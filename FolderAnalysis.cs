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
        public DateTime Modified;
        public long Bytes, Stored, Unknown, Files, Dirs;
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

        static bool IsLink(FileSystemInfo i) { return (i.Attributes & FileAttributes.ReparsePoint) != 0; }

        public static FolderReport Analyze(CancellationToken t, IProgress<string> prog, List<string> roots = null)
        {
            var rep = new FolderReport { Start = DateTime.Now };
            long seenFiles = 0; var tick = Stopwatch.StartNew();
            Action<string, string> error = (path, msg) => { rep.Errors++; if (rep.Examples.Count < ExampleMax) rep.Examples.Add(path + " :: " + msg); };
            try
            {
                foreach (var rootPath in roots ?? DefaultRoots())
                {
                    t.ThrowIfCancellationRequested();
                    var rr = new RootResult { Path = rootPath }; rr.Total.Path = rootPath; rep.Roots.Add(rr);
                    int e0 = rep.Errors, s0 = rep.Skipped;
                    FileSystemInfo[] items;
                    try
                    {
                        var ri = new DirectoryInfo(rootPath);
                        if (!ri.Exists) { rr.Unavailable = true; rr.Note = "폴더 없음"; continue; }
                        if (IsLink(ri)) { rep.Skipped++; rr.Unavailable = true; rr.Note = "루트가 연결 경로(재분석 지점)라 건너뜀"; continue; }
                        items = ri.GetFileSystemInfos();
                    }
                    catch (Exception ex) { error(rootPath, ex.Message); rr.Unavailable = true; rr.Note = "열 수 없음"; continue; }

                    foreach (var item in items)
                    {
                        t.ThrowIfCancellationRequested();
                        var top = new FolderStat { Path = item.FullName, Root = rootPath, Modified = SafeTime(item), IsFile = !(item is DirectoryInfo) };
                        rr.Items.Add(top);
                        try
                        {
                            if (IsLink(item)) { rep.Skipped++; top.Skipped = true; continue; }
                            if (top.IsFile) { AddFile((FileInfo)item, top, null, rep, error); seenFiles++; continue; }
                            var stack = new Stack<KeyValuePair<DirectoryInfo, FolderStat>>(); // (폴더, 소속 2단계 집계)
                            stack.Push(new KeyValuePair<DirectoryInfo, FolderStat>((DirectoryInfo)item, null));
                            bool first = true;
                            while (stack.Count > 0)
                            {
                                var node = stack.Pop();
                                IEnumerable<FileSystemInfo> children;
                                try { children = node.Key.EnumerateFileSystemInfos(); }
                                catch (Exception ex) { error(node.Key.FullName, ex.Message); first = false; continue; }
                                try
                                {
                                    foreach (var child in children)
                                    {
                                        if ((++seenFiles & 1023) == 0)
                                        {
                                            t.ThrowIfCancellationRequested();
                                            if (tick.ElapsedMilliseconds > 250) { prog.Report("폴더 분석: " + child.FullName + "  (" + seenFiles.ToString("N0") + "개 확인)"); tick.Restart(); }
                                        }
                                        try
                                        {
                                            if (IsLink(child)) { rep.Skipped++; continue; }
                                            var dir = child as DirectoryInfo;
                                            if (dir != null)
                                            {
                                                top.Dirs++;
                                                var sub = node.Value;
                                                if (first) { sub = new FolderStat { Path = dir.FullName, Root = rootPath, Modified = SafeTime(dir) }; top.Subs.Add(sub); }
                                                else if (sub != null) sub.Dirs++;
                                                stack.Push(new KeyValuePair<DirectoryInfo, FolderStat>(dir, sub));
                                            }
                                            else AddFile((FileInfo)child, top, node.Value, rep, error);
                                        }
                                        catch (OperationCanceledException) { throw; }
                                        catch (Exception ex) { error(child.FullName, ex.Message); }
                                    }
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { error(node.Key.FullName, ex.Message); }
                                first = false;
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { error(item.FullName, ex.Message); }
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

        static DateTime SafeTime(FileSystemInfo i) { try { return i.LastWriteTime; } catch { return DateTime.MinValue; } }

        internal static long DiagStoredTicks, DiagLenTicks, DiagCalls;
        static void AddFile(FileInfo f, FolderStat top, FolderStat sub, FolderReport rep, Action<string, string> error)
        {
            long len, stored;
            long t0 = Stopwatch.GetTimestamp();
            try { len = f.Length; } catch (Exception ex) { error(f.FullName, ex.Message); return; }
            long t1 = Stopwatch.GetTimestamp();
            stored = StoredBytes(f.FullName);
            DiagLenTicks += t1 - t0; DiagStoredTicks += Stopwatch.GetTimestamp() - t1; DiagCalls++;
            foreach (var s in new[] { top, sub })
            {
                if (s == null) continue;
                s.Bytes += len; s.Files++;
                if (stored >= 0) s.Stored += stored; else s.Unknown++;
            }
            if (len >= LargeMin || stored >= LargeMin)
            {
                rep.Large.Add(new LargeFile { Path = f.FullName, Bytes = len, Stored = stored, Modified = SafeTime(f) });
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
        public static string SaveReport(FolderReport rep, List<App> apps, string folder)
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
