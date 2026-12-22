using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>
    /// R1·R2 (1.2.0) 설치 기록: 저장·불러오기, 설치 프로그램 실행, 기록을 근거로 한 흔적 후보·판정·정리·복원.
    /// 기록에 있어도 정리 직전에 다시 확인합니다: 허용된 위치인지, 다른 프로그램이 쓰는지, 설치 뒤 값이 바뀌었는지, 지금 있는 파일을 가리키는지.
    /// </summary>
    static partial class Engine
    {
        internal const string InstallReason = "설치 기록";
        internal const string InstallKey = "설치 키", InstallValue = "설치 값", InstallRevert = "값 되돌리기", SysFile = "설치 파일";
        internal static bool IsInstallKind(string k) { return k == InstallKey || k == InstallValue || k == InstallRevert || k == SysFile; }

        internal static string Quote(string s) { return Q(s); }
        internal static string DirOf(string f) { return Dir(f); }
        internal static int RegQuiet(string args) { return Run(Path.Combine(Sys, "reg.exe"), args, 180000); }

        // ───── 저장 ─────
        internal static string InstallDir { get { return Path.Combine(Data, "Installs"); } }
        static readonly object recLock = new object(); static List<InstallRecord> installs;
        /// <summary>시험용: 기록을 없는 것처럼(이름·경로 추정만으로 얼마나 찾는지 비교).</summary>
        internal static bool InstallsOff;

        internal static List<InstallRecord> InstallRecords()
        {
            if (InstallsOff) return new List<InstallRecord>();
            lock (recLock)
            {
                if (installs != null) return installs.ToList();
                var list = new List<InstallRecord>();
                try
                {
                    if (Directory.Exists(InstallDir))
                        foreach (var f in Directory.EnumerateFiles(InstallDir, "*.json"))
                            try { var r = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<InstallRecord>(File.ReadAllText(f)); if (r != null && r.Items != null && r.Apps != null && r.Dirs != null) { r.File = f; r.Date = r.Date.ToLocalTime(); list.Add(r); } }
                            catch (Exception e) { Log("설치 기록 읽기: " + f + " " + e.Message); }
                }
                catch { }
                installs = list.OrderByDescending(x => x.Date).ToList();
                return installs.ToList();
            }
        }

        internal static void SaveInstall(InstallRecord r)
        {
            Directory.CreateDirectory(InstallDir);
            var name = Regex.Replace(r.Name ?? "", @"[^\p{L}\p{N}\-_. ]", "").Trim(); if (name.Length > 40) name = name.Substring(0, 40); if (name.Length == 0) name = "app";
            r.File = Path.Combine(InstallDir, r.Date.ToString("yyyyMMdd-HHmmss") + "-" + name + ".json");
            File.WriteAllText(r.File, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(r), Encoding.UTF8);
            lock (recLock) installs = null;
            Log("설치 기록 저장: " + r.Name + " — 항목 " + r.Items.Count + "개(확실 " + r.Items.Count(i => i.Sure) + "), 관계없는 변화 " + r.Dropped + "개 제외");
        }

        internal static void DeleteInstall(InstallRecord r)
        {
            var f = Canon(r.File ?? ""); if (!CI.Equals(Canon(Path.GetDirectoryName(f) ?? ""), Canon(InstallDir)) || !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return;
            try { File.Delete(f); } catch { }
            lock (recLock) installs = null;
            Log("설치 기록 삭제: " + r.Name);
        }

        /// <summary>이 프로그램의 설치 기록(여러 번 기록했으면 모두). 목록의 등록(하이브·키)과 이름이 같아야 합니다.</summary>
        internal static List<InstallRecord> InstallsFor(App a)
        {
            if (a.Store || a.RecordsOnly) return new List<InstallRecord>();
            if (a.FromRecord.Length > 0) return InstallRecords().Where(r => CI.Equals(r.File, a.FromRecord)).ToList();
            if (a.Key.Length == 0) return new List<InstallRecord>();
            return InstallRecords().Where(r => r.Apps.Any(x => CI.Equals(x.Key, a.Key) && x.Hive == a.Hive.ToString() && x.View == a.View.ToString() && x.Name == a.Name)).ToList();
        }

        /// <summary>기록에서 프로그램 정보 만들기(이미 다른 방법으로 지웠거나 목록에 등록하지 않는 프로그램).</summary>
        internal static App AppFromRecord(InstallRecord r)
        {
            var x = r.Apps.FirstOrDefault(y => y.Name == r.Name) ?? r.Apps.FirstOrDefault();
            var a = new App { Name = r.Name ?? "", Publisher = r.Publisher ?? "", Version = r.Version ?? "", Location = r.Dirs.FirstOrDefault() ?? "", FromRecord = r.File ?? "" };
            RegistryHive h; RegistryView v; if (x != null && Enum.TryParse(x.Hive, out h) && Enum.TryParse(x.View, out v)) { a.Hive = h; a.View = v; a.Key = x.Key; a.Name = x.Name; }
            return a;
        }

        // ───── 설치 프로그램 실행 ─────
        /// <summary>설치 프로그램(.exe·.msi)을 실행하고 하위 프로세스까지 끝나거나 finished가 참이 될 때까지 기다립니다.</summary>
        internal static int RunInstaller(string file, string args, Func<bool> finished, HashSet<string> images)
        {
            bool msi = file.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
            var psi = msi ? new ProcessStartInfo(Path.Combine(Sys, "msiexec.exe"), "/i " + Q(file) + " " + args) : new ProcessStartInfo(file, args);
            psi.UseShellExecute = false; psi.WorkingDirectory = Path.GetDirectoryName(file);
            IntPtr job = CreateJobObject(IntPtr.Zero, null); var trace = new UninstallTrace { Temp = "" }; Tracing = trace;
            try
            {
                Log("기록하면서 설치 실행: " + file);
                using (var p = Process.Start(psi))
                {
                    bool tracked = job != IntPtr.Zero && AssignProcessToJobObject(job, p.Handle);
                    int calm = 0;
                    while (true)
                    {
                        if (finished()) break;
                        bool running = tracked ? Active(job) > 0 : !p.HasExited;
                        if (running) { calm = 0; if (tracked) SampleJob(job); } else if (++calm >= 8) break; // 2초 동안 아무것도 안 돌면 끝난 것
                        Thread.Sleep(250);
                    }
                    int code = p.HasExited ? p.ExitCode : 0; Log("설치 종료 코드 " + code); return code;
                }
            }
            finally { Tracing = null; foreach (var i in trace.Images) images.Add(i); if (job != IntPtr.Zero) CloseHandle(job); }
        }

        // ───── 위치 허용 ─────
        static readonly Regex NeverDir = new Regex(@"(?i)\\(Windows|Microsoft|Microsoft Shared|WindowsApps|Packages|Installer|System32|SysWOW64|WinSxS|Documents|Desktop|Downloads|Pictures|Videos|Music|System Volume Information|Recovery|PerfLogs|\$Recycle\.Bin)(\\|$)");
        static readonly Regex NeverLeaf = new Regex(@"(?i)\\(Common Files|Programs|Common|Program Files|Program Files \(x86\)|ProgramData|Users|Temp|AppData|Local|LocalLow|Roaming)$");

        /// <summary>설치 기록에 있는 폴더·파일을 정리·복원할 수 있는 위치인지. 추정보다 넓음(Common Files\제작사, C:\제품, 사용자 폴더의 .점 폴더)이지만 Windows·개인 폴더는 여전히 안 됨.</summary>
        internal static bool InstallPlaceOk(string p)
        {
            p = Canon(p); if (p.Length < 5 || Overlap(p, Canon(Data)) || NeverLeaf.IsMatch(p)) return false;
            string win = Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), profile = Canon(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), users = Canon(Path.GetDirectoryName(profile));
            if (Overlap(p, win) || CI.Equals(p, users) || CI.Equals(p, profile) || Roots().Any(r => CI.Equals(r, p) || Under(r, p)) || ShortcutDirs().Any(r => CI.Equals(r, p) || Under(r, p))) return false;
            if (ShortcutDirs().Any(r => Under(p, r))) return true;
            var root = Roots().FirstOrDefault(r => Under(p, r));
            if (root != null) return !NeverDir.IsMatch(p.Substring(root.Length));
            if (Under(p, profile)) return CI.Equals(Path.GetDirectoryName(p), profile) && Path.GetFileName(p).StartsWith(".");
            if (Under(p, users) || NeverDir.IsMatch(p)) return false;
            try { var d = new DriveInfo(Path.GetPathRoot(p)); return d.IsReady && d.DriveType == DriveType.Fixed; } catch { return false; }
        }

        static readonly Regex Runtime = new Regex(@"^(vcruntime|msvc[pr]|mfc|atl|concrt|vccorlib|vcomp|vcamp|ucrtbase|api-ms-|d3d|dx|xinput|xaudio|x3daudio|xapofx|openal|wrap_oal|opencl|vulkan|gdiplus|physx|nvapi|amd|ati|WebView2|msxml|dotnet|mscore)", RegexOptions.IgnoreCase);
        internal static bool SharedRuntime(string path) { return Runtime.IsMatch(path.Substring(path.LastIndexOf((char)92) + 1)) || path.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) && !File.Exists(path); }

        static bool SysFilePlace(string p)
        {
            string d = Canon(Path.GetDirectoryName(p) ?? ""), win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return new[] { Sys, Path.Combine(Sys, "drivers"), Path.Combine(win, "SysWOW64"), Path.Combine(win, "Fonts") }.Any(x => CI.Equals(Canon(x), d));
        }

        /// <summary>기록으로 정리·복원할 수 있는 레지스트리 위치(비교 때와 같은 범위, 최상위 공용 키 제외).</summary>
        internal static bool InstallKeyOk(RegistryHive h, RegistryView v, string path, bool whole)
        {
            if (h != RegistryHive.LocalMachine && h != RegistryHive.CurrentUser) return false;
            if (!path.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase)) return !whole && CI.Equals(path, "SOFTWARE");
            string rel = path.Substring(9); if (InstallSnapshot.RegArea(rel) != 2) return false;
            if (!whole) return true;
            var parts = rel.Split('\\');
            if (parts.Length == 1) return !ReservedKeys.Any(r => CI.Equals(r, parts[0]));
            string x = parts[0].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? rel.Substring(12) : rel; if (x.IndexOf('\\') < 0) return !ReservedKeys.Any(r => CI.Equals(r, x));
            if (Regex.IsMatch(x, @"^Classes\\(CLSID|Interface|TypeLib|Applications|AppID|\*|Directory|Folder|Drive|AllFilesystemObjects|DesktopBackground|WOW6432Node|SystemFileAssociations|MIME|Protocols|Unknown|AudioCD|DVD)$", RegexOptions.IgnoreCase)) return false; // 여러 프로그램이 함께 쓰는 묶음 키
            return !(x.StartsWith(@"Microsoft\", StringComparison.OrdinalIgnoreCase) && !InstallSnapshotLeaf(x)); 
        }
        /// <summary>Microsoft 아래는 허용 목록의 "안쪽" 키만(목록 키 자체는 안 됨).</summary>
        static bool InstallSnapshotLeaf(string x) { return InstallSnapshot.RegArea(x.Substring(0, x.LastIndexOf('\\'))) == 2; }

        // ───── 후보 ─────
        internal static List<Hit> InstallHits(App a)
        {
            var hits = new List<Hit>();
            foreach (var r in InstallsFor(a)) foreach (var i in r.Items)
                {
                    RegistryHive h = RegistryHive.LocalMachine; RegistryView v = RegistryView.Registry64;
                    if (!string.IsNullOrEmpty(i.Hive)) Enum.TryParse(i.Hive, out h); if (!string.IsNullOrEmpty(i.View)) Enum.TryParse(i.View, out v);
                    var hit = new Hit { Kind = i.Kind, Path = i.Path, Hive = h, View = v, Reason = InstallReason, Ref = r.File ?? "", Src = "설치 기록 " + r.Date.ToString("yyyy-MM-dd"), Owner = a, Target = i.Kind == InstallValue || i.Kind == InstallRevert ? i.Value ?? "" : "", Sure = i.Sure };
                    if (InstallExists(hit, i) && !hits.Any(x => x.Kind == hit.Kind && x.Hive == hit.Hive && x.View == hit.View && CI.Equals(x.Path, hit.Path) && CI.Equals(x.Target, hit.Target))) hits.Add(hit);
                }
            return hits;
        }

        static bool InstallExists(Hit h, InstallItem i)
        {
            try
            {
                if (h.Kind == "폴더") return Directory.Exists(h.Path);
                if (h.Kind == "파일" || h.Kind == "바로가기" || h.Kind == SysFile) return File.Exists(h.Path);
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path))
                {
                    if (h.Kind == InstallKey || h.Kind == "서비스") return k != null;
                    bool has = k != null && k.GetValueNames().Contains(h.Target, StringComparer.OrdinalIgnoreCase);
                    if (h.Kind == InstallValue) return has;
                    if (h.Kind == InstallRevert) return k != null && (!has || !SameValue(SaveValue(k, h.Target), i.Old)); // 이미 원래 값이면 할 일 없음
                }
            }
            catch { }
            return false;
        }

        internal static bool SameValue(string a, string b)
        {
            if (a == b) return true; if (a == null || b == null) return false;
            var x = a.Split('\n'); var y = b.Split('\n'); return x.Length == 3 && y.Length == 3 && x[0] == y[0] && x[2] == y[2];
        }

        static string ValueText(string saved) { try { var l = saved.Split('\n'); return l[0] == "String" || l[0] == "ExpandString" || l[0] == "MultiString" ? Encoding.UTF8.GetString(Convert.FromBase64String(l[2])).Replace("\0", " | ") : l[0]; } catch { return ""; } }

        /// <summary>글자 안의 경로가 지금 있는지(있으면 그 경로). 지운 프로그램 폴더·Windows 폴더는 빼고 봅니다.</summary>
        static string LiveIn(string text, List<string> dirs)
        {
            var m = Regex.Match(Environment.ExpandEnvironmentVariables(text ?? ""), @"[A-Za-z]:\\[^""*?<>|,;]+"); if (!m.Success) return null;
            var e = Exe("\"" + m.Value + "\""); var p = e.Length > 0 ? e : Canon(m.Value.Trim());
            return p.Length > 3 && !InWindows(p) && !dirs.Any(d => Overlap(d, p)) && (File.Exists(p) || Directory.Exists(p)) ? p : null;
        }

        // ───── 판정 ─────
        internal static Verdict JudgeInstall(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            var rec = InstallsFor(c.A).FirstOrDefault(r => CI.Equals(r.File ?? "", h.Ref));
            var i = rec == null ? null : rec.Items.FirstOrDefault(x => x.Kind == h.Kind && CI.Equals(x.Path, h.Path) && (string.IsNullOrEmpty(x.Hive) || x.Hive == h.Hive.ToString() && x.View == h.View.ToString()) && (h.Target.Length == 0 || CI.Equals(x.Value ?? "", h.Target)));
            if (i == null) return Block(out why, "설치 기록에 없음");
            if (!InstallExists(h, i)) return Block(out why, "이미 없음");
            string tail = i.Sure ? "설치할 때 새로 생김(설치 기록: " + i.Why + ")" : "설치하는 동안 생겼지만 이 프로그램 것인지 불확실(같은 시각 다른 프로그램일 수 있음)";
            Verdict ok = i.Sure ? Verdict.Safe : Verdict.Confirm; string head = i.Sure ? "안전: " : "확인 필요: ";
            if (h.Kind == "폴더" || h.Kind == "파일" || h.Kind == "바로가기")
            {
                bool file = h.Kind != "폴더";
                if (!NoLink(h.Path)) return Block(out why, "연결 경로 포함");
                if (!InstallPlaceOk(h.Path)) return Block(out why, "Windows·공용·개인 폴더 보호");
                if (!Movable(h.Path)) return Block(out why, "이동식·네트워크 드라이브 — 안전한 격리 이동 미지원");
                var other = c.UsedByOther(h.Path, file); if (other != null) return Block(out why, "다른 프로그램이 사용 중: " + other);
                var run = c.RunningUnder(h.Path, file); if (run != null) return Block(out why, "실행 중인 프로세스: " + Path.GetFileName(run));
                if (!file && i.Value != null)
                {
                    var known = new HashSet<string>(i.Value.Split('|'), CI); string extra = null;
                    try { extra = Directory.EnumerateFileSystemEntries(h.Path).Select(Path.GetFileName).FirstOrDefault(x => !known.Contains(x)); } catch { }
                    if (extra != null) { why = "확인 필요: 설치 기록의 상위 폴더지만, 설치 뒤 다른 항목이 추가됨(" + extra + ")"; return Verdict.Confirm; }
                }
                if (h.Kind == "바로가기") { var target = Canon(LinkTarget(h.Path)); if (target.Length > 3 && File.Exists(target) && !InWindows(target) && !rec.Dirs.Any(d => Under(target, d))) return Block(out why, "대상 파일이 있음 — 다른 프로그램일 수 있음"); }
                why = head + tail; return ok;
            }
            if (h.Kind == SysFile)
            {
                if (!SysFilePlace(h.Path) || !NoLink(h.Path)) return Block(out why, "허용된 Windows 폴더가 아님");
                if (SharedRuntime(h.Path)) return Block(out why, "공용 구성요소(다른 프로그램도 사용)");
                foreach (var v in new[] { RegistryView.Registry64, RegistryView.Registry32 }) using (var b = Base(RegistryHive.LocalMachine, v)) using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs"))
                        if (k != null) { int n = 0; try { n = Convert.ToInt32(k.GetValue(h.Path, 0)); } catch { } if (n > 0) return Block(out why, "공유 파일로 등록되어 있음(사용 " + n + "곳)"); }
                why = "확인 필요: Windows 폴더에 설치할 때 새로 생긴 파일 — 다른 프로그램도 쓸 수 있어 직접 판단"; return Verdict.Confirm;
            }
            if (h.Kind == "서비스")
            {
                string name = h.Path.Substring(h.Path.LastIndexOf('\\') + 1); if (!CI.Equals(h.Path, ServicesKey + "\\" + name)) return Block(out why, "서비스 경로 오류");
                if (c.Dependents.Contains(name)) return Block(out why, "다른 서비스가 이 서비스에 의존");
                using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(h.Path))
                {
                    int type = 0; try { type = Convert.ToInt32(k.GetValue("Type", 0)); } catch { }
                    string img = S(k, "ImagePath"), file = ServiceFile(img); bool gone = file.Length > 3 && State(file) == "없음", inDirs = rec.Dirs.Any(d => RefersTo(img, d));
                    if ((type & 0x0B) != 0 && !gone) return Block(out why, "드라이버 파일이 아직 있음 — 직접 확인 필요");
                    if (img.IndexOf("svchost", StringComparison.OrdinalIgnoreCase) >= 0) return Block(out why, "Windows 공용 서비스 호스트");
                    if (!gone && !inDirs) return Block(out why, "실행 파일이 이 프로그램 폴더가 아님");
                }
                why = head + tail + " — 중지 후 삭제(백업)"; return ok;
            }
            if (!InstallKeyOk(h.Hive, h.View, h.Path, h.Kind == InstallKey)) return Block(out why, "보호 레지스트리 위치");
            using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path))
            {
                if (h.Kind == InstallKey)
                {
                    foreach (var o in c.Others.Where(o => o.Location.Length > 3)) { int n = 0; if (Mentions(k, o.Location, ref n, 0)) return Block(out why, "다른 프로그램을 가리킴: " + o.Name); }
                    var live = Orphans.LivePath(k);
                    if (live != null && !rec.Dirs.Any(d => Overlap(d, live))) { why = "확인 필요: 설치할 때 생긴 키지만 지금 있는 파일·폴더를 가리킴(" + live + ")"; return Verdict.Confirm; }
                    if (i.Value != null)
                    {
                        var known = new HashSet<string>(i.Value.Split('|'), CI); var extra = KeyNames(k).FirstOrDefault(x => !known.Contains(x));
                        if (extra != null) { why = "확인 필요: 설치할 때 생긴 묶음 키지만, 설치 뒤 다른 등록이 추가됨(" + extra + ") — 다른 프로그램 것일 수 있음"; return Verdict.Confirm; }
                    }
                    why = head + tail; return ok;
                }
                bool has = k != null && k.GetValueNames().Contains(h.Target, StringComparer.OrdinalIgnoreCase); string now = has ? SaveValue(k, h.Target) : null;
                if (h.Kind == InstallValue)
                {
                    if (!SameValue(now, i.New)) return Block(out why, "설치 뒤 다른 값으로 바뀜 — 그대로 둠");
                    var live = LiveIn(ValueText(now), rec.Dirs) ?? LiveIn(h.Target, rec.Dirs); if (live != null) return Block(out why, "지금 있는 파일을 가리킴: " + live);
                    why = head + tail; return ok;
                }
                // 값 되돌리기
                if (has && !SameValue(now, i.New)) return Block(out why, "설치 뒤 다른 값으로 바뀜 — 그대로 둠");
                string old = ValueText(i.Old); var m = Regex.Match(Environment.ExpandEnvironmentVariables(old), @"[A-Za-z]:\\[^""*?<>|,;]+");
                if (m.Success) { var e = Exe(old); var p = e.Length > 0 ? e : Canon(m.Value.Trim()); if (p.Length > 3 && State(p) == "없음") return Block(out why, "원래 값이 가리키던 파일이 이제 없음 — 되돌리지 않음"); }
                why = "안전: 설치가 바꾼 값을 설치 전 값으로 되돌림(" + Short(ValueText(i.New)) + " → " + Short(old) + ")"; return Verdict.Safe;
            }
        }

        static string Short(string s) { s = (s ?? "").Replace("\r", " ").Replace("\n", " "); return s.Length == 0 ? "(빈 값)" : s.Length > 60 ? s.Substring(0, 60) + "…" : s; }

        static bool Mentions(RegistryKey k, string dir, ref int n, int depth)
        {
            if (k == null || ++n > 300) return false;
            foreach (var v in k.GetValueNames()) if (RefersTo(S(k, v), dir)) return true;
            if (depth < 5) foreach (var s in k.GetSubKeyNames()) using (var sk = k.OpenSubKey(s)) if (Mentions(sk, dir, ref n, depth + 1)) return true;
            return false;
        }

        /// <summary>키 안의 하위 키 이름(최대 4단계·500개). 설치 뒤 추가된 것이 있는지 비교용.</summary>
        internal static List<string> KeyNames(RegistryKey k)
        {
            var r = new List<string>(); Action<RegistryKey, string, int> walk = null;
            walk = (key, at, d) => { if (key == null || r.Count > 500) return; foreach (var n in key.GetSubKeyNames()) { var p = at.Length == 0 ? n : at + "\\" + n; r.Add(p); if (d < 3) try { using (var s = key.OpenSubKey(n)) walk(s, p, d + 1); } catch { } } };
            walk(k, "", 0); return r;
        }

        static string ServiceFile(string img)
        {
            var s = Environment.ExpandEnvironmentVariables(img ?? "").Trim(); if (s.StartsWith(@"\??\")) s = s.Substring(4);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(win, s.Substring(12)); else if (s.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(win, s);
            var e = Exe(s); return e.Length > 0 ? e : Canon(s);
        }

        // ───── 정리·복원 ─────
        internal static void CleanInstall(Hit h, Backup e, string dir, List<Backup> entries)
        {
            if (h.Kind == InstallKey)
            {
                e.BackupName += ".reg"; string path = Path.Combine(dir, e.BackupName);
                if (Reg("export " + Q(Native(h.Hive, h.Path)) + " " + Q(path) + " /y /reg:" + (h.View == RegistryView.Registry32 ? "32" : "64")) != 0 || !File.Exists(path)) throw new Exception("레지스트리 백업 실패");
                entries.Add(e); Manifest(dir, entries);
                using (var b = Base(h.Hive, h.View)) b.DeleteSubKeyTree(h.Path, false);
                e.State = "moved"; Manifest(dir, entries);
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path)) if (k != null) throw new Exception("레지스트리 항목 남음");
            }
            else if (h.Kind == InstallValue || h.Kind == InstallRevert)
            {
                var item = InstallsFor(h.Owner).Where(r => CI.Equals(r.File, h.Ref)).SelectMany(r => r.Items).First(x => x.Kind == h.Kind && CI.Equals(x.Path, h.Path) && x.Hive == h.Hive.ToString() && x.View == h.View.ToString() && CI.Equals(x.Value ?? "", h.Target));
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path, true))
                {
                    if (k == null) throw new Exception("키 없음");
                    bool has = k.GetValueNames().Contains(h.Target, StringComparer.OrdinalIgnoreCase);
                    e.BackupName += ".val"; e.Value = h.Target;
                    File.WriteAllText(Path.Combine(dir, e.BackupName), has ? SaveValue(k, h.Target) : "없음");
                    entries.Add(e); Manifest(dir, entries);
                    if (has) k.DeleteValue(h.Target, false);
                    if (h.Kind == InstallRevert) LoadValue(k, item.Old, h.Target);
                }
                e.State = "moved"; Manifest(dir, entries);
            }
            else if (h.Kind == SysFile)
            {
                if (!SameVolume(h.Path, BackupRoot)) e.Store = Path.Combine(StoreDir(h.Path, dir), e.BackupName);
                entries.Add(e); Manifest(dir, entries);
                try { File.Move(h.Path, StoredAt(e, dir)); }
                catch (IOException) when (File.Exists(h.Path) && InUse(h.Path))
                {
                    if (!MoveFileEx(h.Path, StoredAt(e, dir), 4)) throw new Exception("사용 중 — 재부팅 이동 예약 실패");
                    e.State = "reboot-pending"; Manifest(dir, entries); NeedReboot("사용 중이던 파일을 재부팅 때 백업으로 옮기도록 예약: " + Path.GetFileName(h.Path)); return;
                }
                e.State = "moved"; Manifest(dir, entries);
            }
            else throw new Exception("지원하지 않는 설치 기록 항목");
        }

        internal static void RestoreInstall(Backup e, string src)
        {
            if (!NoLink(src) || !File.Exists(src)) throw new Exception("백업 없음");
            if (e.Kind == SysFile)
            {
                var dest = Canon(e.Path); if (!SysFilePlace(dest) || State(dest) != "없음") throw new Exception("복원 경로 충돌/보호");
                File.Move(src, dest); return;
            }
            RegistryHive h; RegistryView v; if (!Enum.TryParse(e.Hive, out h) || !Enum.TryParse(e.View, out v) || !InstallKeyOk(h, v, e.Path, e.Kind == InstallKey)) throw new Exception("복원 위치 오류");
            if (e.Kind == InstallKey)
            {
                using (var b = Base(h, v)) using (var k = b.OpenSubKey(e.Path)) if (k != null) throw new Exception("기존 등록 충돌");
                string prefix = (h == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE\\" : "HKEY_CURRENT_USER\\") + e.Path;
                foreach (string line in File.ReadLines(src))
                {
                    if (line.StartsWith("[-")) throw new Exception("삭제 명령 금지");
                    if (line.StartsWith("[") && line.EndsWith("]") && !(CI.Equals(line.Substring(1, line.Length - 2), prefix) || Under(line.Substring(1, line.Length - 2), prefix))) throw new Exception("백업 범위 오류");
                }
                if (Reg("import " + Q(src) + " /reg:" + (v == RegistryView.Registry32 ? "32" : "64")) != 0) throw new Exception("복원 실패");
                return;
            }
            // 값: 정리 직전 상태로
            string text = File.ReadAllText(src);
            using (var b = Base(h, v)) using (var k = b.CreateSubKey(e.Path))
            {
                bool has = k.GetValueNames().Contains(e.Value ?? "", StringComparer.OrdinalIgnoreCase);
                if (e.Kind == InstallValue && has) throw new Exception("기존 값 충돌");
                if (has) k.DeleteValue(e.Value ?? "", false);
                if (text != "없음") LoadValue(k, text, e.Value ?? "");
            }
        }

        internal static string InstallText(Hit h)
        {
            string at = Native(h.Hive, h.Path) + (h.View == RegistryView.Registry32 ? " (32비트)" : "");
            return h.Kind == SysFile ? h.Path : h.Kind == InstallKey ? at : at + " [" + (h.Target.Length == 0 ? "(기본값)" : h.Target) + "]";
        }

        /// <summary>설치 기록 후보를 검사 결과에 넣습니다. 같은 위치의 추정 후보는 기록(근거가 더 강함)으로 바꾸고, 불확실한 기록은 추정 후보가 있으면 뺍니다.</summary>
        internal static void MergeInstallHits(App a, Report r)
        {
            var mine = InstallHits(a); if (mine.Count == 0) return;
            Func<string, bool> regKind = k => k == "레지스트리" || k == "연결 등록" || k == RecordKey || k == InstallKey;
            Func<Hit, Hit, bool> same = (x, y) => CI.Equals(x.Path, y.Path) && (x.Kind == y.Kind && CI.Equals(x.Target, y.Target) || (x.Kind == "폴더" || x.Kind == "파일" || x.Kind == "바로가기" || x.Kind == "서비스") && x.Kind == y.Kind || regKind(x.Kind) && regKind(y.Kind) && x.Hive == y.Hive && (x.View == y.View || x.Hive == RegistryHive.CurrentUser));
            mine.RemoveAll(m => !m.Sure && r.Hits.Any(x => same(x, m)));
            r.Hits.RemoveAll(x => mine.Any(m => same(x, m)));
            r.Hits.AddRange(mine);
            foreach (var rec in InstallsFor(a)) r.Notes.Add("설치 기록 사용: " + rec.Date.ToString("yyyy-MM-dd HH:mm") + " — 기록 " + rec.Items.Count + "개 중 남아 있는 것 " + mine.Count(m => CI.Equals(m.Ref, rec.File)) + "개");
        }
    }
}
