using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>
    /// 1.2.2 Q5: 목록 머리글 왼쪽의 전체 선택 체크 상자. 모두 해제 ☐ → 누르면 모두 체크 ☑ → 다시 누르면 모두 해제. 일부만 체크면 ■(누르면 모두 체크).
    /// 정리할 수 없는(회색) 항목은 세지도 체크하지도 않습니다.
    /// </summary>
    sealed class HeaderCheck : CheckBox
    {
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }

        readonly ListView list; readonly Func<ListViewItem, bool> can; readonly Func<bool> confirm; readonly Action<bool> bulk; bool working;

        /// <param name="can">체크할 수 있는 줄인지</param>
        /// <param name="confirm">모두 체크하기 전에 물을 것이 있으면(없으면 null). false면 하지 않음</param>
        /// <param name="bulk">한꺼번에 바꾸는 동안 true(줄마다 묻지 않게)</param>
        internal static HeaderCheck Attach(ListView l, Func<ListViewItem, bool> can, Func<bool> confirm, Action<bool> bulk)
        {
            l.Columns[0].Text = "      " + l.Columns[0].Text; // 체크 상자 자리
            var h = new HeaderCheck(l, can, confirm, bulk); l.Controls.Add(h); return h;
        }

        HeaderCheck(ListView l, Func<ListViewItem, bool> can, Func<bool> confirm, Action<bool> bulk)
        {
            list = l; this.can = can; this.confirm = confirm; this.bulk = bulk;
            AutoCheck = false; ThreeState = true; Text = ""; AutoSize = false; TabStop = false; BackColor = Color.White; Size = new Size(15, 15); CheckAlign = ContentAlignment.MiddleCenter; AccessibleName = "전체 선택";
            Click += (s, e) => Toggle();
            l.ColumnClick += (s, e) => { if (e.Column == 0) Toggle(); };
            l.ItemChecked += (s, e) => { if (!working) Sync(); };
            l.HandleCreated += (s, e) => Place(); l.VisibleChanged += (s, e) => { if (l.Visible) { Place(); Sync(); } }; l.Resize += (s, e) => Place();
            if (l.IsHandleCreated) Place();
        }

        /// <summary>머리글 가운데 높이에 놓고, 머리글이 다시 그려져도 덮이지 않게 합니다.</summary>
        void Place()
        {
            if (!list.IsHandleCreated) return;
            var head = SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero); if (head == IntPtr.Zero) return;
            SetWindowLong(head, -16, GetWindowLong(head, -16) | 0x04000000 /*WS_CLIPSIBLINGS*/);
            Rect r; int high = GetWindowRect(head, out r) ? r.B - r.T : 24; float k = Ui.Factor(list); int size = (int)(15 * k);
            Bounds = new Rectangle((int)(5 * k), Math.Max(1, (high - size) / 2), size, size); BringToFront();
        }

        internal static CheckState StateOf(int all, int on) { return all == 0 || on == 0 ? CheckState.Unchecked : on >= all ? CheckState.Checked : CheckState.Indeterminate; }

        /// <summary>목록을 다시 채운 뒤 부름.</summary>
        internal void Sync()
        {
            if (!list.IsHandleCreated) return;
            var items = list.Items.Cast<ListViewItem>().Where(can).ToList();
            Enabled = items.Count > 0; CheckState = StateOf(items.Count, items.Count(i => i.Checked));
        }

        internal void Toggle()
        {
            Sync(); if (!Enabled) return;
            bool on = CheckState != CheckState.Checked;
            if (on && confirm != null && !confirm()) return;
            working = true; if (bulk != null) bulk(true);
            try { foreach (ListViewItem i in list.Items) if (can(i)) i.Checked = on; }
            finally { working = false; if (bulk != null) bulk(false); }
            Sync();
        }
    }
}
