using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>잔여물 판정: 안전(기본 체크) / 확인 필요(직접 체크) / 차단(선택 불가, 이유 표시)</summary>
    enum Verdict { Safe, Confirm, Blocked }

    /// <summary>
    /// 0.3.0 잔여물 엔진. 이름 한 가지가 아니라 여러 근거(제거 전 등록 경로, 제작사\제품 구조, 등록 소멸,
    /// 다른 프로그램의 사용 여부, 실행 중 프로세스)로 판정하고, 정리 직전에 같은 판정을 다시 합니다.
    /// </summary>
    static partial class Engine
    {
        // ───────────────────────── 이름 ─────────────────────────
        static readonly HashSet<string> CorpWords = new HashSet<string>(new[] {
            "llc","inc","incorporated","corp","corporation","co","company","ltd","limited","gmbh","ag","sa","sas","srl","bv",
            "plc","kk","oy","ab","as","pty","pte","pvt","private","sro","sarl","nv","kg","llp","lp","spa","bhd","sdn","주식회사","유한회사" });
        static readonly HashSet<string> Generic = new HashSet<string>(new[] {
            "update","updater","uninstall","uninstaller","common","commonfiles","shared","runtime","launcher","program","programs",
            "plugin","plugins","settings","config","temp","cache","data","games","tools","driver","drivers","service","services",
            "microsoft","windows","google","software","application","applications","system","packages","installer","backup","backups" });
        static readonly string[] ReservedKeys = { "Microsoft", "Windows", "Classes", "Policies", "RegisteredApplications", "Clients", "Wow6432Node", "CleanUninstaller", "Intel", "AMD", "NVIDIA Corporation", "ODBC", "Khronos", "Partner" };

        public static bool IsGenericName(string norm) { return Generic.Contains(norm); }

        /// <summary>제작사 이름에서 LLC·Inc.·Corporation·주식회사 같은 법인 표기를 떼고 정규화합니다. "Google LLC" → "google"</summary>
        public static string Vendor(string publisher)
        {
            var s = Regex.Replace(publisher ?? "", @"\(주\)|㈜|\(유\)", " ");
            var words = Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToList();
            while (words.Count > 1 && CorpWords.Contains(words[words.Count - 1])) words.RemoveAt(words.Count - 1);
            while (words.Count > 1 && CorpWords.Contains(words[0])) words.RemoveAt(0);
            return string.Concat(words);
        }

        /// <summary>
        /// 제품 이름 후보. Full: 전체 이름(버전·비트 표기 뺀 이름 포함) — 어디서든 강한 근거.
        /// Short: 앞의 제작사 이름을 뗀 이름("Google Play Games" → "playgames") — 제작사 폴더 아래이거나 등록 경로일 때만 강한 근거.
        /// </summary>
        public static void ProductKeys(App a, out List<string> full, out List<string> shortKeys)
        {
            var f = new List<string>(); var sh = new List<string>();
            Action<List<string>, string> add = (list, s) => { var n = Norm(s); if (n.Length >= 5 && !Generic.Contains(n) && !f.Contains(n) && !sh.Contains(n)) list.Add(n); };
            string name = a.Name ?? "";
            string bare = BareName(name);
            add(f, name); add(f, bare);
            string v = Vendor(a.Publisher);
            if (v.Length >= 3)
                foreach (var s in new[] { name, bare })
                {
                    var n = Norm(s);
                    if (n.StartsWith(v) && n.Length - v.Length >= 5) add(sh, n.Substring(v.Length));
                }
            full = f; shortKeys = sh;
        }

        /// <summary>버전·비트·언어 표기를 뺀 이름. "Mozilla Firefox (x64 en-US)" → "Mozilla Firefox", "Foo 2.4.1 (x64)" → "Foo"</summary>
        public static string BareName(string name)
        {
            string s = (name ?? "").Trim(), prev;
            do { prev = s; s = Regex.Replace(s, @"\s*\([^()]*\)\s*$", "").Trim(); } while (s != prev);
            s = Regex.Replace(s, @"\s+(x64|x86|64-bit|32-bit)\b|\s+v?\d+(\.\d+)+.*$", "", RegexOptions.IgnoreCase).Trim();
            return s;
        }

        /// <summary>문자열 안에 폴더 경로가 "경로 단위로" 들어 있는지. "...\Play Games"는 "...\Play Games Beta"와 일치하지 않습니다.</summary>
        public static bool RefersTo(string value, string dir)
        {
            if (string.IsNullOrEmpty(value) || dir.Length < 4) return false;
            value = Environment.ExpandEnvironmentVariables(value);
            int i = 0;
            while ((i = value.IndexOf(dir, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool startOk = i == 0 || "\"' =,;\\?".IndexOf(value[i - 1]) >= 0; // \??\C:\... 형식 포함
                int end = i + dir.Length;
                bool endOk = end == value.Length || "\\\"',;".IndexOf(value[end]) >= 0;
                if (startOk && endOk) return true;
                i = end;
            }
            return false;
        }

        // ───────────────────────── 위치 ─────────────────────────
        public static string LocalLow { get { return Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "LocalLow"); } }

        /// <summary>바로가기를 찾고 정리할 수 있는 폴더(시작 메뉴 프로그램, 바탕 화면).</summary>
        public static List<string> ShortcutDirs()
        {
            return new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory }
                .Select(x => Canon(Environment.GetFolderPath(x))).Where(x => x.Length > 3).Distinct(CI).ToList();
        }

        /// <summary>사용자 데이터 폴더(AppData Local·LocalLow·Roaming). 설치 위치가 아니면 설정·저장 파일일 수 있어 직접 선택하게 합니다.</summary>
        public static List<string> UserDataRoots()
        {
            return new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LocalLow, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) }.Select(Canon).Where(x => x.Length > 3).ToList();
        }

        static bool SameVolume(string a, string b) { return CI.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b)); }

        /// <summary>N1 (0.8.0): 백업 폴더와 같은 드라이브이거나, 다른 고정 디스크(D: 등)면 그 드라이브 안 백업 폴더로 옮길 수 있음. 이동식·네트워크 드라이브는 안 됨.</summary>
        internal static bool Movable(string p)
        {
            if (MovableTest != null) return MovableTest(p);
            if (SameVolume(p, BackupRoot)) return true;
            try { var root = Path.GetPathRoot(p); return !string.IsNullOrEmpty(root) && root.Length == 3 && new DriveInfo(root).DriveType == DriveType.Fixed; } catch { return false; }
        }

        internal const string StoreName = "CleanUninstaller-Backup";

        /// <summary>다른 드라이브의 백업 보관 위치: X:\CleanUninstaller-Backup\&lt;백업 폴더 이름&gt; (숨김). 같은 드라이브 안 이동이라 복사 없음.</summary>
        internal static string StoreDir(string path, string backupDir)
        {
            var top = Path.Combine(Path.GetPathRoot(path), StoreName);
            if (!Directory.Exists(top)) { Directory.CreateDirectory(top); try { File.SetAttributes(top, FileAttributes.Directory | FileAttributes.Hidden); } catch { } }
            if (!NoLink(top)) throw new Exception("백업 보관 위치가 연결 경로");
            var d = Path.Combine(top, Path.GetFileName(backupDir)); Directory.CreateDirectory(d);
            if (!NoLink(d)) throw new Exception("백업 보관 위치가 연결 경로");
            return d;
        }

        /// <summary>백업 항목의 실제 보관 위치(같은 드라이브면 백업 폴더 안, 다른 드라이브면 그 드라이브의 보관 위치). 형식이 틀리면 예외.</summary>
        internal static string StoredAt(Backup e, string dir)
        {
            if (string.IsNullOrEmpty(e.Store)) return Path.Combine(dir, e.BackupName);
            var p = Canon(e.Store);
            var expect = Canon(Path.Combine(Path.GetPathRoot(p) ?? "", StoreName, Path.GetFileName(dir), e.BackupName));
            if (p.Length == 0 || !CI.Equals(p, expect)) throw new Exception("보관 위치 오류");
            return p;
        }

        /// <summary>주요 앱 폴더 밖이라도 등록된 설치 경로라면 허용할 수 있는지(드라이브 최상위·Windows·사용자 폴더 등 제외).</summary>
        static bool OutsideFolderAllowed(string p)
        {
            if (p.Length < 4 || p.Count(c => c == '\\') < 2) return false; // C:\X 같은 최상위 폴더 제외
            string win = Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            string users = Canon(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            if (Overlap(p, win) || Overlap(p, users) || Overlap(p, Canon(Data))) return false;
            foreach (var r in Roots()) if (Overlap(p, r)) return false; // 주요 폴더 자체나 그 상위는 안 됨
            try { var d = new DriveInfo(Path.GetPathRoot(p)); if (!d.IsReady || d.DriveType != DriveType.Fixed) return false; } catch { return false; }
            return !Regex.IsMatch(p, @"(?i)\\(Windows|Users|ProgramData|Program Files|Program Files \(x86\)|System Volume Information|\$Recycle\.Bin|Recovery|PerfLogs|Documents and Settings)(\\|$)");
        }

        // ───────────────────────── 실행 중 프로세스 ─────────────────────────
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        public static List<string> RunningImages()
        {
            var list = new List<string>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    IntPtr h = OpenProcess(0x1000, false, p.Id);
                    if (h == IntPtr.Zero) continue;
                    try { var sb = new StringBuilder(1024); int n = sb.Capacity; if (QueryFullProcessImageName(h, 0, sb, ref n)) list.Add(sb.ToString(0, n)); }
                    finally { CloseHandle(h); }
                }
                catch { }
                finally { p.Dispose(); }
            }
            return list;
        }

        // ───────────────────────── 판정 ─────────────────────────
        /// <summary>판정에 필요한 정보 한 묶음. 검사 때와 정리 직전에 새로 만듭니다.</summary>
        internal sealed class Ctx
        {
            public App A; public bool Present; public List<App> Others; public List<string> Registered, Full, Short, Running;
            public string VendorKey;
            public string Twin; // 수동 검사: 같은 이름으로 아직 설치된 프로그램
            public List<string> Exact; // 짧은 이름 포함 전체·버전 뺀 이름(등록 경로 폴더 이름 비교에만 사용)
            public HashSet<string> Dependents = new HashSet<string>(CI); // 다른 서비스가 의존하는 서비스 이름

            public static Ctx Build(App a, List<App> apps, bool running = true) { return Build(a, apps, running ? RunningImages() : new List<string>(), null); }

            /// <summary>여러 후보를 한꺼번에 판정할 때: 실행 중 프로세스·서비스 의존 정보를 한 번만 모아 함께 씁니다.</summary>
            public static Ctx Build(App a, List<App> apps, List<string> runningImages, HashSet<string> dependents)
            {
                var c = new Ctx { A = a, Present = Present(a) };
                c.Others = apps.Where(b => b.Id != a.Id && !(b.Key == a.Key && b.Hive == a.Hive && b.View == a.View && b.Key.Length > 0)).ToList();
                c.Registered = new[] { a.Location, Dir(Exe(a.Icon)), Dir(Exe(a.Command)) }.Concat(InstallsFor(a).SelectMany(r => r.Dirs)).Where(RegisteredOk).Distinct(CI).ToList(); // 1.2.0: 설치 기록의 폴더도 근거
                List<string> f, s; ProductKeys(a, out f, out s); c.Full = f; c.Short = s;
                c.VendorKey = Vendor(a.Publisher);
                c.Exact = new[] { Norm(a.Name), Norm(BareName(a.Name)) }.Where(x => x.Length >= 2 && !Generic.Contains(x)).Distinct().ToList();
                c.Running = runningImages ?? new List<string>();
                if (a.Manual)
                {
                    var mine = new HashSet<string>(c.Full.Concat(c.Exact).Where(x => x.Length >= 5));
                    foreach (var o in c.Others)
                    {
                        List<string> of, os; ProductKeys(o, out of, out os);
                        if (of.Concat(new[] { Norm(o.Name), Norm(BareName(o.Name)) }).Any(mine.Contains)) { c.Twin = o.Name; break; }
                    }
                }
                if (dependents != null) { c.Dependents = dependents; return c; }
                try
                {
                    using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                        if (k != null)
                            foreach (var n in k.GetSubKeyNames())
                                using (var sk = k.OpenSubKey(n))
                                {
                                    var dep = sk == null ? null : sk.GetValue("DependOnService") as string[];
                                    if (dep != null) foreach (var d in dep) c.Dependents.Add(d);
                                }
                }
                catch { }
                return c;
            }

            public string UsedByOther(string path, bool isFile)
            {
                foreach (var b in Others)
                {
                    if (!isFile && Overlap(path, b.Location)) return b.Name;
                    if (isFile && b.Location.Length > 3 && (CI.Equals(Path.GetDirectoryName(path), b.Location) || Under(path, b.Location))) return b.Name;
                    foreach (var e in new[] { Exe(b.Icon), Exe(b.Command) })
                        if (e.Length > 3 && (isFile ? CI.Equals(e, path) : Under(e, path))) return b.Name;
                }
                return null;
            }

            public string RunningUnder(string path, bool isFile)
            {
                return Running.FirstOrDefault(x => isFile ? CI.Equals(x, path) : Under(x, path));
            }
        }

        /// <summary>
        /// 등록 경로로 인정할 폴더인지. 아이콘이나 제거 명령이 Windows 폴더(msiexec.exe 등)·주요 폴더 자체·공용/개인 폴더를
        /// 가리키는 경우는 "이 프로그램의 폴더"가 아니므로 근거에서 뺍니다.
        /// </summary>
        public static bool RegisteredOk(string p)
        {
            if (p == null || p.Length <= 3) return false;
            string win = Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (Overlap(p, win)) return false;
            if (Roots().Any(r => CI.Equals(r, p) || Under(r, p))) return false;
            if (Roots().Any(r => Under(p, r))) return !ProtectedPath(p);
            return OutsideFolderAllowed(p);
        }

        static string Dir(string file) { try { return file.Length > 3 ? Canon(Path.GetDirectoryName(file)) : ""; } catch { return ""; } }

        static Verdict Block(out string why, string reason) { why = reason; return Verdict.Blocked; }

        /// <summary>프로그램 자체 상태 때문에 무엇도 정리할 수 없는 경우.</summary>
        static bool OwnerBlocked(Ctx c, out string why)
        {
            why = null;
            if (c.A.Protected) why = "조회 전용 (보호 항목 또는 수동 흔적 검사)";
            else if (c.A.Store) why = "스토어 앱은 Windows 정상 제거만 지원";
            else if (c.A.ForceMode && c.A.Msi) why = "MSI 프로그램은 강제 제거하지 않음 — Windows 설치 관리자 정보가 꼬일 수 있음";
            else if (c.Present && !c.A.ForceMode) why = "설치 등록이 아직 남아 있음 — 먼저 정상 제거한 뒤 다시 검사(제거 프로그램이 없거나 고장 났으면 [강제 제거])";
            else if (c.Twin != null) why = "같은 이름의 프로그램이 설치되어 있음(" + c.Twin + ") — 목록에서 정상 제거하세요";
            return why != null;
        }

        public static Verdict JudgeFolder(string p, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (!Directory.Exists(p)) return Block(out why, "이미 없음");
            if (!NoLink(p)) return Block(out why, "연결 경로(정션/심볼릭 링크) 포함");
            if (Overlap(p, Canon(Data))) return Block(out why, "CleanUninstaller 자체 폴더");
            bool registered = c.Registered.Any(x => CI.Equals(x, p));
            string folderName = Norm(Path.GetFileName(p));
            if (registered && c.A.Manual && !c.Full.Contains(folderName) && !c.Short.Contains(folderName) && !c.Exact.Contains(folderName))
                return Block(out why, "입력한 설치 경로의 폴더 이름이 제품명과 다름");
            var root = Roots().FirstOrDefault(r => Under(p, r));
            if (root == null) { if (!registered || !OutsideFolderAllowed(p)) return Block(out why, "주요 앱 폴더 밖 (등록된 설치 경로가 아님)"); }
            else if (ProtectedPath(p)) return Block(out why, "Windows·공용·개인 폴더 보호");
            if (!Movable(p)) return Block(out why, "이동식·네트워크 드라이브 — 안전한 격리 이동 미지원");
            var other = c.UsedByOther(p, false); if (other != null) return Block(out why, "다른 프로그램이 사용 중: " + other);
            var run = c.RunningUnder(p, false); if (run != null) return Block(out why, "실행 중인 프로세스: " + Path.GetFileName(run));

            string name = Norm(Path.GetFileName(p)), parent = Norm(Path.GetFileName(Path.GetDirectoryName(p)));
            bool full = c.Full.Contains(name) || (registered && c.Exact.Contains(name)), sh = c.Short.Contains(name);
            bool userData = !registered && UserDataRoots().Any(r => Under(p, r));
            bool vendorChild = c.VendorKey.Length >= 3 && parent == c.VendorKey && (full || sh);
            var ev = new List<string>();
            if (registered) ev.Add("제거 전 등록 경로");
            if (vendorChild) ev.Add("제작사\\제품 폴더");
            else if (full) ev.Add("제품명 일치");
            else if (sh) ev.Add("제품명 일부(제작사 제외) 일치");
            ev.Add(c.A.ForceMode ? "강제 제거 중" : "설치 등록 없음");
            if (root != null && !userData && (full || vendorChild || (registered && sh))) { why = "안전: " + string.Join(", ", ev); return Verdict.Safe; }
            why = "확인 필요: " + string.Join(", ", ev) + (registered && !full && !sh ? " — 폴더 이름이 제품명과 다름" : "") + (userData && (full || vendorChild || sh) ? " — 사용자 데이터 폴더(설정·저장 파일이 있을 수 있음)" : "") + (root == null ? " — 주요 앱 폴더 밖" : "");
            return Verdict.Confirm;
        }

        public static Verdict JudgeFile(string f, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (!File.Exists(f)) return Block(out why, "이미 없음");
            if (!NoLink(f)) return Block(out why, "연결 경로 포함");
            var root = Roots().FirstOrDefault(r => Under(f, r));
            if (root == null || ProtectedPath(Path.GetDirectoryName(f))) return Block(out why, "주요 앱 폴더 밖이거나 보호 폴더");
            if (!Movable(f)) return Block(out why, "이동식·네트워크 드라이브 — 안전한 격리 이동 미지원");
            var other = c.UsedByOther(f, true); if (other != null) return Block(out why, "다른 프로그램이 사용 중: " + other);
            if (c.RunningUnder(f, true) != null) return Block(out why, "실행 중");
            why = "확인 필요: 제거 전 등록된 제거/아이콘 파일, " + (c.A.ForceMode ? "강제 제거 중" : "설치 등록 없음");
            return Verdict.Confirm;
        }

        public static Verdict JudgeShortcut(string lnk, string target, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (!File.Exists(lnk)) return Block(out why, "이미 없음");
            if (!ShortcutDirs().Any(d => Under(lnk, d))) return Block(out why, "시작 메뉴·바탕 화면 밖");
            if (!Movable(lnk)) return Block(out why, "이동식·네트워크 드라이브");
            target = Canon(target);
            bool inRegistered = target.Length > 3 && c.Registered.Any(d => CI.Equals(target, d) || Under(target, d));
            bool targetGone = target.Length > 3 && State(target) == "없음";
            bool nameMatch = c.Full.Contains(Norm(Path.GetFileNameWithoutExtension(lnk))) || c.Short.Contains(Norm(Path.GetFileNameWithoutExtension(lnk)));
            if (inRegistered && c.UsedByOther(target, true) == null) { why = "안전: 대상이 제거된 프로그램 폴더" + (targetGone ? "(대상 없음)" : ""); return Verdict.Safe; }
            if (targetGone && nameMatch) { why = "안전: 대상 파일 없음, 이름 일치"; return Verdict.Safe; }
            if (!targetGone) return Block(out why, "대상 파일이 있음 — 다른 프로그램일 수 있음");
            why = "확인 필요: 대상 파일 없음"; return Verdict.Confirm;
        }

        public static Verdict JudgeReg(RegistryHive h, RegistryView v, string path, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            var parts = path.Split('\\');
            if (parts.Length < 2 || parts.Length > 3 || !CI.Equals(parts[0], "SOFTWARE") || parts.Skip(1).Any(x => ReservedKeys.Any(r => CI.Equals(r, x))))
                return Block(out why, "보호 레지스트리 위치");
            using (var b = Base(h, v)) using (var k = b.OpenSubKey(path)) if (k == null) return Block(out why, "이미 없음");
            string last = Norm(parts[parts.Length - 1]);
            foreach (var o in c.Others)
            {
                List<string> of, os; ProductKeys(o, out of, out os);
                if (of.Contains(last) || os.Contains(last)) return Block(out why, "같은 이름의 다른 프로그램 설치됨: " + o.Name);
            }
            if (parts.Length == 3)
            {
                if (c.VendorKey.Length >= 3 && Norm(parts[1]) == c.VendorKey && (c.Full.Contains(last) || c.Short.Contains(last)))
                { why = "안전: 제작사\\제품 키, " + (c.A.ForceMode ? "강제 제거 중" : "설치 등록 없음"); return Verdict.Safe; }
                return Block(out why, "제작사 이름 불일치");
            }
            if (c.Others.Any(o => Vendor(o.Publisher) == last)) return Block(out why, "다른 프로그램의 제작사 키");
            if (c.Full.Contains(last)) { why = "안전: 제품명 키, " + (c.A.ForceMode ? "강제 제거 중" : "설치 등록 없음"); return Verdict.Safe; }
            if (c.Short.Contains(last)) { why = "확인 필요: 제품명 일부 일치 키"; return Verdict.Confirm; }
            return Block(out why, "이름 불일치");
        }

        const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

        public static Verdict JudgeService(string name, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (name.IndexOf('\\') >= 0 || name.Length == 0) return Block(out why, "이름 오류");
            using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var k = b.OpenSubKey(ServicesKey + "\\" + name))
            {
                if (k == null) return Block(out why, "이미 없음");
                int type = 0; try { type = Convert.ToInt32(k.GetValue("Type", 0)); } catch { }
                if ((type & 0x0B) != 0) return Block(out why, "드라이버 서비스 — 직접 확인 필요");
                if ((type & 0x30) == 0) return Block(out why, "일반 서비스 형식이 아님");
                string img = S(k, "ImagePath");
                if (!c.Registered.Any(d => RefersTo(img, d))) return Block(out why, "실행 파일이 이 프로그램 폴더가 아님");
                if (img.IndexOf("svchost", StringComparison.OrdinalIgnoreCase) >= 0) return Block(out why, "Windows 공용 서비스 호스트");
                foreach (var o in c.Others) if (o.Location.Length > 3 && RefersTo(img, o.Location)) return Block(out why, "다른 프로그램 폴더 사용: " + o.Name);
            }
            if (c.Dependents.Contains(name)) return Block(out why, "다른 서비스가 이 서비스에 의존");
            why = "확인 필요: 이 프로그램 폴더의 전용 서비스 — 중지 후 삭제(백업)";
            return Verdict.Confirm;
        }

        public static Verdict Judge(Hit h, Ctx c, out string why)
        {
            var v = JudgeKind(h, c, out why);
            if (c.A.Manual && v == Verdict.Safe) { why = "확인 필요(이름 기준 수동 검사): " + why.Replace("안전: ", "").Replace("제거 전 등록 경로", "입력한 설치 경로"); v = Verdict.Confirm; }
            return v;
        }

        static Verdict JudgeKind(Hit h, Ctx c, out string why)
        {
            if (h.Reason == UninstallTrace.Reason) return JudgeTrace(h, c, out why); // U4 제거 중 생성
            if (h.Reason == AutorunReason) return JudgeAutorun(h, c, out why);       // N2 끊어진 자동 실행
            if (h.Reason == BrokenReason) return JudgeBroken(h, c, out why);         // N2b 끊어진 연결 등록
            if (h.Reason == InstallReason) return JudgeInstall(h, c, out why);       // 1.2.0 R2 설치 기록
            if (h.Reason == Steam.Reason) return Steam.Judge(h, c, out why);         // 1.2.0 R6 Steam
            if (h.Reason == RecordReason) return JudgeRecord(h, c, out why);         // 1.1.0 R3·R4 기록
            if (h.Reason == OtherVendorReason) return JudgeOtherVendor(h, c, out why); // 1.1.0 B3 다른 제작사 아래 제품 키
            switch (h.Kind)
            {
                case "폴더": return JudgeFolder(h.Path, c, out why);
                case "파일": return JudgeFile(h.Path, c, out why);
                case "바로가기": return JudgeShortcut(h.Path, h.Target, c, out why);
                case "레지스트리": return JudgeReg(h.Hive, h.View, h.Path, c, out why);
                case "서비스": return JudgeService(h.Path.Substring(h.Path.LastIndexOf('\\') + 1), c, out why);
                case "등록 정보":
                    if (!CanRemoveRegistration(h.Owner) || h.Path != h.Owner.Key) return Block(out why, "등록 정보 조건 불충족");
                    if (h.Owner.ForceMode) { why = "안전: 강제 제거 — 다른 흔적을 모두 정리한 뒤 마지막에 등록 정보 제거(앞 항목이 실패하면 남겨 둠)"; return Verdict.Safe; }
                    why = h.Owner.Orphan ? "확인 필요: 삭제 의심 등록 정보" : "확인 필요: 등록 정보만 제거"; return Verdict.Confirm;
                default: why = h.Why.Length > 0 ? h.Why : "조회 전용"; return Verdict.Blocked;
            }
        }

        // ───────────────────────── 검사 ─────────────────────────
        public static Report Scan(App a, List<App> apps, CancellationToken t, IProgress<string> prog, bool force) { return Scan(a, apps, t, prog, force, null); }

        /// <summary>extra: U4 제거하는 동안 새로 생긴 항목처럼 따로 찾은 후보(같은 판정·정리 규칙을 거칩니다).</summary>
        public static Report Scan(App a, List<App> apps, CancellationToken t, IProgress<string> prog, bool force, List<Hit> extra)
        {
            var r = new Report(); var seen = new HashSet<string>(CI); var clock = Stopwatch.StartNew(); int count = 0;
            prog.Report("판정 정보 준비");
            var c = Ctx.Build(a, apps);
            Func<bool> limit = () => { t.ThrowIfCancellationRequested(); if (++count > 50000 || clock.Elapsed.TotalSeconds > 40) { r.Truncated = true; return true; } return false; };
            Action<string, string, string, RegistryHive, RegistryView, string> add = (kind, path, reason, h, v, target) =>
            {
                if (seen.Add(kind + "|" + h + "|" + v + "|" + path + (kind == "자동 실행 값" ? "|" + target : "")))
                    r.Hits.Add(new Hit { Kind = kind, Path = path, Reason = reason, Hive = h, View = v, Owner = a, Target = target ?? "" });
            };
            Action<string, string, string> info = (kind, path, why) => { if (r.Hits.Any(x => (x.Reason == BrokenReason && CI.Equals(x.Path, path)) || (x.Reason == AutorunReason && CI.Equals(x.Path + " [" + x.Target + "]", path)))) return; /* 0.8.0: 정리 후보로 잡힌 것은 조회 줄을 따로 만들지 않음 */ if (seen.Add(kind + "|" + path)) r.Hits.Add(new Hit { Kind = kind, Path = path, Reason = "참조", Why = why, Owner = a, Hive = RegistryHive.LocalMachine, View = RegistryView.Registry64 }); };

            r.Notes.Add("설치 등록: " + (a.Store ? "스토어 앱" : c.Present ? "있음" : "없음"));
            r.Notes.Add("제품명 기준: " + string.Join(", ", c.Full.Concat(c.Short)) + (c.VendorKey.Length > 0 ? " / 제작사 기준: " + c.VendorKey : ""));

            // 1) 제거 전 등록 경로와 등록 파일
            foreach (var p in new[] { a.Location, Exe(a.Icon), Exe(a.Command) }.Where(x => x.Length > 0).Distinct(CI))
            {
                t.ThrowIfCancellationRequested();
                r.Notes.Add(p + " : " + State(p));
                if (Directory.Exists(p)) add("폴더", p, "등록 경로", a.Hive, a.View, null);
                else if (File.Exists(p))
                {
                    add("파일", p, "등록 실행/아이콘 파일", a.Hive, a.View, null);
                    var parent = Path.GetDirectoryName(p);
                    if (parent.Length > 3) add("폴더", parent, "등록 파일 상위 경로", a.Hive, a.View, null);
                }
            }

            // 2) 주요 앱 폴더(Program Files, ProgramData, AppData Local/LocalLow/Roaming) 1~2단계
            if (c.Full.Count + c.Short.Count > 0 && !a.RecordsOnly)
                foreach (var root in Roots())
                {
                    if (limit()) break; prog.Report("폴더: " + root);
                    try
                    {
                        foreach (var p in Directory.EnumerateDirectories(root))
                        {
                            if (limit()) break;
                            string n = Norm(Path.GetFileName(p));
                            if (c.Full.Contains(n)) add("폴더", p, "제품명 일치", a.Hive, a.View, null);
                            else if (c.Short.Contains(n)) add("폴더", p, "제품명 일부 일치", a.Hive, a.View, null);
                            else if (c.VendorKey.Length >= 4 && n == c.VendorKey)
                            {
                                try
                                {
                                    foreach (var q in Directory.EnumerateDirectories(p))
                                    {
                                        if (limit()) break;
                                        string m = Norm(Path.GetFileName(q));
                                        if (c.Full.Contains(m) || c.Short.Contains(m)) add("폴더", q, "제작사\\제품명 일치", a.Hive, a.View, null);
                                    }
                                }
                                catch { r.Errors++; }
                            }
                        }
                    }
                    catch { r.Errors++; }
                }

            // 3) 시작 메뉴·바탕 화면 바로가기
            prog.Report("바로가기 검사");
            foreach (var d in ShortcutDirs())
            {
                if (limit()) break;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories))
                    {
                        if (limit()) break;
                        string target = LinkTarget(lnk);
                        string ln = Norm(Path.GetFileNameWithoutExtension(lnk)), folder = Norm(Path.GetFileName(Path.GetDirectoryName(lnk)));
                        bool byTarget = target.Length > 3 && c.Registered.Any(x => CI.Equals(Canon(target), x) || Under(Canon(target), x));
                        bool byName = !a.RecordsOnly && (c.Full.Contains(ln) || c.Short.Contains(ln) || c.Full.Contains(folder) || c.Short.Contains(folder));
                        if (byTarget || byName) add("바로가기", lnk, byTarget ? "대상이 등록 경로" : "이름 일치", RegistryHive.CurrentUser, RegistryView.Registry64, target);
                    }
                }
                catch { r.Errors++; }
            }

            // 4) 레지스트리 SOFTWARE\제품, SOFTWARE\제작사\제품 (HKCU·HKLM, 64·32비트)
            if (c.Full.Count + c.Short.Count > 0 && !a.RecordsOnly)
                foreach (var h in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                    foreach (var v in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    {
                        if (h == RegistryHive.CurrentUser && v == RegistryView.Registry32) continue; // HKCU\SOFTWARE는 32/64비트 공용 → 중복 방지
                        if (limit()) break; prog.Report("레지스트리: " + h + " / " + v);
                        try
                        {
                            using (var b = Base(h, v)) using (var sw = b.OpenSubKey("SOFTWARE"))
                            {
                                if (sw == null) continue;
                                foreach (var n in sw.GetSubKeyNames())
                                {
                                    if (limit()) break;
                                    string nn = Norm(n), key = "SOFTWARE\\" + n;
                                    if (c.Full.Contains(nn) || c.Short.Contains(nn)) add("레지스트리", key, "제품명 키", h, v, null);
                                    if (nn != c.VendorKey && !ReservedKeys.Any(x => CI.Equals(x, n)) && c.Full.Any(x => x.Length >= 6))
                                        try
                                        {
                                            // 1.1.0 B3: 제작사 이름을 모를 때(예: Software\Activision\Call of duty) — 제품 전체 이름이 정확히 같은 키만
                                            using (var other = sw.OpenSubKey(n))
                                                if (other != null)
                                                    foreach (var sub in other.GetSubKeyNames())
                                                        if (c.Full.Contains(Norm(sub)) && Norm(sub).Length >= 6) add("레지스트리", key + "\\" + sub, OtherVendorReason, h, v, null);
                                        }
                                        catch { }
                                    if (c.VendorKey.Length >= 3 && nn == c.VendorKey)
                                        using (var vendor = sw.OpenSubKey(n))
                                            if (vendor != null)
                                                foreach (var sub in vendor.GetSubKeyNames())
                                                {
                                                    if (limit()) break;
                                                    var sn = Norm(sub);
                                                    if (c.Full.Contains(sn) || c.Short.Contains(sn)) add("레지스트리", key + "\\" + sub, "제작사\\제품 키", h, v, null);
                                                }
                                }
                            }
                        }
                        catch { r.Errors++; }
                    }

            // 5) 서비스(정리 가능) · CLSID/셸/자동 실행 · 예약 작업(조회 전용). 등록 경로를 "경로 단위"로 비교합니다.
            if (c.Registered.Count > 0)
            {
                prog.Report("서비스 검사");
                try
                {
                    using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(ServicesKey))
                        if (k != null)
                            foreach (var n in k.GetSubKeyNames())
                            {
                                if (limit()) break;
                                using (var sk = k.OpenSubKey(n))
                                    if (sk != null && c.Registered.Any(d => RefersTo(S(sk, "ImagePath"), d)))
                                        add("서비스", ServicesKey + "\\" + n, "실행 파일이 등록 경로", RegistryHive.LocalMachine, RegistryView.Registry64, null);
                            }
                }
                catch { r.Errors++; }

                // N2·N2b (0.8.0): 지운 프로그램 폴더를 가리키는데 그 파일이 없는 자동 실행·연결 등록은 정리 후보(근거 필수). 파일이 남아 있으면 기존처럼 조회 전용.
                prog.Report("끊어진 자동 실행·연결 검사");
                try { foreach (var x in BrokenRefs(c.Registered, () => { t.ThrowIfCancellationRequested(); if (clock.Elapsed.TotalSeconds > 40) { r.Truncated = true; return true; } return false; })) add(x.Kind, x.Path, x.Reason, x.Hive, x.View, x.Target); } catch { r.Errors++; }
                foreach (var root in new[] { @"SOFTWARE\Classes\CLSID", @"SOFTWARE\Classes\*\shell", @"SOFTWARE\Classes\Directory\shell", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run" })
                {
                    if (limit()) break; prog.Report("참조 검사: " + root);
                    try
                    {
                        using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(root))
                        {
                            if (k == null) continue;
                            foreach (var n in k.GetValueNames()) { if (limit()) break; if (c.Registered.Any(d => RefersTo(S(k, n), d))) info("시스템 참조(조회)", root + " [" + n + "]", "조회 전용 — 직접 확인 필요"); }
                            foreach (var n in k.GetSubKeyNames())
                            {
                                if (limit()) break;
                                using (var sk = k.OpenSubKey(n))
                                {
                                    if (sk == null) continue;
                                    var values = new List<string> { S(sk, "") };
                                    foreach (var cn in new[] { "InprocServer32", "LocalServer32", "command" }) using (var sub = sk.OpenSubKey(cn)) if (sub != null) values.Add(S(sub, ""));
                                    if (values.Any(x => c.Registered.Any(d => RefersTo(x, d)))) info("시스템 참조(조회)", root + "\\" + n, "조회 전용 — 직접 확인 필요");
                                }
                            }
                        }
                    }
                    catch { r.Errors++; }
                }

                prog.Report("예약 작업 검사");
                try
                {
                    string tasks = Path.Combine(Sys, "Tasks");
                    foreach (var f in Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories))
                    {
                        if (limit()) break;
                        try
                        {
                            if (new FileInfo(f).Length > 1024 * 1024) continue;
                            var xml = File.ReadAllText(f);
                            foreach (Match m in Regex.Matches(xml, @"<(Command|WorkingDirectory)>([^<]+)</"))
                                if (c.Registered.Any(d => RefersTo(m.Groups[2].Value, d))) { info("예약 작업(조회)", f.Substring(tasks.Length), "조회 전용 — 작업 스케줄러에서 직접 삭제"); break; }
                        }
                        catch { }
                    }
                }
                catch { r.Errors++; }
            }

            // 1.1.0 R3·R4: 지운 프로그램을 가리키는 Windows 기록·끊어진 등록(프로그램 폴더가 없어졌을 때만)
            if (c.Registered.Count > 0)
            {
                prog.Report("Windows 사용 기록 검사");
                try
                {
                    var recs = RecordHits(a, c.Registered, a.RecordsOnly ? new List<string>() : c.Full);
                    foreach (var x in recs) if (seen.Add(x.Kind + "|" + x.Hive + "|" + x.View + "|" + x.Path + "|" + x.Target)) r.Hits.Add(x);
                    var tasks = Canon(Path.Combine(Sys, "Tasks"));
                    r.Hits.RemoveAll(x => x.Kind == "예약 작업(조회)" && recs.Any(y => y.Kind == TaskKind && CI.Equals(y.Path, tasks + x.Path)));
                }
                catch { r.Errors++; }
            }

            if (force && !a.Protected && !a.Hidden && !a.Msi && !a.Store && (a.Orphan || a.ForceMode) && Present(a))
                add("등록 정보", a.Key, a.ForceMode ? "강제 제거 등록 정보" : "삭제 의심 등록 정보", a.Hive, a.View, null);

            if (extra != null) foreach (var h in extra) add(h.Kind, h.Path, h.Reason, h.Hive, h.View, h.Target);
            // 1.2.0: 설치 기록·Steam 라이브러리
            try { MergeInstallHits(a, r); } catch (Exception ex) { r.Errors++; Log("설치 기록 비교: " + ex.Message); }
            try { foreach (var h in Steam.Hits(a)) { r.Hits.RemoveAll(x => x.Kind == h.Kind && CI.Equals(x.Path, h.Path)); r.Hits.Add(h); } } catch { r.Errors++; }
            // 판정
            prog.Report("판정");
            foreach (var h in r.Hits) { string why; h.Verdict = Judge(h, c, out why); h.Why = why; h.Allowed = h.Verdict != Verdict.Blocked; }
            // 정리 가능한 폴더 안에 있는 다른 후보는 그 폴더와 함께 정리되므로 따로 선택하지 않습니다.
            var folders = r.Hits.Where(x => x.Kind == "폴더" && x.Allowed).Select(x => x.Path).ToList();
            foreach (var h in r.Hits)
                if ((h.Kind == "폴더" || h.Kind == "파일") && folders.Any(f => Under(h.Path, f)))
                { h.Verdict = Verdict.Blocked; h.Allowed = false; h.Why = "상위 폴더 정리에 포함됨"; }
            var topKeys = r.Hits.Where(x => x.Kind == InstallKey && x.Allowed).ToList(); // 1.2.0: 설치 기록의 상위 키 안에 든 다른 후보
            foreach (var h in r.Hits.Where(x => x.Kind == "레지스트리" || x.Kind == "연결 등록" || x.Kind == RecordKey || IsInstallKind(x.Kind)))
                if (topKeys.Any(k => k != h && k.Hive == h.Hive && k.View == h.View && Under(h.Path, k.Path))) { h.Verdict = Verdict.Blocked; h.Allowed = false; h.Why = "상위 키 정리에 포함됨"; }

            r.Notes.Add("범위: 등록 경로, 주요 앱 폴더 1~2단계(LocalLow 포함), 시작 메뉴·바탕 화면 바로가기, SOFTWARE 제품/제작사 키, 서비스, 일부 시스템 참조·예약 작업(조회). 전체 디스크 검사 아님.");
            if (r.Truncated) r.Notes.Add("검사 한도 도달: 일부 범위 미검사");
            if (r.Errors > 0) r.Notes.Add("조회 오류/접근 제한: " + r.Errors);
            return r;
        }

        /// <summary>바로가기(.lnk)의 대상 경로. 읽지 못하면 빈 문자열.</summary>
        public static string LinkTarget(string lnk)
        {
            object shell = null, link = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return "";
                shell = Activator.CreateInstance(type);
                link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                return Convert.ToString(link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null)) ?? "";
            }
            catch { return ""; }
            finally
            {
                try { if (link != null) Marshal.FinalReleaseComObject(link); } catch { }
                try { if (shell != null) Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }

        // ───────────────────────── 제거 프로그램 대기 (A3) ─────────────────────────
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out JobAccounting info, int size, IntPtr ret);
        [StructLayout(LayoutKind.Sequential)]
        struct JobAccounting { public long TotalUser, TotalKernel, PeriodUser, PeriodKernel; public uint PageFaults, TotalProcesses, ActiveProcesses, Terminated; }

        static uint Active(IntPtr job)
        {
            JobAccounting info;
            return QueryInformationJobObject(job, 1, out info, Marshal.SizeOf(typeof(JobAccounting)), IntPtr.Zero) ? info.ActiveProcesses : 0;
        }

        /// <summary>
        /// 제거 프로그램을 실행하고, 그 프로그램이 다시 띄운 하위 프로세스(예: 임시 폴더에 복사된 제거기)까지 끝날 때까지 기다립니다.
        /// 등록 정보가 사라진 뒤에도 하위 프로세스(설문 페이지 등)가 남아 있으면 5초 뒤 더 기다리지 않습니다.
        /// 마지막으로 등록 정보가 사라질 때까지 최대 15초 더 확인합니다.
        /// </summary>
        internal static int RunTracked(ProcessStartInfo psi, App a)
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            try
            {
                using (var p = Process.Start(psi))
                {
                    bool tracked = job != IntPtr.Zero && AssignProcessToJobObject(job, p.Handle);
                    if (tracked) { while (!p.WaitForExit(250)) SampleJob(job); } // U4: 제거 프로그램이 띄운 하위 프로세스 위치 기록
                    p.WaitForExit();
                    int code = p.ExitCode;
                    if (tracked)
                    {
                        var w = Stopwatch.StartNew(); double goneAt = -1;
                        while (Active(job) > 0 && w.Elapsed.TotalMinutes < 30)
                        {
                            SampleJob(job);
                            if (!Present(a)) { if (goneAt < 0) goneAt = w.Elapsed.TotalSeconds; else if (w.Elapsed.TotalSeconds - goneAt > 5) { Log("하위 프로세스가 남았지만 등록이 사라져 대기 종료: " + a.Name); break; } }
                            Thread.Sleep(500);
                        }
                        if (w.Elapsed.TotalSeconds > 1) Log("하위 프로세스 대기 " + (int)w.Elapsed.TotalSeconds + "초: " + a.Name);
                    }
                    if (code == 0) for (int i = 0; i < 30 && Present(a); i++) Thread.Sleep(500);
                    return code;
                }
            }
            finally { if (job != IntPtr.Zero) CloseHandle(job); }
        }

        // ───────────────────────── 정리 ─────────────────────────
        [DllImport("advapi32.dll", SetLastError = true)] static extern IntPtr OpenSCManager(string machine, string db, uint access);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenService(IntPtr scm, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool DeleteService(IntPtr svc);
        [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);

        static void DeleteServiceByName(string name)
        {
            using (var sc = new ServiceController(name))
            {
                sc.Refresh();
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                }
            }
            IntPtr scm = OpenSCManager(null, null, 0x0001);
            if (scm == IntPtr.Zero) throw new Exception("서비스 관리자 열기 실패");
            try
            {
                IntPtr svc = OpenService(scm, name, 0x10000);
                if (svc == IntPtr.Zero) throw new Exception("서비스 열기 실패(" + Marshal.GetLastWin32Error() + ")");
                try { if (!DeleteService(svc)) { int err = Marshal.GetLastWin32Error(); if (err != 1072) throw new Exception("서비스 삭제 실패(" + err + ")"); } }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        static int Order(Hit h)
        {
            switch (h.Kind) { case "서비스": return 0; case "바로가기": return 1; case "파일": return 2; case "폴더": return 3; case "등록 정보": return 5; default: return 4; }
        }

        static void CheckTree(string root)
        {
            var pending = new Stack<string>(); pending.Push(root); int count = 0;
            while (pending.Count > 0)
            {
                var p = pending.Pop();
                foreach (var q in Directory.EnumerateFileSystemEntries(p))
                {
                    if (++count > 100000) throw new Exception("폴더 검증 한도 초과(10만 항목)");
                    var at = File.GetAttributes(q);
                    if ((at & FileAttributes.ReparsePoint) != 0) throw new Exception("연결 경로 포함");
                    if ((at & FileAttributes.Directory) != 0) pending.Push(q);
                }
            }
        }

        /// <summary>선택한 후보를 백업(격리) 후 정리합니다. 각 항목은 정리 직전에 다시 판정하며, 차단으로 바뀌면 건너뜁니다.</summary>
        public static string Cleanup(List<Hit> hits, List<App> apps, IProgress<string> prog)
        {
            Directory.CreateDirectory(BackupRoot);
            if (!NoLink(BackupRoot)) throw new Exception("백업 경로 보호");
            var dir = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var entries = new List<Backup>(); int done = 0, fail = 0; var details = new List<string>();
            var ctxs = new Dictionary<App, Ctx>();
            var shortcutParents = new HashSet<string>(CI);
            foreach (var h in hits.OrderBy(Order))
            {
                try
                {
                    prog.Report("백업/정리: " + h.Path);
                    // P2-F: 강제 제거는 등록 정보를 마지막에 지우되, 앞 항목이 하나라도 실패하면 남겨 둠(목록에 남아 다시 시도 가능)
                    if (h.Kind == "등록 정보" && h.Owner.ForceMode && fail > 0) { details.Add("남겨 둠: 등록 정보 " + h.Path + " — 앞 항목 " + fail + "개 실패, 목록에 남겨 다시 시도할 수 있게 함"); Log(details.Last()); continue; }
                    Ctx c; if (!ctxs.TryGetValue(h.Owner, out c)) ctxs[h.Owner] = c = Ctx.Build(h.Owner, apps);
                    else c.Running = RunningImages();
                    string why; if (Judge(h, c, out why) == Verdict.Blocked) throw new Exception("재검증 실패: " + why);
                    var e = new Backup { Kind = h.Kind, Path = h.Path, BackupName = Guid.NewGuid().ToString("N"), Hive = h.Hive.ToString(), View = h.View.ToString(), State = "prepared" };
                    if ((h.Kind == "폴더" || h.Kind == "파일") && NoBackupTrace(h))
                    {
                        // I12: 램디스크 등 보관할 수 없는 드라이브의 임시 폴더 — 제거 프로그램 복사본이라 백업 없이 삭제
                        if (h.Kind == "폴더") Directory.Delete(h.Path, true); else File.Delete(h.Path);
                        done++; details.Add("삭제(백업 없음): " + h.Kind + " " + h.Path + " — 임시 폴더의 제거 프로그램 복사본"); Log(details.Last());
                        continue;
                    }
                    if (h.Kind == "폴더")
                    {
                        CheckTree(h.Path);
                        if (!SameVolume(h.Path, BackupRoot)) e.Store = Path.Combine(StoreDir(h.Path, dir), e.BackupName); // N1
                        entries.Add(e); Manifest(dir, entries);
                        Directory.Move(h.Path, StoredAt(e, dir));
                        e.State = "moved"; Manifest(dir, entries);
                        if (Directory.Exists(h.Path)) throw new Exception("원래 경로 남음");
                    }
                    else if (h.Kind == "파일" || h.Kind == "바로가기")
                    {
                        if (!SameVolume(h.Path, BackupRoot)) e.Store = Path.Combine(StoreDir(h.Path, dir), e.BackupName); // N1
                        entries.Add(e); Manifest(dir, entries);
                        try { File.Move(h.Path, StoredAt(e, dir)); }
                        catch (IOException) when (File.Exists(h.Path) && InUse(h.Path))
                        {
                            // P2-B: 사용 중이라 못 옮기면 재부팅 때 백업 위치로 옮기도록 예약(삭제 예약이 아니라 이동 예약 — 복원 가능)
                            if (!MoveFileEx(h.Path, StoredAt(e, dir), 4 /*MOVEFILE_DELAY_UNTIL_REBOOT*/)) throw new Exception("사용 중 — 재부팅 이동 예약 실패");
                            e.State = "reboot-pending"; Manifest(dir, entries); NeedReboot("사용 중이던 파일을 재부팅 때 백업으로 옮기도록 예약: " + Path.GetFileName(h.Path));
                            done++; details.Add("예약: " + h.Kind + " " + h.Path + " — 사용 중이라 다음 재부팅 때 백업으로 옮김"); Log(details.Last());
                            continue;
                        }
                        e.State = "moved"; Manifest(dir, entries);
                        if (File.Exists(h.Path)) throw new Exception("원래 파일 남음");
                        if (h.Kind == "바로가기") shortcutParents.Add(Path.GetDirectoryName(h.Path));
                    }
                    else if (h.Kind == "자동 실행 값")
                    {
                        // N2: 값 하나만 백업(종류·내용) 후 삭제
                        string text;
                        using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path, true))
                        {
                            if (k == null) throw new Exception("키 없음");
                            var val = k.GetValue(h.Target, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (val == null) throw new Exception("값 없음");
                            text = k.GetValueKind(h.Target) + "\n" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(val));
                            e.BackupName += ".val"; e.Value = h.Target;
                            File.WriteAllText(Path.Combine(dir, e.BackupName), text);
                            entries.Add(e); Manifest(dir, entries);
                            k.DeleteValue(h.Target);
                        }
                        e.State = "moved"; Manifest(dir, entries);
                    }
                    else if (h.Kind == "레지스트리" || h.Kind == "등록 정보" || h.Kind == "서비스" || h.Kind == "연결 등록")
                    {
                        var hive = h.Kind == "서비스" ? RegistryHive.LocalMachine : h.Hive;
                        var view = h.Kind == "서비스" ? RegistryView.Registry64 : h.View;
                        e.BackupName += ".reg"; string path = Path.Combine(dir, e.BackupName);
                        if (Reg("export " + Q(Native(hive, h.Path)) + " " + Q(path) + " /y /reg:" + (view == RegistryView.Registry32 ? "32" : "64")) != 0 || !File.Exists(path)) throw new Exception("레지스트리 백업 실패");
                        entries.Add(e); Manifest(dir, entries);
                        if (h.Kind == "서비스")
                        {
                            string name = h.Path.Substring(h.Path.LastIndexOf('\\') + 1);
                            DeleteServiceByName(name);
                            e.State = "moved"; Manifest(dir, entries);
                            bool gone = false;
                            for (int i = 0; i < 20 && !gone; i++) { using (var b = Base(hive, view)) using (var k = b.OpenSubKey(h.Path)) gone = k == null; if (!gone) Thread.Sleep(250); }
                            if (!gone) { details.Add("알림: " + name + " 서비스는 삭제 예약됨 — 재부팅 후 완전히 사라집니다."); NeedReboot("서비스 삭제 예약: " + name); }
                        }
                        else
                        {
                            using (var b = Base(hive, view)) b.DeleteSubKeyTree(h.Path, false);
                            e.State = "moved"; Manifest(dir, entries);
                            using (var b = Base(hive, view)) using (var k = b.OpenSubKey(h.Path)) if (k != null) throw new Exception("레지스트리 항목 남음");
                        }
                    }
                    else if (IsInstallKind(h.Kind)) CleanInstall(h, e, dir, entries); // 1.2.0
                    else if (IsRecordKind(h.Kind)) CleanRecord(h, e, dir, entries); // 1.1.0
                    else throw new Exception("지원하지 않는 정리");
                    if ((h.Kind == "연결 등록" || h.Kind == InstallKey) && Regex.IsMatch(h.Path, @"\\(CLSID|shell)\\", RegexOptions.IgnoreCase)) NeedExplorer("오른쪽 클릭 메뉴·COM 등록 정리: 탐색기를 다시 시작하면 완전히 빠짐");
                    done++; details.Add("성공: " + h.Kind + " " + h.Path); Log(details.Last());
                }
                catch (Exception ex) { fail++; details.Add("실패: " + h.Kind + " " + h.Path + " / " + ex.Message); Log(details.Last()); }
            }
            // 1.1.0: 폴더를 정리하고 나서야 "가리키는 것이 없어진" Windows 기록(바로가기 만들 때 생기는 UFH, 실행 기록 등)을 같은 백업에 함께 정리
            int follow = 0;
            try
            {
                var cleanedDirs = entries.Where(x => x.Kind == "폴더" && x.State == "moved").Select(x => x.Path).ToList();
                if (cleanedDirs.Count > 0)
                {
                    ResetLive();
                    var taken = new HashSet<string>(hits.Select(x => x.Kind + "|" + x.Hive + "|" + x.Path + "|" + x.Target), CI);
                    foreach (var grp in hits.Where(x => x.Kind == "폴더" && x.Owner != null && cleanedDirs.Any(d => CI.Equals(d, x.Path))).GroupBy(x => x.Owner))
                    {
                        var dirs = grp.Select(x => x.Path).Distinct(CI).ToList();
                        Ctx c; if (!ctxs.TryGetValue(grp.Key, out c)) ctxs[grp.Key] = c = Ctx.Build(grp.Key, apps);
                        var fc = new Ctx { A = c.A, Present = c.Present, Others = c.Others, Registered = c.Registered.Concat(dirs).Distinct(CI).ToList(), Full = c.Full, Short = c.Short, VendorKey = c.VendorKey, Exact = c.Exact, Running = RunningImages(), Dependents = c.Dependents, Twin = c.Twin };
                        foreach (var h in RecordHits(grp.Key, dirs, grp.Key.RecordsOnly ? new List<string>() : c.Full))
                        {
                            if (!taken.Add(h.Kind + "|" + h.Hive + "|" + h.Path + "|" + h.Target)) continue;
                            string why; if (JudgeRecord(h, fc, out why) == Verdict.Blocked) continue;
                            var e = new Backup { Kind = h.Kind, Path = h.Path, BackupName = Guid.NewGuid().ToString("N"), Hive = h.Hive.ToString(), View = h.View.ToString(), State = "prepared", Follow = true };
                            try { CleanRecord(h, e, dir, entries); follow++; Log("함께 정리: " + h.Kind + " " + h.Path + " " + h.Target); }
                            catch (Exception ex) { entries.Remove(e); Manifest(dir, entries); details.Add("알림: 함께 정리 못한 기록 " + h.Path + " / " + ex.Message); }
                        }
                    }
                }
            }
            catch (Exception ex) { Log("함께 정리 오류: " + ex.Message); }
            if (follow > 0) details.Add("함께 정리: 정리한 폴더를 가리키던 Windows 기록 " + follow + "개(같은 백업에 들어 있어 함께 복원됨)");

            // 바로가기를 옮긴 뒤 비게 된 시작 메뉴 하위 폴더 정리(복원 시 다시 만듦)
            var programs = new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs }.Select(x => Canon(Environment.GetFolderPath(x))).ToList();
            foreach (var p in shortcutParents)
            {
                try
                {
                    if (programs.Any(x => Under(p, x)) && NoLink(p) && !Directory.EnumerateFileSystemEntries(p).Any())
                    {
                        var e = new Backup { Kind = "빈 폴더", Path = p, BackupName = Guid.NewGuid().ToString("N"), Hive = "", View = "", State = "prepared" };
                        entries.Add(e); Manifest(dir, entries); Directory.Delete(p, false); e.State = "moved"; Manifest(dir, entries);
                        details.Add("성공: 빈 시작 메뉴 폴더 " + p);
                    }
                }
                catch (Exception ex) { details.Add("알림: 빈 폴더 정리 못함 " + p + " / " + ex.Message); }
            }
            ResetLive(); // 1.1.0: 기록 목록 다시 읽게
            return "정리 성공 " + done + "개 / 실패 " + fail + "개\r\n백업: " + dir + "\r\n" + string.Join("\r\n", details);
        }

        // ───────────────────────── N12 여러 흔적 결과 합치기 ─────────────────────────
        /// <summary>
        /// 여러 흔적 검사 결과를 하나로 합칩니다. 같은 항목(종류·하이브·뷰·경로)이 여러 번 나오면 하나만 남기고 판정은 더 엄격한 쪽(정리 불가 &gt; 확인 필요 &gt; 안전)을 따릅니다.
        /// 정리 가능한 폴더 안의 다른 후보는 그 폴더와 함께 정리되므로 따로 고르지 않게 합니다(단일 검사와 같은 규칙).
        /// </summary>
        public static Report MergeReports(IEnumerable<Report> reports)
        {
            var merged = new Report(); var index = new Dictionary<string, Hit>(CI);
            foreach (var r in reports)
            {
                merged.Errors += r.Errors; merged.Truncated |= r.Truncated;
                foreach (var n in r.Notes) merged.Notes.Add(n);
                foreach (var h in r.Hits)
                {
                    string key = h.Kind + "|" + h.Hive + "|" + h.View + "|" + h.Path + (h.Kind == "자동 실행 값" || IsRecordKind(h.Kind) || IsInstallKind(h.Kind) ? "|" + h.Target : ""); Hit old;
                    if (!index.TryGetValue(key, out old)) { index[key] = h; merged.Hits.Add(h); continue; }
                    if (h.Verdict > old.Verdict)
                    {
                        old.Verdict = h.Verdict; old.Why = h.Why + " (다른 흔적 검사(" + (h.Owner == null ? "?" : h.Owner.Name) + ")의 더 엄격한 판정)"; old.Allowed = h.Allowed && old.Allowed;
                    }
                    if (h.Verdict == Verdict.Blocked) old.Allowed = false;
                }
            }
            var folders = merged.Hits.Where(x => x.Kind == "폴더" && x.Allowed).Select(x => x.Path).ToList();
            foreach (var h in merged.Hits)
                if ((h.Kind == "폴더" || h.Kind == "파일") && folders.Any(f => Under(h.Path, f)))
                { h.Verdict = Verdict.Blocked; h.Allowed = false; h.Why = "상위 폴더 정리에 포함됨"; }
            return merged;
        }

        // ───────────────────────── N3 비게 된 제작사 폴더 ─────────────────────────
        /// <summary>
        /// 정리로 옮긴 폴더의 바로 위 폴더 가운데, 주요 6곳 바로 아래에 있고 파일이 하나도 남지 않은 폴더(예: Program Files\Google).
        /// 연결 경로·보호 경로·Windows·공용 이름·다른 프로그램 위치·실행 중 프로세스가 있으면 빼고, 정리하지 않고 목록만 돌려줍니다.
        /// </summary>
        public static List<string> EmptyParents(IEnumerable<Hit> cleaned, List<App> apps)
        {
            var result = new List<string>(); var roots = Roots(); var running = RunningImages();
            foreach (var h in cleaned.Where(x => x.Kind == "폴더"))
            {
                try
                {
                    if (Directory.Exists(h.Path)) continue; // 정리되지 않은 폴더
                    string parent = Canon(Path.GetDirectoryName(h.Path));
                    if (parent.Length < 4 || result.Contains(parent, CI) || !Directory.Exists(parent)) continue;
                    if (!roots.Any(r => CI.Equals(Canon(Path.GetDirectoryName(parent)), r))) continue; // 주요 위치 바로 아래만
                    if (!NoLink(parent) || ProtectedPath(parent) || Overlap(parent, Canon(Data)) || Orphans.IsSystem(Path.GetFileName(parent))) continue;
                    if (Directory.EnumerateFiles(parent, "*", SearchOption.AllDirectories).Any()) continue;
                    if (Directory.EnumerateDirectories(parent, "*", SearchOption.AllDirectories).Any(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)) continue;
                    if (apps.Any(a => new[] { a.Location, Exe(a.Icon), Exe(a.Command) }.Any(p => p.Length > 3 && (Overlap(p, parent) || Under(p, parent))))) continue;
                    if (running.Any(x => Under(x, parent))) continue;
                    result.Add(parent);
                }
                catch { }
            }
            return result;
        }

        /// <summary>빈 폴더를 백업 기록(manifest의 "빈 폴더") 후 지웁니다. 복원하면 같은 경로에 빈 폴더를 다시 만듭니다. 지우기 직전에 파일이 없는지 다시 확인합니다.</summary>
        public static string CleanupEmptyFolders(List<string> dirs, IProgress<string> prog)
        {
            Directory.CreateDirectory(BackupRoot);
            if (!NoLink(BackupRoot)) throw new Exception("백업 경로 보호");
            var dir = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var entries = new List<Backup>(); int done = 0, fail = 0; var details = new List<string>();
            foreach (var d in dirs)
            {
                try
                {
                    prog.Report("빈 폴더 정리: " + d);
                    var p = Canon(d);
                    if (!Roots().Any(r => CI.Equals(Canon(Path.GetDirectoryName(p)), r)) || !NoLink(p) || ProtectedPath(p)) throw new Exception("보호 경로");
                    if (Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Any()) throw new Exception("파일이 생김 — 정리 안 함");
                    var subs = Directory.EnumerateDirectories(p, "*", SearchOption.AllDirectories).ToList();
                    if (subs.Any(s => (File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0)) throw new Exception("연결 경로 포함");
                    foreach (var s in new[] { p }.Concat(subs))
                        entries.Add(new Backup { Kind = "빈 폴더", Path = s, BackupName = Guid.NewGuid().ToString("N"), Hive = "", View = "", State = "prepared" });
                    Manifest(dir, entries);
                    Directory.Delete(p, true);
                    foreach (var e in entries.Where(x => x.State == "prepared")) e.State = "moved";
                    Manifest(dir, entries);
                    done++; details.Add("성공: 빈 폴더 " + p); Log(details.Last());
                }
                catch (Exception ex) { fail++; details.Add("실패: 빈 폴더 " + d + " / " + ex.Message); Log(details.Last()); }
            }
            return "빈 폴더 정리 성공 " + done + "개 / 실패 " + fail + "개\r\n백업: " + dir + "\r\n" + string.Join("\r\n", details);
        }

        // ───────────────────────── N4 백업 관리 ─────────────────────────
        internal sealed class BackupInfo
        {
            public string Dir, Manifest, First = ""; public DateTime Date; public int Count, Restored, Pending; public long Bytes;
            public string State { get { return Pending > 0 ? "재부팅 대기 " + Pending + "개" : Count > 0 && Restored == Count ? "모두 복원" : Restored > 0 ? "일부 복원" : "보관 중"; } }
        }

        /// <summary>BackupsV2 안의 백업 목록(최근 순). manifest.json이 없는 폴더는 백업으로 보지 않습니다.</summary>
        public static List<BackupInfo> Backups()
        {
            var list = new List<BackupInfo>();
            try
            {
                if (!Directory.Exists(BackupRoot)) return list;
                foreach (var d in Directory.EnumerateDirectories(BackupRoot))
                {
                    try
                    {
                        var m = Path.Combine(d, "manifest.json");
                        if (!File.Exists(m)) continue;
                        var entries = new JavaScriptSerializer().Deserialize<List<Backup>>(File.ReadAllText(m)) ?? new List<Backup>();
                        var b = new BackupInfo { Dir = d, Manifest = m, Count = entries.Count, Restored = entries.Count(e => e.State == "restored"), First = entries.Count > 0 ? entries[0].Kind + " " + entries[0].Path + (entries.Count > 1 ? " 외 " + (entries.Count - 1) + "개" : "") : "" };
                        DateTime dt;
                        var name = Path.GetFileName(d);
                        b.Date = name.Length >= 15 && DateTime.TryParseExact(name.Substring(0, 15), "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out dt) ? dt : Directory.GetCreationTime(d);
                        if (NoLink(d)) foreach (var f in new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories)) b.Bytes += f.Length;
                        if (ResolvePending(d, entries)) b.Restored = entries.Count(e => e.State == "restored");
                        b.Pending = entries.Count(e => e.State == "reboot-pending");
                        foreach (var e in entries.Where(e => !string.IsNullOrEmpty(e.Store) && e.State != "restored"))
                            try { var sp = StoredAt(e, d); if (NoLink(sp)) { if (File.Exists(sp)) b.Bytes += new FileInfo(sp).Length; else if (Directory.Exists(sp)) foreach (var f in new DirectoryInfo(sp).EnumerateFiles("*", SearchOption.AllDirectories)) b.Bytes += f.Length; } } catch { }
                        list.Add(b);
                    }
                    catch (Exception e) { Log("백업 목록: " + d + " " + e.Message); }
                }
            }
            catch (Exception e) { Log("백업 목록: " + e.Message); }
            return list.OrderByDescending(x => x.Date).ToList();
        }

        /// <summary>백업 하나를 영구 삭제합니다. BackupsV2 바로 아래의 백업 폴더(manifest.json 있음, 연결 경로 아님)만 허용합니다.</summary>
        public static void DeleteBackup(string dir)
        {
            var d = Canon(dir); var root = Canon(BackupRoot);
            if (d.Length < 4 || !CI.Equals(Canon(Path.GetDirectoryName(d)), root)) throw new Exception("백업 폴더가 아님");
            if (!NoLink(d) || !File.Exists(Path.Combine(d, "manifest.json"))) throw new Exception("백업 기록이 없거나 연결 경로");
            // N1: 다른 드라이브 보관 위치도 함께
            try
            {
                var entries = new JavaScriptSerializer().Deserialize<List<Backup>>(File.ReadAllText(Path.Combine(d, "manifest.json"))) ?? new List<Backup>();
                if (entries.Any(e => e.State == "reboot-pending")) throw new Exception("재부팅 이동 예약이 남은 백업 — 재부팅 뒤에 지우세요");
                foreach (var drive in entries.Where(e => !string.IsNullOrEmpty(e.Store)).Select(e => Path.GetPathRoot(e.Store)).Distinct(CI))
                {
                    var sd = Path.Combine(drive, StoreName, Path.GetFileName(d));
                    if (Directory.Exists(sd) && NoLink(sd) && NoLink(Path.GetDirectoryName(sd))) Directory.Delete(sd, true);
                }
            }
            catch (Exception ex) when (ex.Message.StartsWith("재부팅")) { throw; }
            catch (Exception ex) { Log("다른 드라이브 보관 위치 삭제: " + ex.Message); }
            Directory.Delete(d, true);
            Log("백업 영구 삭제: " + d);
        }

        /// <summary>"빈 폴더" 복원 허용 위치: 시작 메뉴·바탕 화면, 또는 주요 6곳 안(보호 경로 제외).</summary>
        static bool EmptyDirRestoreOk(string dest)
        {
            return ShortcutDirs().Any(d => Under(dest, d)) || (Roots().Any(r => Under(dest, r)) && !ProtectedPath(dest));
        }

        // ───────────────────────── 복원 ─────────────────────────
        static bool FileDestAllowed(string dest)
        {
            var parent = Path.GetDirectoryName(dest);
            if (ShortcutDirs().Any(d => CI.Equals(parent, d) || Under(dest, d))) return true;
            return Roots().Any(r => Under(dest, r)) && !ProtectedPath(parent);
        }

        public static string Restore(string file, IProgress<string> prog)
        {
            file = Canon(file);
            if (!Under(file, Canon(BackupRoot)) || !NoLink(file) || Path.GetFileName(file) != "manifest.json") throw new Exception("0.2.0 이후 백업(BackupsV2)만 복원 가능");
            var entries = new JavaScriptSerializer().Deserialize<List<Backup>>(File.ReadAllText(file));
            string dir = Path.GetDirectoryName(file);
            int ok = 0, fail = 0, skipped = 0, followed = 0; bool reboot = false; var details = new List<string>();
            // 정리의 반대 순서: 빈 폴더 → 폴더 → 파일/바로가기 → 레지스트리 → 서비스
            Func<Backup, int> order = e => e.Kind == "빈 폴더" ? 0 : e.Kind == "폴더" ? 1 : e.Kind == "파일" || e.Kind == "바로가기" ? 2 : e.Kind == "서비스" ? 4 : 3;
            foreach (var e in entries.OrderBy(order))
            {
                try
                {
                    prog.Report("복원: " + e.Path);
                    if (e.State == "restored") { skipped++; continue; }
                    if (!Regex.IsMatch(e.BackupName ?? "", @"^[a-f0-9]{32}(\.reg|\.val|\.xml)?$") || (e.State != "moved" && e.State != "prepared" && e.State != "reboot-pending")) throw new Exception("백업 정보 오류");
                    var src = StoredAt(e, dir);
                    if (e.State == "reboot-pending")
                    {
                        // P2-B: 아직 재부팅 전 → 이동 예약을 취소하면 원래 자리에 그대로 있음. 재부팅 뒤 → 보통 복원.
                        if (File.Exists(e.Path) && !File.Exists(src)) { CancelPending(e.Path); e.State = "restored"; Manifest(dir, entries); ok++; details.Add("성공: 재부팅 이동 예약 취소 " + e.Path); continue; }
                    }
                    if (e.Kind == "빈 폴더")
                    {
                        var dest = Canon(e.Path);
                        if (!EmptyDirRestoreOk(dest)) throw new Exception("복원 경로 보호");
                        Directory.CreateDirectory(dest);
                    }
                    else if (e.Kind == "폴더")
                    {
                        if (!NoLink(src) || !Directory.Exists(src)) throw new Exception("백업 없음/연결 경로");
                        var dest = Canon(e.Path);
                        bool allowed = Roots().Any(x => Under(dest, x)) ? !ProtectedPath(dest) : OutsideFolderAllowed(dest);
                        if (!allowed) allowed = InstallPlaceOk(dest); // 1.2.0 설치 기록으로 정리한 폴더
                        if (!allowed || !Directory.Exists(Path.GetDirectoryName(dest)) || !NoLink(Path.GetDirectoryName(dest)) || State(dest) != "없음") throw new Exception("복원 경로 충돌/보호");
                        Directory.Move(src, dest);
                    }
                    else if (e.Kind == "파일" || e.Kind == "바로가기")
                    {
                        if (!NoLink(src) || !File.Exists(src)) throw new Exception("백업 없음/연결 경로");
                        var dest = Canon(e.Path);
                        if (!(FileDestAllowed(dest) || InstallPlaceOk(dest)) || State(dest) != "없음") throw new Exception("복원 경로 충돌/보호");
                        var parent = Path.GetDirectoryName(dest);
                        Directory.CreateDirectory(parent);
                        if (!NoLink(parent)) throw new Exception("복원 경로 연결 경로");
                        File.Move(src, dest);
                    }
                    else if (e.Kind == "자동 실행 값")
                    {
                        if (!NoLink(src) || !File.Exists(src)) throw new Exception("백업 없음");
                        RegistryHive h2; RegistryView v2;
                        if (!Enum.TryParse(e.Hive, out h2) || !Enum.TryParse(e.View, out v2) || (h2 != RegistryHive.LocalMachine && h2 != RegistryHive.CurrentUser) || !RunKeys.Any(x => CI.Equals(x, e.Path)) || string.IsNullOrEmpty(e.Value)) throw new Exception("자동 실행 경로 오류");
                        var lines = File.ReadAllText(src).Split('\n');
                        RegistryValueKind vk; if (lines.Length != 2 || !Enum.TryParse(lines[0], out vk) || (vk != RegistryValueKind.String && vk != RegistryValueKind.ExpandString)) throw new Exception("백업 형식 오류");
                        using (var b = Base(h2, v2)) using (var k = b.CreateSubKey(e.Path))
                        {
                            if (k.GetValue(e.Value) != null) throw new Exception("기존 값 충돌");
                            k.SetValue(e.Value, System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(lines[1])), vk);
                        }
                    }
                    else if (e.Kind == "등록 정보" || e.Kind == "레지스트리" || e.Kind == "서비스" || e.Kind == "연결 등록")
                    {
                        if (!NoLink(src) || !File.Exists(src)) throw new Exception("백업 없음");
                        RegistryHive h; RegistryView v;
                        if (!Enum.TryParse(e.Hive, out h) || !Enum.TryParse(e.View, out v) || (h != RegistryHive.LocalMachine && h != RegistryHive.CurrentUser) || (v != RegistryView.Registry32 && v != RegistryView.Registry64)) throw new Exception("등록 경로 오류");
                        if (e.Kind == "등록 정보")
                        {
                            if (!e.Path.StartsWith(Uninstall + "\\", StringComparison.OrdinalIgnoreCase) || e.Path.Substring(Uninstall.Length + 1).Contains("\\")) throw new Exception("등록 경로 오류");
                        }
                        else if (e.Kind == "서비스")
                        {
                            h = RegistryHive.LocalMachine; v = RegistryView.Registry64;
                            if (!e.Path.StartsWith(ServicesKey + "\\", StringComparison.OrdinalIgnoreCase) || e.Path.Substring(ServicesKey.Length + 1).Contains("\\")) throw new Exception("서비스 경로 오류");
                        }
                        else if (e.Kind == "연결 등록")
                        {
                            if (!BrokenKeyShape(e.Path)) throw new Exception("연결 등록 경로 오류");
                        }
                        else
                        {
                            var parts = e.Path.Split('\\');
                            if (parts.Length < 2 || parts.Length > 3 || !CI.Equals(parts[0], "SOFTWARE") || parts.Skip(1).Any(x => ReservedKeys.Any(r => CI.Equals(r, x)))) throw new Exception("보호 경로");
                        }
                        using (var b = Base(h, v)) using (var k = b.OpenSubKey(e.Path)) if (k != null) throw new Exception("기존 등록 충돌");
                        string prefix = (h == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE\\" : "HKEY_CURRENT_USER\\") + e.Path;
                        bool header = false;
                        foreach (string line in File.ReadLines(src))
                        {
                            if (line.StartsWith("["))
                            {
                                if (!line.EndsWith("]")) throw new Exception("백업 형식 오류");
                                var key = line.Substring(1, line.Length - 2);
                                if (!CI.Equals(key, prefix) && !Under(key, prefix)) throw new Exception("백업 범위 오류");
                                header = true;
                            }
                            else if (line.StartsWith("\"-") || line.StartsWith("[-")) throw new Exception("삭제 명령 금지");
                        }
                        if (!header || Reg("import " + Q(src) + " /reg:" + (v == RegistryView.Registry32 ? "32" : "64")) != 0) throw new Exception("복원 실패");
                        if (e.Kind == "서비스") { reboot = true; NeedReboot("서비스 복원: 재부팅 뒤 다시 등록됨 — " + e.Path.Substring(e.Path.LastIndexOf('\\') + 1)); }
                    }
                    else if (IsInstallKind(e.Kind)) RestoreInstall(e, src); // 1.2.0
                    else if (IsRecordKind(e.Kind)) RestoreRecord(e, src); // 1.1.0
                    else throw new Exception("종류 오류");
                    e.State = "restored"; Manifest(dir, entries);
                    if (e.Follow) { followed++; Log("복원 성공(함께 정리한 기록): " + e.Path); continue; }
                    ok++; details.Add("성공: " + e.Kind + " " + e.Path); Log("복원 성공: " + e.Path);
                }
                catch (Exception ex) { fail++; details.Add("실패: " + e.Kind + " " + e.Path + " / " + ex.Message); Log("복원 실패: " + e.Path + " " + ex.Message); }
            }
            ResetLive();
            return "복원 성공 " + ok + "개 / 실패 " + fail + "개" + (skipped > 0 ? " / 이미 복원됨 " + skipped + "개" : "") +
                (followed > 0 ? "\r\n함께 정리했던 Windows 기록 " + followed + "개도 복원" : "") + (reboot ? "\r\n서비스는 재부팅 후 다시 등록됩니다." : "") + (details.Count > 0 ? "\r\n" + string.Join("\r\n", details) : "");
        }
    }
}
