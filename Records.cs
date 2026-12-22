using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>
    /// 1.1.0 R3·R4·B3: "원래 없었던 것처럼" — 지운 프로그램을 가리키는 Windows 사용 기록·끊어진 등록.
    /// 규칙은 하나: 기록이 가리키는 파일·폴더가 **지금 없고**, 그 위치가 지운 프로그램 폴더 안일 때만(이름 기준 기록은 같은 이름의 살아 있는 실행 파일이 없을 때만).
    /// 프리페치·최근 항목 "전체 비우기" 같은 일괄 삭제는 하지 않습니다.
    /// </summary>
    static partial class Engine
    {
        internal const string RecordReason = "Windows 사용 기록·끊어진 등록";
        internal const string RecordValue = "기록 값", RecordKey = "등록 키", RecordFile = "기록 파일", TaskKind = "예약 작업", PathKind = "PATH 항목";
        internal static bool IsRecordKind(string k) { return k == RecordValue || k == RecordKey || k == RecordFile || k == TaskKind || k == PathKind; }

        /// <summary>기록 하나. Ref: 가리키는 경로, 또는 "name:정규화이름"(이름만 남는 기록), "prefix:…"(29자로 잘린 프리페치 이름).</summary>
        internal sealed class Rec
        {
            public string Kind, Key = "", Value = "", Ref = "", Label = "";
            public RegistryHive Hive = RegistryHive.CurrentUser; public RegistryView View = RegistryView.Registry64;
        }

        const string StoreKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
        const string LayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        const string WerKey = @"Software\Microsoft\Windows\Windows Error Reporting\RuntimeExceptionHelperModules";
        const string MuiKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        const string UaKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        const string TypedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths";
        const string UfhKey = @"Software\Microsoft\Windows\CurrentVersion\UFH\SHC";
        const string FileExtsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";
        const string FwKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
        const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        const string TracingKey = @"SOFTWARE\Microsoft\Tracing";
        const string EnvUser = "Environment", EnvMachine = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
        const string BamKey = @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings";
        static readonly string[] AumidKeys = {
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppLaunch", @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppSwitched",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\ShowJumpView", @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppBadgeUpdated",
            @"Software\Microsoft\Windows\CurrentVersion\Search\JumplistData" };

        /// <summary>값 이름이 경로인 기록 위치(하이브·키·설명).</summary>
        static readonly Tuple<RegistryHive, string, string>[] PathNameKeys = {
            Tuple.Create(RegistryHive.CurrentUser, StoreKey, "호환성 기록"),
            Tuple.Create(RegistryHive.CurrentUser, LayersKey, "호환성 설정"),
            Tuple.Create(RegistryHive.LocalMachine, LayersKey, "호환성 설정"),
            Tuple.Create(RegistryHive.CurrentUser, WerKey, "오류 보고 모듈 등록"),
            Tuple.Create(RegistryHive.LocalMachine, WerKey, "오류 보고 모듈 등록") };

        internal static string PrefetchDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch"); } }
        internal static string GameReportDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"AMD\CN\GameReport"); } }
        internal static string RecentDir { get { return Canon(Environment.GetFolderPath(Environment.SpecialFolder.Recent)); } }
        internal static string TasksDir { get { return Path.Combine(Sys, "Tasks"); } }
        /// <summary>시험용: 이 폴더들을 대신 씀(평소 null).</summary>
        internal static string PrefetchOverride, GameReportOverride, RecentOverride;
        static string Pf { get { return PrefetchOverride ?? PrefetchDir; } }
        static string Gr { get { return GameReportOverride ?? GameReportDir; } }
        static string Rc { get { return RecentOverride ?? RecentDir; } }

        static readonly Regex PfName = new Regex(@"^(.+)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase);
        static readonly Regex GrName = new Regex(@"^(.+?)(\.exe)?_(x64|x86|arm64)$", RegexOptions.IgnoreCase);
        static readonly Regex TrName = new Regex(@"^(.+)_(RASAPI32|RASMANCS|RASCHAP|RASTLS|RASPPP|RASDLG)$", RegexOptions.IgnoreCase);
        static readonly Regex DevicePath = new Regex(@"^\\Device\\HarddiskVolume\d+\\", RegexOptions.IgnoreCase);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint QueryDosDevice(string name, StringBuilder target, int max);
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        static Dictionary<string, string> devices, known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>\Device\HarddiskVolumeN\… → C:\…</summary>
        static string FromDevice(string p)
        {
            var m = DevicePath.Match(p); if (!m.Success) return p;
            if (devices == null)
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var drive in DriveInfo.GetDrives())
                    try { var sb = new StringBuilder(260); if (QueryDosDevice(drive.Name.Substring(0, 2), sb, 260) > 0) d[sb.ToString().TrimEnd('\\') + "\\"] = drive.Name; } catch { }
                devices = d;
            }
            string root; return devices.TryGetValue(m.Value, out root) ? root + p.Substring(m.Length) : "";
        }

        /// <summary>{알려진 폴더 GUID}\… → 실제 경로(UserAssist).</summary>
        static string FromKnown(string p)
        {
            var m = Regex.Match(p, @"^(\{[0-9A-Fa-f\-]{36}\})\\(.*)$"); if (!m.Success) return p;
            string root;
            lock (known)
                if (!known.TryGetValue(m.Groups[1].Value, out root))
                {
                    root = "";
                    try { IntPtr ptr; if (SHGetKnownFolderPath(new Guid(m.Groups[1].Value), 0, IntPtr.Zero, out ptr) == 0) { root = Marshal.PtrToStringUni(ptr); Marshal.FreeCoTaskMem(ptr); } } catch { }
                    known[m.Groups[1].Value] = root;
                }
            return root.Length > 0 ? Path.Combine(root, m.Groups[2].Value) : "";
        }

        /// <summary>기록에 적힌 문자열 → 경로(드라이브 문자 경로만, 아니면 "").</summary>
        internal static string RecPath(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var s = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            s = FromKnown(FromDevice(s));
            if (!Regex.IsMatch(s, @"^[A-Za-z]:\\") || s.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "";
            return Canon(s.TrimEnd('\\'));
        }

        internal static string Aumid(string n)
        {
            var first = Regex.Split(n, @"[.!_]")[0];
            var k = Norm(first);
            return k.Length >= 4 && !IsGenericName(k) && !Orphans.IsSystem(k) ? k : "";
        }

        static void Values(RegistryHive h, RegistryView v, string key, Action<RegistryKey, string> each)
        {
            try { using (var b = Base(h, v)) using (var k = b.OpenSubKey(key)) if (k != null) foreach (var n in k.GetValueNames()) each(k, n); } catch { }
        }

        /// <summary>이 PC의 기록을 모두 읽습니다(읽기만). 판단은 RecordHits·Ghosts에서.</summary>
        static List<Rec> recCache; static bool recDisc; static DateTime recAt;
        internal static List<Rec> AllRecords(bool forDiscovery = false)
        {
            lock (liveLock) if (recCache != null && recDisc == forDiscovery && (DateTime.Now - recAt).TotalSeconds < 15) return recCache;
            var r = ReadRecords(forDiscovery);
            lock (liveLock) { recCache = r; recDisc = forDiscovery; recAt = DateTime.Now; }
            return r;
        }

        static List<Rec> ReadRecords(bool forDiscovery)
        {
            var r = new List<Rec>();
            foreach (var pk in PathNameKeys)
                Values(pk.Item1, RegistryView.Registry64, pk.Item2, (k, n) => { var p = RecPath(n); if (p.Length > 0) r.Add(new Rec { Kind = RecordValue, Hive = pk.Item1, Key = pk.Item2, Value = n, Ref = p, Label = pk.Item3 }); });
            Values(RegistryHive.CurrentUser, RegistryView.Registry64, MuiKey, (k, n) =>
            {
                var m = Regex.Match(n, @"^(.+?\.exe)\.(FriendlyAppName|ApplicationCompany)$", RegexOptions.IgnoreCase);
                var p = m.Success ? RecPath(m.Groups[1].Value) : ""; if (p.Length > 0) r.Add(new Rec { Kind = RecordValue, Key = MuiKey, Value = n, Ref = p, Label = "실행 기록(MuiCache)" });
            });
            try
            {
                using (var b = Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var ua = b.OpenSubKey(UaKey))
                    if (ua != null)
                        foreach (var g in ua.GetSubKeyNames())
                            Values(RegistryHive.CurrentUser, RegistryView.Registry64, UaKey + "\\" + g + @"\Count", (k, n) =>
                            {
                                var p = RecPath(Orphans.Rot13(n)); if (p.Length > 0) r.Add(new Rec { Kind = RecordValue, Key = UaKey + "\\" + g + @"\Count", Value = n, Ref = p, Label = "실행 기록(UserAssist)" });
                            });
            }
            catch { }
            foreach (var key in AumidKeys)
                Values(RegistryHive.CurrentUser, RegistryView.Registry64, key, (k, n) =>
                {
                    var p = RecPath(n); var a = p.Length > 0 ? "" : Aumid(n);
                    if (p.Length > 0 || a.Length > 0) r.Add(new Rec { Kind = RecordValue, Key = key, Value = n, Ref = p.Length > 0 ? p : "name:" + a, Label = "작업 표시줄·점프 목록 기록" });
                });
            Values(RegistryHive.CurrentUser, RegistryView.Registry64, TypedKey, (k, n) => { var p = RecPath(S(k, n)); if (p.Length > 0) r.Add(new Rec { Kind = RecordValue, Key = TypedKey, Value = n, Ref = p, Label = "주소창 입력 기록" }); });
            Values(RegistryHive.CurrentUser, RegistryView.Registry64, UfhKey, (k, n) =>
            {
                var parts = (k.GetValue(n) as string[]) ?? new[] { S(k, n) };
                var paths = parts.Select(RecPath).Where(x => x.Length > 0).ToList();
                if (paths.Count > 0) r.Add(new Rec { Kind = RecordValue, Key = UfhKey, Value = n, Ref = paths[0] + (paths.Count > 1 ? "|" + string.Join("|", paths.Skip(1)) : ""), Label = "최근 사용 기록" });
            });
            Values(RegistryHive.LocalMachine, RegistryView.Registry64, FwKey, (k, n) =>
            {
                var m = Regex.Match(S(k, n), @"\|App=([^|]+?)\|", RegexOptions.IgnoreCase);
                var p = m.Success ? RecPath(m.Groups[1].Value) : ""; if (p.Length > 0) r.Add(new Rec { Kind = RecordValue, Hive = RegistryHive.LocalMachine, Key = FwKey, Value = n, Ref = p, Label = "방화벽 규칙" });
            });
            try
            {
                using (var b = Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var fe = b.OpenSubKey(FileExtsKey))
                    if (fe != null)
                        foreach (var ext in fe.GetSubKeyNames().Take(3000))
                        {
                            string key = FileExtsKey + "\\" + ext + @"\OpenWithProgids";
                            Values(RegistryHive.CurrentUser, RegistryView.Registry64, key, (k, n) =>
                            {
                                if (n.Length == 0 || ProgIdExists(n)) return;
                                var a = Aumid(n); if (a.Length > 0) r.Add(new Rec { Kind = RecordValue, Key = key, Value = n, Ref = "name:" + a, Label = "파일 연결 기록(없는 형식 " + n + ")" });
                            });
                        }
            }
            catch { }
            foreach (var hv in new[] { Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64), Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32), Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64) })
            {
                try
                {
                    using (var b = Base(hv.Item1, hv.Item2)) using (var ap = b.OpenSubKey(AppPathsKey))
                        if (ap != null)
                            foreach (var n in ap.GetSubKeyNames())
                                using (var sk = ap.OpenSubKey(n))
                                {
                                    var p = sk == null ? "" : RecPath(Exe(S(sk, "")));
                                    if (p.Length > 0) r.Add(new Rec { Kind = RecordKey, Hive = hv.Item1, View = hv.Item2, Key = AppPathsKey + "\\" + n, Ref = p, Label = "실행 경로 등록(App Paths)" });
                                }
                }
                catch { }
                if (hv.Item1 != RegistryHive.LocalMachine) continue;
                try
                {
                    using (var b = Base(hv.Item1, hv.Item2)) using (var tr = b.OpenSubKey(TracingKey))
                        if (tr != null)
                            foreach (var n in tr.GetSubKeyNames())
                            {
                                var m = TrName.Match(n); var a = m.Success ? Norm(m.Groups[1].Value) : "";
                                if (a.Length >= 4) r.Add(new Rec { Kind = RecordKey, Hive = hv.Item1, View = hv.Item2, Key = TracingKey + "\\" + n, Ref = "name:" + a, Label = "네트워크 추적 기록" });
                            }
                }
                catch { }
            }
            foreach (var env in new[] { Tuple.Create(RegistryHive.CurrentUser, EnvUser), Tuple.Create(RegistryHive.LocalMachine, EnvMachine) })
                try
                {
                    using (var b = Base(env.Item1, RegistryView.Registry64)) using (var k = b.OpenSubKey(env.Item2))
                    {
                        var v = k == null ? null : k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (v != null) foreach (var e in v.Split(';')) { var p = RecPath(e); if (p.Length > 0) r.Add(new Rec { Kind = PathKind, Hive = env.Item1, Key = env.Item2, Value = e, Ref = p, Label = "PATH 환경 변수 항목" }); }
                    }
                }
                catch { }
            try
            {
                if (Directory.Exists(Pf))
                    foreach (var f in Directory.EnumerateFiles(Pf, "*.pf").Take(5000))
                    {
                        var m = PfName.Match(Path.GetFileName(f)); if (!m.Success) continue;
                        var raw = Regex.Replace(m.Groups[1].Value, @"\.EXE$", "", RegexOptions.IgnoreCase); var a = Norm(raw);
                        if (a.Length >= 4) r.Add(new Rec { Kind = RecordFile, Key = f, Ref = (m.Groups[1].Value.Length >= 29 ? "prefix:" : "name:") + a, Label = "프리페치(실행 속도용 기록)" });
                    }
            }
            catch { }
            try
            {
                if (Directory.Exists(Gr))
                    foreach (var d in Directory.EnumerateDirectories(Gr))
                    {
                        var m = GrName.Match(Path.GetFileName(d)); var a = m.Success ? Norm(m.Groups[1].Value) : "";
                        if (a.Length >= 4) r.Add(new Rec { Kind = RecordFile, Key = Canon(d), Ref = "name:" + a, Label = "그래픽 드라이버 게임 기록(AMD)" });
                    }
            }
            catch { }
            try
            {
                if (Directory.Exists(Rc))
                    foreach (var f in Directory.EnumerateFiles(Rc, "*.lnk").Take(3000))
                    {
                        var p = RecPath(LinkTarget(f)); if (p.Length > 0) r.Add(new Rec { Kind = RecordFile, Key = Canon(f), Ref = p, Label = "최근 항목" });
                    }
            }
            catch { }
            try
            {
                if (Directory.Exists(TasksDir))
                    foreach (var f in Directory.EnumerateFiles(TasksDir, "*", SearchOption.AllDirectories).Take(3000))
                    {
                        try
                        {
                            if (new FileInfo(f).Length > 1024 * 1024) continue;
                            var cmds = Regex.Matches(File.ReadAllText(f), @"<Command>([^<]+)</Command>").Cast<Match>().Select(m => RecPath(Exe(m.Groups[1].Value.Replace("&quot;", "\"")))).ToList();
                            if (cmds.Count > 0 && cmds.All(x => x.Length > 0)) r.Add(new Rec { Kind = TaskKind, Key = Canon(f), Ref = string.Join("|", cmds), Label = "예약 작업" });
                        }
                        catch { }
                    }
            }
            catch { }
            if (forDiscovery)
            {
                // 찾기에만 쓰는 기록(정리하지 않음): 자동 실행, 실행 시각 기록(BAM — Windows가 관리)
                foreach (var hv in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                    Values(hv, RegistryView.Registry64, RunKeys[0], (k, n) => { var p = RecPath(RefPath(S(k, n))); if (p.Length > 0) r.Add(new Rec { Kind = "", Ref = p, Label = "자동 실행" }); });
                try
                {
                    using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var bam = b.OpenSubKey(BamKey))
                        if (bam != null)
                            foreach (var sid in bam.GetSubKeyNames())
                                Values(RegistryHive.LocalMachine, RegistryView.Registry64, BamKey + "\\" + sid, (k, n) => { var p = RecPath(n); if (p.Length > 0) r.Add(new Rec { Kind = "", Ref = p, Label = "실행 시각 기록" }); });
                }
                catch { }
            }
            return r;
        }

        static bool ProgIdExists(string id)
        {
            try { using (var k = Registry.ClassesRoot.OpenSubKey(id)) return k != null; } catch { return true; }
        }

        static readonly object liveLock = new object(); static HashSet<string> live; static DateTime liveAt;
        /// <summary>지금 살아 있는 실행 파일 이름(정규화). 기록·실행 중 프로세스·바로가기·App Paths에서 파일이 있는 것. 1분 동안 재사용.</summary>
        internal static HashSet<string> LiveNames(List<Rec> recs = null)
        {
            lock (liveLock)
            {
                if (live != null && recs == null && (DateTime.Now - liveAt).TotalSeconds < 60) return live;
                var s = new HashSet<string>();
                Action<string> add = p => { if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { var n = Norm(Path.GetFileNameWithoutExtension(p)); if (n.Length > 0) s.Add(n); } };
                foreach (var x in recs ?? AllRecords(true)) foreach (var p in x.Ref.Split('|')) if (p.Length > 3 && !p.StartsWith("name:") && !p.StartsWith("prefix:") && State(p) != "없음") add(p);
                foreach (var p in RunningImages()) add(p);
                foreach (var d in ShortcutDirs())
                    try { foreach (var l in Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories).Take(3000)) { var t = LinkTarget(l); if (t.Length > 3 && File.Exists(t)) add(t); } } catch { }
                live = s; liveAt = DateTime.Now;
                return s;
            }
        }
        internal static void ResetLive() { lock (liveLock) { live = null; recCache = null; } }

        /// <summary>이름 기준 기록이 지운 프로그램 것인지: 그 이름의 실행 파일이 지금 어디에도 없어야 함.</summary>
        static bool NameMatches(string reference, ICollection<string> names, HashSet<string> alive)
        {
            if (reference.StartsWith("name:")) { var n = reference.Substring(5); return names.Contains(n) && !alive.Contains(n); }
            if (reference.StartsWith("prefix:")) { var n = reference.Substring(7); return n.Length >= 10 && names.Any(x => x.StartsWith(n)) && !alive.Any(x => x.StartsWith(n)); }
            return false;
        }

        static bool DeadUnder(string p, ICollection<string> dirs)
        {
            return p.Length > 3 && dirs.Any(d => CI.Equals(p, d) || Under(p, d)) && State(p) == "없음" && !InWindows(p);
        }

        /// <summary>기록 하나가 지운 프로그램(dirs: 없어진 폴더, names: 그 프로그램의 실행 파일·제품 이름) 것인지.</summary>
        internal static bool RecordMatches(Rec x, ICollection<string> dirs, ICollection<string> names, HashSet<string> alive)
        {
            if (x.Ref.StartsWith("name:") || x.Ref.StartsWith("prefix:")) return NameMatches(x.Ref, names, alive);
            var refs = x.Ref.Split('|');
            if (x.Kind == TaskKind || x.Key == UfhKey) return refs.All(p => p.Length > 3 && State(p) == "없음" && !InWindows(p)) && refs.Any(p => DeadUnder(p, dirs));
            return DeadUnder(refs[0], dirs);
        }

        /// <summary>지운 프로그램 폴더의 실행 파일 이름(기록에 남은 경로에서).</summary>
        internal static HashSet<string> DeadExeNames(IEnumerable<Rec> recs, ICollection<string> dirs)
        {
            var s = new HashSet<string>();
            foreach (var x in recs) foreach (var p in x.Ref.Split('|'))
                    if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && DeadUnder(p, dirs)) { var n = Norm(Path.GetFileNameWithoutExtension(p)); if (n.Length >= 4 && !IsGenericName(n)) s.Add(n); }
            return s;
        }

        /// <summary>지운 프로그램의 기록을 흔적 후보로(판정은 Scan의 판정 단계에서).</summary>
        internal static List<Hit> RecordHits(App a, ICollection<string> dirs, IEnumerable<string> extraNames)
        {
            var hits = new List<Hit>();
            var gone = dirs.Where(d => State(d) == "없음").ToList();
            if (gone.Count == 0) return hits; // 프로그램 폴더가 아직 있으면 기록도 아직 쓰는 것
            var recs = AllRecords();
            var alive = LiveNames(); var names = DeadExeNames(recs, gone);
            foreach (var n in extraNames) if (n.Length >= 6 && !IsGenericName(n)) names.Add(n);
            foreach (var x in recs)
                if (x.Kind.Length > 0 && RecordMatches(x, gone, names, alive))
                    hits.Add(new Hit { Kind = x.Kind, Path = x.Key, Target = x.Value, Hive = x.Hive, View = x.View, Reason = RecordReason, Ref = x.Ref, Src = x.Label, Owner = a });
            return hits;
        }

        /// <summary>판정(검사 때·정리 직전): 기록이 아직 있고, 가리키는 것이 여전히 없고, 위치가 허용된 기록 위치일 때만.</summary>
        internal static Verdict JudgeRecord(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            var x = new Rec { Kind = h.Kind, Key = h.Path, Value = h.Target, Ref = h.Ref ?? "", Hive = h.Hive, View = h.View };
            if (!RecordPlaceOk(x)) return Block(out why, "기록 위치가 아님");
            if (!RecordExists(x)) return Block(out why, "이미 없음");
            var dirs = c.Registered.Count > 0 ? c.Registered : new List<string>();
            if (x.Ref.StartsWith("name:") || x.Ref.StartsWith("prefix:"))
            {
                var n = x.Ref.Substring(x.Ref.IndexOf(':') + 1);
                if (LiveNames().Contains(n) || (x.Ref.StartsWith("prefix:") && LiveNames().Any(y => y.StartsWith(n)))) return Block(out why, "같은 이름의 실행 파일이 지금 있음");
                if (c.Others.Any(o => Norm(o.Name).StartsWith(n) && n.Length >= 5)) return Block(out why, "같은 이름의 프로그램이 설치되어 있음");
            }
            else
            {
                var refs = x.Ref.Split('|');
                if (refs.Any(p => p.Length <= 3 || State(p) != "없음")) return Block(out why, "가리키는 파일·폴더가 지금 있음(또는 확인 불가)");
                if (refs.Any(InWindows)) return Block(out why, "Windows 폴더를 가리킴");
                if (dirs.Count > 0 && !refs.Any(p => dirs.Any(d => CI.Equals(p, d) || Under(p, d)))) return Block(out why, "이 프로그램 폴더가 아님");
                if (c.Others.Any(o => refs.Any(p => o.Location.Length > 3 && Overlap(p, o.Location)))) return Block(out why, "설치된 다른 프로그램 폴더");
            }
            why = "안전: " + (h.Src.Length > 0 ? h.Src : "Windows 기록") + " — 가리키는 " + (x.Ref.StartsWith("name:") || x.Ref.StartsWith("prefix:") ? "실행 파일(" + x.Ref.Substring(x.Ref.IndexOf(':') + 1) + ")이 이제 없음" : "파일·폴더가 이제 없음(" + x.Ref.Split('|')[0] + ")") + ". 지워도 Windows 동작에 영향 없음";
            return Verdict.Safe;
        }

        /// <summary>정리할 수 있는 기록 위치(허용 목록). 다른 레지스트리·파일은 이 종류로 지울 수 없습니다.</summary>
        internal static bool RecordPlaceOk(Rec x)
        {
            if (x.Kind == RecordValue)
            {
                if (x.Value == null) return false;
                if (x.Hive == RegistryHive.CurrentUser && (CI.Equals(x.Key, StoreKey) || CI.Equals(x.Key, LayersKey) || CI.Equals(x.Key, WerKey) || CI.Equals(x.Key, MuiKey) || CI.Equals(x.Key, TypedKey) || CI.Equals(x.Key, UfhKey) || AumidKeys.Any(k => CI.Equals(k, x.Key)))) return x.Value.Length > 0;
                if (x.Hive == RegistryHive.CurrentUser && Regex.IsMatch(x.Key, "^" + Regex.Escape(UaKey) + @"\\\{[0-9A-Fa-f\-]{36}\}\\Count$", RegexOptions.IgnoreCase)) return x.Value.Length > 0;
                if (x.Hive == RegistryHive.CurrentUser && Regex.IsMatch(x.Key, "^" + Regex.Escape(FileExtsKey) + @"\\\.[^\\]+\\OpenWithProgids$", RegexOptions.IgnoreCase)) return x.Value.Length > 0;
                if (x.Hive == RegistryHive.LocalMachine && (CI.Equals(x.Key, LayersKey) || CI.Equals(x.Key, WerKey) || CI.Equals(x.Key, FwKey))) return x.Value.Length > 0;
                return false;
            }
            if (x.Kind == RecordKey)
            {
                var m = Regex.Match(x.Key, "^(" + Regex.Escape(AppPathsKey) + "|" + Regex.Escape(TracingKey) + @")\\([^\\]+)$", RegexOptions.IgnoreCase);
                if (!m.Success) return false;
                if (CI.Equals(m.Groups[1].Value, TracingKey)) return x.Hive == RegistryHive.LocalMachine && TrName.IsMatch(m.Groups[2].Value);
                return x.Hive == RegistryHive.LocalMachine || x.Hive == RegistryHive.CurrentUser;
            }
            if (x.Kind == RecordFile)
            {
                var p = Canon(x.Key);
                Func<string, bool> NoLink = q => File.Exists(q) || Directory.Exists(q) ? Engine.NoLink(q) : Engine.NoLink(Path.GetDirectoryName(q)); // 복원 때는 아직 없음 → 폴더 쪽 확인
                if (CI.Equals(Path.GetDirectoryName(p), Canon(Pf))) return PfName.IsMatch(Path.GetFileName(p)) && NoLink(p);
                if (CI.Equals(Path.GetDirectoryName(p), Canon(Gr))) return GrName.IsMatch(Path.GetFileName(p)) && NoLink(p);
                if (CI.Equals(Path.GetDirectoryName(p), Canon(Rc))) return p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && NoLink(p);
                return false;
            }
            if (x.Kind == TaskKind) { var p = Canon(x.Key); return Under(p, Canon(TasksDir)) && NoLink(p); }
            if (x.Kind == PathKind) return CI.Equals(x.Value, x.Value.Trim()) && x.Value.Length > 0 && ((x.Hive == RegistryHive.CurrentUser && x.Key == EnvUser) || (x.Hive == RegistryHive.LocalMachine && x.Key == EnvMachine));
            return false;
        }

        static bool RecordExists(Rec x)
        {
            try
            {
                if (x.Kind == RecordValue) using (var b = Base(x.Hive, x.View)) using (var k = b.OpenSubKey(x.Key)) return k != null && k.GetValueNames().Contains(x.Value, StringComparer.OrdinalIgnoreCase);
                if (x.Kind == RecordKey) using (var b = Base(x.Hive, x.View)) using (var k = b.OpenSubKey(x.Key)) return k != null;
                if (x.Kind == RecordFile) return File.Exists(x.Key) || Directory.Exists(x.Key);
                if (x.Kind == TaskKind) return File.Exists(x.Key);
                if (x.Kind == PathKind) return PathEntries(x.Hive, x.Key).Any(e => CI.Equals(e, x.Value));
            }
            catch { }
            return false;
        }

        static List<string> PathEntries(RegistryHive h, string key)
        {
            using (var b = Base(h, RegistryView.Registry64)) using (var k = b.OpenSubKey(key))
            {
                var v = k == null ? null : k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                return v == null ? new List<string>() : v.Split(';').ToList();
            }
        }

        // ───── 정리·복원 (Residue.Cleanup·Restore에서 부름) ─────

        /// <summary>레지스트리 값 하나를 종류 그대로 글자로(복원용).</summary>
        internal static string SaveValue(RegistryKey k, string name)
        {
            var kind = k.GetValueKind(name); var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string data;
            if (v is string) data = Convert.ToBase64String(Encoding.UTF8.GetBytes((string)v));
            else if (v is string[]) data = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\0", (string[])v)));
            else if (v is byte[]) data = Convert.ToBase64String((byte[])v);
            else if (v is int) data = ((int)v).ToString();
            else if (v is long) data = ((long)v).ToString();
            else data = "";
            return kind + "\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(name)) + "\n" + data;
        }

        internal static void LoadValue(RegistryKey k, string text, string fallbackName)
        {
            var lines = text.Split('\n');
            RegistryValueKind kind; if (lines.Length != 3 || !Enum.TryParse(lines[0], out kind)) throw new Exception("백업 형식 오류");
            var name = lines[1].Length > 0 ? Encoding.UTF8.GetString(Convert.FromBase64String(lines[1])) : fallbackName;
            object v;
            switch (kind)
            {
                case RegistryValueKind.String: case RegistryValueKind.ExpandString: v = Encoding.UTF8.GetString(Convert.FromBase64String(lines[2])); break;
                case RegistryValueKind.MultiString: v = Encoding.UTF8.GetString(Convert.FromBase64String(lines[2])).Split('\0'); break;
                case RegistryValueKind.DWord: v = int.Parse(lines[2]); break;
                case RegistryValueKind.QWord: v = long.Parse(lines[2]); break;
                case RegistryValueKind.Binary: case RegistryValueKind.None: case RegistryValueKind.Unknown: v = Convert.FromBase64String(lines[2]); if (kind != RegistryValueKind.Binary) kind = RegistryValueKind.Binary; break;
                default: throw new Exception("값 종류 오류");
            }
            if (k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                if (!Regex.IsMatch(name, @"^url\d+$", RegexOptions.IgnoreCase)) throw new Exception("기존 값 충돌");
                int i = 1; while (k.GetValue("url" + i) != null) i++; name = "url" + i; // 주소창 기록은 빈 번호로
            }
            k.SetValue(name, v, kind);
        }

        /// <summary>주소창 입력 기록은 url1부터 빈틈없이 이어져야 탐색기가 끝까지 읽습니다.</summary>
        static void CompactTyped()
        {
            try
            {
                using (var b = Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(TypedKey, true))
                {
                    if (k == null) return;
                    var items = k.GetValueNames().Select(n => Regex.Match(n, @"^url(\d+)$", RegexOptions.IgnoreCase)).Where(m => m.Success).OrderBy(m => int.Parse(m.Groups[1].Value)).Select(m => Tuple.Create(m.Value, S(k, m.Value))).ToList();
                    for (int i = 0; i < items.Count; i++) if (!CI.Equals(items[i].Item1, "url" + (i + 1))) { k.SetValue("url" + (i + 1), items[i].Item2); k.DeleteValue(items[i].Item1, false); }
                }
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, string l, uint flags, uint timeout, out UIntPtr result);
        static void EnvChanged() { try { UIntPtr r; SendMessageTimeout((IntPtr)0xffff, 0x001A, UIntPtr.Zero, "Environment", 2, 3000, out r); } catch { } }

        /// <summary>기록 종류 하나를 백업 후 정리. e.State·BackupName은 여기서 채움.</summary>
        internal static void CleanRecord(Hit h, Backup e, string dir, List<Backup> entries)
        {
            if (h.Kind == RecordValue)
            {
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path, true))
                {
                    if (k == null) throw new Exception("키 없음");
                    var name = k.GetValueNames().FirstOrDefault(n => CI.Equals(n, h.Target)); if (name == null) throw new Exception("값 없음");
                    e.BackupName += ".val"; e.Value = name;
                    File.WriteAllText(Path.Combine(dir, e.BackupName), SaveValue(k, name));
                    entries.Add(e); Manifest(dir, entries);
                    k.DeleteValue(name);
                }
                e.State = "moved"; Manifest(dir, entries);
                if (CI.Equals(h.Path, TypedKey)) CompactTyped();
                if (CI.Equals(h.Path, FwKey)) NeedReboot("방화벽 규칙 정리: 재부팅하면 방화벽 목록에서도 빠짐");
            }
            else if (h.Kind == RecordKey)
            {
                e.BackupName += ".reg"; string path = Path.Combine(dir, e.BackupName);
                if (Reg("export " + Q(Native(h.Hive, h.Path)) + " " + Q(path) + " /y /reg:" + (h.View == RegistryView.Registry32 ? "32" : "64")) != 0 || !File.Exists(path)) throw new Exception("레지스트리 백업 실패");
                entries.Add(e); Manifest(dir, entries);
                using (var b = Base(h.Hive, h.View)) b.DeleteSubKeyTree(h.Path, false);
                e.State = "moved"; Manifest(dir, entries);
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path)) if (k != null) throw new Exception("레지스트리 항목 남음");
            }
            else if (h.Kind == RecordFile)
            {
                entries.Add(e); Manifest(dir, entries);
                if (Directory.Exists(h.Path)) { if (!SameVolume(h.Path, BackupRoot)) e.Store = Path.Combine(StoreDir(h.Path, dir), e.BackupName); Directory.Move(h.Path, StoredAt(e, dir)); }
                else { if (!SameVolume(h.Path, BackupRoot)) e.Store = Path.Combine(StoreDir(h.Path, dir), e.BackupName); File.Move(h.Path, StoredAt(e, dir)); }
                e.State = "moved"; Manifest(dir, entries);
            }
            else if (h.Kind == TaskKind)
            {
                string name = "\\" + h.Path.Substring(Canon(TasksDir).Length + 1);
                e.BackupName += ".xml"; e.Value = name;
                File.Copy(h.Path, Path.Combine(dir, e.BackupName));
                entries.Add(e); Manifest(dir, entries);
                if (Run(Path.Combine(Sys, "schtasks.exe"), "/Delete /TN " + Q(name) + " /F") != 0 && File.Exists(h.Path)) throw new Exception("예약 작업 삭제 실패");
                e.State = "moved"; Manifest(dir, entries);
            }
            else if (h.Kind == PathKind)
            {
                using (var b = Base(h.Hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(h.Path, true))
                {
                    if (k == null) throw new Exception("키 없음");
                    var kind = k.GetValueKind("Path");
                    var entriesNow = ((k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "").Split(';').ToList();
                    if (!entriesNow.Any(x => CI.Equals(x, h.Target))) throw new Exception("항목 없음");
                    e.BackupName += ".val"; e.Value = h.Target;
                    File.WriteAllText(Path.Combine(dir, e.BackupName), "PathEntry\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes(h.Target)) + "\n");
                    entries.Add(e); Manifest(dir, entries);
                    k.SetValue("Path", string.Join(";", entriesNow.Where(x => !CI.Equals(x, h.Target))), kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
                }
                e.State = "moved"; Manifest(dir, entries); EnvChanged();
            }
            else throw new Exception("지원하지 않는 기록");
        }

        static int Run(string exe, string args, int timeout = 30000)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeout)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        /// <summary>기록 복원.</summary>
        internal static void RestoreRecord(Backup e, string src)
        {
            RegistryHive h; RegistryView v;
            if (!Enum.TryParse(e.Hive, out h) || !Enum.TryParse(e.View, out v) || (h != RegistryHive.LocalMachine && h != RegistryHive.CurrentUser)) throw new Exception("하이브 오류");
            var x = new Rec { Kind = e.Kind, Key = e.Path, Value = e.Value ?? "", Hive = h, View = v };
            if (e.Kind == RecordValue)
            {
                if (!RecordPlaceOk(x) || !File.Exists(src)) throw new Exception("복원 위치 오류");
                using (var b = Base(h, v)) using (var k = b.CreateSubKey(e.Path)) LoadValue(k, File.ReadAllText(src), e.Value);
            }
            else if (e.Kind == RecordKey)
            {
                if (!RecordPlaceOk(x) || !File.Exists(src)) throw new Exception("복원 위치 오류");
                using (var b = Base(h, v)) using (var k = b.OpenSubKey(e.Path)) if (k != null) throw new Exception("기존 등록 충돌");
                string prefix = (h == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE\\" : "HKEY_CURRENT_USER\\") + e.Path;
                foreach (string line in File.ReadLines(src))
                {
                    if (line.StartsWith("[") && (!line.EndsWith("]") || !(CI.Equals(line.Substring(1, line.Length - 2), prefix) || Under(line.Substring(1, line.Length - 2), prefix)))) throw new Exception("백업 범위 오류");
                    if (line.StartsWith("\"-") || line.StartsWith("[-")) throw new Exception("삭제 명령 금지");
                }
                if (Reg("import " + Q(src) + " /reg:" + (v == RegistryView.Registry32 ? "32" : "64")) != 0) throw new Exception("복원 실패");
            }
            else if (e.Kind == RecordFile)
            {
                var dest = Canon(e.Path);
                if (!RecordPlaceOk(new Rec { Kind = RecordFile, Key = dest }) && !(Directory.Exists(src) && CI.Equals(Path.GetDirectoryName(dest), Canon(Gr)))) throw new Exception("복원 위치 오류");
                if (State(dest) != "없음") throw new Exception("복원 경로 충돌");
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (Directory.Exists(src)) Directory.Move(src, dest); else if (File.Exists(src)) File.Move(src, dest); else throw new Exception("백업 없음");
            }
            else if (e.Kind == TaskKind)
            {
                if (!File.Exists(src) || !Regex.IsMatch(e.Value ?? "", @"^\\[^""]+$")) throw new Exception("백업 없음");
                if (Run(Path.Combine(Sys, "schtasks.exe"), "/Create /TN " + Q(e.Value) + " /XML " + Q(src) + " /F") != 0) throw new Exception("예약 작업 복원 실패");
            }
            else if (e.Kind == PathKind)
            {
                if (!RecordPlaceOk(new Rec { Kind = PathKind, Hive = h, Key = e.Path, Value = e.Value ?? "" })) throw new Exception("복원 위치 오류");
                using (var b = Base(h, RegistryView.Registry64)) using (var k = b.CreateSubKey(e.Path))
                {
                    var cur = (k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "";
                    if (!cur.Split(';').Any(y => CI.Equals(y, e.Value)))
                        k.SetValue("Path", cur.Length == 0 ? e.Value : cur.TrimEnd(';') + ";" + e.Value, k.GetValue("Path") == null ? RegistryValueKind.ExpandString : k.GetValueKind("Path"));
                }
                EnvChanged();
            }
            else throw new Exception("종류 오류");
        }

        /// <summary>결과창 경로 칸 글자.</summary>
        internal static string RecordText(Hit h)
        {
            if (h.Kind == RecordValue) return Native(h.Hive, h.Path) + " [" + (h.Path.StartsWith(UaKey, StringComparison.OrdinalIgnoreCase) ? Orphans.Rot13(h.Target) : h.Target) + "]";
            if (h.Kind == RecordKey) return Native(h.Hive, h.Path) + (h.View == RegistryView.Registry32 ? " (32비트)" : "");
            if (h.Kind == PathKind) return Native(h.Hive, h.Path) + " [Path: " + h.Target + "]";
            if (h.Kind == TaskKind) return "작업 스케줄러 " + h.Path.Substring(Math.Min(h.Path.Length, Canon(TasksDir).Length));
            return h.Path;
        }
    }
}
