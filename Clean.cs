using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanUninstaller
{
    /// <summary>[PC 정리] 항목 하나(예: 사용자 임시 파일). 검사하면 후보 파일 목록과 크기가 채워집니다.</summary>
    sealed class CleanCat
    {
        public string Id, Title, Note, How; // How: "영구 삭제(다시 생기는 파일)" / "휴지통으로"
        public bool DefaultOn, ToRecycle, Admin, Generic; // Generic: 0.7.1 캐시 항목(정해진 폴더 안을 통째로, 나이 MinAgeMinutes 이상)
        public int MinAgeMinutes;
        public Dictionary<string, string[]> Busy = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase); // 위치 → 실행 중이면 건너뛸 프로세스 이름
        public Dictionary<string, string> RootName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 위치 → 보이는 이름(Brave 등)
        public List<string> Skips = new List<string>(); // "Brave 실행 중 — 건너뜀"
        public List<string> Roots = new List<string>();
        public long Bytes; public int Count; public bool Scanned; public string Error = "";
        public List<CleanFile> Files = new List<CleanFile>();
        public List<string> Dirs = new List<string>(); // 비면 지울 하위 폴더(임시 폴더만, 깊은 것부터)
    }

    sealed class CleanFile
    {
        public string Path, Note = ""; public long Bytes; public DateTime Time; public bool On = true;
    }

    /// <summary>
    /// C1 [PC 정리] 1단계 (0.7.0). 원칙: 정해진 위치만, "다시 생기는 것"만 영구 삭제, 사용자 파일(다운로드)은 휴지통으로,
    /// 연결 경로(정션·심볼릭 링크)는 따라가지 않음, 사용 중인 파일은 건너뜀, 정리 직전 다시 확인(위치·나이·연결 경로), 결과(지운 크기·건너뛴 수) 표시.
    /// </summary>
    static class Cleaner
    {
        public const int TempHours = 24, DumpMinutes = 60, DownloadDays = 30;
        static readonly Regex InstallerExt = new Regex(@"\.(exe|msi|msix|msixbundle|appx|appxbundle)$", RegexOptions.IgnoreCase);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        /// <summary>다운로드 폴더(사용자가 위치를 옮겼어도 Windows가 아는 실제 위치).</summary>
        internal static string Downloads()
        {
            IntPtr p;
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                    try { return Engine.Canon(Marshal.PtrToStringUni(p)); } finally { Marshal.FreeCoTaskMem(p); }
            }
            catch { }
            return Engine.Canon(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        }

        internal static List<CleanCat> Categories()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            Func<string[], List<string>> roots = a => a.Select(Engine.Canon).Where(x => x.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new List<CleanCat>
            {
                new CleanCat { Id = "usertemp", Title = "사용자 임시 파일", DefaultOn = true, How = "영구 삭제(다시 생기는 파일)",
                    Note = "프로그램들이 잠깐 쓰고 남긴 파일. " + TempHours + "시간 넘게 안 바뀐 것만, 사용 중이면 건너뜀", Roots = roots(new[] { Path.GetTempPath() }) },
                new CleanCat { Id = "wintemp", Title = "Windows 임시 파일", DefaultOn = true, Admin = true, How = "영구 삭제(다시 생기는 파일)",
                    Note = "Windows와 서비스가 남긴 임시 파일(C:\\Windows\\Temp). " + TempHours + "시간 넘은 것만", Roots = roots(new[] { Path.Combine(win, "Temp") }) },
                new CleanCat { Id = "dumps", Title = "오류 보고·크래시 덤프", DefaultOn = true, How = "영구 삭제(진단용 기록)",
                    Note = "프로그램·Windows가 멈췄을 때 남긴 진단 파일. 오류 원인을 조사 중이면 체크 해제",
                    Roots = roots(new[] { Path.Combine(local, "CrashDumps"), Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                        Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"), Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports") }) },
                new CleanCat { Id = "thumbs", Title = "썸네일·아이콘 캐시", DefaultOn = true, How = "영구 삭제(다시 생기는 파일)",
                    Note = "탐색기의 미리 보기 그림 저장 파일. 탐색기가 쓰는 중인 파일은 건너뜀(다시 시작한 뒤 정리 가능)", Roots = roots(new[] { Path.Combine(local, @"Microsoft\Windows\Explorer") }) },
            }.Concat(CacheCategories(local)).Concat(new List<CleanCat> {
                new CleanCat { Id = "recycle", Title = "휴지통 비우기", DefaultOn = false, How = "영구 삭제",
                    Note = "휴지통에 있는 파일을 완전히 지웁니다. 되살릴 파일이 있으면 체크하지 마세요" },
                new CleanCat { Id = "downloads", Title = "다운로드 폴더의 오래된 설치 파일", DefaultOn = false, ToRecycle = true, How = "휴지통으로(되살릴 수 있음)",
                    Note = DownloadDays + "일 넘은 설치 파일(exe·msi 등). [자세히]에서 파일별로 고를 수 있음", Roots = roots(new[] { Downloads() }) },
            }).ToList();
        }

        // ── C2 (0.7.1): 다시 생기는 캐시 ─────────────────────────────
        /// <summary>Chromium 계열 브라우저의 캐시 폴더 이름(로그인·기록·쿠키·비밀번호 파일은 이 폴더들에 없음).</summary>
        internal static readonly string[] ChromiumProfileCaches = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache" };
        internal static readonly string[] ChromiumRootCaches = { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" };

        /// <summary>브라우저: 이름, User Data 위치(LOCALAPPDATA 기준), 실행 중이면 건너뛸 프로세스.</summary>
        internal static readonly Tuple<string, string, string[]>[] Browsers =
        {
            Tuple.Create("Brave", @"BraveSoftware\Brave-Browser\User Data", new[] { "brave" }),
            Tuple.Create("Edge", @"Microsoft\Edge\User Data", new[] { "msedge" }),
            Tuple.Create("Chrome", @"Google\Chrome\User Data", new[] { "chrome" }),
            Tuple.Create("Whale", @"Naver\Naver Whale\User Data", new[] { "whale" }),
            Tuple.Create("Vivaldi", @"Vivaldi\User Data", new[] { "vivaldi" }),
        };

        /// <summary>프로그램 캐시 이름 표: 보이는 이름, 위치(%LOCALAPPDATA%·%APPDATA% 변수), 실행 중이면 건너뛸 프로세스. 확인된 캐시 폴더만.</summary>
        internal static readonly Tuple<string, string, string[]>[] AppCaches =
        {
            Tuple.Create("Steam 웹 화면", @"%LOCALAPPDATA%\Steam\htmlcache", new[] { "steam", "steamwebhelper" }),
            Tuple.Create("Epic Games 웹 화면", @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache", new[] { "EpicGamesLauncher", "EpicWebHelper" }),
            Tuple.Create("Epic Games 웹 화면", @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache_4147", new[] { "EpicGamesLauncher", "EpicWebHelper" }),
            Tuple.Create("Epic Games 웹 화면", @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache_4430", new[] { "EpicGamesLauncher", "EpicWebHelper" }),
            Tuple.Create("Discord", @"%APPDATA%\discord\Cache", new[] { "Discord" }),
            Tuple.Create("Discord", @"%APPDATA%\discord\Code Cache", new[] { "Discord" }),
            Tuple.Create("Discord", @"%APPDATA%\discord\GPUCache", new[] { "Discord" }),
            Tuple.Create("VS Code", @"%APPDATA%\Code\Cache", new[] { "Code" }),
            Tuple.Create("VS Code", @"%APPDATA%\Code\CachedData", new[] { "Code" }),
            Tuple.Create("VS Code", @"%APPDATA%\Code\Code Cache", new[] { "Code" }),
            Tuple.Create("VS Code", @"%APPDATA%\Code\GPUCache", new[] { "Code" }),
            Tuple.Create("Notion", @"%APPDATA%\Notion\Cache", new[] { "Notion" }),
            Tuple.Create("Notion", @"%APPDATA%\Notion\Code Cache", new[] { "Notion" }),
            Tuple.Create("Notion", @"%APPDATA%\Notion\GPUCache", new[] { "Notion" }),
            Tuple.Create("Slack", @"%APPDATA%\Slack\Cache", new[] { "slack" }),
            Tuple.Create("Slack", @"%APPDATA%\Slack\Code Cache", new[] { "slack" }),
            Tuple.Create("Slack", @"%APPDATA%\Slack\GPUCache", new[] { "slack" }),
            Tuple.Create("카카오톡", @"%LOCALAPPDATA%\Kakao\KakaoTalk\cache", new[] { "KakaoTalk" }),
        };

        static IEnumerable<CleanCat> CacheCategories(string local)
        {
            var browser = new CleanCat { Id = "browser", Title = "브라우저 캐시", DefaultOn = true, Generic = true, MinAgeMinutes = 0, How = "영구 삭제(다시 생기는 파일)",
                Note = "Brave·Edge·Chrome·Whale·Vivaldi의 웹 캐시. 브라우저가 꺼져 있을 때만, 로그인·방문 기록·비밀번호·쿠키는 건드리지 않음" };
            foreach (var b in Browsers)
            {
                string ud = Engine.Canon(Path.Combine(local, b.Item2)); if (ud.Length == 0 || !Directory.Exists(ud)) continue;
                var dirs = new List<string>();
                foreach (var name in ChromiumRootCaches) dirs.Add(Path.Combine(ud, name));
                try
                {
                    foreach (var prof in Directory.GetDirectories(ud))
                        if (File.Exists(Path.Combine(prof, "Preferences")))
                            foreach (var name in ChromiumProfileCaches) dirs.Add(Path.Combine(prof, name));
                }
                catch { }
                AddRoots(browser, dirs, b.Item1, b.Item3);
            }
            string ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            try { if (Directory.Exists(ff)) AddRoots(browser, Directory.GetDirectories(ff).Select(p => Path.Combine(p, "cache2")), "Firefox", new[] { "firefox" }); } catch { }
            yield return browser;

            string low = Engine.Canon(Path.Combine(Path.GetDirectoryName(local.TrimEnd('\\')) ?? "", "LocalLow"));
            var shader = new CleanCat { Id = "shader", Title = "그래픽 셰이더 캐시", DefaultOn = false, Generic = true, MinAgeMinutes = 60, How = "영구 삭제(다시 생기는 파일)",
                Note = "그래픽 카드 드라이버·DirectX가 만든 셰이더 저장 파일. 지우면 게임 첫 실행 때 잠깐 끊길 수 있음(다시 만들어짐)" };
            AddRoots(shader, new[] { Path.Combine(local, "D3DSCache"), Path.Combine(local, @"NVIDIA\DXCache"), Path.Combine(local, @"NVIDIA\GLCache"), Path.Combine(local, @"AMD\DxCache"), Path.Combine(local, @"AMD\DxcCache"),
                Path.Combine(local, @"AMD\GLCache"), Path.Combine(local, @"AMD\VkCache"), Path.Combine(local, @"AMD\OglCache"), Path.Combine(local, @"Intel\ShaderCache"), Path.Combine(low, @"NVIDIA\PerDriverVersion\DXCache"), Path.Combine(low, @"Intel\ShaderCache") }, "", new string[0]);
            yield return shader;

            var app = new CleanCat { Id = "appcache", Title = "프로그램 캐시", DefaultOn = true, Generic = true, MinAgeMinutes = 0, How = "영구 삭제(다시 생기는 파일)",
                Note = "Steam·Epic·Discord·VS Code·Notion·Slack·카카오톡의 웹 화면 캐시(이름 표에 있는 것만). 그 프로그램이 켜져 있으면 건너뜀" };
            foreach (var x in AppCaches) AddRoots(app, new[] { Environment.ExpandEnvironmentVariables(x.Item2) }, x.Item1, x.Item3);
            yield return app;

            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var wu = new CleanCat { Id = "wu", Title = "Windows 업데이트 남은 다운로드", DefaultOn = true, Admin = true, Generic = true, MinAgeMinutes = 24 * 60, How = "영구 삭제(필요하면 다시 받음)",
                Note = "설치가 끝난 업데이트 내려받기 파일(SoftwareDistribution\\Download). 업데이트가 작업 중이면 건너뜀" };
            AddRoots(wu, new[] { Path.Combine(win, @"SoftwareDistribution\Download") }, "Windows 업데이트", new string[0]);
            yield return wu;
        }

        static void AddRoots(CleanCat c, IEnumerable<string> dirs, string name, string[] procs)
        {
            foreach (var d in dirs)
            {
                var p = Engine.Canon(d); if (p.Length <= 3 || c.Roots.Contains(p, StringComparer.OrdinalIgnoreCase)) continue;
                c.Roots.Add(p); c.Busy[p] = procs; c.RootName[p] = name;
            }
        }

        /// <summary>그 위치를 쓰는 프로그램이 실행 중이면 이름을, 아니면 null. Windows 업데이트는 서비스 상태로 판단.</summary>
        internal static string BusyBy(CleanCat c, string root)
        {
            if (c.Id == "wu") return UpdateBusy() ? "Windows 업데이트 작업 중" : null;
            string[] procs; if (!c.Busy.TryGetValue(root, out procs)) return null;
            foreach (var p in procs) try { var list = System.Diagnostics.Process.GetProcessesByName(p); bool any = list.Length > 0; foreach (var x in list) x.Dispose(); if (any) return (c.RootName.ContainsKey(root) ? c.RootName[root] : p) + " 실행 중"; } catch { }
            return null;
        }

        /// <summary>
        /// 업데이트 작업 중인지: 설치 서비스(TrustedInstaller)가 돌고 있거나, 업데이트 서비스(wuauserv)가 돌면서 최근 2시간 안에 내려받기 폴더가 바뀌었으면 작업 중.
        /// (wuauserv는 쉬는 중에도 켜져 있는 경우가 많아 서비스 상태만으로는 늘 "작업 중"이 됨 — 0.7.1 시험 서버에서 확인)
        /// </summary>
        internal static bool UpdateBusy()
        {
            Func<string, bool> running = n => { try { using (var sc = new System.ServiceProcess.ServiceController(n)) return sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped; } catch { return false; } };
            if (running("TrustedInstaller")) return true;
            if (!running("wuauserv")) return false;
            try
            {
                var dl = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SoftwareDistribution\Download"));
                if (!dl.Exists) return false;
                var cut = DateTime.Now.AddHours(-2);
                return dl.LastWriteTime > cut || dl.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Take(5000).Any(i => i.LastWriteTime > cut);
            }
            catch { return true; }
        }

        static bool IsLink(FileSystemInfo i) { try { return (i.Attributes & FileAttributes.ReparsePoint) != 0; } catch { return true; } }
        static DateTime Newest(FileSystemInfo i) { try { return i.LastWriteTime > i.CreationTime ? i.LastWriteTime : i.CreationTime; } catch { return DateTime.MaxValue; } }

        /// <summary>폴더 안을 연결 경로 없이 훑습니다(깊이·개수 제한). 파일과 하위 폴더(깊은 것부터)를 돌려줍니다.</summary>
        static void Walk(string root, Func<FileInfo, bool> take, CleanCat c, bool dirs, CancellationToken t, int max = 200000)
        {
            var di = new DirectoryInfo(root);
            if (!di.Exists || IsLink(di) || !Engine.NoLink(root)) return;
            var stack = new Stack<Tuple<DirectoryInfo, int>>(); stack.Push(Tuple.Create(di, 0));
            var found = new List<string>();
            while (stack.Count > 0 && c.Files.Count < max)
            {
                t.ThrowIfCancellationRequested();
                var cur = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = cur.Item1.GetFileSystemInfos(); } catch { continue; }
                foreach (var e in entries)
                {
                    if (IsLink(e)) continue;
                    var d = e as DirectoryInfo;
                    if (d != null) { if (cur.Item2 < 30) { stack.Push(Tuple.Create(d, cur.Item2 + 1)); if (dirs) found.Add(Engine.Canon(d.FullName)); } continue; }
                    var f = (FileInfo)e;
                    if (!take(f)) continue;
                    long len = 0; try { len = f.Length; } catch { }
                    c.Files.Add(new CleanFile { Path = f.FullName, Bytes = len, Time = Newest(f) });
                }
            }
            if (dirs) c.Dirs.AddRange(found.OrderByDescending(x => x.Length));
        }

        [StructLayout(LayoutKind.Sequential)] struct RecycleInfo { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref RecycleInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

        /// <summary>검사: 지우지 않고 후보와 크기만 셉니다. apps: 설치된 프로그램(다운로드 설치 파일에 "설치됨" 표시용).</summary>
        internal static void Scan(CleanCat c, List<App> apps, CancellationToken t, DateTime now)
        {
            c.Files.Clear(); c.Dirs.Clear(); c.Bytes = 0; c.Count = 0; c.Error = ""; c.Skips.Clear();
            try
            {
                if (c.Generic)
                {
                    var cutG = now.AddMinutes(-c.MinAgeMinutes);
                    var busyNames = new HashSet<string>();
                    foreach (var r in c.Roots)
                    {
                        if (!Directory.Exists(r)) continue;
                        var busy = BusyBy(c, r); if (busy != null) { busyNames.Add(busy); continue; }
                        Walk(r, f => c.MinAgeMinutes == 0 || Newest(f) < cutG, c, true, t);
                    }
                    c.Skips.AddRange(busyNames.Select(b => b + " — 건너뜀"));
                    Recount(c); c.Scanned = true; return;
                }
                switch (c.Id)
                {
                    case "usertemp":
                    case "wintemp":
                        var cut = now.AddHours(-TempHours);
                        foreach (var r in c.Roots) Walk(r, f => Newest(f) < cut && !Own(f.FullName), c, true, t);
                        break;
                    case "dumps":
                        var cutD = now.AddMinutes(-DumpMinutes);
                        foreach (var r in c.Roots)
                        {
                            bool dmpOnly = r.EndsWith("\\LiveKernelReports", StringComparison.OrdinalIgnoreCase) || r.EndsWith("\\Minidump", StringComparison.OrdinalIgnoreCase);
                            Walk(r, f => Newest(f) < cutD && (!dmpOnly || f.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase)), c, !dmpOnly, t);
                        }
                        var mem = Engine.Canon(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "MEMORY.DMP"));
                        try { var fi = new FileInfo(mem); if (fi.Exists && !IsLink(fi) && Newest(fi) < cutD) c.Files.Add(new CleanFile { Path = fi.FullName, Bytes = fi.Length, Time = Newest(fi) }); } catch { }
                        break;
                    case "thumbs":
                        foreach (var r in c.Roots)
                        {
                            var di = new DirectoryInfo(r);
                            if (!di.Exists || IsLink(di)) continue;
                            foreach (var f in di.GetFiles("*.db").Where(f => !IsLink(f) && Regex.IsMatch(f.Name, @"^(thumbcache|iconcache)_[\w]+\.db$", RegexOptions.IgnoreCase)))
                                c.Files.Add(new CleanFile { Path = f.FullName, Bytes = f.Length, Time = Newest(f) });
                        }
                        break;
                    case "recycle":
                        var info = new RecycleInfo { cbSize = Marshal.SizeOf(typeof(RecycleInfo)) };
                        if (SHQueryRecycleBin(null, ref info) == 0) { c.Bytes = info.i64Size; c.Count = (int)Math.Min(int.MaxValue, info.i64NumItems); }
                        c.Scanned = true; return;
                    case "downloads":
                        var cutDl = now.AddDays(-DownloadDays);
                        foreach (var r in c.Roots)
                        {
                            var di = new DirectoryInfo(r);
                            if (!di.Exists || IsLink(di)) continue;
                            foreach (var f in di.GetFiles().Where(f => !IsLink(f) && InstallerExt.IsMatch(f.Name) && Newest(f) < cutDl))
                            {
                                var owner = InstalledFor(f.Name, apps);
                                c.Files.Add(new CleanFile { Path = f.FullName, Bytes = f.Length, Time = Newest(f), Note = owner == null ? "" : "설치됨: " + owner.Name });
                            }
                        }
                        break;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { c.Error = e.Message; }
            Recount(c); c.Scanned = true;
        }

        internal static void Recount(CleanCat c) { if (c.Id == "recycle") return; c.Bytes = c.Files.Where(f => f.On).Sum(f => f.Bytes); c.Count = c.Files.Count(f => f.On); }

        /// <summary>CleanUninstaller 자신이 쓰는 파일(업데이트 내려받기 등)은 건드리지 않음.</summary>
        static bool Own(string p) { return p.IndexOf("CleanUninstaller", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>설치 파일 이름이 설치된 프로그램과 맞는지(예: "ShareX-18.0.1-setup.exe" ↔ ShareX). 확실할 때만.</summary>
        internal static App InstalledFor(string fileName, List<App> apps)
        {
            // 이름을 구분 기호로 나눠 버전·"setup" 같은 조각만 뺌(이름 안의 숫자는 그대로: Zq9Dl → zq9dl)
            var parts = Regex.Split(Path.GetFileNameWithoutExtension(fileName), @"[\s._\-()\[\]]+")
                .Where(x => x.Length > 0 && !Regex.IsMatch(x, @"^(?i)(v?\d+|setup|install|installer|x64|x86|win|win32|win64|amd64|arm64|portable|full|offline|online|release|stable|latest|ko|kor|en)$"));
            string bare = string.Join(" ", parts);
            string n = Engine.Norm(bare);
            if (n.Length < 4) return null;
            return apps.Where(a => !a.Hidden).Select(a => new { a, k = Engine.Norm(Engine.BareName(a.Name)) })
                .Where(x => x.k.Length >= 4 && (x.k == n || (n.Length >= 5 && x.k.StartsWith(n)) || (x.k.Length >= 5 && n.StartsWith(x.k))))
                .OrderByDescending(x => x.k.Length).Select(x => x.a).FirstOrDefault();
        }

        internal sealed class Result { public long Bytes; public int Done, Skipped, Recycled; public List<string> Notes = new List<string>(); }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShFileOp { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref ShFileOp op);

        /// <summary>파일 하나를 휴지통으로(고정 디스크만 — 휴지통이 없는 드라이브는 영구 삭제가 되므로 하지 않음).</summary>
        internal static bool Recycle(string path)
        {
            try
            {
                var root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
                var op = new ShFileOp { wFunc = 3 /*FO_DELETE*/, pFrom = path + "\0\0", fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000 /*ALLOWUNDO|NOCONFIRMATION|SILENT|NOERRORUI|WANTNUKEWARNING*/ };
                return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
            }
            catch { return false; }
        }

        /// <summary>정리 직전 다시 확인: 아직 그 위치(연결 경로 없이) 안에 있고, 나이 조건을 지키는지.</summary>
        internal static bool StillOk(CleanCat c, CleanFile f, DateTime now, bool checkBusy = true)
        {
            try
            {
                var p = Engine.Canon(f.Path);
                if (p.Length == 0 || !c.Roots.Any(r => Engine.Under(p, r) && !CI(p, r)) || !Engine.NoLink(p)) return false;
                var fi = new FileInfo(p);
                if (!fi.Exists || IsLink(fi)) return false;
                var t = Newest(fi);
                switch (c.Id)
                {
                    case "usertemp": case "wintemp": return t < now.AddHours(-TempHours) && !Own(p);
                    case "dumps": return t < now.AddMinutes(-DumpMinutes);
                    case "downloads": return t < now.AddDays(-DownloadDays) && InstallerExt.IsMatch(p) && CI(Engine.Canon(Path.GetDirectoryName(p)), c.Roots[0]);
                    case "thumbs": return Regex.IsMatch(fi.Name, @"^(thumbcache|iconcache)_[\w]+\.db$", RegexOptions.IgnoreCase);
                }
                if (c.Generic)
                {
                    var root = c.Roots.First(r => Engine.Under(p, r) && !CI(p, r));
                    return (c.MinAgeMinutes == 0 || t < now.AddMinutes(-c.MinAgeMinutes)) && (!checkBusy || BusyBy(c, root) == null);
                }
            }
            catch { }
            return false;
        }

        static bool CI(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>정리. 임시·캐시는 영구 삭제, 다운로드는 휴지통으로. 실패(사용 중 등)는 건너뜀.</summary>
        internal static Result Clean(IEnumerable<CleanCat> cats, CancellationToken t, IProgress<string> prog, DateTime now)
        {
            var res = new Result();
            foreach (var c in cats)
            {
                long before = res.Bytes; int done0 = res.Done, skip0 = res.Skipped;
                prog.Report(c.Title);
                if (c.Id == "recycle")
                {
                    int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
                    if (hr == 0) { res.Bytes += c.Bytes; res.Done += c.Count; } else if (c.Count > 0) { res.Skipped += c.Count; res.Notes.Add("휴지통 비우기 실패(0x" + hr.ToString("X8") + ")"); }
                }
                else
                {
                    var busyRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (c.Generic) foreach (var r in c.Roots) { var b = BusyBy(c, r); if (b != null) { busyRoots.Add(r); if (!res.Notes.Contains(b + " — 건너뜀")) res.Notes.Add(b + " — 건너뜀"); } }
                    foreach (var f in c.Files.Where(x => x.On))
                    {
                        if (t.IsCancellationRequested) break;
                        if (c.Generic && busyRoots.Any(r => Engine.Under(f.Path, r))) { res.Skipped++; continue; }
                        if (!StillOk(c, f, now, false)) { res.Skipped++; continue; }
                        try
                        {
                            if (c.ToRecycle)
                            {
                                if (Recycle(f.Path)) { res.Bytes += f.Bytes; res.Done++; res.Recycled++; } else res.Skipped++;
                            }
                            else
                            {
                                var fi = new FileInfo(f.Path);
                                if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
                                fi.Delete(); res.Bytes += f.Bytes; res.Done++;
                            }
                        }
                        catch { res.Skipped++; }
                    }
                    // 비어 있게 된 하위 폴더(정리 위치 자체는 남김). 만든 지 오래된 것만.
                    foreach (var d in c.Dirs)
                        try
                        {
                            var di = new DirectoryInfo(d);
                            if (di.Exists && !IsLink(di) && c.Roots.Any(r => Engine.Under(d, r) && !CI(d, r)) && di.CreationTime < now.AddHours(-TempHours) && !di.EnumerateFileSystemInfos().Any()) di.Delete();
                        }
                        catch { }
                }
                Engine.Log("PC 정리: " + c.Title + " — " + (res.Done - done0) + "개 " + FolderAnalysis.Size(res.Bytes - before) + (c.ToRecycle ? " 휴지통으로" : " 삭제") + ", 건너뜀 " + (res.Skipped - skip0) + "개");
            }
            return res;
        }
    }
}
