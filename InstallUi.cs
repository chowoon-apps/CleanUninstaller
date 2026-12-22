using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>R1·R2 화면: [도구 → 기록하면서 설치], [도구 → 설치 기록 관리].</summary>
    partial class MainForm
    {
        async Task RecordInstall()
        {
            if (busy) return;
            string file;
            using (var d = new OpenFileDialog { Title = "기록하면서 설치할 설치 파일 고르기", Filter = "설치 파일 (*.exe;*.msi)|*.exe;*.msi", CheckFileExists = true }) { if (d.ShowDialog(this) != DialogResult.OK) return; file = d.FileName; }
            if (!Ask("[기록하면서 설치] " + Path.GetFileName(file) + "\r\n\r\n1) 지금 상태(파일 목록·레지스트리)를 기록합니다(보통 1분 안팎).\r\n2) 설치 프로그램을 실행합니다. 평소처럼 설치하세요.\r\n3) 설치가 끝나면 무엇이 새로 생기고 바뀌었는지 저장합니다.\r\n\r\n나중에 이 프로그램을 [정밀 제거]하면 기록을 보고 설치 전 상태로 되돌립니다.\r\n정확한 기록을 위해 설치하는 동안 다른 프로그램은 설치하지 마세요.\r\n믿을 수 있는 곳에서 받은 설치 파일인가요? 계속할까요?")) return;
            InstallSnapshot snap = null; InstallRecord rec = null;
            try
            {
                snap = await Run("설치 전 상태 기록", true, (t, p) => InstallSnapshot.Take(p, t));
                bool stop = false; var s0 = snap; int code = 0;
                var job = Task.Run(() => Engine.RunInstaller(file, "", () => stop, s0.Images));
                using (var w = WaitForm(Path.GetFileName(file), Font, dark))
                {
                    var timer = new System.Windows.Forms.Timer { Interval = 300 };
                    timer.Tick += (s, e) => { if (job.IsCompleted) { timer.Stop(); w.DialogResult = DialogResult.OK; w.Close(); } };
                    w.Shown += (s, e) => timer.Start();
                    w.ShowDialog(this); timer.Dispose(); stop = true;
                }
                progress.Text = "설치 마무리 확인 중..."; code = await job;
                rec = await Run("설치 뒤 비교", true, (t, p) => s0.Compare(file, p, t));
                if (rec.Items.Count == 0) { Info("새로 생기거나 바뀐 것이 없습니다(설치를 취소했거나 이미 설치된 프로그램). 기록을 저장하지 않았습니다."); return; }
                Engine.SaveInstall(rec);
                await Reload();
                int sure = rec.Items.Count(i => i.Sure);
                Info("설치 기록을 저장했습니다: " + rec.Name + "\r\n\r\n" + Summary(rec) + "\r\n\r\n이 프로그램 것으로 확인됨 " + sure + "개 · 불확실(나중에 직접 판단) " + (rec.Items.Count - sure) + "개" + (code != 0 && code != 3010 ? "\r\n설치 종료 코드 " + code + " — 설치가 중간에 끝났을 수 있습니다." : "") + (code == 3010 ? "\r\n설치 프로그램이 재부팅이 필요하다고 알렸습니다." : "") +
                     (rec.Apps.Count == 0 ? "\r\n프로그램 목록에 등록하지 않는 프로그램입니다. 지울 때는 [도구 → 설치 기록 관리]를 쓰세요." : "\r\n목록에 [기록]으로 표시됩니다. 지울 때 [정밀 제거]를 쓰세요."));
            }
            catch (OperationCanceledException) { Info("기록을 취소했습니다." + (snap != null ? " 설치된 프로그램은 그대로이고, 기록만 저장하지 않았습니다." : "")); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("기록하면서 설치 오류: " + e.Message); }
            finally { if (snap != null) { var s1 = snap; await Task.Run(() => s1.Dispose()); } progress.Text = ""; }
        }

        internal static string Summary(InstallRecord r)
        {
            var names = new[] { "폴더", "파일", "바로가기", Engine.InstallKey, Engine.InstallValue, Engine.InstallRevert, "서비스", Engine.SysFile };
            var show = new[] { "새 폴더", "새 파일", "바로가기", "레지스트리 키", "레지스트리 값", "바뀐 값(되돌릴 수 있음)", "서비스", "Windows 폴더의 새 파일" };
            return string.Join(" · ", names.Select((n, i) => Tuple.Create(show[i], r.Items.Count(x => x.Kind == n))).Where(x => x.Item2 > 0).Select(x => x.Item1 + " " + x.Item2 + "개"));
        }

        internal static Form WaitForm(string name, Font font, bool dark)
        {
            var d = new Form { Text = "기록하면서 설치", Size = new Size(500, 210), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ControlBox = false, Font = font, ShowInTaskbar = false };
            var label = new Label { Dock = DockStyle.Fill, Padding = new Padding(14, 14, 14, 0), Text = name + "\r\n\r\n설치 프로그램에서 평소처럼 설치하세요.\r\n설치 창이 모두 닫히면 자동으로 다음 단계로 넘어갑니다.\r\n설치 뒤 프로그램이 바로 실행되어 넘어가지 않으면 [설치 끝남]을 누르세요." };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            flow.Controls.Add(new Button { Text = "설치 끝남", Width = 110, DialogResult = DialogResult.OK });
            d.Controls.Add(label); d.Controls.Add(flow);
            if (dark) { d.BackColor = Color.FromArgb(35, 35, 35); d.ForeColor = Color.Gainsboro; }
            Ui.Fit(d, true); return d;
        }

        async Task ManageInstalls()
        {
            while (true)
            {
                InstallRecord pick; bool scan;
                using (var f = new InstallsForm(Engine.InstallRecords(), dark)) { f.ShowDialog(this); pick = f.Pick; scan = f.Scan; }
                if (pick == null) return;
                if (!scan)
                {
                    if (Ask("설치 기록을 지울까요?\r\n" + pick.Name + "\r\n\r\n프로그램은 그대로입니다. 다만 나중에 제거할 때 설치 전 상태로 되돌리는 근거가 없어지고, 이름·경로로만 찾게 됩니다.")) Engine.DeleteInstall(pick);
                    Render(); continue;
                }
                var a = Engine.AppFromRecord(pick);
                if (Engine.Present(a)) { Info("아직 설치되어 있습니다. [프로그램] 목록에서 [정밀 제거]를 하세요.\r\n" + a.Name); continue; }
                await Inspect(a, false, false); return;
            }
        }

        /// <summary>흔적을 모두 정리했으면 설치 기록도 필요 없으니 지웁니다(다시 설치할 때 옛 기록을 쓰지 않게).</summary>
        static void DropInstall(App a, Report last)
        {
            try { if (last != null && !last.Hits.Any(h => h.Reason == Engine.InstallReason && h.Allowed) && !Engine.Present(a)) foreach (var r in Engine.InstallsFor(a)) Engine.DeleteInstall(r); } catch { }
        }
    }

    /// <summary>[도구 → 설치 기록 관리] 창.</summary>
    class InstallsForm : Form
    {
        internal InstallRecord Pick; internal bool Scan;
        public InstallsForm(List<InstallRecord> records, bool dark)
        {
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = "설치 기록 관리"; Size = new Size(820, 420); MinimumSize = new Size(560, 300); StartPosition = FormStartPosition.CenterParent; Font = new Font("Segoe UI", 9);
            var head = new Label { Dock = DockStyle.Top, Height = 48, Padding = new Padding(10, 8, 10, 0), Text = "[기록하면서 설치]로 남긴 기록입니다. 설치되어 있는 프로그램은 목록에서 [정밀 제거]를 하면 기록을 자동으로 씁니다.\r\n다른 방법으로 이미 지웠거나 목록에 없는 프로그램은 여기서 [남은 흔적 검사]를 누르세요." };
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
            list.Columns.Add("프로그램", 240); list.Columns.Add("설치한 날", 120); list.Columns.Add("상태", 100); list.Columns.Add("기록 내용", 320);
            foreach (var r in records)
            {
                bool here; try { here = Engine.Present(Engine.AppFromRecord(r)); } catch { here = false; }
                list.Items.Add(new ListViewItem(new[] { r.Name, r.Date.ToString("yyyy-MM-dd HH:mm"), here ? "설치됨" : r.Apps.Count == 0 ? "목록에 없음" : "지워짐", MainForm.Summary(r) }) { Tag = r });
            }
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var close = new Button { Text = "닫기", Width = 90, DialogResult = DialogResult.Cancel };
            var del = new Button { Text = "기록 지우기", Width = 100, Enabled = false }; var scan = new Button { Text = "남은 흔적 검사", Width = 120, Enabled = false };
            Action<bool> choose = s => { if (list.SelectedItems.Count == 0) return; Pick = (InstallRecord)list.SelectedItems[0].Tag; Scan = s; DialogResult = DialogResult.OK; Close(); };
            del.Click += (s, e) => choose(false); scan.Click += (s, e) => choose(true);
            list.SelectedIndexChanged += (s, e) => { del.Enabled = scan.Enabled = list.SelectedItems.Count > 0; };
            flow.Controls.AddRange(new Control[] { close, del, scan });
            Controls.Add(list); Controls.Add(head); Controls.Add(flow); CancelButton = close;
            MainForm.FillColumn(list, 3, 0);
            Shown += (s, e) => MainForm.FitNow(list);
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            Ui.Fit(this, true);
        }
    }
}
