using System;
using System.Linq;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>
    /// I6 목록 열 너비 자동 맞춤 (0.7.0): 크기·날짜·버전·마지막 실행 열은 내용 길이에 맞추고, 이름 열이 남는 너비를 채웁니다(최소 200px·배율 반영).
    /// 창 크기를 바꾸면 다시 맞춥니다. 사용자가 열 경계를 끌어 바꾸면 그 너비를 기억하고 자동 맞춤을 멈춥니다([보기 → 열 너비 자동 맞춤]으로 되돌림).
    /// </summary>
    partial class MainForm
    {
        int[] userCols; // null이면 자동
        bool fitting, colsReady; int fitClient = -1;

        internal static int[] AutoWidths(int client, int[] contentWidths, int nameMin)
        {
            var w = (int[])contentWidths.Clone();
            int others = w.Skip(1).Sum();
            w[0] = Math.Max(nameMin, client - others - 4);
            return w;
        }

        void FitColumns()
        {
            if (lv.Columns.Count == 0 || fitting) return;
            fitting = true;
            try
            {
                if (userCols != null && userCols.Length == lv.Columns.Count)
                {
                    for (int i = 0; i < userCols.Length; i++) if (lv.Columns[i].Width != userCols[i]) lv.Columns[i].Width = userCols[i];
                    return;
                }
                float k = Ui.Factor(this); int pad = (int)(18 * k);
                var widths = new int[lv.Columns.Count];
                var items = lv.Items.Cast<ListViewItem>().Take(400).ToList();
                for (int i = 1; i < widths.Length; i++)
                {
                    int w = TextRenderer.MeasureText(lv.Columns[i].Text, lv.Font).Width + pad;
                    foreach (var it in items) if (i < it.SubItems.Count && it.SubItems[i].Text.Length > 0) w = Math.Max(w, TextRenderer.MeasureText(it.SubItems[i].Text, lv.Font).Width + pad);
                    widths[i] = Math.Min(w, (int)(260 * k));
                }
                int client = lv.ClientSize.Width; fitClient = client; // 세로 스크롤바를 뺀 너비
                var r = AutoWidths(client, widths, (int)(200 * k));
                for (int i = 0; i < r.Length; i++) if (lv.Columns[i].Width != r[i]) lv.Columns[i].Width = r[i];
            }
            catch { }
            finally { fitting = false; }
        }

        /// <summary>창이 뜬 뒤 연결(시작할 때의 배율 조정이 사용자 변경으로 잡히지 않게).</summary>
        void HookColumns()
        {
            if (colsReady) return; colsReady = true;
            lv.Resize += (s, e) => { if (lv.ClientSize.Width != fitClient && lv.Visible) FitColumns(); }; // 너비가 바뀔 때만(스크롤바 표시 변화로 되풀이되지 않게)
            lv.ColumnWidthChanged += (s, e) =>
            {
                if (fitting) return;
                userCols = lv.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
                Save();
            };
            FitColumns();
        }

        void AutoColumns() { userCols = null; FitColumns(); Save(); }
    }
}
