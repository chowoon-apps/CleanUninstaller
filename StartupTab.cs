using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>C3 [시작 프로그램] 탭 (0.8.0): 끄기·켜기(지우지 않음) + 끊어진 항목(N2) 백업 후 정리. 체크 상자 대신 버튼으로 바꿉니다(실수로 바뀌지 않게).</summary>
    partial class MainForm
    {
        TabPage pageStartup;
        ListView sList;
        Label sSummary;
        Button sOff, sOn, sBroken, sOpen, sUndo;
        List<StartupItem> startupItems = new List<StartupItem>();

        void BuildStartupTab()
        {
            pageStartup = new TabPage("시작 프로그램");
            var top = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(6) };
            var refresh = new Button { Text = "새로 고침", Width = 90, Height = 30, Left = 6, Top = 6 };
            sOff = new Button { Text = "끄기", Width = 70, Height = 30, Left = 102, Top = 6, Enabled = false };
            sOn = new Button { Text = "켜기", Width = 70, Height = 30, Left = 178, Top = 6, Enabled = false };
            sBroken = new Button { Text = "끊어진 항목 정리", Width = 130, Height = 30, Left = 254, Top = 6, Enabled = false };
            sOpen = new Button { Text = "파일 위치", Width = 80, Height = 30, Left = 390, Top = 6, Enabled = false };
            sUndo = new Button { Text = "되돌리기", Width = 80, Height = 30, Left = 476, Top = 6, Enabled = false };
            sUndo.Click += (s, e) => StartupUndo();
            tips.SetToolTip(sUndo, "이번에 이 창에서 끄거나 켠 항목만 원래대로 되돌립니다(시작 프로그램에는 정해진 기본값이 없음).");
            sSummary = new Label { Left = 562, Top = 4, Height = 50, Width = 300, Anchor = AnchorStyles.Left | AnchorStyles.Top, AutoEllipsis = true,
                Text = "Windows가 켜질 때 함께 실행되는 프로그램입니다. [끄기]는 지우지 않고 실행만 막습니다(작업 관리자와 같은 방식, [켜기]로 되돌림)." };
            top.Controls.AddRange(new Control[] { refresh, sOff, sOn, sBroken, sOpen, sUndo, sSummary });
            top.Resize += (s, e) => sSummary.Width = Math.Max(120, top.ClientSize.Width - sSummary.Left - 6);
            sList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowItemToolTips = true };
            sList.Columns.Add("이름", 220); sList.Columns.Add("상태", 80); sList.Columns.Add("실행 파일", 360); sList.Columns.Add("위치", 200);
            sList.SelectedIndexChanged += (s, e) => StartupButtons();
            refresh.Click += (s, e) => LoadStartup();
            sOff.Click += (s, e) => ToggleStartup(false);
            sOn.Click += (s, e) => ToggleStartup(true);
            sBroken.Click += async (s, e) => await CleanBrokenStartup();
            sOpen.Click += (s, e) => { var i = StartupSelected().FirstOrDefault(); if (i == null) return; var p = i.Lnk.Length > 0 && !i.Missing ? i.Target : i.Target; try { if (File.Exists(p)) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + p + "\""); else if (i.Lnk.Length > 0) System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + i.Lnk + "\""); } catch { } };
            tips.SetToolTip(sOff, "고른 항목이 Windows 시작 때 실행되지 않게 합니다(항목은 지우지 않음).");
            tips.SetToolTip(sOn, "꺼 둔 항목을 다시 켭니다.");
            tips.SetToolTip(sBroken, "실행 파일이 없어진 항목만 백업한 뒤 정리합니다. [도구 → 백업 관리]에서 되돌릴 수 있습니다.");
            pageStartup.Controls.Add(sList); pageStartup.Controls.Add(top);
            FillColumn(sList, 2, 1); // I8
        }

        List<StartupItem> StartupSelected() { return sList.SelectedItems.Cast<ListViewItem>().Select(i => (StartupItem)i.Tag).ToList(); }

        void StartupButtons()
        {
            var sel = StartupSelected();
            sOff.Enabled = sel.Any(i => i.Enabled && !i.Missing); sOn.Enabled = sel.Any(i => !i.Enabled);
            sOpen.Enabled = sel.Count == 1;
            sBroken.Enabled = startupItems.Any(i => i.Missing);
            sUndo.Enabled = startupOriginal.Count > 0;
        }

        string StartupStatusLine()
        {
            if (startupItems.Count == 0) return "시작 프로그램: 목록을 읽으려면 [새로 고침](F5)을 누르세요.";
            return "시작 프로그램 " + startupItems.Count + "개 · 켜짐 " + startupItems.Count(i => i.Enabled && !i.Missing) + " · 꺼짐 " + startupItems.Count(i => !i.Enabled) + " · 끊어짐(실행 파일 없음) " + startupItems.Count(i => i.Missing);
        }

        internal void LoadStartup(List<StartupItem> items = null)
        {
            try { startupItems = items ?? Startup.List(); } catch (Exception e) { Engine.Log(e.ToString()); startupItems = new List<StartupItem>(); }
            sList.BeginUpdate(); sList.Items.Clear();
            foreach (var i in startupItems.OrderBy(x => x.Missing ? 0 : 1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                string state = i.Missing ? "끊어짐" : i.Enabled ? "켜짐" : "꺼짐";
                var it = new ListViewItem(new[] { i.Name, state, i.Target.Length > 0 ? i.Target : i.Command, i.Where }) { Tag = i, ToolTipText = i.Command };
                if (i.Missing) it.ForeColor = Color.DarkOrange; else if (!i.Enabled) it.ForeColor = Color.Gray;
                sList.Items.Add(it);
            }
            sList.EndUpdate(); FitNow(sList);
            StartupButtons();
            if (tabs != null && tabs.SelectedTab == pageStartup) status.Text = StartupStatusLine();
        }

        void ToggleStartup(bool on)
        {
            var sel = StartupSelected().Where(i => i.Enabled != on && !i.Missing).ToList();
            if (sel.Count == 0) return;
            var fail = new List<string>();
            foreach (var i in sel) try { if (!startupOriginal.ContainsKey(StartupId(i))) startupOriginal[StartupId(i)] = i.Enabled; Startup.SetEnabled(i, on); } catch (Exception e) { fail.Add(i.Name + ": " + (e is UnauthorizedAccessException ? "관리자 권한 필요" : e.Message)); }
            if (fail.Count > 0) Info("바꾸지 못한 항목:\r\n" + string.Join("\r\n", fail));
            LoadStartup();
        }

        async Task CleanBrokenStartup()
        {
            if (busy) return;
            var broken = startupItems.Where(i => i.Missing).ToList(); if (broken.Count == 0) return;
            if (!Ask("실행 파일이 없어진 시작 프로그램 " + broken.Count + "개를 백업한 뒤 정리할까요?\r\n\r\n" + string.Join("\r\n", broken.Take(15).Select(i => "• " + i.Name + " — " + i.Target)) + "\r\n\r\n[도구 → 백업 관리]에서 되돌릴 수 있습니다.")) return;
            var owner = new App { Name = "끊어진 시작 프로그램", Manual = true };
            var hits = broken.Select(i => Startup.ToHit(i, owner)).ToList();
            try
            {
                var result = await Run("끊어진 시작 프로그램 정리", false, (t, p) => Engine.Cleanup(hits, Engine.Desktop(t), p));
                Info(result);
            }
            catch (Exception e) { Engine.Log(e.ToString()); Info("정리 오류: " + e.Message); }
            LoadStartup();
            OfferReboot();
        }
    }
}
