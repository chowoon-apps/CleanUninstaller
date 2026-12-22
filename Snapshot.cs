using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>설치 기록의 항목 하나. Kind: 폴더·파일·바로가기·설치 파일(Windows 폴더)·서비스·설치 키·설치 값·값 되돌리기.</summary>
    sealed class InstallItem
    {
        public string Kind { get; set; } public string Hive { get; set; } public string View { get; set; }
        public string Path { get; set; } public string Value { get; set; }
        /// <summary>설치가 넣은 값 / 설치 전 원래 값(Engine.SaveValue 형식).</summary>
        public string New { get; set; } public string Old { get; set; }
        /// <summary>이 프로그램 것이 확실한지(폴더·이름·서로 가리키는 등록으로 확인). 아니면 "직접 판단".</summary>
        public bool Sure { get; set; } public string Why { get; set; }
        internal List<string> Texts; // 비교하는 동안에만 씀
    }

    sealed class InstallApp { public string Hive { get; set; } public string View { get; set; } public string Key { get; set; } public string Name { get; set; } public string Location { get; set; } }

    /// <summary>[기록하면서 설치] 한 번의 기록. %LOCALAPPDATA%\CleanUninstaller\Installs\*.json</summary>
    sealed class InstallRecord
    {
        public string Name { get; set; } public string Publisher { get; set; } public string Version { get; set; }
        public string Installer { get; set; } public DateTime Date { get; set; } public int Dropped { get; set; }
        public List<InstallApp> Apps { get; set; } public List<string> Dirs { get; set; } public List<InstallItem> Items { get; set; }
        internal string File;
        public InstallRecord() { Apps = new List<InstallApp>(); Dirs = new List<string>(); Items = new List<InstallItem>(); }
    }

    /// <summary>
    /// R1 (1.2.0) 설치 전후 비교. 설치 전에 ① 주요 위치의 파일·폴더 이름표(64비트 지문만) ② 레지스트리 하이브 사본(reg save)을 남기고,
    /// 설치 뒤 새로 생긴 것·바뀐 값을 찾습니다. 상주하지 않으며 비교가 끝나면 사본을 지웁니다.
    /// 설치하는 동안 다른 프로그램이 만든 변화가 섞이므로, 이 프로그램의 폴더·이름·서로 가리키는 등록으로 확인된 것만 "확실"로 표시합니다.
    /// </summary>
    sealed class InstallSnapshot : IDisposable
    {
        internal const string HivePrefix = "CUSnap_";
        public readonly DateTime Since; readonly long sinceFt;
        readonly HashSet<ulong> files = new HashSet<ulong>();
        internal List<string> Names; // 시험용: 설치 전 이름 전체(잘못 지운 것 확인)
        readonly string dir; readonly Dictionary<string, string> hives = new Dictionary<string, string>(); // 뿌리 → 하이브 파일
        readonly List<string> loaded = new List<string>();
        internal readonly List<App> AppsBefore;
        internal HashSet<string> Images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal List<string> MissingKeys = new List<string>(); // 비교 때: 설치 전에는 있었는데 지금 없는 키·값(시험에서 확인)

        // ───── 파일 ─────
        static readonly Regex SkipName = new Regex(@"^(Temp|Packages|Microsoft|Microsoft Shared|WindowsApps|ModifiableWindowsApps|Windows Defender.*|Windows NT|Windows Mail|Windows Media Player|Windows Photo Viewer|Windows Sidebar|Windows Security|Windows|Users|ProgramData|Program Files|Program Files \(x86\)|System Volume Information|\$.*|Recovery|PerfLogs|Documents and Settings|Config\.Msi|CrashDumps|D3DSCache|ConnectedDevicesPlatform|Comms|PlaceholderTileLogoFolder|PeerDistRepub|Publishers|regid\..*|USOShared|USOPrivate|SoftwareDistribution|WindowsHolographicDevices|History|Temporary Internet Files|Application Data|Desktop|Documents|Start Menu|Templates|CleanUninstaller|CleanUninstaller-Backup)$", RegexOptions.IgnoreCase);

        static readonly Regex Container = new Regex(@"^(Programs|Common Files|Common|Games|Apps|SteamLibrary|steamapps)$", RegexOptions.IgnoreCase);

        sealed class Root { public string Path; public int Depth; public string Type; } // Type: 프로그램/데이터/바로가기/시스템/드라이브/사용자

        static List<Root> Roots()
        {
            var r = new List<Root>(); Action<string, int, string> add = (p, d, t) => { p = Engine.Canon(p); if (p.Length > 2 && Directory.Exists(p) && !r.Any(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase))) r.Add(new Root { Path = p, Depth = d, Type = t }); };
            Func<Environment.SpecialFolder, string> sf = x => Environment.GetFolderPath(x);
            add(sf(Environment.SpecialFolder.ProgramFiles), 5, "프로그램"); add(sf(Environment.SpecialFolder.ProgramFilesX86), 5, "프로그램");
            add(sf(Environment.SpecialFolder.CommonApplicationData), 4, "데이터"); add(sf(Environment.SpecialFolder.LocalApplicationData), 4, "데이터"); add(sf(Environment.SpecialFolder.ApplicationData), 4, "데이터"); add(Engine.LocalLow, 4, "데이터");
            foreach (var d in Engine.ShortcutDirs()) add(d, 4, "바로가기");
            string win = sf(Environment.SpecialFolder.Windows);
            add(Engine.Sys, 1, "시스템"); add(Path.Combine(Engine.Sys, "drivers"), 1, "시스템"); add(Path.Combine(win, "SysWOW64"), 1, "시스템"); add(Path.Combine(win, "Fonts"), 1, "시스템");
            add(sf(Environment.SpecialFolder.UserProfile), 1, "사용자");
            try { foreach (var d in DriveInfo.GetDrives()) if (d.IsReady && d.DriveType == DriveType.Fixed) r.Add(new Root { Path = d.Name.TrimEnd('\\'), Depth = 3, Type = "드라이브" }); } catch { }
            return r;
        }

        static ulong Hash(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in s) { char u = char.ToUpperInvariant(c); h = (h ^ (byte)u) * 1099511628211UL; h = (h ^ (byte)(u >> 8)) * 1099511628211UL; }
            return h;
        }

        /// <summary>폴더를 깊이 제한까지 훑습니다. each가 false를 돌려주면 그 안으로 들어가지 않습니다.</summary>
        static void Walk(string dir, int depth, bool sys, Func<string, bool, bool> each, CancellationToken t)
        {
            t.ThrowIfCancellationRequested();
            List<FileSystemInfo> list;
            try { list = new DirectoryInfo(dir.Length == 2 ? dir + "\\" : dir).EnumerateFileSystemInfos().ToList(); } catch { return; }
            foreach (var f in list)
            {
                bool isDir, link; try { isDir = (f.Attributes & FileAttributes.Directory) != 0; link = (f.Attributes & FileAttributes.ReparsePoint) != 0; } catch { continue; }
                if (isDir && !sys && SkipName.IsMatch(f.Name)) continue;
                string p = dir + "\\" + f.Name;
                if (each(p, isDir) && isDir && !link && depth > 1) Walk(p, depth - 1, sys, each, t);
            }
        }

        // ───── 레지스트리 ─────
        const string SvcKey = @"SYSTEM\CurrentControlSet\Services";
        static readonly Tuple<RegistryHive, string>[] RegRoots = {
            Tuple.Create(RegistryHive.LocalMachine, "SOFTWARE"), Tuple.Create(RegistryHive.CurrentUser, "Software"),
            Tuple.Create(RegistryHive.CurrentUser, @"Software\Classes"), Tuple.Create(RegistryHive.LocalMachine, SvcKey) };

        /// <summary>Microsoft 아래에서 설치 프로그램이 등록하는 자리만 봅니다(나머지는 Windows가 계속 바꾸는 곳).</summary>
        static readonly string[] MsAllow = new[] {
            @"Windows\CurrentVersion\Run", @"Windows\CurrentVersion\RunOnce", @"Windows\CurrentVersion\App Paths", @"Windows\CurrentVersion\SharedDLLs", @"Windows\CurrentVersion\Shell Extensions\Approved",
            @"Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers", @"Windows\CurrentVersion\Explorer\Desktop\NameSpace", @"Windows\CurrentVersion\Explorer\MyComputer\NameSpace", @"Windows\CurrentVersion\Explorer\AutoplayHandlers",
            @"Windows\CurrentVersion\Explorer\Browser Helper Objects", @"Windows\CurrentVersion\PreviewHandlers", @"Windows\CurrentVersion\PropertySystem\PropertyHandlers", @"Windows\CurrentVersion\ApplicationAssociationToasts",
            @"Windows NT\CurrentVersion\Fonts", @"Windows NT\CurrentVersion\Image File Execution Options", @"Windows NT\CurrentVersion\AppCompatFlags\Layers", @"Tracing", @"MediaPlayer\ShimInclusionList" };
        static readonly Regex RegSkip = new Regex(@"^(Policies|Intel|AMD|ATI Technologies|NVIDIA Corporation|Khronos|ODBC|Partner|CleanUninstaller|OEM|Setup|WOW6432Node\\Classes|WOW6432Node\\Policies|Classes\\Local Settings|Classes\\Installer|Classes\\Extensions|Classes\\ActivatableClasses|Classes\\PackagedCom|Classes\\VirtualStore|Classes\\AppX[^\\]*|Classes\\AppUserModelId\\(Microsoft|Windows)[^\\]*)(\\|$)", RegexOptions.IgnoreCase);

        /// <summary>SOFTWARE 아래 경로(SOFTWARE\ 뺀 것)를 볼지. 0 안 봄, 1 지나가기만(그 아래에 볼 곳이 있음), 2 봄.</summary>
        internal static int RegArea(string rel)
        {
            if (rel.Length == 0) return 2;
            if (RegSkip.IsMatch(rel)) return 0;
            string x = rel.StartsWith(@"WOW6432Node\", StringComparison.OrdinalIgnoreCase) ? rel.Substring(12) : rel;
            if (string.Equals(x, "WOW6432Node", StringComparison.OrdinalIgnoreCase)) return 2;
            if (string.Equals(x, "Microsoft", StringComparison.OrdinalIgnoreCase)) return 1;
            if (!x.StartsWith(@"Microsoft\", StringComparison.OrdinalIgnoreCase)) return RegSkip.IsMatch(x) ? 0 : 2;
            x = x.Substring(10);
            if (MsAllow.Any(a => string.Equals(a, x, StringComparison.OrdinalIgnoreCase) || Engine.Under(x, a))) return 2;
            return MsAllow.Any(a => a.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegOpenKeyEx(IntPtr key, string sub, int opt, int sam, out IntPtr result);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int RegEnumKeyEx(IntPtr key, int index, char[] name, ref int len, IntPtr reserved, IntPtr cls, IntPtr clsLen, out long time);
        [DllImport("advapi32.dll")] static extern int RegCloseKey(IntPtr key);
        static IntPtr HiveHandle(RegistryHive h) { return new IntPtr(unchecked((int)(h == RegistryHive.LocalMachine ? 0x80000002 : 0x80000001))); }

        // ───── 만들기 ─────
        InstallSnapshot(List<App> apps)
        {
            Since = DateTime.Now; sinceFt = Since.AddSeconds(-2).ToFileTimeUtc(); AppsBefore = apps;
            dir = Path.Combine(Engine.Data, "Snapshot", Guid.NewGuid().ToString("N"));
        }

        public static InstallSnapshot Take(IProgress<string> p, CancellationToken t, bool keepNames = false)
        {
            CleanStale();
            var s = new InstallSnapshot(Engine.Desktop(t));
            try
            {
                Directory.CreateDirectory(s.dir);
                if (keepNames) s.Names = new List<string>();
                foreach (var r in Roots())
                {
                    p.Report("설치 전 상태 기록: " + r.Path);
                    Walk(r.Path, r.Depth, r.Type == "시스템", (path, isDir) => { s.files.Add(Hash(path)); if (s.Names != null) s.Names.Add(path); return true; }, t);
                }
                int i = 0;
                foreach (var r in RegRoots)
                {
                    t.ThrowIfCancellationRequested(); p.Report("설치 전 레지스트리 사본: " + r.Item2);
                    string f = Path.Combine(s.dir, "h" + i++ + ".hiv");
                    if (Engine.RegQuiet("save " + Engine.Quote(Engine.Native(r.Item1, r.Item2)) + " " + Engine.Quote(f) + " /y /reg:64") != 0 || !File.Exists(f))
                    {
                        if (r.Item2 == @"Software\Classes") continue; // 사용자 분류 키가 없는 계정
                        throw new Exception("레지스트리 사본을 만들지 못했습니다(관리자 권한 확인): " + r.Item2);
                    }
                    s.hives[r.Item1 + "|" + r.Item2] = f;
                }
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        /// <summary>지난번에 비정상 종료해 남은 사본(연결된 하이브·임시 폴더) 정리.</summary>
        internal static void CleanStale()
        {
            try { using (var u = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)) foreach (var n in u.GetSubKeyNames().Where(x => x.StartsWith(HivePrefix))) Engine.RegQuiet("unload " + Engine.Quote("HKU\\" + n)); } catch { }
            try { var top = Path.Combine(Engine.Data, "Snapshot"); if (Directory.Exists(top) && Engine.NoLink(top)) Directory.Delete(top, true); } catch { }
        }

        public void Dispose()
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
            foreach (var n in loaded.ToList()) for (int i = 0; i < 5; i++) { if (Engine.RegQuiet("unload " + Engine.Quote("HKU\\" + n)) == 0) { loaded.Remove(n); break; } Thread.Sleep(300); GC.Collect(); GC.WaitForPendingFinalizers(); }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        // ───── 비교 ─────
        sealed class Found { public List<InstallItem> Items = new List<InstallItem>(); public int Dropped; }

        /// <summary>지금 상태와 비교해 기록을 만듭니다. known이 있으면 그 기록의 폴더·이름을 기준으로 봅니다(제거 뒤 남은 차이를 셀 때).</summary>
        public InstallRecord Compare(string installer, IProgress<string> p, CancellationToken t, InstallRecord known = null)
        {
            var rec = new InstallRecord { Installer = installer ?? "", Date = Since };
            var after = Engine.Desktop(t);
            var fresh = after.Where(a => { var b = AppsBefore.FirstOrDefault(x => x.Id == a.Id && x.Name == a.Name); return b == null || b.Version != a.Version || b.Location != a.Location; }).ToList();
            var mine = fresh.Where(a => !a.Protected && !a.Store).ToList();
            var main = mine.Where(a => !a.Hidden).OrderByDescending(a => a.Size).FirstOrDefault() ?? mine.FirstOrDefault();
            string prodName = "", prodCompany = "";
            try { if (File.Exists(installer)) { var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(installer); prodName = (v.ProductName ?? "").Trim(); prodCompany = (v.CompanyName ?? "").Trim(); } } catch { }
            rec.Name = main != null ? main.Name : known != null ? known.Name : prodName.Length > 0 ? prodName : Path.GetFileNameWithoutExtension(installer ?? "");
            rec.Publisher = main != null ? main.Publisher : known != null ? known.Publisher : prodCompany; rec.Version = main != null ? main.Version : "";
            rec.Apps = mine.Select(a => new InstallApp { Hive = a.Hive.ToString(), View = a.View.ToString(), Key = a.Key, Name = a.Name, Location = a.Location }).ToList();

            // 이름 기준
            var keys = new HashSet<string>(); string vendor = Engine.Vendor(rec.Publisher);
            foreach (var a in mine.Concat(new[] { new App { Name = rec.Name, Publisher = rec.Publisher } })) { List<string> f, s; Engine.ProductKeys(a, out f, out s); foreach (var k in f.Concat(s)) keys.Add(k); foreach (var k in new[] { Engine.Norm(Engine.BareName(a.Name)) }) if (k.Length >= 3 && !Engine.IsGenericName(k)) keys.Add(k); }
            var dirs = new List<string>(); Action<string> addDir = d => { if (Engine.RegisteredOk(d) && !dirs.Any(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase) || Engine.Under(d, x))) dirs.Add(d); };
            if (known != null) foreach (var d in known.Dirs) addDir(d);
            foreach (var a in mine) foreach (var d in new[] { a.Location, Engine.DirOf(Engine.Exe(a.Icon)), Engine.DirOf(Engine.Exe(a.Command)) }) addDir(d);

            // ① 새 파일·폴더(가장 바깥 것만)
            var news = new List<Tuple<string, bool, Root>>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Roots())
            {
                p.Report("설치 뒤 비교: " + r.Path);
                Walk(r.Path, r.Depth, r.Type == "시스템", (path, isDir) =>
                {
                    if (files.Contains(Hash(path))) return true;
                    if (isDir && Container.IsMatch(Path.GetFileName(path))) return true; // 여러 프로그램이 함께 쓰는 이름(Programs 등)은 통째로 기록하지 않고 안쪽만
                    if (seen.Add(path)) news.Add(Tuple.Create(path, isDir, r));
                    return false;
                }, t);
            }
            var found = new Found();
            var newDirs = news.Where(x => x.Item2).Select(x => x.Item1).ToList();
            var others = after.Where(a => !mine.Contains(a) && a.Location.Length > 3).Select(a => a.Location).ToList();
            // 새 바로가기가 가리키는 새 폴더 = 프로그램 폴더
            var links = news.Where(x => !x.Item2 && x.Item1.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).Select(x => x.Item1)
                .Concat(news.Where(x => x.Item2 && x.Item3.Type == "바로가기").SelectMany(x => { try { return Directory.EnumerateFiles(x.Item1, "*.lnk", SearchOption.AllDirectories).Take(200); } catch { return new string[0]; } })).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(x => x, x => Engine.Canon(Engine.LinkTarget(x)), StringComparer.OrdinalIgnoreCase);
            foreach (var target in links.Values.Where(x => x.Length > 3)) { var nd = newDirs.FirstOrDefault(d => Engine.Under(target, d)); if (nd != null && !others.Any(o => Engine.Overlap(o, nd))) addDir(nd); }

            Func<string, bool> nameHit = n => { n = Engine.Norm(n); return n.Length >= 3 && (keys.Contains(n) || keys.Any(k => k.Length >= 5 && n.StartsWith(k)) || (vendor.Length >= 4 && n == vendor)); };
            foreach (var x in news)
            {
                string path = x.Item1; var root = x.Item3; string rel = path.Substring(root.Path.Length).TrimStart('\\'); bool first = rel.IndexOf('\\') < 0;
                string kind = x.Item2 ? "폴더" : root.Type == "바로가기" && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? "바로가기" : "파일";
                string why = null;
                if (dirs.Any(d => Engine.Overlap(d, path) && (x.Item2 || Engine.Under(path, d)))) why = "프로그램 폴더";
                else if (Images.Any(i => Engine.Under(i, path))) why = "설치 프로그램이 그 안에서 실행됨";
                else if (kind == "바로가기" && links.ContainsKey(path) && dirs.Any(d => Engine.Under(links[path], d))) why = "바로가기 대상이 프로그램 폴더";
                else if (root.Type == "바로가기" && x.Item2 && links.Any(l => Engine.Under(l.Key, path) && dirs.Any(d => Engine.Under(l.Value, d)))) why = "바로가기 대상이 프로그램 폴더";
                else if (rel.Split('\\').Any(nameHit) || nameHit(Path.GetFileNameWithoutExtension(path))) why = "이름 일치";
                if (why == null && known != null && known.Items.Any(k => k.Sure && k.Kind == kind && string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase))) why = "설치 기록";
                if (root.Type == "시스템")
                {
                    if (x.Item2 || Regex.IsMatch(path, @"\\(LogFiles|config|Tasks|sru|wbem|spool|catroot2?)(\\|$)|\.(log|etl|dat|tmp|evtx|cat)$", RegexOptions.IgnoreCase) || Engine.SharedRuntime(path)) { found.Dropped++; continue; }
                    found.Items.Add(new InstallItem { Kind = Engine.SysFile, Path = path, Sure = false, Why = why ?? "Windows 폴더에 새로 생김" }); continue;
                }
                if (others.Any(o => Engine.Under(path, o) || string.Equals(o, path, StringComparison.OrdinalIgnoreCase)) && why == null) { found.Dropped++; continue; }
                if (why == null && (!first || root.Type == "사용자" || (root.Type == "드라이브" && !x.Item2) || kind == "파일")) { found.Dropped++; continue; } // 이미 있던 폴더 안의 관계없는 변화
                string kids = null;
                if (x.Item2 && dirs.Any(d => Engine.Under(d, path))) try { kids = string.Join("|", Directory.EnumerateFileSystemEntries(path).Take(500).Select(Path.GetFileName)); } catch { } // 상위 폴더(제작사 폴더 등): 나중에 다른 것이 추가됐는지 확인용
                found.Items.Add(new InstallItem { Kind = kind, Path = path, Sure = why != null, Why = why ?? "설치하는 동안 새로 생김", Value = kids });
            }

            // ② 레지스트리
            foreach (var r in RegRoots)
            {
                string file; if (!hives.TryGetValue(r.Item1 + "|" + r.Item2, out file)) continue;
                p.Report("설치 뒤 레지스트리 비교: " + Engine.Native(r.Item1, r.Item2));
                string mount = HivePrefix + Path.GetFileNameWithoutExtension(file) + "_" + Path.GetFileName(dir).Substring(0, 8);
                if (!loaded.Contains(mount)) { if (Engine.RegQuiet("load " + Engine.Quote("HKU\\" + mount) + " " + Engine.Quote(file)) != 0) throw new Exception("레지스트리 사본을 열지 못했습니다: " + r.Item2); loaded.Add(mount); }
                using (var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)) using (var saved = users.OpenSubKey(mount))
                {
                    if (saved == null) continue;
                    IntPtr top; if (RegOpenKeyEx(HiveHandle(r.Item1), r.Item2, 0, 0x20019 | 0x100, out top) != 0) continue;
                    try { WalkReg(top, r.Item1, r.Item2, "", long.MaxValue, saved, found, t, 0); } finally { RegCloseKey(top); }
                }
            }
            Classify(found, dirs, nameHit, keys, known);
            rec.Items = found.Items.OrderBy(i => i.Kind).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList(); rec.Dropped = found.Dropped; rec.Dirs = dirs;
            return rec;
        }

        void WalkReg(IntPtr key, RegistryHive hive, string root, string rel, long time, RegistryKey savedRoot, Found found, CancellationToken t, int depth)
        {
            t.ThrowIfCancellationRequested(); if (depth > 40) return;
            bool svc = root == SvcKey, cls = root == @"Software\Classes";
            Func<string, string> soft = x => cls ? "Classes" + (x.Length > 0 ? "\\" + x : "") : x; // SOFTWARE 기준 경로
            var kids = new List<Tuple<string, long>>(); var buf = new char[256];
            for (int i = 0; ; i++) { int len = buf.Length; long ft; int e = RegEnumKeyEx(key, i, buf, ref len, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out ft); if (e != 0) break; kids.Add(Tuple.Create(new string(buf, 0, len), ft)); }
            var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (time >= sinceFt)
                try
                {
                    using (var saved = rel.Length == 0 ? savedRoot.OpenSubKey("") : savedRoot.OpenSubKey(rel))
                    {
                        if (saved == null) return;
                        var old = new HashSet<string>(saved.GetSubKeyNames(), StringComparer.OrdinalIgnoreCase);
                        foreach (var k in kids) if (!old.Contains(k.Item1)) fresh.Add(k.Item1);
                        foreach (var o in old) if (!kids.Any(k => string.Equals(k.Item1, o, StringComparison.OrdinalIgnoreCase))) { var full = rel.Length == 0 ? o : rel + "\\" + o; if (svc || RegArea(soft(full)) == 2) MissingKeys.Add(Engine.Native(hive, root + "\\" + full)); }
                        if (!svc && RegArea(soft(rel)) == 2) CompareValues(hive, root, rel, saved, found);
                    }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
            foreach (var k in kids)
            {
                string full = rel.Length == 0 ? k.Item1 : rel + "\\" + k.Item1;
                if (root == "Software" && rel.Length == 0 && string.Equals(k.Item1, "Classes", StringComparison.OrdinalIgnoreCase)) continue; // 따로 봄
                int area = svc ? 2 : RegArea(soft(full)); if (area == 0) continue;
                if (fresh.Contains(k.Item1)) { if (area == 2) NewTree(hive, root, full, svc, found, 0); continue; }
                if (svc) continue; // 있던 서비스 안의 변화는 보지 않음
                IntPtr sub; if (RegOpenKeyEx(key, k.Item1, 0, 0x20019 | 0x100, out sub) != 0) continue;
                try { WalkReg(sub, hive, root, full, k.Item2, savedRoot, found, t, depth + 1); } finally { RegCloseKey(sub); }
            }
        }

        /// <summary>64비트 전체 경로 → 정리에 쓰는 (뷰, 경로). WOW6432Node\X는 32비트 뷰의 X로.</summary>
        static void Place(InstallItem i, RegistryHive hive, string full)
        {
            i.Hive = hive.ToString(); i.View = RegistryView.Registry64.ToString(); i.Path = full;
            if (hive == RegistryHive.LocalMachine && full.StartsWith(@"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase)) { i.View = RegistryView.Registry32.ToString(); i.Path = @"SOFTWARE\" + full.Substring(21); }
        }

        /// <summary>새 키. 여러 프로그램이 함께 쓰는 묶음 키(Classes\Directory, App Paths 등)가 처음 생긴 경우에는 통째로 기록하지 않고 안쪽을 따로 기록합니다.</summary>
        static void NewTree(RegistryHive hive, string root, string rel, bool svc, Found found, int depth)
        {
            var probe = new InstallItem(); Place(probe, hive, root + "\\" + rel);
            if (svc || Engine.InstallKeyOk(hive, probe.View == "Registry32" ? RegistryView.Registry32 : RegistryView.Registry64, probe.Path, true)) { NewKey(hive, root, rel, svc, found); return; }
            if (depth > 6 || (probe.View == "Registry32" && hive == RegistryHive.LocalMachine)) return; // WOW6432Node의 Clients·RegisteredApplications·App Paths 등은 64비트 키로 가는 연결 — 새 키가 아님
            try
            {
                CompareValues(hive, root, rel, null, found);
                using (var b = Engine.Base(hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(root + "\\" + rel)) if (k != null) foreach (var n in k.GetSubKeyNames()) NewTree(hive, root, rel + "\\" + n, svc, found, depth + 1);
            }
            catch { }
        }

        static void NewKey(RegistryHive hive, string root, string rel, bool svc, Found found)
        {
            var i = new InstallItem { Kind = svc ? "서비스" : Engine.InstallKey, Texts = new List<string>() }; Place(i, hive, root + "\\" + rel);
            try
            {
                using (var b = Engine.Base(hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(root + "\\" + rel))
                {
                    int n = 0; Action<RegistryKey, int> walk = null;
                    walk = (key, d) =>
                    {
                        if (key == null || ++n > 400) return;
                        foreach (var vn in key.GetValueNames().Take(200)) { i.Texts.Add(vn); var v = key.GetValue(vn); if (v is string) i.Texts.Add((string)v); else if (v is string[]) i.Texts.AddRange((string[])v); }
                        if (d < 6) foreach (var sn in key.GetSubKeyNames().Take(300)) try { using (var sk = key.OpenSubKey(sn)) walk(sk, d + 1); } catch { }
                    };
                    walk(k, 0);
                }
            }
            catch { }
            found.Items.Add(i);
        }

        static void CompareValues(RegistryHive hive, string root, string rel, RegistryKey saved, Found found)
        {
            string full = rel.Length == 0 ? root : root + "\\" + rel;
            using (var b = Engine.Base(hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(full))
            {
                if (k == null) return;
                var old = new HashSet<string>(saved == null ? new string[0] : saved.GetValueNames(), StringComparer.OrdinalIgnoreCase);
                foreach (var n in k.GetValueNames())
                {
                    string now = Engine.SaveValue(k, n), before = old.Contains(n) ? Engine.SaveValue(saved, n) : null;
                    if (before != null && Engine.SameValue(before, now)) continue;
                    var i = new InstallItem { Kind = before == null ? Engine.InstallValue : Engine.InstallRevert, Value = n, New = now, Old = before, Texts = new List<string> { n } }; Place(i, hive, full);
                    var v = k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames); if (v is string) i.Texts.Add((string)v); else if (v is string[]) i.Texts.AddRange((string[])v);
                    found.Items.Add(i);
                }
            }
        }

        /// <summary>레지스트리 변화가 이 프로그램 것인지: 폴더를 가리킴·이름 일치 → 그 등록을 가리키는 다른 등록(ProgID·CLSID·TypeLib)까지 이어서 확인.</summary>
        static void Classify(Found found, List<string> dirs, Func<string, bool> nameHit, HashSet<string> keys, InstallRecord known)
        {
            var regs = found.Items.Where(i => i.Texts != null).ToList(); var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs) try { foreach (var f in Directory.EnumerateFiles(d, "*.exe").Take(100)) if (!Engine.IsGenericName(Engine.Norm(Path.GetFileNameWithoutExtension(f)))) exes.Add(Path.GetFileName(f)); } catch { }
            Action<InstallItem, string> sure = (i, why) => { i.Sure = true; i.Why = why; if (i.Kind == Engine.InstallKey) { var last = i.Path.Substring(i.Path.LastIndexOf('\\') + 1); if (last.Length >= 5) tokens.Add(last); var x = i.Path.IndexOf('\\'); if (x > 0) tokens.Add("Software" + i.Path.Substring(x)); } };
            foreach (var i in regs)
            {
                string last = i.Path.Substring(i.Path.LastIndexOf('\\') + 1);
                if (i.Texts.Any(x => dirs.Any(d => Engine.RefersTo(x, d)))) sure(i, "프로그램 폴더를 가리킴");
                else if (i.Kind == Engine.InstallKey && (nameHit(last) || exes.Contains(last) || TraceName(last, exes))) sure(i, "이름 일치");
                else if (i.Kind == "서비스" && nameHit(last)) sure(i, "이름 일치");
                else if (i.Kind == Engine.InstallValue && i.Value.Length > 0 && (nameHit(i.Value) || exes.Contains(i.Value))) sure(i, "값 이름 일치");
            }
            if (known != null) foreach (var i in regs.Where(x => !x.Sure)) if (known.Items.Any(k => k.Sure && SameItem(k, i))) sure(i, "설치 기록"); // 제거 뒤 내용이 비워진 채 남은 키도 셈
            for (int pass = 0; pass < 3; pass++)
                foreach (var i in regs.Where(x => !x.Sure))
                    if (i.Texts.Any(x => x.Length >= 5 && (tokens.Contains(x) || tokens.Any(k => k.StartsWith(@"Software\") && k.Length > 14 && x.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))))) sure(i, "이 프로그램의 등록(형식·구성요소)을 가리킴");
            foreach (var i in regs.Where(x => !x.Sure).ToList())
            {
                // 확실하지 않은 것: 새 최상위 키(SOFTWARE\X)와 새 서비스만 "직접 판단"으로 남기고, 나머지는 같은 시각 다른 프로그램의 변화로 보고 뺌
                bool topKey = i.Kind == Engine.InstallKey && i.Path.Count(c => c == '\\') == 1;
                if (topKey || i.Kind == "서비스") i.Why = "설치하는 동안 새로 생김"; else { found.Items.Remove(i); found.Dropped++; }
            }
            // 제품 이름과 정확히 같은 키가 아니면(제작사 키·묶음 키) 지금 안에 있는 것을 적어 둠 → 나중에 다른 프로그램이 추가했는지 확인용
            foreach (var i in found.Items.Where(x => x.Kind == Engine.InstallKey && x.Sure && !keys.Contains(Engine.Norm(x.Path.Substring(x.Path.LastIndexOf('\\') + 1)))))
                try { RegistryHive h; RegistryView v; Enum.TryParse(i.Hive, out h); Enum.TryParse(i.View, out v); using (var b = Engine.Base(h, v)) using (var k = b.OpenSubKey(i.Path)) i.Value = string.Join("|", Engine.KeyNames(k)); } catch { }
            foreach (var i in found.Items) i.Texts = null;
        }

        internal static bool SameItem(InstallItem a, InstallItem b) { return a.Kind == b.Kind && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) && a.Hive == b.Hive && a.View == b.View && (a.Kind == Engine.InstallKey || a.Kind == "폴더" || string.Equals(a.Value ?? "", b.Value ?? "", StringComparison.OrdinalIgnoreCase)); }

        static bool TraceName(string last, HashSet<string> exes) { var m = Regex.Match(last, @"^(.+)_RAS[A-Z0-9]+$", RegexOptions.IgnoreCase); return m.Success && exes.Contains(m.Groups[1].Value + ".exe"); }
    }
}
