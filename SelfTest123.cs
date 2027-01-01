using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CleanUninstaller
{
    static partial class SelfTest
    {
        /// <summary>1.2.3 실제 사례(2027-01-01): 제거 완료 창이 떠 있는 동안 검사해 R:\Temp\_iu14D2N.tmp가 "정리 불가"로, 옆의 is-DTQND.tmp에는 "프로그램 설정을 잃음" ⚠가 붙음.</summary>
        internal static void V123Tests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 3), temp = Path.Combine(Path.GetTempPath(), "Zq9Settle" + tag), ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
            var runs = new List<Process>();
            Func<string, int, Process> start = (exe, n) => { File.Copy(ping, exe); var p = Process.Start(new ProcessStartInfo(exe, "-n " + n + " 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }); runs.Add(p); return p; };
            try
            {
                Directory.CreateDirectory(temp); UninstallTrace.TempOverride = temp;
                var owner = new App { Name = "Zq9 Settle " + tag, Publisher = "Zq9" };
                Func<UninstallTrace, List<Hit>> scan = t => Engine.Scan(owner, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false, t.Hits(owner)).Hits;

                // ① 제거 완료 창이 잠깐 떠 있는 경우: 닫힐 때까지 기다린 뒤 검사 → 실행 중 항목 없음
                var one = UninstallTrace.Begin(); Thread.Sleep(50);
                start(Path.Combine(temp, "_iuZA" + tag + ".tmp"), 5); var said = new List<string>(); var w = Stopwatch.StartNew();
                string work = Path.Combine(temp, "is-ZB" + tag + ".tmp"); Directory.CreateDirectory(work); File.WriteAllText(Path.Combine(work, "setup.ini"), "x=1");
                bool closed = one.Settle(said.Add, 20); double waited = w.Elapsed.TotalSeconds; var hits = scan(one);
                log.AppendLine("     1.2.3 기다린 시간 " + waited.ToString("0.0") + "초: " + string.Join(" | ", hits.Select(h => Path.GetFileName(h.Path) + " " + h.Verdict + " " + h.Why)));
                Check(closed && waited > 1.5 && waited < 15 && said.Count == 1, "제거 창이 닫힐 때까지 기다림: " + closed + " " + waited + " 안내 " + said.Count);
                Check(hits.Count(h => h.Path.StartsWith(Engine.Canon(temp), StringComparison.OrdinalIgnoreCase)) == 2 && hits.All(h => h.Verdict != Verdict.Blocked), "기다린 뒤에는 정리 불가 없음");
                // ② 설치·제거용 임시 폴더에는 "설정을 잃음" ⚠를 붙이지 않음
                var dir = hits.First(h => h.Kind == "폴더" && h.Path.EndsWith("is-ZB" + tag + ".tmp", StringComparison.OrdinalIgnoreCase)); Engine.MarkLoss(dir);
                Check(dir.Loss == 0 && dir.LossText == "", "제거용 임시 폴더에 ⚠ 없음: " + dir.LossText);
                var plain = new Hit { Kind = "폴더", Path = dir.Path, Allowed = true, Verdict = Verdict.Safe, Reason = "등록 경로" }; Engine.MarkLoss(plain);
                Check(plain.Loss == 1, "일반 프로그램 폴더의 ⚠는 그대로");

                // ③ 계속 떠 있으면 정해진 시간만 기다리고, 무엇을 하면 되는지 알려 줌
                var two = UninstallTrace.Begin(); Thread.Sleep(50);
                start(Path.Combine(temp, "_iuZC" + tag + ".tmp"), 60); w.Restart(); closed = two.Settle(null, 2); waited = w.Elapsed.TotalSeconds;
                var stuck = scan(two).First(h => h.Path.EndsWith("_iuZC" + tag + ".tmp", StringComparison.OrdinalIgnoreCase));
                Check(!closed && waited < 10 && !stuck.Allowed && stuck.Why.Contains("제거 창을 닫으면"), "계속 켜져 있으면 안내: " + stuck.Why);
                // ④ 켜진 것이 없으면 기다리지 않음
                var none = UninstallTrace.Begin(); w.Restart(); Check(none.Settle(null, 20) && w.Elapsed.TotalSeconds < 2, "켜진 제거 프로그램이 없으면 바로 진행");
                ok("1.2.3 제거 프로그램이 닫힐 때까지 기다린 뒤 검사, 임시 폴더에 잘못된 ⚠ 없음");
            }
            finally
            {
                UninstallTrace.TempOverride = null;
                foreach (var p in runs) { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch { } p.Dispose(); }
                for (int i = 0; i < 10 && Directory.Exists(temp); i++) try { Directory.Delete(temp, true); } catch { Thread.Sleep(200); }
            }
        }
    }
}
