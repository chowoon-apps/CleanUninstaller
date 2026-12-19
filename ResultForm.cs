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
        bool bulk;

        static string Label(Verdict v) { return v == Verdict.Safe ? "안전" : v == Verdict.Confirm ? "확인 필요" : "정리 불가"; }

        static string PathText(Hit h)
        {
            return h.Kind == "레지스트리" || h.Kind == "등록 정보" || h.Kind == "서비스" ? Engine.Native(h.Kind == "서비스" ? Microsoft.Win32.RegistryHive.LocalMachine : h.Hive, h.Path) + (h.View == Microsoft.Win32.RegistryView.Registry32 && h.Kind == "레지스트리" ? " (32비트)" : "") : h.Path;
        }

        public Tier TierOf(Hit h) { Tier t; return tiers != null && tiers.TryGetValue(h, out t) ? t : (h.Verdict == Verdict.Blocked ? Tier.Blocked : Tier.Judge); }

        public ResultForm(App a, Report r, bool after, bool dark) : this(a, r, after, dark, false, null, null, null, false) { }

        /// <summary>N12 묶음 결과창.</summary>
        public ResultForm(string title, Report r, bool dark, Dictionary<Hit, Tier> tiers, List<string> skipped, bool partial) : this(null, r, false, dark, true, tiers, title, skipped, partial) { }

        ResultForm(App a, Report r, bool after, bool dark, bool batch, Dictionary<Hit, Tier> tiers, string title, List<string> skipped, bool partial)
        {
            app = a; report = r; this.after = after; this.batch = batch; this.tiers = tiers; this.title = title; this.skipped = skipped ?? new List<string>(); this.partial = partial;
            hits = batch
                ? r.Hits.OrderBy(x => TierOf(x)).ThenBy(x => x.Owner == null ? "" : x.Owner.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Kind).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList()
                : r.Hits.OrderBy(x => x.Verdict).ThenBy(x => x.Kind).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = batch ? "여러 흔적 검사 결과" : "잔여물 검사 결과"; Size = new Size(batch ? 1100 : 1000, 600); MinimumSize = new Size(640, 400); StartPosition = FormStartPosition.CenterParent;
            head = new Label { Dock = DockStyle.Top, Height = batch ? 96 : 78, Padding = new Padding(10) };
            list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true; list.ShowItemToolTips = true;
            if (batch)
            {
                list.SmallImageList = Tiers.Images();
                list.Columns.Add("추천", 100); list.Columns.Add("판정", 80); list.Columns.Add("대상 흔적", 150); list.Columns.Add("종류", 90); list.Columns.Add("경로", 380); list.Columns.Add("이유", 300);
            }
            else { list.Columns.Add("판정", 95); list.Columns.Add("종류", 110); list.Columns.Add("경로", 430); list.Columns.Add("이유", 330); }
            foreach (var h in hits)
            {
                string why = h.Why.Length > 0 ? h.Why : h.Reason;
                var tip = "발견 근거: " + h.Reason + "\r\n판정: " + h.Why + (h.Target.Length > 0 ? "\r\n바로가기 대상: " + h.Target : "");
                ListViewItem it;
                if (batch)
                {
                    var t = TierOf(h);
                    it = new ListViewItem(new[] { Tiers.Label(t), Label(h.Verdict), h.Owner == null ? "" : h.Owner.Name, h.Kind, PathText(h), why }) { Tag = h, ToolTipText = "추천: " + Tiers.Label(t) + "\r\n" + tip, ImageIndex = (int)t };
                }
                else it = new ListViewItem(new[] { Label(h.Verdict), h.Kind, PathText(h), why }) { Tag = h, ToolTipText = tip };
                if (h.Verdict == Verdict.Blocked) it.ForeColor = Color.Gray;
                else if (h.Verdict == Verdict.Confirm) it.ForeColor = dark ? Color.Orange : Color.DarkOrange;
                it.Checked = !batch && h.Verdict == Verdict.Safe; // 단일 검사: 안전 항목 미리 체크(기존 동작). 묶음: 처음엔 체크 없음
                list.Items.Add(it);
            }
            list.ItemCheck += (s, e) =>
            {
                var h = (Hit)list.Items[e.Index].Tag;
                if (!h.Allowed) { e.NewValue = CheckState.Unchecked; return; }
                if (batch && !bulk && e.NewValue == CheckState.Checked && e.CurrentValue != CheckState.Checked && TierOf(h) == Tier.Keep)
                    if (MessageBox.Show(this, "유지 권장 항목입니다.\r\n" + h.Path + "\r\n\r\n이유: " + h.Why + "\r\n\r\n게임 저장 파일·보안 모듈 등 다시 필요할 수 있는 항목입니다. 그래도 선택할까요?", "유지 권장", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        e.NewValue = CheckState.Unchecked;
            };
            list.ItemChecked += (s, e) => UpdateHead();

            var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var close = new Button { Text = "닫기", Width = 85, DialogResult = DialogResult.Cancel };
            del = new Button { Text = "선택 항목 정리", Width = 130 };
            del.Click += (s, e) =>
            {
                Chosen = list.CheckedItems.Cast<ListViewItem>().Select(x => (Hit)x.Tag).Where(x => x.Allowed).ToList();
                if (Chosen.Count == 0) { MessageBox.Show(this, "선택한 항목이 없습니다."); return; }
                DialogResult = DialogResult.OK; Close();
            };
            var detail = new Button { Text = "상세 검사 결과", Width = 120 };
            detail.Click += (s, e) => MessageBox.Show(this, string.Join("\r\n", report.Notes.Concat(this.skipped.Select(x => "검사 제외: " + x)).Take(60)), "검사 범위");
            var none = new Button { Text = "전체 해제", Width = 90 };
            none.Click += (s, e) => { foreach (ListViewItem it in list.Items) it.Checked = false; };
            var all = new Button { Text = "전체 선택", Width = 90 };
            all.Click += (s, e) =>
            {
                if (batch && hits.Any(h => h.Allowed && TierOf(h) == Tier.Keep) && MessageBox.Show(this, "유지 권장 항목 " + hits.Count(h => h.Allowed && TierOf(h) == Tier.Keep) + "개도 함께 선택됩니다. 계속할까요?", "전체 선택", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                bulk = true; try { foreach (ListViewItem it in list.Items) if (((Hit)it.Tag).Allowed) it.Checked = true; } finally { bulk = false; }
            };
            panel.Controls.AddRange(new Control[] { close, del, detail, none, all });
            if (batch)
            {
                var rec = new Button { Text = "추천 항목 모두 선택", Width = 150, Image = list.SmallImageList.Images[(int)Tier.Recommend], TextImageRelation = TextImageRelation.ImageBeforeText };
                rec.Click += (s, e) => { foreach (ListViewItem it in list.Items) { var h = (Hit)it.Tag; if (h.Allowed && TierOf(h) == Tier.Recommend) it.Checked = true; } };
                panel.Controls.Add(rec);
            }
            Controls.Add(list); Controls.Add(head); Controls.Add(panel);
            CancelButton = close;
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            UpdateHead();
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
                    "발견 후보 " + hits.Count + "개 (정리 추천 " + rec + " · 유지 권장 " + keep + " · 정리 불가 " + blocked + ") / 조회 오류 " + report.Errors + "개" + (report.Truncated ? " / 일부 미검사" : "") + (skipped.Count > 0 ? " / 검사 제외 " + skipped.Count + "개([상세 검사 결과])" : "") + "\r\n" +
                    "처음엔 아무것도 선택되어 있지 않습니다. 초록(정리 추천)은 [추천 항목 모두 선택]으로 고를 수 있고, 빨강(유지 권장)은 고를 때 한 번 더 묻습니다.\r\n" +
                    "선택 " + chosen + "개" + (keepChosen > 0 ? " (유지 권장 " + keepChosen + "개 포함)" : "") + " — 정리하면 모두 백업 후 옮기며 [도구 → 백업 복원]으로 되돌릴 수 있습니다.";
            }
            else
                head.Text = app.Name + "\r\n" + (after ? "일반 제거 완료 / " : "") + "발견 후보 " + hits.Count + "개 (안전 " + safe + " · 확인 필요 " + confirm + " · 정리 불가 " + blocked + ") / 조회 오류 " + report.Errors + "개" + (report.Truncated ? " / 일부 미검사" : "") + "\r\n" +
                    (hits.Count == 0 ? "검사 범위 내 잔여물 발견 없음. 완전 제거 보장은 아닙니다." :
                     "안전 항목은 미리 선택되어 있습니다. 주황색(확인 필요)은 이유를 보고 직접 선택하세요. 회색은 이유 열을 확인하세요. 선택 " + chosen + "개");
            del.Enabled = chosen > 0;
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
