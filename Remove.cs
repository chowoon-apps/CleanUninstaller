using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>
    /// 제거 흐름(0.6.2): 제거 방식 고르기 → 제거 프로그램 실행(U4: 그동안 임시 폴더에 새로 생긴 것 기록) →
    /// 한 개면 기존 결과창, 여러 개를 정밀 제거하면 U1: 모두 제거한 뒤 남은 흔적을 결과창 하나로.
    /// </summary>
    partial class MainForm
    {
        /// <summary>제거 방식 창. 정밀=true, 일반=false, 취소=null.</summary>
        bool? AskMode(List<App> chosen, bool quietDefault, out bool quiet)
        {
            quiet = false;
            using (var d = ModeForm(chosen, quietDefault, Font, dark))
            {
                var result = d.ShowDialog(this);
                quiet = ((CheckBox)d.Tag).Checked;
                if (result == DialogResult.Yes) return true;
                if (result == DialogResult.No) return false;
                return null;
            }
        }

        /// <summary>제거 방식 창(화면 시험에서도 씀). Tag = 무인 제거 체크 상자.</summary>
        internal static Form ModeForm(List<App> chosen, bool quietDefault, Font font, bool dark)
        {
            var d = new Form { Text = "제거 방식", Size = new Size(540, 310), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = font };
            var label = new Label { Dock = DockStyle.Top, Height = 40, Text = chosen.Count == 1 ? chosen[0].Name : chosen.Count + "개 프로그램: " + string.Join(", ", chosen.Take(3).Select(x => x.Name)) + (chosen.Count > 3 ? " …" : ""), Padding = new Padding(10, 10, 10, 0), AutoEllipsis = true };
            var help = new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 0),
                Text = "[정밀 제거] (권장) 프로그램의 제거 프로그램을 실행한 뒤, 남은 파일·레지스트리·바로가기와 제거하는 동안 임시 폴더에 새로 생긴 것을 검사해 보여 줍니다. 보고 골라서 백업 후 정리합니다." +
                       (chosen.Count > 1 ? "\r\n여러 개는 차례로 제거한 뒤 남은 흔적을 결과창 하나로 모아 보여 줍니다." : "") +
                       "\r\n\r\n[일반 제거] 제거 프로그램만 실행하고 끝냅니다. 남은 흔적은 검사하지 않습니다."
            };
            // R5: 창 없이 제거할 수 있는 것
            string kind; var can = chosen.Where(x => Silent.Command(x, out kind) != null).ToList(); int steam = chosen.Count(x => x.Steam.Length > 0);
            var box = new CheckBox { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(12, 0, 8, 0), Enabled = can.Count > 0, Checked = quietDefault && can.Count > 0,
                Text = chosen.Count == 1 ? (can.Count == 1 ? "창 없이 자동으로 제거 (묻는 창 없이 기본값으로 진행)" : steam > 0 ? "Steam 게임은 Steam이 확인 창을 띄웁니다" : "이 제거 프로그램은 창 없이 제거할 수 없습니다(직접 눌러야 함)")
                    : "창 없이 자동으로 제거: " + can.Count + "개 가능" + (can.Count < chosen.Count ? ", " + (chosen.Count - can.Count) + "개는 창이 떠서 직접 눌러야 함" : "") + " — 제거하는 동안 PC를 계속 쓸 수 있습니다" };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var a = new Button { Text = "정밀 제거 (권장)", Width = 130, DialogResult = DialogResult.Yes };
            var b = new Button { Text = "일반 제거", Width = 100, DialogResult = DialogResult.No };
            var c = new Button { Text = "취소", Width = 80, DialogResult = DialogResult.Cancel };
            flow.Controls.AddRange(new Control[] { c, b, a });
            d.Controls.Add(help); d.Controls.Add(box); d.Controls.Add(flow); d.Controls.Add(label); d.Tag = box;
            d.AcceptButton = a; d.CancelButton = c; d.Shown += (s2, e2) => a.Focus();
            if (dark) { d.BackColor = Color.FromArgb(35, 35, 35); d.ForeColor = Color.Gainsboro; }
            Ui.Fit(d, true);
            return d;
        }

        /// <summary>제거 프로그램 하나 실행(작업 스레드). trace가 있으면 하위 프로세스 위치를 기록하고 끝난 뒤 새로 생긴 항목을 찾습니다.</summary>
        static int RunUninstall(App a, bool quiet, UninstallTrace trace, IProgress<string> p)
        {
            Engine.Tracing = trace;
            try { return Engine.Remove(a, quiet); }
            finally { Engine.Tracing = null; if (trace != null) trace.Settle(p == null ? (Action<string>)null : p.Report, 20); }
        }

        /// <summary>제거 실행. Steam 게임은 Steam의 확인을 기다리므로 취소할 수 있게 합니다.</summary>
        Task<int> RunRemove(string title, App a, bool quiet, UninstallTrace trace)
        {
            return Run(title + (a.Steam.Length > 0 ? " — Steam 창에서 [제거]를 누르세요" : ""), a.Steam.Length > 0, (t, p) => { Engine.RemoveCancel = t; try { return RunUninstall(a, quiet, trace, p); } finally { Engine.RemoveCancel = default(CancellationToken); } });
        }

        internal async Task RemoveSelected(bool batch, bool unused, bool? preset = null, bool quietPreset = false)
        {
            List<App> chosen; if (!Ready(out chosen)) return; // I11: 조용히 끝나지 않게
            if (!batch && chosen.Count > 1) batch = true;
            if (chosen.Any(a => a.Protected)) { Info("보호 항목이 선택되어 있습니다. 선택을 해제하세요."); return; }
            // 1.2.1: 하나를 제거할 때는 방식을 묻지 않고 바로 정밀 제거(긱언인스톨러처럼). 여러 개는 지금처럼 방식 창 한 번.
            bool quiet = quietPreset; bool? mode = preset ?? (batch ? AskMode(chosen, true, out quiet) : true);
            if (mode == null) return;
            if (quietPreset) { string sk0; var cannot = chosen.Where(x => Silent.Command(x, out sk0) == null).ToList(); if (!Ask("창 없이 자동으로 제거할까요? 더 묻지 않고 바로 지웁니다.\r\n" + Names(chosen) + (cannot.Count > 0 ? "\r\n\r\n창 없이 제거할 수 없어 창이 뜨는 프로그램 " + cannot.Count + "개: " + string.Join(", ", cannot.Take(3).Select(x => x.Name)) : ""))) return; }
            else if ((preset == false && chosen.Count > 1) || (chosen.Count == 1 && !AsksItself(chosen[0]))) { if (!Ask("제거할까요?\r\n" + Names(chosen) + (chosen.Count == 1 ? "\r\n\r\n제거 프로그램이 따로 묻지 않고 바로 지울 수 있어 먼저 확인합니다." : ""))) return; }
            doneText = "";
            bool precise = mode.Value;
            Engine.Log("제거 방식: " + (precise ? "정밀 제거" : "일반 제거") + " — " + string.Join(", ", chosen.Select(x => x.Name)));
            if (precise && chosen.Count > 1) { await RemoveManyPrecise(chosen, quiet); await Reload(); OfferReboot(); ShowDone(); return; }
            foreach (var a in chosen)
            {
                try
                {
                    var trace = precise && !a.Store ? UninstallTrace.Begin() : null;
                    var exit = await RunRemove("제거 프로그램 실행 중: " + a.Name, a, quiet, trace);
                    if (a.Steam.Length > 0 && exit == 1602) { Info("Steam에서 제거하지 않았거나 취소했습니다. 흔적을 검사하지 않습니다.\r\n" + a.Name); continue; }
                    if (exit != 0 && exit != 3010 && exit != 1641)
                    {
                        // P2-F: 제거 프로그램이 실패했고 아직 목록에 있으면 강제 제거를 제안(취소한 경우는 [아니요])
                        if (!a.Store && Engine.Present(a) && Engine.ForceBlock(a) == null)
                            await ForceRemove(a, "제거 프로그램이 종료 코드 " + exit + "로 끝났고 프로그램이 아직 목록에 있습니다.\r\n제거를 직접 취소하셨다면 [아니요]를 누르세요.");
                        else Info("제거 종료 코드: " + exit + "\r\n추가 정리는 자동 실행하지 않습니다.");
                        continue;
                    }
                    if (exit == 3010 || exit == 1641) { Engine.NeedReboot("제거 프로그램이 재부팅이 필요하다고 알림: " + a.Name + " — 재부팅 뒤 [도구 → 삭제된 프로그램 흔적 검사]"); continue; }
                    await Reload();
                    if (Engine.Present(a)) { Info("프로그램이 아직 목록에 남아 있습니다. 제거를 취소했거나 제거 프로그램이 아직 끝나지 않았습니다.\r\n" + a.Name + "\r\n\r\n남은 흔적은 검사하지 않았습니다."); continue; }
                    if (!a.Store && precise) { await RemoveChildren(a, quiet); await Inspect(a, false, true, trace); }
                    else Done("✔ " + a.Name + ": 제거 완료" + (a.Store ? "" : " (남은 흔적은 검사하지 않음)"));
                }
                catch (Exception e)
                {
                    Engine.Log(e.ToString());
                    // P2-F: 제거 프로그램을 실행할 수 없으면(파일 없음 등) 강제 제거를 제안
                    if (!busy && !a.Store && Engine.Present(a) && Engine.ForceBlock(a) == null) await ForceRemove(a, "제거 프로그램을 실행할 수 없습니다: " + e.Message);
                    else Info("제거 오류: " + e.Message);
                }
            }
            await Reload();
            OfferReboot();
            ShowDone();
        }

        static string Names(List<App> l) { return string.Join("\r\n", l.Take(8).Select(x => "• " + x.Name)) + (l.Count > 8 ? "\r\n… 외 " + (l.Count - 8) + "개" : ""); }

        /// <summary>남은 하위 MSI 구성요소(확인된 것만) 정상 제거를 한 번 묻습니다.</summary>
        async Task RemoveChildren(App a, bool batch)
        {
            var children = Engine.Children(a, desktop.ToList());
            if (Engine.Present(a) || children.Count == 0) return;
            if (!Ask("확인된 하위 MSI " + children.Count + "개가 남았습니다. 정상 제거를 실행할까요?\r\n" + string.Join("\r\n", children.Select(x => x.Name)))) return;
            foreach (var child in children)
            {
                try { var code = await Run("하위 구성요소 제거", false, (t, p) => Engine.Remove(child, batch)); if (code != 0) Info(child.Name + " 종료 코드: " + code); }
                catch (Exception e) { Info(e.Message); }
            }
            await Reload();
        }

        /// <summary>U1 여러 프로그램 검사: 제거한 프로그램마다 흔적 검사(제거 중 생긴 항목 포함) → 하나로 합침.</summary>
        internal static Report ScanMany(List<Tuple<App, UninstallTrace>> done, CancellationToken t, IProgress<string> p)
        {
            var all = Engine.Desktop(t); var reports = new List<Report>(); int k = 0;
            foreach (var x in done)
            {
                k++; var a = x.Item1;
                reports.Add(Engine.Scan(a, all, t, new Prefixed(p, k + "/" + done.Count + " " + a.Name + ": "), false, x.Item2 == null ? null : x.Item2.Hits(a)));
            }
            return Engine.MergeReports(reports);
        }

        /// <summary>
        /// U1 일괄 정밀 제거: 차례로 제거(조용한 제거 명령이 있으면 사용) → 실패·취소·재부팅 필요는 흔적 검사에서 빼고 이유 기록 →
        /// 남은 흔적을 결과창 하나로(안전 항목 미리 체크) → 골라서 백업 후 정리 → 같은 프로그램들 재검사.
        /// </summary>
        async Task RemoveManyPrecise(List<App> chosen, bool quiet)
        {
            var done = new List<Tuple<App, UninstallTrace>>(); var skipped = new List<string>(); int i = 0;
            var retry = new List<App>(); // R5: 창 없이 제거하지 못한 것
            var queue = new Queue<App>(chosen); bool again = false;
            while (queue.Count > 0 || (!again && retry.Count > 0))
            {
                if (queue.Count == 0)
                {
                    again = true;
                    if (!Ask("창 없이 제거하지 못한 프로그램 " + retry.Count + "개:\r\n" + string.Join("\r\n", retry.Take(10).Select(x => "• " + x.Name)) + "\r\n\r\n제거 창을 띄워 다시 해 볼까요?")) break;
                    foreach (var x in retry) { queue.Enqueue(x); skipped.RemoveAll(y => y.StartsWith(x.Name + " — ")); }
                    quiet = false; i = 0; continue;
                }
                var a = queue.Dequeue(); int total = again ? retry.Count : chosen.Count; string sk; bool silent = quiet && Silent.Command(a, out sk) != null;
                i++;
                try
                {
                    var trace = a.Store ? null : UninstallTrace.Begin();
                    var exit = await RunRemove("제거 " + i + "/" + total + ": " + a.Name, a, quiet, trace);
                    if (exit == 3010 || exit == 1641) { skipped.Add(a.Name + " — 재부팅 필요: 재부팅 뒤 [도구 → 삭제된 프로그램 흔적 검사]로 확인"); Engine.NeedReboot("제거 프로그램이 재부팅이 필요하다고 알림: " + a.Name); continue; }
                    if (exit != 0) { if (silent && Engine.Present(a)) retry.Add(a); skipped.Add(a.Name + " — 제거 종료 코드 " + exit + "(취소 또는 실패): 흔적 검사 안 함"); continue; }
                    if (a.Store) { skipped.Add(a.Name + " — 스토어 앱: Windows가 정리하므로 흔적 검사 안 함"); continue; }
                    await Reload();
                    if (Engine.Present(a)) { if (silent) retry.Add(a); skipped.Add(a.Name + " — 설치 등록이 아직 남아 있음(제거 창을 닫았거나 재부팅 필요): 흔적 검사 안 함"); continue; }
                    await RemoveChildren(a, quiet);
                    done.Add(Tuple.Create(a, trace));
                }
                catch (Exception e) { Engine.Log(e.ToString()); skipped.Add(a.Name + " — 제거 오류: " + e.Message); }
            }
            Engine.Log("일괄 정밀 제거: 제거 " + done.Count + "개 / 제외 " + skipped.Count + "개");
            if (done.Count == 0) { Info("흔적을 검사할 프로그램이 없습니다.\r\n" + string.Join("\r\n", skipped.Take(15))); return; }
            string title = "프로그램 " + done.Count + "개 정밀 제거 완료 — 남은 흔적" + (skipped.Count > 0 ? " (제외 " + skipped.Count + "개)" : "");
            try
            {
                var rep = await Run("남은 흔적 검사", true, (t, p) => ScanMany(done, t, p));
                if (!rep.Hits.Any(x => x.Allowed) && skipped.Count == 0) { foreach (var x in done) DropInstall(x.Item1, rep); Done("✔ 프로그램 " + done.Count + "개 제거 완료, 남은 흔적 없음"); return; }
                while (true)
                {
                    var r0 = rep;
                    var tiers = await Run("추천 단계 확인", false, (t, p) => Orphans.TiersFor(r0));
                    List<Hit> picked;
                    using (var d = new ResultForm(title, rep, dark, tiers, skipped))
                    {
                        if (d.ShowDialog(this) != DialogResult.OK || d.Chosen.Count == 0) break;
                        picked = d.Chosen;
                    }
                    var question = CleanQuestion(picked, tiers); if (question != null && !Ask(question)) break;
                    var result = await Run("백업 및 정리", false, (t, p) => Engine.Cleanup(picked, Engine.Desktop(t), p));
                    result += await OfferEmpty(await Run("빈 제작사 폴더 확인", false, (t, p) => Engine.EmptyParents(picked, Engine.Desktop(t))));
                    rep = await Run("정리 후 재검사", true, (t, p) => ScanMany(done, t, p));
                    foreach (var x in done) DropInstall(x.Item1, rep);
                    if (!AfterClean("프로그램 " + done.Count + "개", result, picked.Count, r0, rep)) break;
                }
            }
            catch (OperationCanceledException) { Info("검사를 취소했습니다. 추가 삭제하지 않았습니다."); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("검사 오류: " + e.Message); }
        }

        /// <summary>U5 [삭제해도 될까?] (Ctrl+I): 근거를 모아 판단 카드를 보여 주고, [정밀 제거]를 누르면 바로 정밀 제거.</summary>
        async Task AdviceSelected()
        {
            List<App> ch; if (!Ready(out ch)) return; var a = ch[0];
            Advice d;
            try { var apps = desktop.ToList(); d = await Run("삭제 판단 근거 확인: " + a.Name, false, (t, p) => Advisor.Make(a, apps, DateTime.Now)); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("판단 근거 확인 오류: " + e.Message); return; }
            Engine.Log("삭제 판단: " + a.Name + " → " + Advice.LevelText(d.Level));
            DialogResult r;
            using (var f = new AdviceForm(d, dark)) r = f.ShowDialog(this);
            if (r != DialogResult.Yes) return;
            foreach (ListViewItem it in lv.Items) it.Selected = it.Tag == a;
            if (Selected().Count == 1) await RemoveSelected(false, false, true);
        }

        static string IconSource(App a) { string f; int i; var s = AppIcons.Source(a, out f, out i); return s + (f.Length > 0 ? " (" + f + (i != 0 ? "," + i : "") + ")" : ""); }
    }
}
