using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CleanUninstaller
{
    /// <summary>
    /// U4 제거 프로그램이 만든 흔적 (0.6.2). 제거 프로그램은 자기 자신을 사용자 임시 폴더(%TEMP%)에 복사해 실행하는 경우가 많고
    /// (Inno Setup: is-XXXXX.tmp·_iuXXXXX.tmp, NSIS: ~nsuA.tmp 등), 끝난 뒤 그 폴더를 남기기도 합니다.
    /// 제거 직전에 %TEMP% 맨 위 항목 이름을 기록하고, 제거하는 동안 제거 프로그램이 띄운 하위 프로세스의 실행 파일 위치를 모아,
    /// 제거 뒤 "새로 생긴 항목"을 근거와 함께 결과창에 넣습니다. 근거: ① 제거 프로그램(하위 프로세스)이 그 안에서 실행됨 → 안전
    /// ② 알려진 제거 프로그램 임시 폴더 이름 → 안전 ③ 실행 파일이 든 새 폴더 → 확인 필요(같은 시각 다른 프로그램이 만들었을 수 있음).
    /// 그 밖의 새 파일은 넣지 않습니다. Windows\Temp(공용)는 다루지 않습니다.
    /// </summary>
    sealed class UninstallTrace
    {
        public const string Reason = "제거 중 생성";
        public DateTime Since;
        public string Temp;
        public HashSet<string> Before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<Tuple<string, bool, string>> Found = new List<Tuple<string, bool, string>>(); // 경로, 폴더 여부, 근거(실행/이름/실행 파일)

        internal static readonly Regex KnownTemp = new Regex(@"^(is-[A-Za-z0-9]{5}\.tmp|_iu[A-Za-z0-9]{5}\.tmp|~nsu[A-Za-z0-9]*\.tmp|ns[a-z][A-Za-z0-9]{4}\.tmp)$", RegexOptions.IgnoreCase);

        /// <summary>시험용: 임시 폴더 위치를 바꿔 볼 때만 씀(평소 null).</summary>
        internal static string TempOverride;
        public static string TempDir() { return TempOverride != null ? Engine.Canon(TempOverride) : Engine.Canon(Path.GetTempPath()); }

        public static UninstallTrace Begin() { return Begin(TempDir()); }

        internal static UninstallTrace Begin(string temp)
        {
            var t = new UninstallTrace { Since = DateTime.Now, Temp = temp };
            try { foreach (var e in Directory.EnumerateFileSystemEntries(temp)) t.Before.Add(Path.GetFileName(e)); } catch { }
            return t;
        }

        /// <summary>제거하는 동안 본 하위 프로세스 실행 파일(여러 스레드에서 부르지 않음 — 제거 작업 스레드 한 곳).</summary>
        public void Saw(string image) { var p = Engine.Canon(image); if (p.Length > 3) Images.Add(p); }

        /// <summary>제거가 끝난 직후 부릅니다. 새로 생긴 항목 중 근거가 있는 것만 Found에 담습니다(최대 50개).</summary>
        public void Finish()
        {
            Found.Clear();
            if (string.IsNullOrEmpty(Temp) || !Directory.Exists(Temp)) return;
            try
            {
                foreach (var e in Directory.EnumerateFileSystemEntries(Temp))
                {
                    if (Found.Count >= 50) break;
                    string name = Path.GetFileName(e);
                    if (Before.Contains(name)) continue;
                    string p = Engine.Canon(e); if (p.Length <= 3 || !Engine.NoLink(p)) continue;
                    bool dir = Directory.Exists(p);
                    DateTime created; try { created = dir ? Directory.GetCreationTime(p) : File.GetCreationTime(p); } catch { continue; }
                    if (created < Since.AddSeconds(-2)) continue;
                    string why = Evidence(p, dir);
                    if (why != null) Found.Add(Tuple.Create(p, dir, why));
                }
            }
            catch { }
            if (Found.Count > 0 || Images.Count > 0)
                Engine.Log("제거 중 생성 확인: 새 항목 " + Found.Count + "개, 하위 프로세스 " + Images.Count + "개" + (Found.Count > 0 ? " — " + string.Join(", ", Found.Select(f => Path.GetFileName(f.Item1))) : ""));
        }

        /// <summary>
        /// 1.2.3: 제거가 끝난 직후 부릅니다. 제거 프로그램이 새로 만든 임시 파일·폴더에서 아직 실행 중이면(제거 완료 창이 떠 있는 경우 등) 닫힐 때까지 기다린 뒤
        /// 새로 생긴 항목을 다시 찾습니다. 설문 페이지(브라우저)나 다른 프로그램은 기다리지 않습니다. 시간 안에 닫히면 true.
        /// </summary>
        internal bool Settle(Action<string> say, int seconds)
        {
            Finish();
            if (!StillOpen()) return true;
            if (say != null) say("제거 프로그램이 아직 켜져 있습니다 — 제거 창을 닫으면 바로 흔적을 검사합니다(최대 " + seconds + "초 기다림)");
            var w = System.Diagnostics.Stopwatch.StartNew(); bool open = true;
            while (open && w.Elapsed.TotalSeconds < seconds) { System.Threading.Thread.Sleep(400); open = StillOpen(); }
            if (!open) System.Threading.Thread.Sleep(1000); // 끝나면서 자기 임시 파일을 지울 시간
            Engine.Log("제거 프로그램이 닫히기를 " + (int)w.Elapsed.TotalSeconds + "초 기다림: " + (open ? "아직 켜져 있음" : "닫힘"));
            Finish();
            return !open;
        }

        bool StillOpen()
        {
            var mine = Found.Where(f => f.Item3 != "실행 파일").ToList(); if (mine.Count == 0) return false;
            var run = Engine.RunningImages();
            return mine.Any(f => run.Any(i => f.Item2 ? Engine.Under(i, f.Item1) : string.Equals(i, f.Item1, StringComparison.OrdinalIgnoreCase)));
        }

        string Evidence(string p, bool dir)
        {
            if (dir ? Images.Any(i => Engine.Under(i, p)) : Images.Contains(p)) return "실행";
            if (KnownTemp.IsMatch(Path.GetFileName(p))) return "이름";
            if (dir)
                try { if (Directory.EnumerateFiles(p).Take(50).Any(f => Regex.IsMatch(f, @"\.(exe|dll|tmp)$", RegexOptions.IgnoreCase))) return "실행 파일"; } catch { }
            return null;
        }

        /// <summary>검사 결과에 넣을 후보(정리 직전에 다시 판정합니다).</summary>
        public List<Hit> Hits(App owner)
        {
            return Found.Where(f => f.Item2 ? Directory.Exists(f.Item1) : File.Exists(f.Item1)).Select(f => new Hit
            {
                Kind = f.Item2 ? "폴더" : "파일", Path = f.Item1, Reason = Reason, Owner = owner, Hive = owner.Hive, View = owner.View,
                Target = Since.Ticks + "|" + f.Item3
            }).ToList();
        }
    }

    static partial class Engine
    {
        /// <summary>제거 중 하위 프로세스를 볼 때 기록할 곳(제거는 한 번에 하나씩만 실행).</summary>
        internal static UninstallTrace Tracing;

        [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject")] static extern bool QueryJobList(IntPtr job, int infoClass, IntPtr info, int size, IntPtr ret);

        /// <summary>작업 개체(제거 프로그램과 그 하위 프로세스) 안 프로세스의 실행 파일 위치를 Tracing에 기록합니다.</summary>
        static void SampleJob(IntPtr job)
        {
            var t = Tracing; if (t == null || job == IntPtr.Zero) return;
            int size = 8 + 128 * IntPtr.Size; IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryJobList(job, 3, buf, size, IntPtr.Zero)) return;
                int n = Math.Min(Marshal.ReadInt32(buf, 4), 128);
                for (int i = 0; i < n; i++)
                {
                    int pid = (int)Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size).ToInt64();
                    IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) continue;
                    try { var sb = new StringBuilder(1024); int len = sb.Capacity; if (QueryFullProcessImageName(h, 0, sb, ref len)) t.Saw(sb.ToString(0, len)); }
                    finally { CloseHandle(h); }
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>U4 후보 판정(검사 때와 정리 직전 모두). 사용자 임시 폴더 바로 아래, 제거 시작 뒤에 생긴 것, 연결 경로·실행 중 아님.</summary>
        internal static Verdict JudgeTrace(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            bool dir = h.Kind == "폴더";
            if (dir ? !Directory.Exists(h.Path) : !File.Exists(h.Path)) return Block(out why, "이미 없음");
            if (!NoLink(h.Path)) return Block(out why, "연결 경로 포함");
            if (!CI.Equals(Canon(Path.GetDirectoryName(h.Path)), UninstallTrace.TempDir())) return Block(out why, "사용자 임시 폴더 바로 아래가 아님");
            if (Overlap(h.Path, Canon(Data))) return Block(out why, "CleanUninstaller 자체 폴더");
            var parts = (h.Target ?? "").Split('|'); long ticks;
            if (parts.Length < 2 || !long.TryParse(parts[0], out ticks)) return Block(out why, "제거 시각 기록 없음");
            DateTime created; try { created = dir ? Directory.GetCreationTime(h.Path) : File.GetCreationTime(h.Path); } catch { return Block(out why, "만든 시각 확인 불가"); }
            if (created < new DateTime(ticks).AddSeconds(-2)) return Block(out why, "제거 시작 전에 있던 항목");
            var run = c.RunningUnder(h.Path, !dir); if (run != null) return Block(out why, parts[1] == "실행 파일" ? "실행 중인 프로세스: " + Path.GetFileName(run) : "제거 프로그램이 아직 켜져 있음 — 제거 창을 닫으면 보통 스스로 사라짐(남으면 다시 시작한 뒤 삭제 가능)");
            string nb = Movable(h.Path) ? "" : " — 이 드라이브(램디스크 등)는 백업 보관이 안 돼 백업 없이 삭제";
            if (parts[1] == "실행") { why = "안전: 제거하는 동안 제거 프로그램이 이 임시 " + (dir ? "폴더" : "파일") + "에서 실행됨(남은 제거 프로그램 복사본)" + nb; return Verdict.Safe; }
            if (parts[1] == "이름") { why = "안전: 제거하는 동안 임시 폴더에 새로 생긴 제거 프로그램 작업 폴더(Inno·NSIS 이름 형식)" + nb; return Verdict.Safe; }
            why = "확인 필요: 제거하는 동안 임시 폴더에 새로 생긴 폴더(실행 파일 포함) — 같은 시각 다른 프로그램이 만들었을 수 있음" + nb;
            return Verdict.Confirm;
        }
    }
}
