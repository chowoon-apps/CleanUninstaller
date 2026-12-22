using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>N14 추천 단계. 엔진 판정(확인 필요/정리 불가)과 별개로, 사용자가 고르기 쉽게 붙이는 "추천"입니다. 정리 추천도 "안전" 판정이 아닙니다.</summary>
    enum Tier { Recommend, Judge, Keep, Blocked }

    static class Tiers
    {
        public static string Label(Tier t) { return t == Tier.Recommend ? "정리 추천" : t == Tier.Judge ? "직접 판단" : t == Tier.Keep ? "유지 권장" : "정리 불가"; }
        public static System.Drawing.Color Color(Tier t)
        {
            return t == Tier.Recommend ? System.Drawing.Color.FromArgb(46, 160, 67) : t == Tier.Judge ? System.Drawing.Color.FromArgb(220, 170, 20) : t == Tier.Keep ? System.Drawing.Color.FromArgb(215, 58, 73) : System.Drawing.Color.FromArgb(140, 140, 140);
        }
        /// <summary>목록 앞에 붙일 색 동그라미(16px). 컬러 이모지는 WinForms 목록에서 흑백으로 그려질 수 있어 직접 그립니다.</summary>
        public static System.Windows.Forms.ImageList Images()
        {
            var il = new System.Windows.Forms.ImageList { ImageSize = new System.Drawing.Size(16, 16), ColorDepth = System.Windows.Forms.ColorDepth.Depth32Bit };
            foreach (Tier t in Enum.GetValues(typeof(Tier)))
            {
                var bmp = new System.Drawing.Bitmap(16, 16);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var b = new System.Drawing.SolidBrush(Color(t)))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);
                    g.FillEllipse(b, 2, 2, 11, 11);
                    if (t == Tier.Blocked) using (var p = new System.Drawing.Pen(System.Drawing.Color.White, 2)) g.DrawLine(p, 4, 7.5f, 11, 7.5f);
                }
                il.Images.Add(bmp);
            }
            return il;
        }
    }

    /// <summary>
    /// N7 주인 없는 흔적: 폴더 분석 결과의 최상위·2단계 폴더 가운데 지금 설치된 어떤 프로그램과도 연결되지 않는 폴더를 찾습니다.
    /// 이름만이 근거라서 "안전"은 없고, 모든 후보는 기존 판정 엔진(수동 흔적 검사와 같은 규칙)을 거쳐 "확인 필요" 또는 "정리 불가"가 됩니다.
    /// 이 목록에서 바로 지우지 않고, [흔적 검사로 확인] 또는 [선택한 흔적 정리…](N12)를 거쳐야 정리됩니다.
    /// 0.6.0: 게임 세이브 연결(N13), 원래 프로그램 이름 표(N14a), 포터블 프로그램 감지(N8), 추천 단계(N14).
    /// </summary>
    static partial class Orphans
    {
        public sealed class Item { public FolderStat Stat; public string Vendor = ""; public Verdict Verdict; public string Why; public Tier Tier = Tier.Judge; public string Alias = ""; public bool Ghost, RecordsOnly; /* 1.1.0: 폴더 없이 기록만 남은 지운 프로그램 */ }
        /// <summary>주인이 확인되어 목록에서 뺀 폴더(보고서용).</summary>
        public sealed class Excluded { public string Path, Why; }

        public const int RecentDays = 7, OldDays = 182;

        // Windows·드라이버·공용 구성요소 이름(정규화). 이 이름이나 접두어로 시작하는 폴더는 후보로 보지 않습니다.
        static readonly HashSet<string> SystemNames = new HashSet<string>(new[] {
            "packages","temp","tmp","d3dscache","connecteddevicesplatform","crashdumps","comms","placeholdertilelogofolder","publishers",
            "virtualstore","peerdistrepub","packagecache","packagemanagement","uninstallinformation","commonfiles","internetexplorer",
            "referenceassemblies","msbuild","modifiablewindowsapps","usoshared","usoprivate","ssh","softwaredistribution","cleanuninstaller",
            "applicationdata","desktop","documents","startmenu","templates","favorites","history","cookies","programs","history","identities",
            "windowsapps","dotnet","iconcache","fontcache","assembly","installer","winsxs","system32","servicing","wer","diagnostics","oem",
            "isolatedstorage","toastnotificationmanagercompat","speech","comgr","whesvc","crossdevice","mygames","savedgames","propagation","appdata","localstate",
            "hyperv","onlineservices","windowsnt","commonfilesx86","dell","hp","lenovo","asus","acer","msi","samsung","lg","dolby","synaptics","elan","waves","conexant","killer","rivet"
        });
        static readonly string[] SystemPrefixes = { "microsoft", "windows", "nvidia", "intel", "amd", "realtek", "regid", "dotnet", "msedge", "edge" };

        /// <summary>Windows·드라이버·공용 구성요소 이름이거나, Common·Backup처럼 어느 프로그램 것인지 알 수 없는 일반 이름인지.</summary>
        internal static bool IsSystem(string name)
        {
            if (name.StartsWith("{") || name.StartsWith(".") || name.StartsWith("$")) return true;
            string n = Engine.Norm(name);
            return n.Length == 0 || SystemNames.Contains(n) || SystemPrefixes.Any(p => n.StartsWith(p)) || Engine.IsGenericName(n);
        }

        static readonly Regex SaveName = new Regex(@"^(saved?|saves|savegames?|savedata|savefiles?|userdata|profiles?)$", RegexOptions.IgnoreCase);

        // ───────────────────────── N14a 원래 프로그램 이름 표 ─────────────────────────
        internal sealed class Alias { public string Folder, Program; public string[] Keys; }
        /// <summary>폴더 이름만 봐서는 어느 프로그램 것인지 알기 어려운 폴더. 실사용 보고서나 사용자가 확인한 것만 넣습니다(추측으로 늘리지 않음).</summary>
        internal static readonly Alias[] Aliases = {
            new Alias { Folder = "piriform", Program = "CCleaner", Keys = new[] { "ccleaner" } },
            new Alias { Folder = "bsxcache", Program = "BlueStacks", Keys = new[] { "bluestacks" } },
            new Alias { Folder = "nemuserver", Program = "MuMu Player (NetEase)", Keys = new[] { "mumu" } },
            new Alias { Folder = "unrealenginelauncher", Program = "Epic Games Launcher", Keys = new[] { "epicgameslauncher" } },
        };
        internal static Alias AliasOf(string norm) { return Aliases.FirstOrDefault(a => a.Folder == norm); }

        // ───────────────────────── N13 게임 세이브 ─────────────────────────
        /// <summary>에뮬레이터 세이브 폴더(정규화 이름 → 번호 종류). 안쪽의 번호 폴더를 하나씩 판단합니다.</summary>
        internal static readonly Dictionary<string, string> SaveRoots = new Dictionary<string, string> {
            { "goldbergsteamemusaves", "Steam" }, { "gsesaves", "Steam" }, { "goldberguplayemusaves", "Ubisoft" } };
        /// <summary>확인된 Ubisoft 제품 번호 ↔ 게임 실행 파일. Ubisoft 에뮬레이터 설정 파일(upc_r2.ini)에는 게임 번호가 없어서 이 표로 연결합니다(실사용 확인분만).</summary>
        internal static readonly Dictionary<string, string> KnownUbisoft = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "4553", "anno1800.exe" } };

        internal sealed class EmuGame { public string App, Dir, SavePath = "", SaveExt = ""; public List<string> Exes = new List<string>(); }

        /// <summary>upc_r2.ini에서 SavePath·SaveExtension 두 값만 읽습니다. 사용자 이름·이메일 같은 다른 줄은 읽지 않습니다.</summary>
        internal static void ParseUpc(string text, out string savePath, out string saveExt)
        {
            savePath = ""; saveExt = "";
            foreach (var line in (text ?? "").Split('\n'))
            {
                var m = Regex.Match(line, @"^\s*(SavePath|SaveExtension)\s*=\s*(.*?)\s*$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                if (m.Groups[1].Value.Equals("SavePath", StringComparison.OrdinalIgnoreCase)) savePath = m.Groups[2].Value.Trim('"');
                else saveExt = m.Groups[2].Value.Trim('"');
            }
        }

        // ───────────────────────── N8 포터블 프로그램 ─────────────────────────
        internal sealed class Portable
        {
            public string Exe, Source; public DateTime LastRun; public bool Alive;
            public List<string> Keys = new List<string>(); public List<string> Vendors = new List<string>();
            public string Label { get { return Path.GetFileName(Exe) + " (" + Exe + ", 근거: " + Source + (LastRun > DateTime.MinValue ? ", 최근 실행 " + LastRun.ToString("yyyy-MM-dd") : "") + ")"; } }
        }

        static readonly Regex ToolExe = new Regex(@"^(unins.*|uninstall.*|setup.*|install.*|update.*|updater|msiexec|rundll32|helper|launcher|crashpad.*|crashreport.*|vc_?redist.*|dxwebsetup)$");
        static readonly Regex PlainDir = new Regex(@"^(bin|bin64|bin32|app|application|x64|x86|win64|win32|release|debug|portable|tools|tool|downloads|desktop|documents|onedrive|programs|programfiles|programfilesx86|users|public|games)$");

        /// <summary>UserAssist 값 이름은 ROT13으로 섞여 있습니다.</summary>
        internal static string Rot13(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c >= 'a' && c <= 'z') sb.Append((char)('a' + (c - 'a' + 13) % 26));
                else if (c >= 'A' && c <= 'Z') sb.Append((char)('A' + (c - 'A' + 13) % 26));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        sealed class Owners
        {
            public List<string> Keys = new List<string>();            // 설치된 프로그램 이름 근거(전체·짧은·버전 뺀 이름)
            public HashSet<string> Vendors = new HashSet<string>();     // 설치된 프로그램의 제작사(법인 표기 뺀 이름)
            public List<string> Paths = new List<string>();            // 설치 위치·등록 실행 파일 폴더·에뮬레이터 SavePath
            public List<KeyValuePair<string, string>> Refs = new List<KeyValuePair<string, string>>(); // (참조 값, 출처) 서비스·자동 실행·예약 작업·PATH
            public List<Portable> Portables = new List<Portable>();
            public Dictionary<string, string> SteamIds = new Dictionary<string, string>(), UbiIds = new Dictionary<string, string>();
            public List<EmuGame> UbiEmu = new List<EmuGame>();
        }

        /// <summary>등록 없이 설치된 프로그램도 Windows 서비스·자동 실행·예약 작업·PATH에는 흔적이 있습니다. 이런 참조가 있는 폴더는 사용 중으로 봅니다.</summary>
        static void CollectRefs(Owners o)
        {
            Action<string, string> add = (v, src) => { if (!string.IsNullOrEmpty(v)) o.Refs.Add(new KeyValuePair<string, string>(Environment.ExpandEnvironmentVariables(v), src)); };
            try
            {
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    if (k != null)
                        foreach (var n in k.GetSubKeyNames())
                            using (var sk = k.OpenSubKey(n))
                                if (sk != null) { add(Convert.ToString(sk.GetValue("ImagePath")), "Windows 서비스 " + n); using (var p = sk.OpenSubKey("Parameters")) if (p != null) add(Convert.ToString(p.GetValue("ServiceDll")), "Windows 서비스 " + n); }
            }
            catch { }
            foreach (var h in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var v in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" })
                        try
                        {
                            using (var b = Engine.Base(h, v)) using (var k = b.OpenSubKey(key))
                                if (k != null) foreach (var n in k.GetValueNames()) add(Convert.ToString(k.GetValue(n)), "자동 실행 " + n);
                        }
                        catch { }
            try
            {
                string tasks = Path.Combine(Engine.Sys, "Tasks");
                foreach (var f in Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories))
                    try
                    {
                        if (new FileInfo(f).Length > 1024 * 1024) continue;
                        foreach (Match m in Regex.Matches(File.ReadAllText(f), @"<(Command|WorkingDirectory)>([^<]+)</")) add(m.Groups[2].Value, "예약 작업 " + Path.GetFileName(f));
                    }
                    catch { }
            }
            catch { }
            foreach (var target in new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User })
                try { foreach (var p in (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';')) if (p.Trim().Length > 3) add(p.Trim().TrimEnd('\\') + "\\", "PATH 환경 변수"); }
                catch { }
        }

        /// <summary>N13: 설치된 게임의 Steam·Ubisoft 번호와 에뮬레이터 설정(읽기만, 실행·DLL 로드 없음).</summary>
        static void CollectGames(Owners o, List<App> apps)
        {
            // Ubisoft Connect 정식 설치: HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\<번호>\InstallDir
            try
            {
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (var k = b.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs"))
                    if (k != null)
                        foreach (var id in k.GetSubKeyNames().Where(x => Regex.IsMatch(x, @"^\d{1,10}$")))
                            using (var sk = k.OpenSubKey(id))
                            {
                                var dir = (Engine.S(sk, "InstallDir") ?? "").Replace('/', '\\').TrimEnd('\\');
                                if (dir.Length > 3 && Directory.Exists(dir)) o.UbiIds[id] = Path.GetFileName(dir);
                            }
            }
            catch { }
            // Steam 정식 설치: 제거 목록의 "Steam App <번호>" 키, 라이브러리의 appmanifest_<번호>.acf
            foreach (var a in apps)
            {
                var m = Regex.Match(a.Key ?? "", @"\\Steam App (\d{1,10})$", RegexOptions.IgnoreCase);
                if (m.Success) o.SteamIds[m.Groups[1].Value] = a.Name;
            }
            try
            {
                string steam = null;
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(@"Software\Valve\Steam")) if (k != null) steam = Engine.S(k, "SteamPath").Replace('/', '\\');
                if (!string.IsNullOrEmpty(steam) && Directory.Exists(steam))
                {
                    var libs = new List<string> { steam };
                    var vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf) && new FileInfo(vdf).Length < 1024 * 1024)
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), @"""path""\s+""([^""]+)""")) libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                    foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
                        try
                        {
                            foreach (var f in Directory.EnumerateFiles(Path.Combine(lib, "steamapps"), "appmanifest_*.acf").Take(2000))
                            {
                                var id = Regex.Match(Path.GetFileName(f), @"appmanifest_(\d+)\.acf").Groups[1].Value;
                                if (id.Length == 0) continue;
                                string name = id;
                                try { var nm = Regex.Match(File.ReadAllText(f), @"""name""\s+""([^""]+)"""); if (nm.Success) name = nm.Groups[1].Value; } catch { }
                                o.SteamIds[id] = name;
                            }
                        }
                        catch { }
                }
            }
            catch { }
            // 설치된 프로그램 폴더 안의 에뮬레이터 설정 파일(깊이 3단계, 정해진 이름, 작은 파일만)
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var a in apps.Where(x => !x.Store))
            {
                var starts = new[] { a.Location, Dir(Engine.Exe(a.Icon)), Dir(Engine.Exe(a.Command)) }.Where(p => p.Length > 3 && !Engine.Overlap(p, win) && !Engine.Roots().Any(r => string.Equals(r, p, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var start in starts)
                {
                    var clock = Stopwatch.StartNew(); int dirs = 0;
                    var queue = new Queue<KeyValuePair<string, int>>(); queue.Enqueue(new KeyValuePair<string, int>(start, 0));
                    while (queue.Count > 0 && dirs < 400 && clock.ElapsedMilliseconds < 1500)
                    {
                        var cur = queue.Dequeue(); dirs++;
                        try
                        {
                            if (!Directory.Exists(cur.Key) || !Engine.NoLink(cur.Key)) continue;
                            var appid = Path.Combine(cur.Key, "steam_appid.txt");
                            if (File.Exists(appid) && new FileInfo(appid).Length < 64)
                            {
                                var id = File.ReadAllText(appid).Trim();
                                if (Regex.IsMatch(id, @"^\d{1,10}$")) o.SteamIds[id] = a.Name;
                            }
                            var ini = Path.Combine(cur.Key, "upc_r2.ini");
                            if (File.Exists(ini) && new FileInfo(ini).Length < 64 * 1024)
                            {
                                var g = new EmuGame { App = a.Name, Dir = cur.Key };
                                ParseUpc(File.ReadAllText(ini), out g.SavePath, out g.SaveExt);
                                try { g.Exes = Directory.EnumerateFiles(cur.Key, "*.exe").Select(x => Path.GetFileName(x).ToLowerInvariant()).ToList(); } catch { }
                                if (g.SavePath.Length > 0)
                                {
                                    var sp = Engine.Canon(Path.IsPathRooted(g.SavePath) ? g.SavePath : Path.Combine(cur.Key, g.SavePath));
                                    if (sp.Length > 3) { g.SavePath = sp; o.Paths.Add(sp); } else g.SavePath = "";
                                }
                                o.UbiEmu.Add(g);
                            }
                            if (cur.Value < 3) foreach (var d in Directory.EnumerateDirectories(cur.Key)) queue.Enqueue(new KeyValuePair<string, int>(d, cur.Value + 1));
                        }
                        catch { }
                    }
                }
            }
        }

        /// <summary>N8: 바로가기·실행 기록(UserAssist·MuiCache)·방화벽 규칙·실행 중 프로세스에서 설치 없이 쓰는 프로그램의 실행 파일 위치를 모읍니다. 이 PC 안에서 읽기만 합니다.</summary>
        static void CollectPortables(Owners o)
        {
            var found = new Dictionary<string, Portable>(StringComparer.OrdinalIgnoreCase);
            var friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var company = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), temp = Engine.Canon(Path.GetTempPath()), data = Engine.Canon(Engine.Data);
            Action<string, string, DateTime> add = (exe, src, last) =>
            {
                exe = Engine.Canon(exe);
                if (exe.Length < 8 || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || found.Count > 3000) return;
                if (Engine.Overlap(exe, win) || Engine.Under(exe, temp) || Engine.Under(exe, data) || exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) return;
                if (ToolExe.IsMatch(Engine.Norm(Path.GetFileNameWithoutExtension(exe)))) return;
                if (o.Paths.Any(p => Engine.Under(exe, p))) return; // 이미 설치 목록에 있는 프로그램
                Portable p0;
                if (!found.TryGetValue(exe, out p0)) found[exe] = p0 = new Portable { Exe = exe, Source = src };
                else if (!p0.Source.Contains(src)) p0.Source += "·" + src;
                if (last > p0.LastRun) p0.LastRun = last;
            };
            // 바로가기: 시작 메뉴·바탕 화면(사용자·공용), 작업 표시줄 고정
            var linkDirs = Engine.ShortcutDirs().ToList();
            linkDirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));
            int links = 0;
            foreach (var d in linkDirs)
                try
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (var lnk in Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories))
                    {
                        if (++links > 3000) break;
                        add(Engine.LinkTarget(lnk), "바로가기", DateTime.MinValue);
                    }
                }
                catch { }
            // 실행 기록: UserAssist(이름 ROT13, 값 72바이트 중 60번째부터 마지막 실행 시각), MuiCache(표시 이름·회사 이름)
            try
            {
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var ua = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist"))
                    if (ua != null)
                        foreach (var g in ua.GetSubKeyNames())
                            using (var c = ua.OpenSubKey(g + @"\Count"))
                                if (c != null)
                                    foreach (var n in c.GetValueNames())
                                    {
                                        var path = Rot13(n);
                                        if (!Regex.IsMatch(path, @"^[A-Za-z]:\\")) continue;
                                        DateTime last = DateTime.MinValue;
                                        try { var bytes = c.GetValue(n) as byte[]; if (bytes != null && bytes.Length >= 68) { long ft = BitConverter.ToInt64(bytes, 60); if (ft > 0) last = DateTime.FromFileTime(ft); } } catch { }
                                        add(path, "실행 기록", last);
                                    }
            }
            catch { }
            try
            {
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var mc = b.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache"))
                    if (mc != null)
                        foreach (var n in mc.GetValueNames())
                        {
                            var m = Regex.Match(n, @"^([A-Za-z]:\\.+?\.exe)\.(FriendlyAppName|ApplicationCompany)$", RegexOptions.IgnoreCase);
                            if (!m.Success) continue;
                            add(m.Groups[1].Value, "실행 기록", DateTime.MinValue);
                            var v = Convert.ToString(mc.GetValue(n));
                            if (m.Groups[2].Value.Equals("FriendlyAppName", StringComparison.OrdinalIgnoreCase)) friendly[Engine.Canon(m.Groups[1].Value)] = v; else company[Engine.Canon(m.Groups[1].Value)] = v;
                        }
            }
            catch { }
            // 방화벽 규칙: 네트워크를 쓴 프로그램(App=경로)
            try
            {
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var fw = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules"))
                    if (fw != null)
                        foreach (var n in fw.GetValueNames())
                        {
                            var m = Regex.Match(Convert.ToString(fw.GetValue(n)) ?? "", @"\|App=([^|]+?\.exe)\|", RegexOptions.IgnoreCase);
                            if (m.Success) add(Environment.ExpandEnvironmentVariables(m.Groups[1].Value), "방화벽 규칙", DateTime.MinValue);
                        }
            }
            catch { }
            foreach (var r in Engine.RunningImages()) add(r, "실행 중", DateTime.Now);

            foreach (var p in found.Values)
            {
                string st = Engine.State(p.Exe);
                p.Alive = st != "없음"; // 확인 불가(USB 등 연결 안 됨)는 안전 쪽으로 "있음" 처리
                Action<string, int> key = (k, min) => { k = Engine.Norm(k); if (k.Length >= min && !Engine.IsGenericName(k) && !p.Keys.Contains(k)) p.Keys.Add(k); };
                var exeName = Engine.Norm(Path.GetFileNameWithoutExtension(p.Exe));
                key(exeName, 5);
                var leaf = Engine.Norm(Path.GetFileName(Path.GetDirectoryName(p.Exe) ?? ""));
                if (PlainDir.IsMatch(leaf)) leaf = Engine.Norm(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(p.Exe) ?? "") ?? ""));
                if (!PlainDir.IsMatch(leaf) && !IsSystem(leaf)) key(leaf, 5);
                string fn; if (friendly.TryGetValue(p.Exe, out fn)) key(fn, 5);
                string cn; if (company.TryGetValue(p.Exe, out cn)) { var v = Engine.Vendor(cn); if (v.Length >= 5 && !Engine.IsGenericName(v) && !IsSystem(v)) p.Vendors.Add(v); }
                if (st == "있음")
                    try
                    {
                        var vi = FileVersionInfo.GetVersionInfo(p.Exe);
                        key(vi.ProductName ?? "", 5); key(vi.FileDescription ?? "", 5);
                        var v = Engine.Vendor(vi.CompanyName ?? ""); if (v.Length >= 5 && !Engine.IsGenericName(v) && !IsSystem(v) && !p.Vendors.Contains(v)) p.Vendors.Add(v);
                    }
                    catch { }
                p.Keys.RemoveAll(k => IsSystem(k));
                if (p.Keys.Count > 0 || p.Vendors.Count > 0) o.Portables.Add(p);
            }
        }

        static Owners Build(List<App> apps)
        {
            var o = new Owners();
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Action<string, int> key = (k, min) => { if (k.Length >= min && !Engine.IsGenericName(k) && !o.Keys.Contains(k)) o.Keys.Add(k); };
            foreach (var a in apps)
            {
                List<string> f, s; Engine.ProductKeys(a, out f, out s);
                foreach (var k in f.Concat(s).Concat(new[] { Engine.Norm(a.Name), Engine.Norm(Engine.BareName(a.Name)) })) key(k, 4);
                string pub = a.Publisher ?? "";
                if (a.Store) { var cn = Regex.Match(pub, @"(?:^|,)\s*(?:O|CN)=""?([^,""]+)"); pub = cn.Success ? cn.Groups[1].Value : ""; foreach (var part in (a.Name ?? "").Split('.')) key(Engine.Norm(part), 5); }
                var v = Engine.Vendor(pub); if (v.Length >= 3) o.Vendors.Add(v);
                foreach (var p in new[] { a.Location, Dir(Engine.Exe(a.Icon)), Dir(Engine.Exe(a.Command)) })
                    if (p.Length > 3 && !Engine.Overlap(p, win))
                    {
                        o.Paths.Add(p);
                        // 설치 폴더 이름(예: DAUM\PotPlayer → potplayer). 한글 이름 프로그램도 영문 폴더와 연결됩니다.
                        var leaf = Engine.Norm(Path.GetFileName(p));
                        if (leaf == "application" || leaf == "bin" || leaf == "app") leaf = Engine.Norm(Path.GetFileName(Path.GetDirectoryName(p) ?? ""));
                        if (!Regex.IsMatch(leaf, @"^(programfiles|programfilesx86|local|roaming|programs)$")) key(leaf, 4);
                    }
                foreach (var e in new[] { Engine.Exe(a.Icon), Engine.Exe(a.Command) })
                {
                    if (e.Length <= 3) continue;
                    var b = Engine.Norm(Path.GetFileNameWithoutExtension(e));
                    if (!Regex.IsMatch(b, @"^(unins.*|uninstall.*|setup.*|install.*|update.*|msiexec|rundll32|helper|launcher)$")) key(b, 5);
                }
            }
            CollectRefs(o);
            CollectGames(o, apps);
            CollectPortables(o);
            return o;
        }

        static string Dir(string f) { try { return f.Length > 3 ? Engine.Canon(Path.GetDirectoryName(f)) : ""; } catch { return ""; } }

        /// <summary>설치된 프로그램과 이름이나 경로로 연결되는지. 한쪽 이름이 다른 쪽을 포함해도 연결로 봅니다(예: Brave-Browser ↔ Brave).</summary>
        static string OwnedBy(string path, string n, Owners o)
        {
            if (o.Paths.Any(p => Engine.Overlap(path, p))) return "설치된 프로그램 위치와 겹침";
            var k = o.Keys.FirstOrDefault(x => x == n || (x.Length >= 4 && n.Contains(x)) || (n.Length >= 4 && x.Contains(n)));
            if (k != null) return "설치된 프로그램 이름과 연결(" + k + ")";
            var v = o.Vendors.FirstOrDefault(x => (x.Length >= 5 && n.Contains(x)) || (x.Length >= 4 && n.StartsWith(x)) || (n.Length >= 5 && x.StartsWith(n)));
            return v != null ? "설치된 프로그램 제작사 이름과 연결(" + v + ")" : null;
        }

        /// <summary>T4: 같거나, 한쪽이 다른 쪽의 앞부분·뒷부분일 때만 연결. 이름 "중간"에만 들어 있으면 연결로 보지 않음(Origin ↔ Divinity Original Sin 2 오탐).</summary>
        internal static bool KeyMatch(string n, string x)
        {
            return x == n || (x.Length >= 5 && (n.StartsWith(x) || n.EndsWith(x))) || (n.Length >= 5 && (x.StartsWith(n) || x.EndsWith(n)));
        }

        /// <summary>폴더 이름과 연결되는 포터블 프로그램. 실행 파일이 남아 있는 것을 먼저 고릅니다.</summary>
        static Portable PortableFor(string n, Owners o)
        {
            var m = o.Portables.Where(p => p.Keys.Any(x => KeyMatch(n, x)) || p.Vendors.Any(v => n.StartsWith(v))).ToList();
            return m.FirstOrDefault(p => p.Alive) ?? m.OrderByDescending(p => p.LastRun).FirstOrDefault();
        }

        // ───────────────────────── N14 추천 단계 (0.6.1 T1~T5) ─────────────────────────
        static readonly Regex CacheDir = new Regex(@"^(cache|caches|.*cache|codecache|log|logs|temp|tmp|crashpad|crashdumps|crashreports|dumps)$");
        static readonly Regex CacheExt = new Regex(@"\.(log|tmp|temp|dmp|mdmp|etl)$|\.log\.\d+$", RegexOptions.IgnoreCase);
        /// <summary>T3 사용자 파일: 문서·한글·PDF·압축·영상·음악·포토샵·게임 저장. 사진은 500KB 이상만(프로그램 아이콘·작은 그림 제외).</summary>
        static readonly Regex UserExt = new Regex(@"\.(doc|docx|xls|xlsx|ppt|pptx|hwp|hwpx|pdf|zip|7z|rar|mp4|mkv|avi|mp3|wav|flac|psd|sav|save|sl2)$", RegexOptions.IgnoreCase);
        static readonly Regex PhotoExt = new Regex(@"\.(jpg|jpeg|png)$", RegexOptions.IgnoreCase);
        public const long PhotoMin = 500 * 1024;
        public const int UnusedDays = 90;

        /// <summary>캐시·로그·임시 파일인지(후보 폴더 기준 상대 경로). 경로 중 한 단계라도 캐시·로그·임시 폴더이거나, 확장자가 로그·임시·덤프.</summary>
        internal static bool IsCacheFile(string relative)
        {
            var parts = relative.Split('\\', '/');
            for (int i = 0; i < parts.Length - 1; i++) if (CacheDir.IsMatch(Engine.Norm(parts[i]))) return true;
            return CacheExt.IsMatch(parts[parts.Length - 1]);
        }

        /// <summary>사용자 파일인지(T3). 사진은 크기가 500KB 이상일 때만.</summary>
        internal static bool IsUserFile(string name, long bytes)
        {
            return UserExt.IsMatch(name) || (PhotoExt.IsMatch(name) && bytes >= PhotoMin);
        }

        internal enum Content { Empty, CacheOnly, Other, Unknown }

        /// <summary>폴더 안 파일 종류와 사용자 파일 수. 파일이 많거나(5,000개) 오래 걸리면(3초) 또는 읽기 오류가 나면 Unknown.</summary>
        internal static Content Contents(string dir, out int userFiles)
        {
            userFiles = 0;
            try
            {
                var clock = Stopwatch.StartNew(); int count = 0; bool other = false;
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (++count > 5000 || clock.ElapsedMilliseconds > 3000) return Content.Unknown;
                    if (IsUserFile(f.Name, f.Length)) userFiles++;
                    if (!other && !IsCacheFile(f.FullName.Substring(dir.Length).TrimStart('\\', '/'))) other = true;
                }
                return count == 0 ? Content.Empty : other ? Content.Other : Content.CacheOnly;
            }
            catch { return Content.Unknown; }
        }
        internal static Content Contents(string dir) { int u; return Contents(dir, out u); }

        /// <summary>
        /// 추천 단계와 그 이유 문구(0.6.1). "이미 지운 프로그램의 흔적은 정리 쪽으로, 진짜 필요해 보이는 것만 남김".
        /// 정리 불가 → 유지 권장(게임 저장만) → 정리 추천(빈 폴더 / 사용자 파일 없이 [6개월+ 캐시만 | 90일+ 변경 없음 | 예전 실행 파일이 없어짐]) → 직접 판단.
        /// </summary>
        internal static Tier TierOf(Verdict v, string path, string norm, DateTime lastChange, bool saves, bool keep, out string note, bool exeGone = false)
        {
            note = "";
            if (v == Verdict.Blocked) return Tier.Blocked;
            if (keep) return Tier.Keep;
            // 1.1.0 R7: 지운 프로그램이 남긴 것은 잃는 것이 있어도 정리 추천 + ⚠ 표시(목표: 처음처럼 완전히 깨끗하게)
            if (saves) { note = "⚠ 지우면: 게임 저장(진행 기록)이 사라짐"; return Tier.Recommend; }
            int user; var c = Contents(path, out user);
            if (c == Content.Empty) { note = "빈 폴더(파일 없음)"; return Tier.Recommend; }
            if (c == Content.Unknown) { note = "파일이 많거나 읽을 수 없어 내용 확인 못 함"; return Tier.Judge; }
            if (user > 0) { note = "⚠ 지우면: 직접 만든 파일 " + user + "개(문서·사진·압축·영상 등)가 사라짐"; return Tier.Recommend; }
            bool known = lastChange != DateTime.MinValue;
            const string again = " — 지운 프로그램의 남은 설정·로그, 필요하면 프로그램을 다시 설치할 때 새로 만들어짐";
            if (c == Content.CacheOnly && known && lastChange < DateTime.Now.AddDays(-OldDays)) { note = "6개월 넘게 바뀌지 않았고 캐시·로그·임시 파일만 있음"; return Tier.Recommend; }
            if (known && lastChange < DateTime.Now.AddDays(-UnusedDays)) { note = UnusedDays + "일 넘게 바뀌지 않음" + again; return Tier.Recommend; }
            if (exeGone) { note = "예전 실행 파일이 없어짐" + again; return Tier.Recommend; }
            note = "최근 " + UnusedDays + "일 안에 바뀜 — 아직 쓰는 프로그램일 수 있음";
            return Tier.Judge;
        }

        /// <summary>
        /// T7: 흔적 검사 결과(단일 프로그램 제거 후 등) 한 줄의 추천 단계. 정리 불가 → 정리 불가, 안전 → 정리 추천,
        /// 확인 필요 폴더는 게임 저장 → 유지 권장, 사용자 파일 → 직접 판단, 그 밖 → 정리 추천(제거한 프로그램의 흔적),
        /// 대상 파일이 없는 바로가기 → 정리 추천, 나머지(레지스트리·파일·서비스·등록 정보) → 직접 판단.
        /// </summary>
        internal static Tier ForHit(Hit h)
        {
            if (!h.Allowed || h.Verdict == Verdict.Blocked) return Tier.Blocked;
            if (h.Verdict == Verdict.Safe) return Tier.Recommend;
            if (h.Reason == UninstallTrace.Reason) return Tier.Judge; // U4: 근거가 약한(실행 파일만 있는) 임시 폴더는 직접 판단
            if (h.Reason == Engine.InstallReason) return Tier.Judge; // 1.2.0: 불확실한 설치 기록·Windows 폴더 파일은 직접 판단
            if (Engine.IsRecordKind(h.Kind) || h.Reason == Engine.BrokenReason || h.Reason == Engine.AutorunReason) return Tier.Recommend; // 1.1.0: 지운 프로그램을 가리키는 Windows 기록·끊어진 등록(판정에서 대상 없음 확인됨)
            if (h.Kind == "폴더")
            {
                // 1.1.0 R7: 게임 저장·직접 만든 파일도 정리 추천(⚠ 표시) — 내용을 못 읽으면 직접 판단
                int user; var c = Contents(h.Path, out user);
                if (c == Content.Unknown && !IsSaveFolder(h.Path)) return Tier.Judge;
                return Tier.Recommend;
            }
            if (h.Kind == "바로가기" && h.Target.Length > 3 && Engine.State(Engine.Canon(h.Target)) == "없음") return Tier.Recommend;
            return Tier.Judge;
        }

        /// <summary>검사 결과 전체의 추천 단계(바깥 스레드에서 계산 — 폴더 내용을 읽으므로 화면 스레드에서 부르지 않음).</summary>
        internal static Dictionary<Hit, Tier> TiersFor(Report r)
        {
            var map = new Dictionary<Hit, Tier>();
            foreach (var h in r.Hits) { map[h] = ForHit(h); Engine.MarkLoss(h); }
            RaiseRegistry(map, r.Hits, DateTime.Now); // I10
            return map;
        }

        // ───────────────────────── 찾기 ─────────────────────────
        public static List<Item> Find(FolderReport rep, List<App> apps, CancellationToken t) { List<Excluded> ex; return Find(rep, apps, t, out ex); }

        public static List<Item> Find(FolderReport rep, List<App> apps, CancellationToken t, out List<Excluded> excluded)
        {
            var result = new List<Item>(); var ex = new List<Excluded>(); excluded = ex;
            if (rep == null) return result;
            var o = Build(apps);
            var running = Engine.RunningImages();
            HashSet<string> deps = null;
            Action<FolderStat, string, bool> consider = (stat, vendor, vendorInstalled) =>
            {
                t.ThrowIfCancellationRequested();
                if (stat.IsFile || stat.Skipped) return;
                string name = Path.GetFileName(stat.Path), n = Engine.Norm(name);
                if (n.Length < 5 || IsSystem(name)) return; // 시스템·일반 이름(Common, Backup 등)은 후보로 보지 않음
                if (OwnedBy(stat.Path, n, o) != null) return;
                var alias = AliasOf(n);
                if (alias != null && alias.Keys.Any(k => o.Keys.Any(x => x.Contains(k)) || o.Vendors.Contains(k)))
                { ex.Add(new Excluded { Path = stat.Path, Why = "원래 프로그램 " + alias.Program + "이(가) 설치되어 있음(이름 표)" }); return; }
                var port = PortableFor(n, o);
                if (port != null && port.Alive) { ex.Add(new Excluded { Path = stat.Path, Why = "포터블 프로그램과 연결: " + port.Label }); return; }
                var used = o.Refs.FirstOrDefault(r => Engine.RefersTo(r.Key, stat.Path));
                if (used.Key != null) { result.Add(new Item { Stat = stat, Vendor = vendor, Verdict = Verdict.Blocked, Tier = Tier.Blocked, Why = "사용 중: " + used.Value + "이(가) 이 폴더를 가리킴", Alias = alias == null ? "" : alias.Program }); return; }
                var app = new App { Name = name, Publisher = vendor, Location = Engine.Canon(stat.Path), Manual = true };
                var c = Engine.Ctx.Build(app, apps, running, deps); deps = c.Dependents;
                string why; var v = Engine.Judge(new Hit { Kind = "폴더", Path = app.Location, Owner = app }, c, out why);
                if (v != Verdict.Blocked) why = "확인 필요: 지금 설치된 프로그램과 연결되지 않는 폴더(이름 기준 판정)";
                if (v != Verdict.Blocked && vendorInstalled) { v = Verdict.Blocked; why = "같은 제작사(" + vendor + ")의 프로그램이 설치되어 있어 공용 구성요소일 수 있음 — 확실하면 [흔적 검사로 확인]으로 직접 검사"; }
                if (v != Verdict.Blocked && stat.LastChange > DateTime.Now.AddDays(-RecentDays)) { v = Verdict.Blocked; why = "최근 " + RecentDays + "일 안에 안쪽 파일이 바뀜(" + stat.LastChange.ToString("MM-dd") + ") — 사용 중인 프로그램일 수 있음"; }
                // R6 게임 저장 파일
                bool saves = false;
                if (v != Verdict.Blocked)
                {
                    saves = SaveName.IsMatch(name) || n.Contains("save");
                    if (!saves) try { saves = Directory.EnumerateDirectories(stat.Path).Any(d => SaveName.IsMatch(Path.GetFileName(d))); } catch { }
                    if (saves) why += " — 주의: 게임 저장 파일(Saved·Saves 등)이 있을 수 있음";
                    if (port != null) why += " — 예전 실행 위치 " + port.Exe + " (파일 없음" + (port.LastRun > DateTime.MinValue ? ", 마지막 실행 " + port.LastRun.ToString("yyyy-MM-dd") : "") + ")";
                }
                string note; var tier = TierOf(v, stat.Path, n, stat.LastChange, saves, false, out note, port != null && !port.Alive);
                if (note.Length > 0 && !why.Contains(note)) why += " — " + Tiers.Label(tier) + ": " + note;
                result.Add(new Item { Stat = stat, Vendor = vendor, Verdict = v, Why = why, Tier = tier, Alias = alias == null ? "" : alias.Program });
            };
            // N13 에뮬레이터 세이브 폴더 안의 번호 폴더
            Action<FolderStat, string, string> considerSave = (sub, platform, rootName) =>
            {
                t.ThrowIfCancellationRequested();
                if (sub.IsFile || sub.Skipped) return;
                string id = Path.GetFileName(sub.Path);
                if (!Regex.IsMatch(id, @"^\d{1,10}$")) return; // 번호가 아닌 폴더(에뮬레이터 설정 등)는 후보로 보지 않음
                string owner = null, maybe = null, nm;
                if (o.Paths.Any(p => Engine.Overlap(sub.Path, p))) owner = "에뮬레이터 설정의 저장 위치(SavePath)";
                else if (platform == "Steam" && o.SteamIds.TryGetValue(id, out nm)) owner = "설치된 게임 " + nm + " (Steam 번호 " + id + ")";
                else if (platform == "Ubisoft" && o.UbiIds.TryGetValue(id, out nm)) owner = "Ubisoft Connect에 설치된 " + nm + " (번호 " + id + ")";
                else if (platform == "Ubisoft")
                {
                    List<string> files = new List<string>();
                    try { files = Directory.EnumerateFiles(sub.Path).Take(200).Select(Path.GetFileName).ToList(); } catch { }
                    var cands = o.UbiEmu.Where(e => e.SaveExt.Length == 0 || files.Count == 0 || files.Any(f => f.EndsWith(e.SaveExt, StringComparison.OrdinalIgnoreCase))).ToList();
                    string exe;
                    if (KnownUbisoft.TryGetValue(id, out exe))
                    {
                        var g = cands.FirstOrDefault(e => e.Exes.Contains(exe.ToLowerInvariant()));
                        if (g != null) owner = "설치된 게임 " + g.App + " (Ubisoft 번호 " + id + " = " + exe + (g.SaveExt.Length > 0 ? ", 저장 확장자 " + g.SaveExt : "") + ")";
                    }
                    if (owner == null && cands.Count > 0) maybe = string.Join(", ", cands.Select(e => e.App).Distinct());
                }
                if (owner != null) { ex.Add(new Excluded { Path = sub.Path, Why = "게임 세이브로 연결: " + owner }); return; }
                var v = sub.LastChange > DateTime.Now.AddDays(-RecentDays) ? Verdict.Blocked : Verdict.Confirm;
                string why = v == Verdict.Blocked ? "최근 " + RecentDays + "일 안에 바뀜(" + sub.LastChange.ToString("MM-dd") + ") — 게임에서 쓰는 중일 수 있음"
                    : maybe != null ? "확인 필요: " + platform + " 에뮬레이터를 쓰는 설치된 게임(" + maybe + ")의 세이브일 수 있음"
                    : "확인 필요: 설치되지 않은 게임(" + platform + " 번호 " + id + ")의 세이브 — 다시 설치하면 필요할 수 있음";
                result.Add(new Item { Stat = sub, Vendor = rootName, Verdict = v, Why = why, Tier = v == Verdict.Blocked ? Tier.Blocked : Tier.Keep, Alias = platform + " 게임 세이브" });
            };
            foreach (var root in rep.Roots.Where(r => !r.Unavailable))
                foreach (var top in root.Items)
                {
                    if (top.IsFile || top.Skipped) continue;
                    string name = Path.GetFileName(top.Path), n = Engine.Norm(name);
                    string platform;
                    if (SaveRoots.TryGetValue(n, out platform)) { foreach (var sub in top.Subs) considerSave(sub, platform, name); continue; }
                    if (IsSystem(name)) continue;
                    bool vendorInstalled = o.Vendors.Contains(n);
                    if (vendorInstalled || Engine.IsGenericName(n))
                    {
                        // 제작사·묶음 폴더(예: Google, Programs): 그 안의 2단계 폴더를 하나씩 봅니다.
                        foreach (var sub in top.Subs) consider(sub, name, vendorInstalled);
                    }
                    else consider(top, "", false);
                }
            return result.OrderBy(x => x.Tier).ThenByDescending(x => x.Stat.Bytes).ToList();
        }
    }
}
