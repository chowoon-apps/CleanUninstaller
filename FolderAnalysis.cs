using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanUninstaller
{
    /// <summary>폴더(또는 최상위 파일) 하나의 집계.</summary>
    sealed class FolderStat
    {
        public string Path, Root;
        public DateTime Modified, Newest; // Newest: 안쪽 파일·폴더 중 가장 최근에 바뀐 시각
        public long Bytes, Stored, Unknown, Files, Dirs;
        public DateTime LastChange { get { return Newest > Modified ? Newest : Modified; } }
        public bool Skipped, IsFile;
        public List<FolderStat> Subs = new List<FolderStat>();
    }

    sealed class RootResult
    {
        public string Path, Note = "";
        public FolderStat Total = new FolderStat();
        public List<FolderStat> Items = new List<FolderStat>();
        public int Errors, Skipped;
        public bool Unavailable;
    }

    sealed class LargeFile { public string Path; public long Bytes, Stored; public DateTime Modified; }

    sealed class FolderReport
    {
        public DateTime Start, End;
        public bool StoredApi = true, Cancelled;
        public List<RootResult> Roots = new List<RootResult>();
        public List<LargeFile> Large = new List<LargeFile>();
        public List<FolderStat> Cache = new List<FolderStat>();
        public int Errors, Skipped;
        public List<string> Examples = new List<string>();
        public long TotalBytes { get { return Roots.Sum(r => r.Total.Bytes); } }
        public long TotalStored { get { return Roots.Sum(r => r.Total.Stored); } }
    }

    /// <summary>
    /// 폴더 분석(FolderAudit 1.0 통합). 읽기 전용: 파일 내용은 읽지 않고 이름·크기·날짜만 봅니다. 아무것도 지우거나 바꾸지 않습니다.
    /// </summary>
    static class FolderAnalysis
    {
        public const long LargeMin = 50L * 1024 * 1024;
        public const int LargeMax = 200, SubMax = 20, ExampleMax = 100;
        public static readonly Regex CacheName = new Regex(@"^(temp|tmp|cache|caches|.*cache|crashdumps|crashpad|logs?|.*\.log|installer|.*installer|.*cleanup)$", RegexOptions.IgnoreCase);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string path, out uint high);

        /// <summary>디스크 저장 크기 추정(압축·스파스 반영). 실패하면 -1.</summary>
        static long StoredBytes(string path)
        {
            try
            {
                uint high; uint low = GetCompressedFileSizeW(path, out high);
                if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return -1;
                return (long)(((ulong)high << 32) | low);
            }
            catch { return -1; }
        }

        /// <summary>검사 범위: AppData Local·LocalLow·Roaming, ProgramData, Program Files, Program Files (x86) (FolderAudit 1.0과 같은 6곳).</summary>
        public static List<string> DefaultRoots()
        {
            return new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Engine.LocalLow,
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                .Where(x => !string.IsNullOrEmpty(x)).Select(Engine.Canon).Where(x => x.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ── Windows 기본 목록 함수(FindFirstFileEx, 큰 묶음 읽기). .NET 객체를 파일마다 만들지 않아 빠르고, \\?\ 접두어로 260자 넘는 경로도 읽습니다.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindData
        {
            public uint Attr; public uint CreLow, CreHigh, AccLow, AccHigh, WriteLow, WriteHigh; public uint SizeHigh, SizeLow, R0, R1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alt;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileExW(string name, int level, out FindData data, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileW(IntPtr h, out FindData data);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        const uint DIR = 0x10, LINK = 0x400, COMPRESSED = 0x800, SPARSE = 0x200;

        struct Entry { public string Path; public uint Attr; public long Size; public DateTime Modified; }

        static string Long(string p) { return p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p; }

        /// <summary>폴더 하나의 항목 목록. 열지 못하면 오류 메시지를 돌려주고 빈 목록.</summary>
        static List<Entry> List(string dir, out string err)
        {
            err = null; var list = new List<Entry>();
            FindData d;
            IntPtr h = FindFirstFileExW(Long(dir.TrimEnd('\\')) + "\\*", 1 /*Basic*/, out d, 0, IntPtr.Zero, 2 /*LARGE_FETCH*/);
            if (h == new IntPtr(-1))
            {
                int code = Marshal.GetLastWin32Error();
                if (code != 2 && code != 18) err = code == 5 ? "액세스 거부" : new System.ComponentModel.Win32Exception(code).Message;
                return list;
            }
            try
            {
                do
                {
                    if (d.Name == "." || d.Name == "..") continue;
                    long ft = ((long)d.WriteHigh << 32) | d.WriteLow;
                    DateTime m; try { m = ft > 0 ? DateTime.FromFileTime(ft) : DateTime.MinValue; } catch { m = DateTime.MinValue; }
                    list.Add(new Entry { Path = dir.TrimEnd('\\') + "\\" + d.Name, Attr = d.Attr, Size = ((long)d.SizeHigh << 32) | d.SizeLow, Modified = m });
                }
                while (FindNextFileW(h, out d));
                int code = Marshal.GetLastWin32Error();
                if (code != 18 && code != 0) err = new System.ComponentModel.Win32Exception(code).Message;
            }
            finally { FindClose(h); }
            return list;
        }

        public static FolderReport Analyze(CancellationToken t, IProgress<string> prog, List<string> roots = null, bool shallow = false)
        {
            var rep = new FolderReport { Start = DateTime.Now };
            long seen = 0; var tick = Stopwatch.StartNew();
            Action<string, string> error = (path, msg) => { rep.Errors++; if (rep.Examples.Count < ExampleMax) rep.Examples.Add(path + " :: " + msg); };
            try
            {
                foreach (var rootPath in roots ?? DefaultRoots())
                {
                    t.ThrowIfCancellationRequested();
                    var rr = new RootResult { Path = rootPath }; rr.Total.Path = rootPath; rep.Roots.Add(rr);
                    int e0 = rep.Errors, s0 = rep.Skipped;
                    try
                    {
                        var ri = new DirectoryInfo(rootPath);
                        if (!ri.Exists) { rr.Unavailable = true; rr.Note = "폴더 없음"; continue; }
                        if ((ri.Attributes & FileAttributes.ReparsePoint) != 0) { rep.Skipped++; rr.Unavailable = true; rr.Note = "루트가 연결 경로(재분석 지점)라 건너뜀"; continue; }
                    }
                    catch (Exception ex) { error(rootPath, ex.Message); rr.Unavailable = true; rr.Note = "열 수 없음"; continue; }
                    string rootErr;
                    var items = List(rootPath, out rootErr);
                    if (rootErr != null && items.Count == 0) { error(rootPath, rootErr); rr.Unavailable = true; rr.Note = "열 수 없음: " + rootErr; continue; }
                    if (rootErr != null) error(rootPath, rootErr);

                    foreach (var item in items)
                    {
                        t.ThrowIfCancellationRequested();
                        bool isDir = (item.Attr & DIR) != 0;
                        var top = new FolderStat { Path = item.Path, Root = rootPath, Modified = item.Modified, IsFile = !isDir };
                        rr.Items.Add(top);
                        if ((item.Attr & LINK) != 0) { rep.Skipped++; top.Skipped = true; continue; }
                        if (!isDir) { AddFile(item, top, null, rep); seen++; continue; }
                        var stack = new Stack<KeyValuePair<string, FolderStat>>(); // (폴더, 소속 2단계 집계)
                        stack.Push(new KeyValuePair<string, FolderStat>(item.Path, null));
                        bool first = true;
                        while (stack.Count > 0)
                        {
                            var node = stack.Pop();
                            string err;
                            var children = List(node.Key, out err);
                            if (err != null) error(node.Key, err);
                            foreach (var child in children)
                            {
                                if ((++seen & 1023) == 0)
                                {
                                    t.ThrowIfCancellationRequested();
                                    if (tick.ElapsedMilliseconds > 250) { prog.Report("폴더 분석: " + child.Path + "  (" + seen.ToString("N0") + "개 확인)"); tick.Restart(); }
                                }
                                if ((child.Attr & LINK) != 0) { rep.Skipped++; continue; }
                                if ((child.Attr & DIR) != 0)
                                {
                                    top.Dirs++;
                                    if (child.Modified > top.Newest) top.Newest = child.Modified;
                                    if (node.Value != null && child.Modified > node.Value.Newest) node.Value.Newest = child.Modified;
                                    var sub = node.Value;
                                    if (first) { sub = new FolderStat { Path = child.Path, Root = rootPath, Modified = child.Modified }; top.Subs.Add(sub); }
                                    else if (sub != null) sub.Dirs++;
                                    if (!shallow) stack.Push(new KeyValuePair<string, FolderStat>(child.Path, sub)); // shallow: 2단계 폴더 이름만(크기 없음) — 시험용
                                }
                                else AddFile(child, top, node.Value, rep);
                            }
                            first = false;
                        }
                    }
                    foreach (var i in rr.Items) { rr.Total.Bytes += i.Bytes; rr.Total.Stored += i.Stored; rr.Total.Unknown += i.Unknown; rr.Total.Files += i.Files; rr.Total.Dirs += i.Dirs + (i.IsFile || i.Skipped ? 0 : 1); }
                    rr.Items = rr.Items.OrderByDescending(x => x.Stored).ThenByDescending(x => x.Bytes).ToList();
                    foreach (var i in rr.Items)
                    {
                        i.Subs = i.Subs.OrderByDescending(x => x.Stored).ThenByDescending(x => x.Bytes).ToList();
                        foreach (var s in new[] { i }.Concat(i.Subs))
                            if (!s.Skipped && CacheName.IsMatch(System.IO.Path.GetFileName(s.Path))) rep.Cache.Add(s);
                    }
                    rr.Errors = rep.Errors - e0; rr.Skipped = rep.Skipped - s0;
                }
            }
            catch (OperationCanceledException) { rep.Cancelled = true; }
            rep.Large = rep.Large.OrderByDescending(SortSize).Take(LargeMax).ToList();
            rep.Cache = rep.Cache.OrderByDescending(x => x.Stored).ThenByDescending(x => x.Bytes).ToList();
            rep.StoredApi = !rep.Roots.Any() || rep.Roots.Sum(r => r.Total.Files) == 0 || rep.Roots.Sum(r => r.Total.Unknown) < rep.Roots.Sum(r => r.Total.Files);
            rep.End = DateTime.Now;
            return rep;
        }

        static long SortSize(LargeFile f) { return f.Stored >= 0 ? f.Stored : f.Bytes; }

        internal static long DiagStoredCalls, DiagFiles;
        /// <summary>디스크 저장 크기는 압축·스파스 파일일 때만 Windows에 묻습니다(일반 파일은 그 값이 파일 길이와 같음).</summary>
        static void AddFile(Entry f, FolderStat top, FolderStat sub, FolderReport rep)
        {
            long len = f.Size, stored = len;
            DiagFiles++;
            if ((f.Attr & (COMPRESSED | SPARSE)) != 0) { stored = StoredBytes(Long(f.Path)); DiagStoredCalls++; }
            foreach (var s in new[] { top, sub })
            {
                if (s == null) continue;
                s.Bytes += len; s.Files++;
                if (f.Modified > s.Newest) s.Newest = f.Modified;
                if (stored >= 0) s.Stored += stored; else s.Unknown++;
            }
            if (len >= LargeMin || stored >= LargeMin)
            {
                rep.Large.Add(new LargeFile { Path = f.Path, Bytes = len, Stored = stored, Modified = f.Modified });
                if (rep.Large.Count >= LargeMax * 2) rep.Large = rep.Large.OrderByDescending(SortSize).Take(LargeMax).ToList();
            }
        }

        // ───────────────────────── 표시 ─────────────────────────
        public static string Size(long n)
        {
            if (n < 0) return "확인 불가";
            if (n >= 1L << 30) return (n / (double)(1L << 30)).ToString("N2") + " GB";
            if (n >= 1L << 20) return (n / (double)(1L << 20)).ToString("N1") + " MB";
            if (n >= 1L << 10) return (n / 1024.0).ToString("N0") + " KB";
            return n.ToString("N0") + " B";
        }

        static string Line(FolderStat s)
        {
            if (s.Skipped) return s.Path + " | 연결 경로(재분석 지점) — 건너뜀";
            return s.Path + " | 실제 " + Size(s.Bytes) + " | 디스크 저장(추정) " + Size(s.Stored) + (s.Unknown > 0 ? " (크기 확인 불가 파일 " + s.Unknown.ToString("N0") + "개 제외)" : "") +
                " | 파일 " + s.Files.ToString("N0") + "개 | 하위 폴더 " + s.Dirs.ToString("N0") + "개 | 수정 " + (s.Modified == DateTime.MinValue ? "?" : s.Modified.ToString("yyyy-MM-dd HH:mm"));
        }

        /// <summary>보고서를 TXT(UTF-8)로 저장합니다. 같은 이름이 있으면 (2), (3)…을 붙여 덮어쓰지 않습니다. 저장된 경로를 돌려줍니다.</summary>
        public static string SaveReport(FolderReport rep, List<App> apps, string folder, List<Orphans.Item> orphans = null, List<Orphans.Excluded> excluded = null)
        {
            Directory.CreateDirectory(folder);
            string name = "CleanUninstaller-폴더분석-" + rep.Start.ToString("yyyyMMdd-HHmmss");
            string path = System.IO.Path.Combine(folder, name + ".txt");
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(folder, name + " (" + i + ").txt");
            var sb = new StringBuilder();
            Action<string> L = s => sb.AppendLine(s);
            L(AppInfo.Title + " 폴더 분석 보고서 | 조회 전용 — 아무것도 지우거나 바꾸지 않았습니다");
            L("검사 시각: " + rep.Start.ToString("yyyy-MM-dd HH:mm:ss") + " ~ " + rep.End.ToString("HH:mm:ss") + (rep.Cancelled ? " (사용자가 중간에 취소 — 일부 결과)" : ""));
            L("크기 안내: 실제 = 파일 길이 합계 / 디스크 저장(추정) = Windows API 추정치(압축·스파스 반영). 정확한 디스크 할당량이 아니며 하드링크는 중복 집계될 수 있습니다.");
            L("연결 경로(재분석 지점)는 건너뛰고, 접근 권한이 없는 항목은 오류로 세고 건너뜁니다. 파일 내용은 읽지 않습니다.");
            L("파일 이름·경로·설치 프로그램 정보가 들어 있으니 다른 사람과 공유하기 전에 확인하세요.");
            L("디스크 저장 크기 확인: " + (rep.StoredApi ? "가능" : "불가(실제 크기만 참고)"));
            foreach (var r in rep.Roots)
            {
                L(""); L("===== 검사 위치: " + r.Path + " =====");
                if (r.Unavailable) { L("건너뜀: " + r.Note); continue; }
                L("합계 | 실제 " + Size(r.Total.Bytes) + " | 디스크 저장(추정) " + Size(r.Total.Stored) + " | 크기 확인 불가 파일 " + r.Total.Unknown.ToString("N0") + "개 | 파일 " + r.Total.Files.ToString("N0") + "개 | 오류 " + r.Errors + " | 연결 경로 건너뜀 " + r.Skipped);
                L("-- 최상위 항목 전체 --");
                foreach (var i in r.Items) L(Line(i));
                L("-- 2단계 폴더 (최상위 항목마다 큰 순서 " + SubMax + "개) --");
                foreach (var i in r.Items) foreach (var s in i.Subs.Take(SubMax)) L(Line(s));
            }
            L(""); L("===== 캐시·임시·로그 후보 (이름 기준 참고용 — 삭제 승인 아님) =====");
            foreach (var c in rep.Cache) L(Line(c));
            if (orphans != null)
            {
                L(""); L("===== 주인 없는 흔적 (지금 설치된 프로그램과 연결되지 않는 폴더 — 이름 기준 판정, 바로 지우지 말고 흔적 검사로 확인) =====");
                foreach (var o in orphans) L((o.Verdict == Verdict.Blocked ? "[정리 불가] " : "[확인 필요] ") + "[" + Tiers.Label(o.Tier) + "] " + o.Stat.Path + " | 실제 " + Size(o.Stat.Bytes) + " | 마지막 변경 " + (o.Stat.LastChange == DateTime.MinValue ? "?" : o.Stat.LastChange.ToString("yyyy-MM-dd")) + (o.Alias.Length > 0 ? " | 원래 프로그램(추정) " + o.Alias : "") + " | " + o.Why);
                if (orphans.Count == 0) L("(없음)");
                if (excluded != null)
                {
                    L(""); L("===== 주인 확인으로 목록에서 뺀 폴더 (게임 세이브 연결·포터블 프로그램·원래 프로그램 이름 표) =====");
                    foreach (var x in excluded) L(x.Path + " | " + x.Why);
                    if (excluded.Count == 0) L("(없음)");
                }
            }
            L(""); L("===== 큰 파일 (" + Size(LargeMin) + " 이상, 큰 순서 최대 " + LargeMax + "개) =====");
            foreach (var f in rep.Large) L(f.Path + " | 실제 " + Size(f.Bytes) + " | 디스크 저장(추정) " + Size(f.Stored) + " | 수정 " + f.Modified.ToString("yyyy-MM-dd HH:mm"));
            L(""); L("===== 등록된 설치 프로그램 (레지스트리 기준, 전체 목록 아님) =====");
            foreach (var a in (apps ?? new List<App>()).Where(x => !x.Store).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                L(a.Name + " | 버전 " + a.Version + " | 제작사 " + a.Publisher + " | 위치 " + a.Location);
            L(""); L("===== 검사 한계 =====");
            L("오류 " + rep.Errors.ToString("N0") + "건, 연결 경로 건너뜀 " + rep.Skipped.ToString("N0") + "건" + (rep.Examples.Count > 0 ? " (오류 예시 최대 " + ExampleMax + "개)" : ""));
            foreach (var e in rep.Examples) L(e);
            L("보고서 끝");
            string temp = path + ".tmp";
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));
            File.Move(temp, path);
            return path;
        }
    }
}
