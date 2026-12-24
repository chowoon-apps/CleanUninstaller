using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>C1 [PC 정리] 탭 (0.7.0): 항목 체크 목록 + [검사](크기만 셈, 지우지 않음) + [선택 항목 정리] + [자세히].</summary>
    partial class MainForm
    {
        TabPage pageClean;
        ListView cList;
        Label cSummary;
        Button cScan, cClean, cDetail;
        List<CleanCat> cats = Cleaner.Categories();
        HeaderCheck cAll, oAll;
        readonly Dictionary<string, bool> cChecked = new Dictionary<string, bool>();
        bool cFilling, cReady; // cReady: 목록 창이 만들어진 뒤에만 채움(체크 상자 목록을 창 생성 전에 채우면 생성 중 체크 알림 때문에 멈출 수 있음 — 0.6.2 백업 관리 창과 같은 문제)

        void BuildCleanTab()
        {
            pageClean = new TabPage("PC 정리");
            var top = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(6) };
            cScan = new Button { Text = "검사", Width = 90, Height = 30, Left = 6, Top = 6 };
            cClean = new Button { Text = "선택 항목 정리", Width = 120, Height = 30, Left = 102, Top = 6, Enabled = false };
            cDetail = new Button { Text = "자세히", Width = 80, Height = 30, Left = 228, Top = 6, Enabled = false };
            var cDefault = new Button { Text = "기본값", Width = 70, Height = 30, Left = 314, Top = 6 };
            cDefault.Click += (s, e) => CleanDefaults();
            tips.SetToolTip(cDefault, "체크를 처음 상태로: 정리 추천 항목만 체크(셰이더·휴지통·다운로드 해제), [자세히]에서 뺀 파일도 다시 포함");
            cSummary = new Label { Left = 392, Top = 4, Height = 50, Width = 540, Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoEllipsis = true,
                Text = "[검사]를 누르면 정리할 수 있는 크기를 셉니다(아무것도 지우지 않음). 체크한 항목만 [선택 항목 정리]로 정리합니다." };
            top.Controls.AddRange(new Control[] { cScan, cClean, cDetail, cDefault, cSummary });
            top.Resize += (s, e) => cSummary.Width = Math.Max(120, top.ClientSize.Width - cSummary.Left - 6); // 1.0.1: 오른쪽 끝에서 줄바꿈(잘리지 않게)
            cList = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
            cList.Columns.Add("항목", 230); cList.Columns.Add("크기", 90, HorizontalAlignment.Right); cList.Columns.Add("파일", 70, HorizontalAlignment.Right); cList.Columns.Add("정리 방법", 170); cList.Columns.Add("설명", 520);
            cList.HandleCreated += (s, e) => cList.BeginInvoke(new Action(() => { cReady = true; FillClean(); }));
            cList.ItemChecked += (s, e) => { if (cFilling || !cReady) return; var c = (CleanCat)e.Item.Tag; cChecked[c.Id] = e.Item.Checked; CleanStatus(); };
            cList.SelectedIndexChanged += (s, e) => cDetail.Enabled = cList.SelectedItems.Count == 1 && ((CleanCat)cList.SelectedItems[0].Tag).Files.Count > 0;
            cList.DoubleClick += (s, e) => CleanDetail();
            cAll = HeaderCheck.Attach(cList, it => true, null, null); tips.SetToolTip(cAll, "모두 선택 / 모두 해제(휴지통·다운로드 포함)"); // 1.2.2 Q5
            cScan.Click += async (s, e) => await ScanClean();
            cClean.Click += async (s, e) => await CleanSelected();
            cDetail.Click += (s, e) => CleanDetail();
            tips.SetToolTip(cScan, "정리할 수 있는 크기를 셉니다(F5). 아무것도 지우지 않습니다.");
            tips.SetToolTip(cClean, "체크한 항목만 정리합니다. 임시·캐시는 다시 생기는 파일이라 영구 삭제, 다운로드 설치 파일은 휴지통으로 옮깁니다.");
            tips.SetToolTip(cDetail, "고른 항목의 파일 목록을 봅니다. 다운로드 설치 파일은 파일별로 뺄 수 있습니다.");
            pageClean.Controls.Add(cList); pageClean.Controls.Add(top);
            FillColumn(cList, 4, 3); // I8: 설명 열이 남는 너비를 채움, 정리 방법 열은 내용에 맞춤
            FillClean();
        }

        void FillClean()
        {
            if (!cReady) { CleanStatus(); return; }
            cFilling = true;
            try
            {
                cList.BeginUpdate(); cList.Items.Clear();
                bool admin = SelfTest.IsAdmin();
                foreach (var c in cats)
                {
                    bool on; if (!cChecked.TryGetValue(c.Id, out on)) on = c.DefaultOn;
                    string size = !c.Scanned ? "" : FolderAnalysis.Size(c.Bytes), count = !c.Scanned ? "" : c.Count.ToString("N0");
                    string note = c.Note + (c.Admin && !admin ? " (관리자 권한 필요)" : "") + (c.Error.Length > 0 ? " — 오류: " + c.Error : "") + (c.Skips.Count > 0 ? " — " + string.Join(", ", c.Skips) : "");
                    if (c.Id == "downloads" && c.Scanned) { int inst = c.Files.Count(f => f.Note.Length > 0); if (inst > 0) note += " — 설치된 프로그램 것 " + inst + "개"; }
                    var it = new ListViewItem(new[] { c.Title, size, count, c.How, note }) { Tag = c, Checked = on, ToolTipText = note };
                    if (c.Scanned && c.Count == 0 && c.Bytes == 0) it.ForeColor = Color.Gray;
                    cList.Items.Add(it);
                }
            }
            finally { cList.EndUpdate(); cFilling = false; }
            FitNow(cList); cAll.Sync();
            CleanStatus();
        }

        List<CleanCat> CleanChosen() { return cList.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (CleanCat)i.Tag).Where(c => c.Scanned && (c.Count > 0 || c.Bytes > 0)).ToList(); }

        string CleanStatusLine()
        {
            if (!cats.Any(c => c.Scanned)) return "PC 정리: 아직 검사하지 않았습니다. [검사](F5)를 누르세요 — 아무것도 지우지 않습니다.";
            var ch = CleanChosen();
            return "PC 정리: 정리 가능 " + FolderAnalysis.Size(cats.Sum(c => c.Bytes)) + " · 선택 " + ch.Count + "개 항목 " + FolderAnalysis.Size(ch.Sum(c => c.Bytes));
        }

        void CleanStatus()
        {
            if (cClean != null) cClean.Enabled = CleanChosen().Count > 0 && !busy;
            if (cats.Any(c => c.Scanned)) cSummary.Text = CleanStatusLine().Substring("PC 정리: ".Length) + "\r\n체크한 항목만 정리합니다. 임시·캐시는 영구 삭제(다시 생기는 파일), 다운로드 설치 파일은 휴지통으로.";
            if (tabs != null && tabs.SelectedTab == pageClean) status.Text = CleanStatusLine();
        }

        async Task ScanClean()
        {
            if (busy) return;
            var apps = desktop.ToList(); var list = cats;
            try
            {
                await Run("PC 정리 검사", true, (t, p) => { foreach (var c in list) { p.Report(c.Title); Cleaner.Scan(c, apps, t, DateTime.Now); } return true; });
                Engine.Log("PC 정리 검사: " + string.Join(", ", list.Select(c => c.Title + " " + FolderAnalysis.Size(c.Bytes))));
            }
            catch (OperationCanceledException) { Info("검사를 취소했습니다."); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("검사 오류: " + e.Message); }
            FillClean();
        }

        async Task CleanSelected()
        {
            if (busy) return;
            var chosen = CleanChosen(); if (chosen.Count == 0) { Info("정리할 항목을 체크하세요. 먼저 [검사]를 눌러야 합니다."); return; }
            string text = "다음 항목을 정리할까요?\r\n\r\n" + string.Join("\r\n", chosen.Select(c => "• " + c.Title + " — " + FolderAnalysis.Size(c.Bytes) + " (" + c.How + ")")) +
                "\r\n\r\n사용 중인 파일은 건너뜁니다." + (chosen.Any(c => c.ToRecycle) ? " 다운로드 설치 파일은 휴지통에서 되살릴 수 있습니다." : "") + (chosen.Any(c => c.Id == "recycle") ? "\r\n휴지통을 비우면 되살릴 수 없습니다." : "");
            if (!Ask(text)) return;
            try
            {
                var r = await Run("PC 정리", true, (t, p) => Cleaner.Clean(chosen, t, p, DateTime.Now));
                Info("정리 완료: " + r.Done.ToString("N0") + "개, " + FolderAnalysis.Size(r.Bytes) + (r.Recycled > 0 ? " (그중 휴지통으로 " + r.Recycled + "개)" : "") +
                     "\r\n건너뜀: " + r.Skipped.ToString("N0") + "개 (사용 중이거나 그사이 바뀐 파일 — 다음에 다시 정리하면 됨)" + (r.Notes.Count > 0 ? "\r\n" + string.Join("\r\n", r.Notes) : ""));
            }
            catch (OperationCanceledException) { Info("정리를 멈췄습니다. 이미 정리한 파일만 처리되었습니다."); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("정리 오류: " + e.Message); }
            await ScanClean();
        }

        /// <summary>화면 시험(I4)용 보기 자료.</summary>
        internal void ShowCleanSample()
        {
            var sizes = new Dictionary<string, long[]> { { "usertemp", new[] { 1288490188L, 3412 } }, { "wintemp", new[] { 356515840L, 214 } }, { "dumps", new[] { 2254857830L, 7 } }, { "thumbs", new[] { 188743680L, 12 } }, { "browser", new[] { 1610612736L, 5210 } }, { "shader", new[] { 943718400L, 880 } }, { "appcache", new[] { 412090368L, 1630 } }, { "wu", new[] { 2684354560L, 96 } }, { "recycle", new[] { 4831838208L, 23 } }, { "downloads", new[] { 734003200L, 3 } } };
            foreach (var c in cats)
            {
                c.Files.Clear(); c.Scanned = true;
                if (c.Id == "downloads")
                {
                    c.Files.Add(new CleanFile { Path = @"C:\Users\Woon\Downloads\ShareX-18.0.1-setup.exe", Bytes = 9437184, Time = new DateTime(2026, 6, 2), Note = "설치됨: ShareX" });
                    c.Files.Add(new CleanFile { Path = @"C:\Users\Woon\Downloads\VSCodeUserSetup-x64-1.99.0.exe", Bytes = 104857600, Time = new DateTime(2026, 4, 11) });
                    c.Files.Add(new CleanFile { Path = @"C:\Users\Woon\Downloads\OldGame_Installer.msi", Bytes = 619708416, Time = new DateTime(2025, 11, 30) });
                    Cleaner.Recount(c);
                }
                else { c.Bytes = sizes[c.Id][0]; c.Count = (int)sizes[c.Id][1]; c.Skips.Clear(); if (c.Id == "browser") c.Skips.Add("Edge 실행 중 — 건너뜀"); }
            }
            FillClean();
        }

        void CleanDetail()
        {
            if (cList.SelectedItems.Count != 1) return;
            var c = (CleanCat)cList.SelectedItems[0].Tag; if (c.Files.Count == 0) return;
            using (var d = new Form { Text = c.Title + " — 파일 " + c.Files.Count.ToString("N0") + "개", Size = new Size(820, 480), StartPosition = FormStartPosition.CenterParent, Font = Font, MinimizeBox = false })
            {
                var l = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = c.ToRecycle, ShowItemToolTips = true };
                l.Columns.Add("파일", 470); l.Columns.Add("크기", 90, HorizontalAlignment.Right); l.Columns.Add("바뀐 날짜", 100); l.Columns.Add("참고", 130);
                var shown = c.Files.OrderByDescending(f => f.Bytes).Take(3000).ToList();
                l.BeginUpdate();
                foreach (var f in shown) l.Items.Add(new ListViewItem(new[] { f.Path, FolderAnalysis.Size(f.Bytes), f.Time.ToString("yyyy-MM-dd"), f.Note }) { Tag = f, Checked = f.On, ToolTipText = f.Path });
                l.EndUpdate();
                var info = new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 6, 8, 0), AutoEllipsis = true,
                    Text = c.ToRecycle ? "체크를 풀면 그 파일은 정리하지 않습니다. 정리하면 휴지통으로 옮겨져 되살릴 수 있습니다." : "보기 전용입니다(큰 순서, 최대 3,000개). 이 항목은 다시 생기는 파일이라 통째로 정리합니다." };
                var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
                var ok = new Button { Text = "확인", Width = 90, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "취소", Width = 80, DialogResult = DialogResult.Cancel };
                flow.Controls.AddRange(new Control[] { ok, cancel });
                d.Controls.Add(l); d.Controls.Add(info); d.Controls.Add(flow); d.AcceptButton = ok; d.CancelButton = cancel;
                if (dark) { d.BackColor = Color.FromArgb(35, 35, 35); d.ForeColor = Color.Gainsboro; l.BackColor = Color.FromArgb(30, 30, 30); l.ForeColor = Color.Gainsboro; }
                Ui.Fit(d, true);
                if (d.ShowDialog(this) == DialogResult.OK && c.ToRecycle)
                {
                    foreach (ListViewItem it in l.Items) ((CleanFile)it.Tag).On = it.Checked;
                    Cleaner.Recount(c); FillClean();
                }
            }
        }
    }
}
