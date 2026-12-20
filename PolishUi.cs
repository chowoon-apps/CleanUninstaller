using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>1.0.1: I7 기본값, I8 탭 목록 열 너비, I9 재부팅 권장, I11 조용히 끝나는 곳 안내.</summary>
    partial class MainForm
    {
        // ── I11 ─────────────────────────────────────────
        internal const string NoSelection = "먼저 목록에서 프로그램을 고르세요.\r\n여러 개는 Ctrl+클릭(하나씩) 또는 Shift+클릭(처음~끝)으로 고른 뒤, 고른 줄 위에서 오른쪽 클릭하세요.";

        /// <summary>작업을 시작할 수 있는지. 안 되면 이유를 알려 주고 false(조용히 끝나지 않게).</summary>
        bool Ready(out List<App> chosen)
        {
            chosen = new List<App>();
            if (busy) { Info("다른 작업이 진행 중입니다: " + progress.Text + "\r\n끝나거나 [검사 취소]를 누른 뒤 다시 하세요."); return false; }
            chosen = Selected();
            if (chosen.Count == 0) { Info(NoSelection); return false; }
            return true;
        }

        // ── I8 ──────────────────────────────────────────
        /// <summary>한 열이 남는 너비를 채우게 합니다(창 크기를 바꾸면 다시 맞춤). measure: 내용 길이에 맞출 열.</summary>
        internal static void FillColumn(ListView l, int fill, params int[] measure)
        {
            Action fit = () =>
            {
                if (l.Columns.Count <= fill || l.ClientSize.Width <= 0) return;
                float k = Ui.Factor(l.FindForm() ?? (Control)l); int pad = (int)(18 * k);
                foreach (var c in measure)
                {
                    if (c >= l.Columns.Count) continue;
                    int w = TextRenderer.MeasureText(l.Columns[c].Text, l.Font).Width + pad;
                    foreach (ListViewItem it in l.Items.Cast<ListViewItem>().Take(300)) if (c < it.SubItems.Count) w = Math.Max(w, TextRenderer.MeasureText(it.SubItems[c].Text, l.Font).Width + pad);
                    l.Columns[c].Width = Math.Min(w, (int)(320 * k));
                }
                int others = l.Columns.Cast<ColumnHeader>().Where(c => c.Index != fill).Sum(c => c.Width);
                int want = Math.Max((int)(150 * k), l.ClientSize.Width - others - 4);
                if (l.Columns[fill].Width != want) l.Columns[fill].Width = want;
            };
            int last = -1;
            l.Resize += (s, e) => { if (l.ClientSize.Width != last && l.Visible) { last = l.ClientSize.Width; fit(); } };
            l.VisibleChanged += (s, e) => { if (l.Visible) { last = l.ClientSize.Width; fit(); } }; // 숨은 탭에서 채운 뒤 처음 보일 때
            l.Tag = fit; // 목록을 다시 채운 뒤 FitNow(l)로 부름
        }

        internal static void FitNow(ListView l) { var a = l.Tag as Action; if (a != null && l.Visible) a(); }

        // ── I7 ──────────────────────────────────────────
        /// <summary>[PC 정리] 기본값: 정리 추천 항목만 체크, [자세히]에서 뺀 다운로드 파일도 다시 포함.</summary>
        internal void CleanDefaults()
        {
            cChecked.Clear();
            foreach (var c in cats) { foreach (var f in c.Files) f.On = true; Cleaner.Recount(c); }
            FillClean();
            status.Text = "PC 정리: 기본값 — 정리 추천 " + cats.Count(c => c.DefaultOn) + "개만 체크(셰이더·휴지통·다운로드는 해제)";
        }

        /// <summary>[보기 → 화면 설정 기본값]: 정렬·열 너비·색·어두운 화면·숨김 보기·창 크기를 처음 값으로.</summary>
        internal void ResetView(bool ask = true)
        {
            if (ask && !Ask("화면 설정을 처음 값으로 되돌릴까요?\r\n\r\n• 데스크톱 프로그램 목록, 숨김·보호 항목 숨기기\r\n• 이름순 정렬, 열 너비 자동 맞춤\r\n• 색 표시 켜기, 어두운 화면 끄기\r\n• 창 크기·위치 가운데로\r\n\r\n프로그램 목록·백업·정리 결과는 바뀌지 않습니다.")) return;
            showStore = false; showHidden = false; showProtected = false; colors = true; dark = false; keepOld = false; sort = 0; desc = false; userCols = null;
            WindowState = FormWindowState.Normal;
            float k = Ui.Factor(this); Size = new Size((int)(900 * k), (int)(620 * k));
            var wa = Screen.FromControl(this).WorkingArea; Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));
            Save(); Theme(); Render(); FitColumns();
            status.Text = "화면 설정을 처음 값으로 되돌렸습니다.";
            Engine.Log("화면 설정 기본값");
        }

        /// <summary>[시작 프로그램]에서 이번에 바꾼 항목의 원래 상태(켜짐 여부). 키: 위치·이름.</summary>
        readonly Dictionary<string, bool> startupOriginal = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        internal static string StartupId(StartupItem i) { return i.Hive + "|" + i.View + "|" + i.Approved + "|" + i.Name; }

        /// <summary>[이번에 바꾼 것 되돌리기]: 이 창에서 끄거나 켠 항목만 원래대로.</summary>
        internal void StartupUndo()
        {
            if (startupOriginal.Count == 0) return;
            var all = Startup.List(); var fail = new List<string>(); int n = 0;
            foreach (var kv in startupOriginal.ToList())
            {
                var i = all.FirstOrDefault(x => StartupId(x) == kv.Key); if (i == null) continue;
                try { if (i.Enabled != kv.Value) { Startup.SetEnabled(i, kv.Value); n++; } } catch (Exception e) { fail.Add(i.Name + ": " + e.Message); }
            }
            startupOriginal.Clear();
            LoadStartup();
            status.Text = "시작 프로그램: 이번에 바꾼 " + n + "개를 원래대로 되돌렸습니다." + (fail.Count > 0 ? " 실패 " + fail.Count + "개" : "");
            if (fail.Count > 0) Info("되돌리지 못한 항목:\r\n" + string.Join("\r\n", fail));
        }

        // ── 시험용(SelfTest101) ──
        internal List<string> TestReady()
        {
            var said = new List<string>(); var keep = InfoHook; InfoHook = t => said.Add(t);
            try
            {
                List<App> c; bool r1 = Ready(out c); bool was = busy; busy = true; progress.Text = "남은 흔적 검사 중";
                bool r2; try { r2 = Ready(out c); } finally { busy = was; }
                said.Add("결과=" + r1 + "/" + r2);
            }
            finally { InfoHook = keep; }
            return said;
        }

        internal string TestResetView()
        {
            showStore = true; showHidden = true; showProtected = true; colors = false; dark = true; keepOld = true; sort = 2; desc = true; userCols = new[] { 50, 50, 50 };
            ResetView(false);
            return string.Join(",", showStore, showHidden, showProtected, colors, dark, keepOld, sort, desc, userCols == null);
        }

        internal string TestCleanDefaults()
        {
            ShowCleanSample();
            foreach (var c in cats) { cChecked[c.Id] = !c.DefaultOn; foreach (var f in c.Files) f.On = false; Cleaner.Recount(c); }
            CleanDefaults();
            bool checks = cats.All(c => !cChecked.ContainsKey(c.Id)) && cList.Items.Cast<ListViewItem>().All(i => i.Checked == ((CleanCat)i.Tag).DefaultOn);
            bool files = cats.All(c => c.Files.All(f => f.On));
            return checks + "/" + files;
        }

        internal bool TestFill()
        {
            ShowCleanSample(); FitNow(cList);
            int sum = cList.Columns.Cast<ColumnHeader>().Sum(c => c.Width);
            return Math.Abs(cList.ClientSize.Width - sum) <= 8 && cList.Columns[4].Width >= 150;
        }

        // ── I9 ──────────────────────────────────────────
        int rebootShown;
        List<string> rebootPending = new List<string>();

        internal string RebootSuffix() { return rebootPending.Count > 0 ? "  ·  재부팅 대기: 이유 " + rebootPending.Count + "개 [도움말 → 재부팅 안내]" : ""; }

        /// <summary>정리·제거·복원이 끝난 뒤: 새 재부팅 이유가 있으면 창 하나로 모아 묻습니다. 자동 재부팅은 하지 않습니다.</summary>
        internal void OfferReboot(bool always = false)
        {
            List<string> reasons;
            lock (Engine.RebootReasons) reasons = Engine.RebootReasons.ToList();
            if (!always && reasons.Count <= rebootShown) return;
            rebootShown = reasons.Count;
            var all = rebootPending.Concat(reasons).Distinct().ToList();
            if (all.Count == 0) { Info("지금 재부팅이 필요한 작업은 없습니다."); return; }
            bool explorerOnly = Engine.ExplorerRestart && all.All(r => r.StartsWith("오른쪽 클릭 메뉴"));
            using (var d = RebootDialog(all, Engine.ExplorerRestart, explorerOnly, Font, dark))
            {
                var r = d.ShowDialog(this);
                if (r == DialogResult.Yes && Ask("열린 프로그램의 작업을 저장하셨나요?\r\n지금 Windows를 다시 시작합니다."))
                {
                    Engine.SaveReboot(all, Engine.BootTime());
                    Engine.Log("재부팅 실행(사용자 선택)");
                    try { Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Engine.Sys, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); } catch (Exception e) { Info("재부팅 실패: " + e.Message); }
                    return;
                }
                if (r == DialogResult.Retry)
                {
                    RestartExplorer();
                    all = all.Where(x => !x.StartsWith("오른쪽 클릭 메뉴")).ToList(); Engine.ExplorerRestart = false;
                }
                rebootPending = all;
                if (all.Count > 0) Engine.SaveReboot(all, Engine.BootTime()); else Engine.ClearReboot();
                lock (Engine.RebootReasons) { Engine.RebootReasons.Clear(); rebootShown = 0; }
                Render();
            }
        }


        /// <summary>재부팅 권장 창(화면 시험에서도 씀). 결과: Yes 지금 재부팅, Retry 탐색기만, Cancel 나중에.</summary>
        internal static Form RebootDialog(List<string> all, bool explorer, bool explorerOnly, Font font, bool dark)
        {
            var d = new Form { Text = "재부팅 권장", Size = new Size(560, 340), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = font, ShowInTaskbar = false };
            var head = new Label { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 10, 12, 0), Font = new Font(font, FontStyle.Bold),
                Text = explorerOnly ? "탐색기를 다시 시작하면 정리가 완전히 적용됩니다." : "재부팅하면 정리가 완전히 끝납니다." };
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control, TabStop = false,
                Text = "이유:\r\n" + string.Join("\r\n", all.Select(r => "• " + r)) + "\r\n\r\n지금 하지 않아도 됩니다. [나중에]를 누르면 다음에 재부팅할 때 적용되고, 그때까지 상태 줄에 표시됩니다." };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 2, 12, 2) }; pad.Controls.Add(box);
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var later = new Button { Text = "나중에", Width = 90, DialogResult = DialogResult.Cancel };
            var now = new Button { Text = "지금 재부팅", Width = 110, DialogResult = DialogResult.Yes, Visible = !explorerOnly };
            var exp = new Button { Text = "탐색기만 다시 시작", Width = 140, DialogResult = DialogResult.Retry, Visible = explorer };
            flow.Controls.AddRange(new Control[] { later, now, exp });
            d.Controls.Add(pad); d.Controls.Add(head); d.Controls.Add(flow); d.CancelButton = later; d.AcceptButton = later;
            if (dark) { d.BackColor = Color.FromArgb(35, 35, 35); d.ForeColor = Color.Gainsboro; box.BackColor = d.BackColor; box.ForeColor = d.ForeColor; }
            Ui.Fit(d, true);
            return d;
        }

        /// <summary>탐색기(작업 표시줄·바탕 화면)만 다시 시작 — 화면이 잠깐 깜빡입니다.</summary>
        static void RestartExplorer()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("explorer")) using (p) { try { if (p.SessionId == Process.GetCurrentProcess().SessionId) { p.Kill(); p.WaitForExit(5000); } } catch { } }
                System.Threading.Thread.Sleep(800);
                if (Process.GetProcessesByName("explorer").Length == 0) Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                Engine.Log("탐색기 다시 시작");
            }
            catch (Exception e) { Engine.Log("탐색기 다시 시작 실패: " + e.Message); }
        }
    }
}
