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

        static string Label(Verdict v) { return v == Verdict.Safe ? "안전" : v == Verdict.Confirm ? "확인 필요" : "정리 불가"; }

        public ResultForm(App a, Report r, bool after, bool dark)
        {
            app = a; report = r; this.after = after;
            hits = r.Hits.OrderBy(x => x.Verdict).ThenBy(x => x.Kind).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = "잔여물 검사 결과"; Size = new Size(1000, 580); MinimumSize = new Size(640, 400); StartPosition = FormStartPosition.CenterParent;
            head = new Label { Dock = DockStyle.Top, Height = 78, Padding = new Padding(10) };
            list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true; list.ShowItemToolTips = true;
            list.Columns.Add("판정", 95); list.Columns.Add("종류", 110); list.Columns.Add("경로", 430); list.Columns.Add("이유", 330);
            foreach (var h in hits)
            {
                string shown = h.Kind == "레지스트리" || h.Kind == "등록 정보" || h.Kind == "서비스" ? Engine.Native(h.Kind == "서비스" ? Microsoft.Win32.RegistryHive.LocalMachine : h.Hive, h.Path) + (h.View == Microsoft.Win32.RegistryView.Registry32 && h.Kind == "레지스트리" ? " (32비트)" : "") : h.Path;
                var it = new ListViewItem(new[] { Label(h.Verdict), h.Kind, shown, h.Why.Length > 0 ? h.Why : h.Reason }) { Tag = h, ToolTipText = "발견 근거: " + h.Reason + "\r\n판정: " + h.Why + (h.Target.Length > 0 ? "\r\n바로가기 대상: " + h.Target : "") };
                if (h.Verdict == Verdict.Blocked) it.ForeColor = Color.Gray;
                else if (h.Verdict == Verdict.Confirm) it.ForeColor = dark ? Color.Orange : Color.DarkOrange;
                it.Checked = h.Verdict == Verdict.Safe;
                list.Items.Add(it);
            }
            list.ItemCheck += (s, e) => { if (!((Hit)list.Items[e.Index].Tag).Allowed) e.NewValue = CheckState.Unchecked; };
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
            detail.Click += (s, e) => MessageBox.Show(this, string.Join("\r\n", report.Notes), "검사 범위");
            var none = new Button { Text = "전체 해제", Width = 90 };
            none.Click += (s, e) => { foreach (ListViewItem it in list.Items) it.Checked = false; };
            var all = new Button { Text = "전체 선택", Width = 90 };
            all.Click += (s, e) => { foreach (ListViewItem it in list.Items) if (((Hit)it.Tag).Allowed) it.Checked = true; };
            panel.Controls.AddRange(new Control[] { close, del, detail, none, all });
            Controls.Add(list); Controls.Add(head); Controls.Add(panel);
            CancelButton = close;
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            UpdateHead();
        }

        void UpdateHead()
        {
            int safe = hits.Count(x => x.Verdict == Verdict.Safe), confirm = hits.Count(x => x.Verdict == Verdict.Confirm), blocked = hits.Count - safe - confirm;
            int chosen = list.CheckedItems.Count;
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
