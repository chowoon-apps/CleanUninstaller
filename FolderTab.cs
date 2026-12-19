using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>[폴더 분석] 탭 (FolderAudit 1.0 통합). 조회 전용 — 이 화면에는 지우는 버튼이 없습니다.
    /// 정리는 항목을 오른쪽 클릭 → [흔적 검사로 확인]을 거쳐 기존 판정 엔진(안전/확인 필요/정리 불가)에서만 합니다.</summary>
    partial class MainForm
    {
        TabControl tabs; TabPage pagePrograms, pageFolders;
        FolderReport folderRep;
        ListView fTop, fSub, fLarge, fCache, fErrors, fOrphan;
        List<Orphans.Item> orphans = new List<Orphans.Item>();
        Label fSummary; Button fStart, fSave;

        /// <summary>정렬용 값(문자열·숫자)을 Tag에 넣고 열 머리글 클릭으로 정렬합니다.</summary>
        sealed class Sorter : IComparer
        {
            public int Col; public bool Desc;
            public int Compare(object x, object y)
            {
                var a = ((ListViewItem)x).Tag as object[]; var b = ((ListViewItem)y).Tag as object[];
                if (a == null || b == null || Col >= a.Length) return 0;
                int c = a[Col] is long ? ((long)a[Col]).CompareTo((long)b[Col]) : a[Col] is DateTime ? ((DateTime)a[Col]).CompareTo((DateTime)b[Col]) : string.Compare(Convert.ToString(a[Col]), Convert.ToString(b[Col]), StringComparison.CurrentCultureIgnoreCase);
                return Desc ? -c : c;
            }
        }

        static ListView MakeList(params object[] cols)
        {
            var l = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, ShowItemToolTips = true };
            for (int i = 0; i < cols.Length; i += 2) l.Columns.Add((string)cols[i], (int)cols[i + 1], i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right);
            var s = new Sorter(); l.ListViewItemSorter = s;
            l.Resize += (o, e) => FitFirstColumn(l);
            l.ColumnClick += (o, e) => { if (s.Col == e.Column) s.Desc = !s.Desc; else { s.Col = e.Column; s.Desc = e.Column > 0; } l.Sort(); };
            return l;
        }

        /// <summary>첫 번째(경로) 열을 남는 너비에 맞춰 가로 스크롤이 생기지 않게 합니다.</summary>
        static void FitFirstColumn(ListView l)
        {
            if (l.Columns.Count == 0) return;
            int others = 0; for (int i = 1; i < l.Columns.Count; i++) others += l.Columns[i].Width;
            l.Columns[0].Width = Math.Max(220, l.ClientSize.Width - others - 4);
        }

        static ListViewItem StatItem(FolderStat s, bool withRoot)
        {
            string date = s.LastChange == DateTime.MinValue ? "" : s.LastChange.ToString("yyyy-MM-dd");
            var cells = new List<string> { s.Path, s.Skipped ? "건너뜀" : FolderAnalysis.Size(s.Bytes), s.Skipped ? "" : FolderAnalysis.Size(s.Stored), s.Files.ToString("N0"), s.Dirs.ToString("N0"), date };
            var keys = new List<object> { s.Path, s.Bytes, s.Stored, s.Files, s.Dirs, s.Modified };
            if (withRoot) { cells.Add(s.Root); keys.Add(s.Root); }
            var it = new ListViewItem(cells.ToArray()) { Tag = keys.ToArray(), ToolTipText = s.Skipped ? "연결 경로(재분석 지점)라 건너뛰었습니다." : (s.Unknown > 0 ? "디스크 저장 크기를 확인하지 못한 파일 " + s.Unknown.ToString("N0") + "개는 저장 크기 합계에서 빠졌습니다." : "") };
            if (s.Skipped) it.ForeColor = Color.Gray;
            return it;
        }

        void BuildTabs()
        {
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            tabs = new TabControl { Dock = DockStyle.Fill };
            pagePrograms = new TabPage("프로그램"); pageFolders = new TabPage("폴더 분석");
            lv.Dock = DockStyle.Fill; pagePrograms.Controls.Add(lv);

            var top = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(6) };
            fStart = new Button { Text = "분석 시작", Width = 100, Height = 30, Left = 6, Top = 6 };
            fSave = new Button { Text = "보고서 저장(TXT)", Width = 130, Height = 30, Left = 112, Top = 6, Enabled = false };
            fSummary = new Label { Left = 250, Top = 4, Height = 50, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, AutoEllipsis = true };
            fSummary.Width = 600;
            fSummary.Text = "AppData·ProgramData·Program Files의 폴더별 용량, 큰 파일, 캐시 후보를 조사합니다. 조회 전용 — 아무것도 지우지 않습니다.\r\n정리가 필요하면 항목을 오른쪽 클릭 → [흔적 검사로 확인]으로 판정을 받으세요.";
            top.Controls.AddRange(new Control[] { fStart, fSave, fSummary });
            top.Resize += (s, e) => fSummary.Width = Math.Max(100, top.ClientSize.Width - fSummary.Left - 6);
            fStart.Click += async (s, e) => await AnalyzeFolders();
            fSave.Click += (s, e) => SaveFolderReport();

            fTop = MakeList("최상위 항목", 380, "실제 크기", 85, "디스크 저장(추정)", 115, "파일 수", 70, "하위 폴더", 70, "마지막 변경", 80, "검사 위치", 150);
            fSub = MakeList("2단계 폴더 (위에서 고른 항목 안)", 380, "실제 크기", 90, "디스크 저장(추정)", 120, "파일 수", 80, "하위 폴더", 75, "마지막 변경", 85);
            fLarge = MakeList("큰 파일 (50MB 이상, 최대 200개)", 520, "실제 크기", 90, "디스크 저장(추정)", 120, "수정 날짜", 85);
            fCache = MakeList("캐시·임시·로그 후보 (이름 기준 참고용 — 삭제 승인 아님)", 520, "실제 크기", 90, "디스크 저장(추정)", 120, "파일 수", 80, "하위 폴더", 75, "마지막 변경", 85);
            fErrors = MakeList("검사 오류 (접근 권한 등, 최대 100개 예시)", 900);
            fOrphan = MakeList("주인 없는 흔적 — 지금 설치된 프로그램과 연결되지 않는 폴더 (오른쪽 클릭 → 흔적 검사로 확인)", 400, "실제 크기", 85, "마지막 변경", 80, "판정", 75, "이유", 330);
            fTop.SelectedIndexChanged += (s, e) => ShowSubs();

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 230 };
            split.Panel1.Controls.Add(fTop); split.Panel2.Controls.Add(fSub);
            var inner = new TabControl { Dock = DockStyle.Fill };
            foreach (var p in new[] { Tuple.Create("폴더별 용량", (Control)split), Tuple.Create("큰 파일", (Control)fLarge), Tuple.Create("캐시·임시·로그 후보", (Control)fCache), Tuple.Create("주인 없는 흔적", (Control)fOrphan), Tuple.Create("검사 오류", (Control)fErrors) })
            { var tp = new TabPage(p.Item1); tp.Controls.Add(p.Item2); inner.TabPages.Add(tp); }
            pageFolders.Controls.Add(inner); pageFolders.Controls.Add(top);

            foreach (var l in new[] { fTop, fSub, fCache, fLarge, fOrphan }) l.ContextMenuStrip = FolderMenu(l);
            tabs.TabPages.Add(pagePrograms); tabs.TabPages.Add(pageFolders);
            tabs.SelectedIndexChanged += (s, e) =>
            {
                bool programs = tabs.SelectedTab == pagePrograms;
                search.Visible = programs;
                if (search.Parent != null) search.Parent.Height = programs ? 80 : 80 - search.Height;
                if (programs) Render(); else status.Text = folderRep == null ? "폴더 분석: 아직 분석하지 않았습니다. [분석 시작]을 누르세요." : FolderStatusLine();
            };
        }

        ContextMenuStrip FolderMenu(ListView l)
        {
            var m = new ContextMenuStrip();
            Func<string> path = () => l.SelectedItems.Count == 1 ? l.SelectedItems[0].Text : null;
            var open = new ToolStripMenuItem("탐색기에서 열기", null, (s, e) => OpenInExplorer(path()));
            var copy = new ToolStripMenuItem("경로 복사", null, (s, e) => { var p = path(); if (p != null) try { Clipboard.SetText(p); } catch { } });
            var trace = new ToolStripMenuItem("흔적 검사로 확인 (정리 판정)", null, async (s, e) => await TraceFromFolder(path()));
            m.Items.Add(open); m.Items.Add(copy);
            if (l != fLarge) { m.Items.Add(new ToolStripSeparator()); m.Items.Add(trace); }
            m.Opening += (s, e) => { var p = path(); e.Cancel = p == null || busy; trace.Enabled = p != null && Directory.Exists(p); };
            return m;
        }

        void OpenInExplorer(string p)
        {
            if (p == null) return;
            try
            {
                if (Directory.Exists(p)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + p + "\"") { UseShellExecute = true });
                else if (File.Exists(p)) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + p + "\"") { UseShellExecute = true });
                else Info("경로가 없습니다. 분석 뒤에 바뀌었을 수 있습니다.");
            }
            catch (Exception e) { Info("열기 실패: " + e.Message); }
        }

        /// <summary>분석 결과의 폴더를 기존 판정 엔진(수동 흔적 검사)으로 넘깁니다. 폴더 이름을 제품명, 상위 폴더 이름을 제작사로 미리 채웁니다.</summary>
        async Task TraceFromFolder(string p)
        {
            if (p == null || busy) return;
            if (!Directory.Exists(p)) { Info("폴더가 없습니다. 다시 분석해 주세요."); return; }
            string name = Path.GetFileName(p), parent = Path.GetDirectoryName(p);
            bool parentIsRoot = FolderAnalysis.DefaultRoots().Any(r => string.Equals(Engine.Canon(parent), r, StringComparison.OrdinalIgnoreCase));
            if (Engine.Norm(name).Length < 5) { Info("폴더 이름이 너무 짧아(5글자 미만) 이름 기준 흔적 검사를 할 수 없습니다.\r\n잘못 지울 위험이 있어 정리 대상에서 제외합니다."); return; }
            await Manual(name, parentIsRoot ? "" : Path.GetFileName(parent), p);
            if (folderRep != null) fSummary.Text = FolderSummary() + "\r\n정리한 항목이 있으면 [분석 시작]을 다시 눌러야 결과에 반영됩니다.";
        }

        string FolderSummary()
        {
            var r = folderRep;
            return (r.Cancelled ? "분석 취소됨(일부 결과)" : "분석 완료") + " · " + r.Start.ToString("HH:mm") + " · " + Math.Max(1, (int)(r.End - r.Start).TotalSeconds) + "초 · 실제 " + FolderAnalysis.Size(r.TotalBytes) + " / 디스크 저장(추정) " + FolderAnalysis.Size(r.TotalStored) + "\r\n" +
                "큰 파일 " + r.Large.Count + "개 · 캐시 후보 " + r.Cache.Count + "개 · 주인 없는 흔적 " + orphans.Count(x => x.Verdict != Verdict.Blocked) + "개(정리 불가 " + orphans.Count(x => x.Verdict == Verdict.Blocked) + "개 별도) · 오류 " + r.Errors.ToString("N0") + "건 · 연결 경로 건너뜀 " + r.Skipped.ToString("N0") + "건" +
                (r.StoredApi ? "" : "\r\n디스크 저장 크기를 확인할 수 없어 실제 크기만 참고하세요.");
        }

        string FolderStatusLine()
        {
            var r = folderRep;
            return "폴더 분석 " + r.Start.ToString("MM-dd HH:mm") + " · 검사 위치 " + r.Roots.Count(x => !x.Unavailable) + "곳 · 파일 " + r.Roots.Sum(x => x.Total.Files).ToString("N0") + "개 · 실제 " + FolderAnalysis.Size(r.TotalBytes);
        }

        async Task AnalyzeFolders()
        {
            if (busy) return;
            var apps = desktop.ToList();
            try
            {
                folderRep = await Run("폴더 분석", true, (t, p) =>
                {
                    var rep = FolderAnalysis.Analyze(t, p);
                    p.Report("주인 없는 흔적 판별 중");
                    var owners = apps.ToList();
                    try { p.Report("스토어 앱 목록 확인 중"); owners.AddRange(Engine.Store()); } catch (Exception ex) { Engine.Log("주인 없는 흔적: 스토어 앱 목록 실패 " + ex.Message); }
                    try { orphans = rep.Cancelled ? new List<Orphans.Item>() : Orphans.Find(rep, owners, t); }
                    catch (OperationCanceledException) { orphans = new List<Orphans.Item>(); }
                    return rep;
                });
            }
            catch (Exception e) { Engine.Log("폴더 분석 오류: " + e); Info("폴더 분석 오류: " + e.Message); return; }
            var r = folderRep;
            foreach (var l in new[] { fTop, fSub, fLarge, fCache, fErrors, fOrphan }) { l.BeginUpdate(); l.Items.Clear(); }
            foreach (var o in orphans)
            {
                var it = new ListViewItem(new[] { o.Stat.Path, FolderAnalysis.Size(o.Stat.Bytes), o.Stat.LastChange == DateTime.MinValue ? "" : o.Stat.LastChange.ToString("yyyy-MM-dd"), o.Verdict == Verdict.Blocked ? "정리 불가" : "확인 필요", o.Why })
                { Tag = new object[] { o.Stat.Path, o.Stat.Bytes, o.Stat.LastChange, (o.Verdict == Verdict.Blocked ? "1" : "0") + (long.MaxValue - o.Stat.Bytes).ToString("D19"), o.Why }, ToolTipText = o.Why };
                it.ForeColor = o.Verdict == Verdict.Blocked ? Color.Gray : (dark ? Color.Orange : Color.DarkOrange);
                fOrphan.Items.Add(it);
            }
            var os = (Sorter)fOrphan.ListViewItemSorter; os.Col = 3; os.Desc = false; // 확인 필요 먼저, 그 안에서 큰 순서
            foreach (var root in r.Roots) foreach (var i in root.Items) fTop.Items.Add(StatItem(i, true));
            foreach (var root in r.Roots.Where(x => x.Unavailable)) fErrors.Items.Add(new ListViewItem(root.Path + " :: " + root.Note) { Tag = new object[] { root.Path } });
            foreach (var f in r.Large) fLarge.Items.Add(new ListViewItem(new[] { f.Path, FolderAnalysis.Size(f.Bytes), FolderAnalysis.Size(f.Stored), f.Modified.ToString("yyyy-MM-dd") }) { Tag = new object[] { f.Path, f.Bytes, f.Stored, f.Modified } });
            foreach (var c in r.Cache) fCache.Items.Add(StatItem(c, false));
            foreach (var e in r.Examples) fErrors.Items.Add(new ListViewItem(e) { Tag = new object[] { e } });
            var s = (Sorter)fTop.ListViewItemSorter; s.Col = 2; s.Desc = true;
            foreach (var l in new[] { fTop, fSub, fLarge, fCache, fErrors }) { l.Sort(); FitFirstColumn(l); l.EndUpdate(); }
            fOrphan.Sort(); FitFirstColumn(fOrphan); fOrphan.EndUpdate();
            if (tabs.SelectedTab == pageFolders) status.Text = FolderStatusLine();
            fSave.Enabled = true;
            fSummary.Text = FolderSummary();
            Engine.Log("폴더 분석: 실제 " + FolderAnalysis.Size(r.TotalBytes) + ", 오류 " + r.Errors + (r.Cancelled ? ", 취소" : ""));
        }

        void ShowSubs()
        {
            fSub.BeginUpdate(); fSub.Items.Clear();
            if (folderRep != null && fTop.SelectedItems.Count == 1)
            {
                string p = fTop.SelectedItems[0].Text;
                var stat = folderRep.Roots.SelectMany(x => x.Items).FirstOrDefault(x => x.Path == p);
                if (stat != null) foreach (var s in stat.Subs) fSub.Items.Add(StatItem(s, false));
                var so = (Sorter)fSub.ListViewItemSorter; so.Col = 2; so.Desc = true; fSub.Sort();
            }
            fSub.EndUpdate();
        }

        void SaveFolderReport()
        {
            if (folderRep == null || busy) return;
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                using (var d = new FolderBrowserDialog { Description = "보고서를 저장할 폴더를 고르세요. 같은 이름이 있으면 덮어쓰지 않고 (2), (3)…을 붙입니다.", SelectedPath = folder })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    folder = d.SelectedPath;
                }
                var apps = desktop.ToList();
                string path = FolderAnalysis.SaveReport(folderRep, apps, folder, orphans);
                Engine.Log("폴더 분석 보고서 저장: " + path);
                if (MessageBox.Show(this, "보고서를 저장했습니다.\r\n" + path + "\r\n\r\n파일 이름·경로·설치 프로그램 정보가 들어 있으니 공유 전에 확인하세요.\r\n지금 열까요?", "보고서 저장", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception e) { Info("보고서 저장 실패: " + e.Message); }
        }

        /// <summary>[도구 → 바탕 화면에 바로가기 만들기]: 지금 실행 중인 CleanUninstaller.exe를 가리키는 바로가기를 만듭니다.</summary>
        void CreateDesktopShortcut()
        {
            try
            {
                string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CleanUninstaller.lnk");
                if (File.Exists(lnk) && !Ask("바탕 화면에 CleanUninstaller 바로가기가 이미 있습니다. 지금 위치로 다시 만들까요?")) return;
                var type = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(type);
                object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Action<string, object> set = (n, v) => link.GetType().InvokeMember(n, BindingFlags.SetProperty, null, link, new[] { v });
                set("TargetPath", AppInfo.Exe); set("WorkingDirectory", AppInfo.Dir); set("IconLocation", AppInfo.Exe + ",0"); set("Description", "CleanUninstaller — 프로그램 제거·잔여물 정리");
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                Engine.Log("바탕 화면 바로가기 생성: " + lnk);
                Info("바탕 화면에 바로가기를 만들었습니다.\r\n대상: " + AppInfo.Exe + "\r\n\r\nCleanUninstaller.exe를 다른 폴더로 옮기면 이 메뉴로 다시 만들어 주세요.");
            }
            catch (Exception e) { Info("바로가기 만들기 실패: " + e.Message); }
        }

        void ThemeFolders()
        {
            if (fTop == null) return;
            foreach (var l in new[] { fTop, fSub, fLarge, fCache, fErrors, fOrphan }) { l.BackColor = lv.BackColor; l.ForeColor = lv.ForeColor; }
            fSummary.ForeColor = ForeColor;
        }
    }
}
