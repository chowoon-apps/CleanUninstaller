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
        public bool DefaultOn, ToRecycle, Admin;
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
                new CleanCat { Id = "recycle", Title = "휴지통 비우기", DefaultOn = false, How = "영구 삭제",
                    Note = "휴지통에 있는 파일을 완전히 지웁니다. 되살릴 파일이 있으면 체크하지 마세요" },
                new CleanCat { Id = "downloads", Title = "다운로드 폴더의 오래된 설치 파일", DefaultOn = false, ToRecycle = true, How = "휴지통으로(되살릴 수 있음)",
                    Note = DownloadDays + "일 넘은 설치 파일(exe·msi 등). [자세히]에서 파일별로 고를 수 있음", Roots = roots(new[] { Downloads() }) },
            };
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
            c.Files.Clear(); c.Dirs.Clear(); c.Bytes = 0; c.Count = 0; c.Error = "";
            try
            {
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
        internal static bool StillOk(CleanCat c, CleanFile f, DateTime now)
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
                    foreach (var f in c.Files.Where(x => x.On))
                    {
                        if (t.IsCancellationRequested) break;
                        if (!StillOk(c, f, now)) { res.Skipped++; continue; }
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
