using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>
    /// I5 프로그램 아이콘 (0.6.2). 찾는 순서:
    /// ① 등록 정보의 DisplayIcon(아이콘 번호 포함, "파일,2"·"파일,-101"·.ico) → ② MSI 제품 아이콘(Installer\Products\&lt;압축 GUID&gt;\ProductIcon)
    /// → ③ 설치 폴더의 대표 실행 파일(이름이 제품명과 맞는 것, 또는 하나뿐인 실행 파일) → ④ 제거 명령 실행 파일(Windows 폴더·msiexec 제외)
    /// → ⑤ 기본 프로그램 아이콘. 빈칸이 생기지 않습니다. 화면 배율에 맞는 크기로 바로 꺼냅니다(큰 아이콘을 줄이지 않음).
    /// </summary>
    static class AppIcons
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHDefExtractIcon(string pszIconFile, int iIndex, uint uFlags, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint count, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        /// <summary>목록 아이콘 크기: 100% 16, 125% 20, 150% 24, 200% 32.</summary>
        internal static int Px(float factor)
        {
            int px = (int)Math.Round(16 * factor);
            if (px <= 17) return 16; if (px <= 21) return 20; if (px <= 26) return 24; return 32;
        }

        /// <summary>DisplayIcon 값 해석: 따옴표·환경 변수·", 번호" 처리. 번호가 없으면 0.</summary>
        internal static bool ParseSpec(string spec, out string path, out int index)
        {
            path = ""; index = 0;
            if (string.IsNullOrWhiteSpace(spec)) return false;
            string s = Environment.ExpandEnvironmentVariables(spec.Trim());
            var m = Regex.Match(s, "^\"([^\"]+)\"\\s*(?:,\\s*(-?\\d+))?\\s*$");
            if (!m.Success) m = Regex.Match(s, @"^(.+?\.(?:exe|dll|ico|icl|cpl|ocx|mun))\s*(?:,\s*(-?\d+))?\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(s, @"^(.+?)\s*,\s*(-?\d+)\s*$");
            if (!m.Success) m = Regex.Match(s, @"^(.+)$");
            path = Engine.Canon(m.Groups[1].Value.Trim().Trim('"'));
            if (m.Groups.Count > 2 && m.Groups[2].Success) int.TryParse(m.Groups[2].Value, out index);
            return path.Length > 3;
        }

        /// <summary>MSI 제품 코드 → Installer\Products 키 이름(압축 GUID). 형식이 다르면 빈 문자열.</summary>
        internal static string PackedGuid(string productCode)
        {
            Guid g; if (!Guid.TryParse(productCode ?? "", out g)) return "";
            string n = g.ToString("N").ToUpperInvariant(); // 32자리
            Func<string, string> rev = x => new string(x.Reverse().ToArray());
            var sb = new System.Text.StringBuilder();
            sb.Append(rev(n.Substring(0, 8))).Append(rev(n.Substring(8, 4))).Append(rev(n.Substring(12, 4)));
            for (int i = 16; i < 32; i += 2) sb.Append(n[i + 1]).Append(n[i]);
            return sb.ToString();
        }

        /// <summary>MSI 제품 아이콘 파일 경로(기계·사용자 설치 모두 확인). 없으면 빈 문자열.</summary>
        internal static string MsiProductIcon(App a)
        {
            string id = a.Key.Length > 0 ? a.Key.Substring(a.Key.LastIndexOf('\\') + 1) : "";
            string packed = PackedGuid(id); if (packed.Length == 0) return "";
            foreach (var where in new[] { Tuple.Create(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Installer\Products\"), Tuple.Create(RegistryHive.CurrentUser, @"Software\Microsoft\Installer\Products\") })
                try
                {
                    using (var b = Engine.Base(where.Item1, RegistryView.Registry64))
                    using (var k = b.OpenSubKey(where.Item2 + packed))
                        if (k != null) { var v = Engine.S(k, "ProductIcon"); if (v.Length > 0) return v; }
                }
                catch { }
            return "";
        }

        static readonly Regex NotMain = new Regex(@"(?i)^(unins\d*|uninst(all)?\w*|setup|install(er)?|update(r)?|crash\w*|helper|elevate\w*|vc_?redist\w*|dxsetup|7z|au_|un_a)$");

        /// <summary>설치 폴더 맨 위의 대표 실행 파일: 이름이 제품명과 맞는 것 → 아니면 제거기·설치기가 아닌 실행 파일이 하나뿐일 때 그것.</summary>
        internal static string MainExe(App a)
        {
            try
            {
                if (a.Location.Length <= 3 || !Directory.Exists(a.Location)) return "";
                var exes = Directory.EnumerateFiles(a.Location, "*.exe").Take(60).Where(x => !NotMain.IsMatch(Path.GetFileNameWithoutExtension(x))).ToList();
                string name = Engine.Norm(Engine.BareName(a.Name));
                var best = exes.FirstOrDefault(x => { var n = Engine.Norm(Path.GetFileNameWithoutExtension(x)); return n.Length >= 3 && (name.StartsWith(n) || n.StartsWith(name)); });
                if (best != null) return best;
                return exes.Count == 1 ? exes[0] : "";
            }
            catch { return ""; }
        }

        /// <summary>파일의 index번째(음수면 리소스 번호) 아이콘을 size 크기로. 실패하면 null.</summary>
        internal static Bitmap Extract(string file, int index, int size)
        {
            if (file.Length <= 3 || !File.Exists(file) || !Engine.NoLink(file)) return null;
            IntPtr h = IntPtr.Zero, small;
            try
            {
                if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    using (var ic = new Icon(file, size, size)) return Fit(ic.ToBitmap(), size);
                if (SHDefExtractIcon(file, index, 0, out h, out small, (uint)((size << 16) | size)) == 0 && h != IntPtr.Zero)
                { if (small != IntPtr.Zero) DestroyIcon(small); }
                else
                {
                    h = IntPtr.Zero; var arr = new IntPtr[1]; var ids = new uint[1];
                    if (PrivateExtractIcons(file, index, size, size, arr, ids, 1, 0) == 1) h = arr[0];
                }
                if (h == IntPtr.Zero) return null;
                using (var ic = Icon.FromHandle(h)) return Fit(ic.ToBitmap(), size);
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) DestroyIcon(h); }
        }

        static Bitmap Fit(Bitmap b, int size)
        {
            if (b == null || (b.Width == size && b.Height == size)) return b;
            var r = new Bitmap(size, size);
            using (var g = Graphics.FromImage(r)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(b, 0, 0, size, size); }
            b.Dispose(); return r;
        }

        /// <summary>기본 프로그램 아이콘(찾지 못했을 때 빈칸 대신).</summary>
        internal static Bitmap Default(int size)
        {
            var b = Extract(Path.Combine(Engine.Sys, "shell32.dll"), 2, size); // shell32.dll 2번: 일반 프로그램 창 아이콘
            if (b != null) return b;
            using (var ic = new Icon(SystemIcons.Application, size, size)) return Fit(ic.ToBitmap(), size);
        }

        /// <summary>어느 단계에서 아이콘을 찾았는지(시험·상세 정보용).</summary>
        internal static string Source(App a, out string file, out int index)
        {
            file = ""; index = 0;
            if (a.Store) return "";
            string p; int i;
            if (ParseSpec(a.Icon, out p, out i) && File.Exists(p) && !IsMsiexec(p)) { file = p; index = i; return "DisplayIcon"; }
            if (a.Msi || PackedGuid(a.Key.Length > 0 ? a.Key.Substring(a.Key.LastIndexOf('\\') + 1) : "").Length > 0)
            {
                var msi = MsiProductIcon(a);
                if (msi.Length > 0 && ParseSpec(msi, out p, out i) && File.Exists(p)) { file = p; index = i; return "MSI 제품 아이콘"; }
            }
            var main = MainExe(a); if (main.Length > 0) { file = main; return "설치 폴더 실행 파일"; }
            var cmd = Engine.Exe(a.Command);
            if (cmd.Length > 0 && File.Exists(cmd) && !IsMsiexec(cmd) && !Engine.Under(cmd, Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows)))) { file = cmd; return "제거 프로그램"; }
            return "기본 아이콘";
        }

        static bool IsMsiexec(string p) { return string.Equals(Path.GetFileName(p), "msiexec.exe", StringComparison.OrdinalIgnoreCase); }

        /// <summary>프로그램 하나의 아이콘. 못 찾으면 null — 목록은 기본 아이콘(한 장만 만들어 함께 씀)을 붙입니다.</summary>
        internal static Bitmap For(App a, int size)
        {
            if (a.Store) return StoreLogo(a, size);
            string file; int index;
            var src = Source(a, out file, out index);
            Bitmap b = null;
            if (file.Length > 0) b = Extract(file, index, size);
            if (b == null && src == "DisplayIcon")
            {
                // 번호가 틀렸거나 리소스가 없는 경우: 다음 단계로
                var main = MainExe(a); if (main.Length > 0) b = Extract(main, 0, size);
            }
            return b;
        }

        /// <summary>스토어 앱: AppxManifest.xml의 Logo 그림(크기별 파일 중 가장 알맞은 것).</summary>
        internal static Bitmap StoreLogo(App a, int size)
        {
            try
            {
                if (a.Location.Length <= 3) return null;
                var manifest = Path.Combine(a.Location, "AppxManifest.xml"); if (!File.Exists(manifest)) return null;
                var m = Regex.Match(File.ReadAllText(manifest), @"<(?:\w+:)?Logo>([^<]+)</");
                if (!m.Success) return null;
                string rel = m.Groups[1].Value.Trim().Replace('/', '\\');
                string dir = Path.Combine(a.Location, Path.GetDirectoryName(rel) ?? ""), bare = Path.GetFileNameWithoutExtension(rel), ext = Path.GetExtension(rel);
                if (!Directory.Exists(dir)) return null;
                var files = Directory.EnumerateFiles(dir, bare + "*" + ext).ToList();
                if (files.Count == 0) return null;
                string pick = files.FirstOrDefault(f => f.IndexOf("targetsize-" + size + "", StringComparison.OrdinalIgnoreCase) >= 0 && f.IndexOf("altform", StringComparison.OrdinalIgnoreCase) < 0)
                    ?? files.FirstOrDefault(f => f.IndexOf("scale-100", StringComparison.OrdinalIgnoreCase) >= 0) ?? files[0];
                using (var fs = File.OpenRead(pick)) using (var img = Image.FromStream(fs))
                {
                    var r = new Bitmap(size, size);
                    using (var g = Graphics.FromImage(r)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(img, 0, 0, size, size); }
                    return r;
                }
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// U2 마지막 실행 날짜 (0.6.2). 근거: ① Windows 실행 기록(UserAssist — 시작 메뉴·탐색기로 실행한 경로와 시각)
    /// ② 프리페치(C:\Windows\Prefetch\실행파일이름-번호.pf 의 마지막 수정 시각). 프리페치는 경로 없이 이름만 있으므로
    /// 그 프로그램 설치 폴더(맨 위와 한 단계 아래)에 있는 실행 파일 이름과 맞을 때만, 흔한 이름(setup·update 등)은 쓰지 않습니다.
    /// 제거 프로그램 실행은 "사용"으로 보지 않습니다. 기록이 없으면 빈칸(추측 안 함).
    /// </summary>
    static class LastRun
    {
        internal sealed class Index
        {
            public Dictionary<string, DateTime> ByPath = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, DateTime> ByName = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        }

        static readonly Regex Generic = new Regex(@"(?i)^(unins\d*|uninst(all)?\w*|setup|install(er)?|update(r)?|launcher|helper|crashreporter|crashpad_handler|elevate|notification_helper|vc_?redist\w*|dxsetup|python|pythonw|java|javaw|node|cmd|powershell|conhost|rundll32|msiexec|au_|un_a|7z|bootstrapper|service|server|client|app|main|start|run|game)$");

        internal static Index Build()
        {
            var ix = new Index();
            try
            {
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var ua = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist"))
                    if (ua != null)
                        foreach (var g in ua.GetSubKeyNames())
                            using (var c = ua.OpenSubKey(g + @"\Count"))
                            {
                                if (c == null) continue;
                                foreach (var n in c.GetValueNames())
                                {
                                    try
                                    {
                                        var path = Orphans.Rot13(n);
                                        path = ExpandKnownFolder(path);
                                        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                                        var bytes = c.GetValue(n) as byte[]; if (bytes == null || bytes.Length < 68) continue;
                                        long ft = BitConverter.ToInt64(bytes, 60); if (ft <= 0) continue;
                                        var when = DateTime.FromFileTime(ft); var p = Engine.Canon(path); if (p.Length == 0) continue;
                                        DateTime old; if (!ix.ByPath.TryGetValue(p, out old) || when > old) ix.ByPath[p] = when;
                                    }
                                    catch { }
                                }
                            }
            }
            catch { }
            try
            {
                string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
                if (Directory.Exists(pf))
                    foreach (var f in Directory.EnumerateFiles(pf, "*.pf"))
                    {
                        var m = Regex.Match(Path.GetFileName(f), @"^(.+\.EXE)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        var when = File.GetLastWriteTime(f); DateTime old;
                        if (!ix.ByName.TryGetValue(m.Groups[1].Value, out old) || when > old) ix.ByName[m.Groups[1].Value] = when;
                    }
            }
            catch { }
            return ix;
        }

        /// <summary>UserAssist 경로 앞의 알려진 폴더 번호({6D809377-…} 등)를 실제 경로로 바꿉니다.</summary>
        internal static string ExpandKnownFolder(string p)
        {
            var map = new Dictionary<string, Environment.SpecialFolder>(StringComparer.OrdinalIgnoreCase)
            {
                { "{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles },
                { "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86 },
                { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System },
                { "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", Environment.SpecialFolder.SystemX86 },
                { "{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows },
            };
            var m = Regex.Match(p, @"^(\{[0-9A-Fa-f\-]{36}\})\\(.*)$");
            Environment.SpecialFolder sf;
            if (m.Success && map.TryGetValue(m.Groups[1].Value, out sf)) return Path.Combine(Environment.GetFolderPath(sf), m.Groups[2].Value);
            return p;
        }

        /// <summary>프로그램 하나의 마지막 실행 시각과 근거. 없으면 DateTime.MinValue.</summary>
        internal static DateTime For(App a, Index ix, out string source)
        {
            source = ""; DateTime best = DateTime.MinValue;
            if (a.Store) return best;
            var dirs = new List<string>();
            if (a.Location.Length > 3) dirs.Add(a.Location);
            string icon; int idx; if (AppIcons.ParseSpec(a.Icon, out icon, out idx) && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { var d = Path.GetDirectoryName(icon); if (!string.IsNullOrEmpty(d)) dirs.Add(Engine.Canon(d)); }
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            dirs = dirs.Where(d => d.Length > 3 && !Engine.Overlap(d, win) && !Engine.Roots().Any(r => string.Equals(r, d, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (dirs.Count == 0) return best;
            foreach (var kv in ix.ByPath)
                if (!Generic.IsMatch(Path.GetFileNameWithoutExtension(kv.Key)) && dirs.Any(d => Engine.Under(kv.Key, d)) && kv.Value > best) { best = kv.Value; source = "실행 기록"; }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
                try
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (var f in Directory.EnumerateFiles(d, "*.exe").Take(200)) names.Add(Path.GetFileName(f));
                    foreach (var sub in Directory.EnumerateDirectories(d).Take(40))
                        try { foreach (var f in Directory.EnumerateFiles(sub, "*.exe").Take(50)) names.Add(Path.GetFileName(f)); } catch { }
                }
                catch { }
            foreach (var n in names)
            {
                if (Generic.IsMatch(Path.GetFileNameWithoutExtension(n))) continue;
                DateTime w; if (ix.ByName.TryGetValue(n, out w) && w > best) { best = w; source = "프리페치(" + n + ")"; }
            }
            return best;
        }

        internal static string Text(DateTime d) { return d == DateTime.MinValue ? "" : d.ToString("yyyy-MM-dd"); }
    }
}
