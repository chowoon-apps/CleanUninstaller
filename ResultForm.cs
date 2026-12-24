using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>
    /// 잔여물 검사 결과. 안전 항목은 미리 체크, 확인 필요 항목은 직접 체크, 차단 항목은 회색으로 이유만 표시합니다.
    /// </summary>
    class ResultForm : Form
    {
        public List<Hit> Chosen = new List<Hit>();
        readonly ListView list = new ListView();
        readonly List<Hit> hits;
        readonly Label head;
        readonly Button del;
        readonly App app;
        readonly Report report;
        readonly bool after;
        // N12 묶음 모드: 여러 흔적 검사 결과를 한 창에. 처음엔 아무것도 체크하지 않고, 추천 단계(N14)를 함께 보여 줍니다.
        readonly bool batch;
        readonly Dictionary<Hit, Tier> tiers;
        readonly string title;
        readonly List<string> skipped;
        readonly bool partial;
        Action resetDefault;
        internal void ResetDefault() { if (resetDefault != null) resetDefault(); }
        internal void TestClean() { del.PerformClick(); }
        internal void TestUncheck() { foreach (ListViewItem it in list.Items) it.Checked = false; }
        internal int CheckedCount { get { return list.CheckedItems.Count; } }
        readonly bool tiered; // 추천 단계 표시(묶음 결과창, 0.6.1부터 제거 후 결과창도)
        readonly bool preSafe; // U1 일괄 정밀 제거 결과(묶음): 안전 항목 미리 체크(단일 제거 후 결과창과 같게)
        bool bulk;

        static string Label(Verdict v) { return v == Verdict.Safe ? "안전" : v == Verdict.Confirm ? "확인 필요" : "정리 불가"; }

        static string PathText(Hit h)
        {
            if (Engine.IsRecordKind(h.Kind)) return Engine.RecordText(h); // 1.1.0
            if (Engine.IsInstallKind(h.Kind)) return Engine.InstallText(h); // 1.2.0
            if (h.Kind == "자동 실행 값") return Engine.Native(h.Hive, h.Path) + (h.View == Microsoft.Win32.RegistryView.Registry32 ? " (32비트)" : "") + " [" + h.Target + "]";
            if (h.Kind == "연결 등록") return Engine.Native(h.Hive, h.Path) + (h.View == Microsoft.Win32.RegistryView.Registry32 ? " (32비트)" : "");
            return h.Kind == "레지스트리" || h.Kind == "등록 정보" || h.Kind == "서비스" ? Engine.Native(h.Kind == "서비스" ? Microsoft.Win32.RegistryHive.LocalMachine : h.Hive, h.Path) + (h.View == Microsoft.Win32.RegistryView.Registry32 && h.Kind == "레지스트리" ? " (32비트)" : "") : h.Path;
        }

        public Tier TierOf(Hit h) { Tier t; return tiers != null && tiers.TryGetValue(h, out t) ? t : (h.Verdict == Verdict.Blocked ? Tier.Blocked : Tier.Judge); }

        public ResultForm(App a, Report r, bool after, bool dark) : this(a, r, after, dark, false, null, null, null, false) { }

        /// <summary>T7: 제거 후·흔적 검사 결과창에 추천 단계 표시. "안전" 항목 미리 체크는 그대로.</summary>
        public ResultForm(App a, Report r, bool after, bool dark, Dictionary<Hit, Tier> tiers) : this(a, r, after, dark, false, tiers, null, null, false) { }

        /// <summary>N12 묶음 결과창.</summary>
        public ResultForm(string title, Report r, bool dark, Dictionary<Hit, Tier> tiers, List<string> skipped, bool partial) : this(null, r, false, dark, true, tiers, title, skipped, partial, false) { }

        /// <summary>U1 일괄 정밀 제거 결과창(여러 프로그램 제거 후 남은 흔적을 한 창에, 안전 항목 미리 체크).</summary>
        public ResultForm(string title, Report r, bool dark, Dictionary<Hit, Tier> tiers, List<string> skipped) : this(null, r, true, dark, true, tiers, title, skipped, false, true) { }

        ResultForm(App a, Report r, bool after, bool dark, bool batch, Dictionary<Hit, Tier> tiers, string title, List<string> skipped, bool partial, bool preSafe = false)
        {
            this.preSafe = preSafe; app = a; report = r; this.after = after; this.batch = batch; this.tiers = tiers; this.title = title; this.skipped = skipped ?? new List<string>(); this.partial = partial;
            tiered = batch || tiers != null;
            hits = batch
                ? r.Hits.OrderBy(x => TierOf(x)).ThenBy(x => x.Owner == null ? "" : x.Owner.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Kind).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList()
                : r.Hits.OrderBy(x => x.Verdict).ThenBy(x => x.Kind).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = preSafe ? "일괄 정밀 제거 결과" : batch ? "여러 흔적 검사 결과" : "잔여물 검사 결과"; Size = new Size(batch ? 1100 : 1000, 600); MinimumSize = new Size(640, 400); StartPosition = FormStartPosition.CenterParent;
            head = new Label { Dock = DockStyle.Top, Height = batch ? 96 : 78, Padding = new Padding(10) };
            list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true; list.ShowItemToolTips = true;
            if (batch)
            {
                list.SmallImageList = Tiers.Images();
                list.Columns.Add("추천", 118); list.Columns.Add("판정", 80); list.Columns.Add("대상 흔적", 150); list.Columns.Add("종류", 90); list.Columns.Add("경로", 380); list.Columns.Add("이유", 300);
            }
            else if (tiered)
            {
                list.SmallImageList = Tiers.Images();
                list.Columns.Add("추천", 118); list.Columns.Add("판정", 80); list.Columns.Add("종류", 100); list.Columns.Add("경로", 400); list.Columns.Add("이유", 300);
            }
            else { list.Columns.Add("판정", 95); list.Columns.Add("종류", 110); list.Columns.Add("경로", 430); list.Columns.Add("이유", 330); }
            foreach (var h in hits)
            {
                string why = (h.Loss > 0 ? "⚠ 지우면: " + h.LossText + " · " : "") + (h.Why.Length > 0 ? h.Why : h.Reason); // 1.1.0 R7
                var tip = PathText(h) + "\r\n" + (h.Loss > 0 ? "⚠ 지우면: " + h.LossText + "\r\n" : "") + "발견 근거: " + h.Reason + (h.Src.Length > 0 ? " (" + h.Src + ")" : "") + "\r\n판정: " + h.Why + (h.Target.Length > 0 ? "\r\n바로가기 대상: " + h.Target : "");
                ListViewItem it;
                if (batch)
                {
                    var t = TierOf(h);
                    it = new ListViewItem(new[] { Tiers.Label(t) + (h.Loss == 2 ? " ⚠" : ""), Label(h.Verdict), h.Owner == null ? "" : h.Owner.Name, h.Kind, PathText(h), why }) { Tag = h, ToolTipText = "추천: " + Tiers.Label(t) + "\r\n" + tip, ImageIndex = (int)t };
                }
                else if (tiered)
                {
                    var t = TierOf(h);
                    it = new ListViewItem(new[] { Tiers.Label(t) + (h.Loss == 2 ? " ⚠" : ""), Label(h.Verdict), h.Kind, PathText(h), why }) { Tag = h, ToolTipText = "추천: " + Tiers.Label(t) + "\r\n" + tip, ImageIndex = (int)t };
                }
                else it = new ListViewItem(new[] { Label(h.Verdict), h.Kind, PathText(h), why }) { Tag = h, ToolTipText = tip };
                if (h.Verdict == Verdict.Blocked) it.ForeColor = Color.Gray;
                else if (h.Verdict == Verdict.Confirm) it.ForeColor = dark ? Color.Orange : Color.DarkOrange;
                it.Checked = h.Allowed && (tiered ? TierOf(h) == Tier.Recommend : h.Verdict == Verdict.Safe); // 1.1.0: 정리 추천(초록)은 모두 미리 체크 — 목표 "처음처럼 완전히 깨끗하게"
                list.Items.Add(it);
            }
            list.ItemCheck += (s, e) =>
            {
                var h = (Hit)list.Items[e.Index].Tag;
                if (!h.Allowed) { e.NewValue = CheckState.Unchecked; return; }
                if (tiered && !bulk && e.NewValue == CheckState.Checked && e.CurrentValue != CheckState.Checked && TierOf(h) == Tier.Keep)
                    if (MessageBox.Show(this, "유지 권장 항목입니다.\r\n" + h.Path + "\r\n\r\n이유: " + h.Why + "\r\n\r\n게임 저장 파일처럼 다시 필요할 수 있는 항목입니다. 그래도 선택할까요?", "유지 권장", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        e.NewValue = CheckState.Unchecked;
            };
            list.ItemChecked += (s, e) => UpdateHead();

            var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink }; // 창이 좁으면 버튼이 두 줄로 내려가도 보이게
            var close = new Button { Text = "닫기", Width = 85, DialogResult = DialogResult.Cancel };
            del = new Button { Text = "선택 항목 정리", Width = 130 };
            del.Click += (s, e) =>
            {
                Chosen = list.CheckedItems.Cast<ListViewItem>().Select(x => (Hit)x.Tag).Where(x => x.Allowed).ToList();
                if (Chosen.Count == 0) { MessageBox.Show(this, "선택한 항목이 없습니다."); return; }
                DialogResult = DialogResult.OK; Close();
            };
            // 1.2.2 Q7: 평소 쓸 일이 없는 검사 범위는 오른쪽 클릭 메뉴로
            var menu = new ContextMenuStrip(); menu.Items.Add("검사 범위 보기", null, (s, e) => MessageBox.Show(this, string.Join("\r\n", this.skipped.Select(x => "검사 제외: " + x).Concat(report.Notes).Take(60)), "검사 범위")); list.ContextMenuStrip = menu;
            // 1.2.2 Q5: 머리글 체크 상자로 전체 선택·해제
            headCheck = HeaderCheck.Attach(list, it => ((Hit)it.Tag).Allowed, () =>
            {
                int keeps = tiered ? hits.Count(h => h.Allowed && TierOf(h) == Tier.Keep) : 0;
                return keeps == 0 || MessageBox.Show(this, "유지 권장 항목 " + keeps + "개도 함께 선택됩니다. 계속할까요?", "전체 선택", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }, x => bulk = x);
            var initial = new HashSet<Hit>(list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (Hit)i.Tag));
            var def = new Button { Text = "기본값", Width = 80 };
            resetDefault = () => { bulk = true; try { foreach (ListViewItem it in list.Items) it.Checked = initial.Contains((Hit)it.Tag); } finally { bulk = false; } };
            def.Click += (s, e) => resetDefault();
            panel.Controls.AddRange(new Control[] { close, del, def });
            if (tiered)
            {
                var rec = new Button { Text = "추천 항목 모두 선택", Width = 150, Image = list.SmallImageList.Images[(int)Tier.Recommend], TextImageRelation = TextImageRelation.ImageBeforeText };
                rec.Click += (s, e) => { foreach (ListViewItem it in list.Items) { var h = (Hit)it.Tag; if (h.Allowed && TierOf(h) == Tier.Recommend) it.Checked = true; } };
                panel.Controls.Add(rec);
            }
            Controls.Add(list); Controls.Add(head); Controls.Add(panel);
            CancelButton = close;
            var tips = new ToolTip();
            tips.SetToolTip(del, "체크한 항목을 백업한 뒤 정리합니다. [도구 → 백업 관리]에서 되돌릴 수 있습니다.");
            tips.SetToolTip(headCheck, "모두 선택 / 모두 해제(회색 '정리 불가'는 제외)");
            tips.SetToolTip(def, "체크를 처음 상태(창이 열렸을 때)로 되돌립니다.");
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            UpdateHead();
            Ui.Fit(this, true);
            // 1.2.2 Q6: 경로·이유 열이 창 너비를 나눠 채움(가로 스크롤 없음), 긴 경로는 가운데를 줄여 끝(파일·값 이름)이 보이게
            pathCol = batch ? 4 : tiered ? 3 : 2;
            Shown += (s, e) => { FitCols(); headCheck.Sync(); }; list.Resize += (s, e) => { if (list.ClientSize.Width != lastWidth) FitCols(); };
            list.ColumnWidthChanged += (s, e) => { if (!fitting && e.ColumnIndex == pathCol) ShortenPaths(); };
        }

        HeaderCheck headCheck; internal HeaderCheck HeadCheck { get { return headCheck; } }
        int pathCol, lastWidth = -1; bool fitting;
        internal bool ColumnsFit { get { return list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width; } }

        void FitCols()
        {
            if (!list.IsHandleCreated || list.ClientSize.Width <= 0) return;
            fitting = true;
            try
            {
                lastWidth = list.ClientSize.Width; int why = list.Columns.Count - 1;
                int rest = lastWidth - 2 - list.Columns.Cast<ColumnHeader>().Where(c => c.Index != pathCol && c.Index != why).Sum(c => c.Width);
                int path = Math.Max(120, rest / 2); list.Columns[pathCol].Width = path; list.Columns[why].Width = Math.Max(120, rest - path);
            }
            finally { fitting = false; }
            ShortenPaths();
        }

        void ShortenPaths()
        {
            int width = list.Columns[pathCol].Width - (int)(14 * Ui.Factor(this));
            foreach (ListViewItem it in list.Items) { var t = Shorten(PathText((Hit)it.Tag), x => TextRenderer.MeasureText(x, list.Font).Width <= width); if (it.SubItems[pathCol].Text != t) it.SubItems[pathCol].Text = t; }
        }

        /// <summary>앞 12글자쯤과 끝부분을 남기고 가운데를 …로.</summary>
        internal static string Shorten(string text, Func<string, bool> fits)
        {
            if (text.Length < 20 || fits(text)) return text;
            string head = text.Substring(0, 8) + "…"; int lo = 6, hi = text.Length - 9;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (fits(head + text.Substring(text.Length - mid))) lo = mid; else hi = mid - 1; }
            return head + text.Substring(text.Length - lo);
        }

        void UpdateHead()
        {
            int safe = hits.Count(x => x.Verdict == Verdict.Safe), confirm = hits.Count(x => x.Verdict == Verdict.Confirm), blocked = hits.Count - safe - confirm;
            int chosen = list.CheckedItems.Count;
            if (batch)
            {
                int rec = hits.Count(x => x.Allowed && TierOf(x) == Tier.Recommend), keep = hits.Count(x => x.Allowed && TierOf(x) == Tier.Keep);
                int keepChosen = list.CheckedItems.Cast<ListViewItem>().Count(x => TierOf((Hit)x.Tag) == Tier.Keep);
                head.Text = title + (partial ? " — 검사를 취소해서 일부만 검사함" : "") + "\r\n" +
                    "발견 후보 " + hits.Count + "개 (정리 추천 " + rec + " · 유지 권장 " + keep + " · 정리 불가 " + blocked + ") / 조회 오류 " + report.Errors + "개" + (report.Truncated ? " / ⚠ 검사 한도에 걸려 일부 미검사" : "") + (skipped.Count > 0 ? " / 검사 제외 " + skipped.Count + "개(오른쪽 클릭 → [검사 범위 보기])" : "") + "\r\n" +
                    "초록(정리 추천)은 미리 선택되어 있습니다. ⚠는 지우면 잃는 것이 있는 항목(이유 열 참고), 노랑(직접 판단)은 직접 고르세요." + (keep > 0 ? " 빨강(유지 권장)은 고를 때 한 번 더 묻습니다." : "") + "\r\n" +
                    "선택 " + chosen + "개" + (keepChosen > 0 ? " (유지 권장 " + keepChosen + "개 포함)" : "") + " — 정리하면 모두 백업 후 옮기며 [도구 → 백업 관리]으로 되돌릴 수 있습니다.";
            }
            else
                head.Text = app.Name + "\r\n" + (after ? "제거 완료 / " : "") + "발견 후보 " + hits.Count + "개 (안전 " + safe + " · 확인 필요 " + confirm + " · 정리 불가 " + blocked + ") / 조회 오류 " + report.Errors + "개" + (report.Truncated ? " / ⚠ 검사 한도에 걸려 일부 미검사" : "") + "\r\n" +
                    (hits.Count == 0 ? "검사 범위 내 잔여물 발견 없음. 완전 제거 보장은 아닙니다." :
                     (tiered ? "초록(정리 추천)은 미리 선택되어 있습니다. ⚠는 지우면 잃는 것이 있는 항목(이유 열 참고), 노랑(직접 판단)은 이유를 보고 직접 고르세요. 회색은 정리 불가입니다." : "안전 항목은 미리 선택되어 있습니다. 주황색(확인 필요)은 이유를 보고 직접 선택하세요. 회색은 이유 열을 확인하세요.") + " 선택 " + chosen + "개");
            del.Enabled = chosen > 0;
        }
    }

    /// <summary>
    /// I1 화면 배율 대응. 프로그램이 Windows에 "배율을 직접 처리함"을 알리면(Program.Main) 글자는 배율에 맞춰 선명하게 커지고,
    /// 픽셀로 정한 크기(버튼·패널 높이·열 너비)는 여기서 같은 비율로 키웁니다. 배율 100%에서는 아무것도 바꾸지 않습니다.
    /// </summary>
    static class Ui
    {
        internal static float Factor(Control c)
        {
            try { using (var g = c.CreateGraphics()) return g.DpiX / 96f; } catch { return 1f; }
        }

        /// <summary>폼 안의 컨트롤 크기·위치와 목록 열 너비를 배율만큼 키웁니다. scaleSize면 창 크기도 키웁니다(저장된 창 위치를 쓰는 메인 창은 false).</summary>
        internal static void Fit(Form f, bool scaleSize, float factor = 0)
        {
            if (factor <= 0) factor = Factor(f);
            if (factor < 1.05f) return;
            f.AutoScaleMode = AutoScaleMode.None;
            var k = new SizeF(factor, factor);
            foreach (Control c in f.Controls) c.Scale(k);
            Columns(f, factor);
            if (!f.MinimumSize.IsEmpty) f.MinimumSize = new Size((int)(f.MinimumSize.Width * factor), (int)(f.MinimumSize.Height * factor));
            if (scaleSize) f.ClientSize = new Size((int)(f.ClientSize.Width * factor), (int)(f.ClientSize.Height * factor));
        }

        static void Columns(Control c, float k)
        {
            var lv = c as ListView;
            if (lv != null) foreach (ColumnHeader h in lv.Columns) h.Width = (int)(h.Width * k);
            foreach (Control ch in c.Controls) Columns(ch, k);
        }

        /// <summary>창 안에 다 보이지 않는(잘리거나 밖으로 나간) 버튼 이름. 화면 시험(I4)에서 0개여야 합니다.</summary>
        internal static List<string> Clipped(Form f)
        {
            var r = new List<string>();
            Action<Control> walk = null;
            walk = c =>
            {
                foreach (Control ch in c.Controls)
                {
                    if (!ch.Visible) continue;
                    if (ch is Button)
                    {
                        var b = f.RectangleToClient(ch.RectangleToScreen(ch.ClientRectangle));
                        var p = ch.Parent == f ? f.ClientRectangle : f.RectangleToClient(ch.Parent.RectangleToScreen(ch.Parent.ClientRectangle));
                        if (!f.ClientRectangle.Contains(b) || !p.Contains(b)) r.Add(ch.Text);
                    }
                    walk(ch);
                }
            };
            walk(f);
            return r;
        }

        /// <summary>시험 서버 화면 확인(I4)용: 배율 150% 화면을 흉내 냅니다(글자도 함께 키움). 사용자 화면에서는 쓰지 않습니다.</summary>
        internal static void Emulate(Form f, float factor)
        {
            f.AutoScaleMode = AutoScaleMode.None;
            f.Font = new Font(f.Font.FontFamily, f.Font.SizeInPoints * factor);
            Fit(f, true, factor);
        }
    }

    /// <summary>
    /// N4 [도구 → 백업 관리]: 정리할 때 만든 백업 목록(날짜·항목 수·크기·복원 상태), 복원, 오래된 백업 영구 삭제.
    /// 자동 삭제는 없습니다(상주 없음). 영구 삭제는 항상 확인창을 거칩니다.
    /// </summary>
    class BackupForm : Form
    {
        public string RestoreManifest;
        readonly ListView list = new ListView();
        readonly Label head = new Label();
        public const int OldDays = 30;

        public BackupForm(bool dark)
        {
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = "백업 관리"; Size = new Size(900, 480); MinimumSize = new Size(600, 320); StartPosition = FormStartPosition.CenterParent;
            head.Dock = DockStyle.Top; head.Height = 58; head.Padding = new Padding(10);
            list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = false; list.ShowItemToolTips = true;
            list.Columns.Add("날짜", 140); list.Columns.Add("항목", 60, HorizontalAlignment.Right); list.Columns.Add("크기", 90, HorizontalAlignment.Right); list.Columns.Add("상태", 90); list.Columns.Add("정리한 항목 (첫 번째)", 460);
            list.ItemChecked += (s, e) => { if (!loading) UpdateHead(); };
            list.DoubleClick += (s, e) => DoRestore();

            var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink }; // 창이 좁으면 버튼이 두 줄로 내려가도 보이게
            var close = new Button { Text = "닫기", Width = 80, DialogResult = DialogResult.Cancel };
            var del = new Button { Text = "체크한 백업 영구 삭제", Width = 160 };
            var old = new Button { Text = "오래된 백업 체크(" + OldDays + "일+)", Width = 160 };
            var open = new Button { Text = "폴더 열기", Width = 90 };
            var restore = new Button { Text = "복원", Width = 80 };
            var other = new Button { Text = "다른 백업 파일 열기…", Width = 150 };
            close.Click += (s, e) => Close();
            restore.Click += (s, e) => DoRestore();
            open.Click += (s, e) => { var b = Current(); try { System.Diagnostics.Process.Start("explorer.exe", "\"" + (b == null ? Engine.BackupRoot : b.Dir) + "\""); } catch { } };
            old.Click += (s, e) => { foreach (ListViewItem it in list.Items) it.Checked = ((Engine.BackupInfo)it.Tag).Date < DateTime.Now.AddDays(-OldDays); };
            del.Click += (s, e) => DoDelete();
            other.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { InitialDirectory = Engine.BackupRoot, Filter = "백업 기록|manifest.json" })
                    if (d.ShowDialog(this) == DialogResult.OK) { RestoreManifest = d.FileName; DialogResult = DialogResult.OK; Close(); }
            };
            panel.Controls.AddRange(new Control[] { close, del, old, open, restore, other });
            var tips = new ToolTip();
            tips.SetToolTip(restore, "고른 백업을 원래 위치로 되돌립니다(원래 위치가 비어 있는 항목만). 줄을 두 번 눌러도 됩니다.");
            tips.SetToolTip(del, "체크한 백업을 영구히 지웁니다. 지운 백업은 복원할 수 없습니다.");
            tips.SetToolTip(old, OldDays + "일이 넘은 백업을 체크합니다(지우지는 않음).");
            Controls.Add(list); Controls.Add(head); Controls.Add(panel);
            CancelButton = close;
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            UpdateHead();
            Ui.Fit(this, true);
            // 목록은 창이 만들어진 뒤 채웁니다(체크 상자 목록을 창 생성 전에 채우면 생성 중 체크 알림이 항목마다 반복됨).
            Shown += (s, e) => LoadList();
        }

        bool loading;

        Engine.BackupInfo Current() { return list.SelectedItems.Count == 1 ? (Engine.BackupInfo)list.SelectedItems[0].Tag : null; }

        internal void LoadList()
        {
            loading = true; list.BeginUpdate(); list.Items.Clear();
            foreach (var b in Engine.Backups())
            {
                var it = new ListViewItem(new[] { b.Date.ToString("yyyy-MM-dd HH:mm"), b.Count.ToString(), FolderAnalysis.Size(b.Bytes), b.State, b.First }) { Tag = b, ToolTipText = b.Dir };
                if (b.Restored == b.Count && b.Count > 0) it.ForeColor = Color.Gray;
                list.Items.Add(it);
            }
            list.EndUpdate(); loading = false;
            UpdateHead();
        }

        void UpdateHead()
        {
            var all = list.Items.Cast<ListViewItem>().Select(x => (Engine.BackupInfo)x.Tag).ToList();
            var chk = list.CheckedItems.Cast<ListViewItem>().Select(x => (Engine.BackupInfo)x.Tag).ToList();
            var olds = all.Where(b => b.Date < DateTime.Now.AddDays(-OldDays)).ToList();
            head.Text = "백업 " + all.Count + "개 · 합계 " + FolderAnalysis.Size(all.Sum(b => b.Bytes)) + " · " + OldDays + "일 넘은 백업 " + olds.Count + "개(" + FolderAnalysis.Size(olds.Sum(b => b.Bytes)) + ")\r\n" +
                "정리한 파일은 지우지 않고 이 백업으로 옮겨 둡니다. 되돌릴 일이 없으면 오래된 백업을 영구 삭제해 공간을 확보하세요." + (chk.Count > 0 ? "  체크 " + chk.Count + "개(" + FolderAnalysis.Size(chk.Sum(b => b.Bytes)) + ")" : "");
        }

        void DoRestore()
        {
            var b = Current();
            if (b == null) { MessageBox.Show(this, "복원할 백업 한 줄을 고르세요."); return; }
            if (b.Count > 0 && b.Restored == b.Count) { MessageBox.Show(this, "이 백업은 이미 모두 복원했습니다."); return; }
            RestoreManifest = b.Manifest; DialogResult = DialogResult.OK; Close();
        }

        void DoDelete()
        {
            var chk = list.CheckedItems.Cast<ListViewItem>().Select(x => (Engine.BackupInfo)x.Tag).ToList();
            if (chk.Count == 0) { MessageBox.Show(this, "영구 삭제할 백업을 체크하세요. [오래된 백업 체크]로 한 번에 고를 수 있습니다."); return; }
            int notRestored = chk.Count(b => b.Restored < b.Count);
            if (MessageBox.Show(this, "백업 " + chk.Count + "개(" + FolderAnalysis.Size(chk.Sum(b => b.Bytes)) + ")를 영구 삭제할까요?\r\n" +
                (notRestored > 0 ? "그중 " + notRestored + "개는 아직 복원하지 않은 백업입니다. 삭제하면 그 안의 파일·설정은 되돌릴 수 없습니다.\r\n" : "모두 이미 복원한 백업입니다.\r\n") +
                "이 작업은 되돌릴 수 없습니다.", "백업 영구 삭제", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int ok = 0; var fails = new List<string>();
            Cursor = Cursors.WaitCursor;
            try { foreach (var b in chk) try { Engine.DeleteBackup(b.Dir); ok++; } catch (Exception ex) { fails.Add(b.Dir + " — " + ex.Message); } }
            finally { Cursor = Cursors.Default; }
            LoadList();
            MessageBox.Show(this, "영구 삭제 " + ok + "개" + (fails.Count > 0 ? " / 실패 " + fails.Count + "개\r\n" + string.Join("\r\n", fails.Take(5)) : ""));
        }
    }
}

namespace CleanUninstaller
{
    /// <summary>버전 문자열을 숫자 단위로 비교합니다. "10.0" &gt; "9.5", "1.2.10" &gt; "1.2.9"</summary>
    sealed class VersionComparer : System.Collections.Generic.IComparer<string>
    {
        public static readonly VersionComparer Instance = new VersionComparer();
        public int Compare(string x, string y)
        {
            var a = System.Text.RegularExpressions.Regex.Matches(x ?? "", @"\d+|[^\d.\s]+");
            var b = System.Text.RegularExpressions.Regex.Matches(y ?? "", @"\d+|[^\d.\s]+");
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                string p = a[i].Value, q = b[i].Value; int c;
                bool pn = char.IsDigit(p[0]), qn = char.IsDigit(q[0]);
                if (pn && qn) { p = p.TrimStart('0'); q = q.TrimStart('0'); c = p.Length != q.Length ? p.Length.CompareTo(q.Length) : string.CompareOrdinal(p, q); }
                else if (pn != qn) c = pn ? 1 : -1;
                else c = string.Compare(p, q, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return a.Count.CompareTo(b.Count);
        }
    }
}
