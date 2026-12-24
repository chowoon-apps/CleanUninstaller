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
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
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
            l.ItemChecked += (s, e) => { if (!working) Sync(); };
            l.HandleCreated += (s, e) => { hook.AssignHandle(l.Handle); Place(); }; l.HandleDestroyed += (s, e) => hook.ReleaseHandle(); l.VisibleChanged += (s, e) => { if (l.Visible) { Place(); Sync(); } }; l.Resize += (s, e) => Place();
            hook = new Hook(this);
            if (l.IsHandleCreated) { hook.AssignHandle(l.Handle); Place(); }
        }

        /// <summary>목록을 스크롤하면 머리글과 함께 움직이도록 자리를 다시 맞춥니다.</summary>
        sealed class Hook : NativeWindow
        {
            readonly HeaderCheck box; internal Hook(HeaderCheck b) { box = b; }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == 0x0F /*WM_PAINT*/ || m.Msg == 0x114 || m.Msg == 0x115 || m.Msg == 0x20A) box.Place();
            }
        }
        readonly Hook hook;

        /// <summary>머리글 가운데 높이에 놓고, 머리글이 다시 그려져도 덮이지 않게 합니다.</summary>
        void Place()
        {
            if (!list.IsHandleCreated) return;
            var head = SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero); if (head == IntPtr.Zero) return;
            SetWindowLong(head, -16, GetWindowLong(head, -16) | 0x04000000 /*WS_CLIPSIBLINGS*/);
            Rect r; if (!GetWindowRect(head, out r) || r.B <= r.T) return;
            float k = Ui.Factor(list); int size = (int)(15 * k); var at = list.PointToClient(new Point(r.L, r.T));
            var want = new Rectangle(at.X + (int)(5 * k), at.Y + Math.Max(1, (r.B - r.T - size) / 2), size, size);
            if (Bounds != want) Bounds = want;
            // BringToFront()는 목록 안의 유일한 컨트롤이면 아무 일도 하지 않아 머리글 뒤에 가려짐 → Windows에 직접 맨 앞으로 요청
            if (IsHandleCreated && GetWindow(Handle, 3 /*바로 앞 창*/) != IntPtr.Zero) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x13 /*크기·위치·활성 그대로*/);
        }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern void mouse_event(int flags, int x, int y, int data, IntPtr extra);

        /// <summary>시험용: 실제 화면에서 체크 상자가 맨 위에 있고 그려져 있는지. 문제가 없으면 빈 글자.</summary>
        internal string TestOnScreen()
        {
            var c = PointToScreen(new Point(Width / 2, Height / 2));
            var top = WindowFromPoint(c);
            if (top != Handle) { var name = new System.Text.StringBuilder(100); GetClassName(top, name, 100); return "다른 창에 가려짐: " + name + " " + Bounds + " 화면 " + c; }
            using (var b = new Bitmap(Width, Height))
            {
                using (var g = Graphics.FromImage(b)) g.CopyFromScreen(PointToScreen(Point.Empty), Point.Empty, b.Size);
                int dark = 0; for (int x = 0; x < b.Width; x++) for (int y = 0; y < b.Height; y++) if (b.GetPixel(x, y).GetBrightness() < 0.75f) dark++;
                return dark < 10 ? "그려지지 않음(점 " + dark + "개)" : "";
            }
        }

        /// <summary>시험용: 진짜 마우스로 누름.</summary>
        internal void TestMouse()
        {
            Cursor.Position = PointToScreen(new Point(Width / 2, Height / 2)); Application.DoEvents();
            mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero);
            for (int i = 0; i < 6; i++) { System.Threading.Thread.Sleep(50); Application.DoEvents(); }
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
