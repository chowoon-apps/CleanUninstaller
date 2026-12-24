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
        TabControl tabs; TabPage pagePrograms, pageFolders, pageOrphans;
        FolderReport folderRep;
        ListView fTop, fSub, fLarge, fCache, fErrors, fOrphan;
        List<Orphans.Item> orphans = new List<Orphans.Item>();
        readonly HashSet<Orphans.Item> cleanedGhosts = new HashSet<Orphans.Item>();
        List<Orphans.Excluded> orphanExcluded = new List<Orphans.Excluded>();
        Label fSummary, fOrphanInfo; Button fStart, fSave; FlowLayoutPanel fOrphanBar;
        bool orphanBulk;
        const int MaxBatch = 50;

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
            fOrphan = MakeList("남은 흔적 — 이미 지운 프로그램이 남긴 폴더(지금 설치된 프로그램과 연결 안 됨)", 300, "추천", 75, "원래 프로그램(추정)", 110, "실제 크기", 75, "마지막 변경", 80, "판정", 70, "이유", 220);
            foreach (int i in new[] { 1, 2, 5, 6 }) fOrphan.Columns[i].TextAlign = HorizontalAlignment.Left;
            fOrphan.CheckBoxes = true; fOrphan.SmallImageList = Tiers.Images();
            FillColumn(fOrphan, 0, 1, 2); // I8: 경로 열이 남는 너비를 채움(창 크기를 바꿔도), 원래 프로그램 열은 내용에 맞춤
            fOrphan.ItemCheck += (s, e) =>
            {
                var o = OrphanOf(fOrphan.Items[e.Index]);
                if (o == null) return;
                if (o.Tier == Tier.Blocked) { e.NewValue = CheckState.Unchecked; return; }
                if (!orphanBulk && e.NewValue == CheckState.Checked && e.CurrentValue != CheckState.Checked && o.Tier == Tier.Keep)
                    if (MessageBox.Show(this, "유지 권장 항목입니다.\r\n" + o.Stat.Path + "\r\n\r\n이유: " + o.Why + "\r\n\r\n게임 저장 파일·게임 세이브처럼 다시 필요할 수 있는 폴더입니다. 그래도 선택할까요?", "유지 권장", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        e.NewValue = CheckState.Unchecked;
            };
            fOrphan.ItemChecked += (s, e) => UpdateOrphanInfo();
            // 1.2.2 Q5
            oAll = HeaderCheck.Attach(fOrphan, it => { var o = OrphanOf(it); return o != null && o.Tier != Tier.Blocked; }, () =>
            {
                int keeps = fOrphan.Items.Cast<ListViewItem>().Count(it => { var o = OrphanOf(it); return o != null && o.Tier == Tier.Keep; });
                return keeps == 0 || Ask("유지 권장 항목 " + keeps + "개도 함께 선택됩니다. 계속할까요?");
            }, x => orphanBulk = x);
            tips.SetToolTip(oAll, "모두 선택 / 모두 해제(회색 '정리 불가'는 제외)");
            fOrphanBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(3), WrapContents = false };
            var bRec = new Button { Text = "추천 항목 모두 선택", Width = 150, Height = 28, Image = fOrphan.SmallImageList.Images[(int)Tier.Recommend], TextImageRelation = TextImageRelation.ImageBeforeText };
            var bClean = new Button { Text = "선택한 흔적 정리…", Width = 140, Height = 28 };
            var bScan = new Button { Text = "검사", Width = 80, Height = 28 };
            bScan.Click += async (s, e) => await AnalyzeFolders();
            tips.SetToolTip(bScan, "이미 지운 프로그램이 남긴 폴더를 찾습니다(F5). 아무것도 지우지 않습니다.");
            tips.SetToolTip(bRec, "초록(정리 추천) 항목만 한 번에 체크합니다.");
            tips.SetToolTip(bClean, "체크한(또는 선택한) 흔적을 검사해 결과창 하나로 보여 줍니다. 결과창에서 다시 골라야 정리되며, 모두 백업 후 정리합니다.");
            fOrphan.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in fOrphan.Items) it.Selected = true; e.Handled = true; e.SuppressKeyPress = true; } };
            fOrphanInfo = new Label { AutoSize = true, Padding = new Padding(6, 8, 0, 0) };
            bRec.Click += (s, e) => { orphanBulk = true; try { foreach (ListViewItem it in fOrphan.Items) { var o = OrphanOf(it); if (o != null && o.Tier == Tier.Recommend) it.Checked = true; } } finally { orphanBulk = false; } };
            bClean.Click += async (s, e) => await TraceMany(OrphanTargets());
            fOrphanBar.Controls.AddRange(new Control[] { bScan, bRec, bClean, fOrphanInfo });
            fTop.SelectedIndexChanged += (s, e) => ShowSubs();

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 230 };
            split.Panel1.Controls.Add(fTop); split.Panel2.Controls.Add(fSub);
            var inner = new TabControl { Dock = DockStyle.Fill };
            foreach (var p in new[] { Tuple.Create("폴더별 용량", (Control)split), Tuple.Create("큰 파일", (Control)fLarge), Tuple.Create("캐시·임시·로그 후보", (Control)fCache), Tuple.Create("검사 오류", (Control)fErrors) })
            { var tp = new TabPage(p.Item1); tp.Controls.Add(p.Item2); inner.TabPages.Add(tp); }
            pageFolders.Controls.Add(inner); pageFolders.Controls.Add(top);
            // I2: [남은 흔적]을 맨 위 탭으로(이전에는 [폴더 분석] 안의 하위 탭이라 찾기 어려웠음)
            pageOrphans = new TabPage("남은 흔적");
            pageOrphans.Controls.Add(fOrphan); pageOrphans.Controls.Add(fOrphanBar);
            tips.SetToolTip(fStart, "AppData·ProgramData·Program Files의 폴더 용량을 조사합니다(F5). 아무것도 지우지 않습니다.");
            tips.SetToolTip(fSave, "분석 결과를 TXT 파일로 저장합니다.");

            foreach (var l in new[] { fTop, fSub, fCache, fLarge }) l.ContextMenuStrip = FolderMenu(l);
            fOrphan.ContextMenuStrip = OrphanMenu();
            UpdateOrphanInfo();
            BuildCleanTab(); // C1 (0.7.0)
            BuildStartupTab(); // C3 (0.8.0)
            tabs.TabPages.Add(pagePrograms); tabs.TabPages.Add(pageOrphans); tabs.TabPages.Add(pageClean); tabs.TabPages.Add(pageStartup); tabs.TabPages.Add(pageFolders);
            tabs.SelectedIndexChanged += (s, e) =>
            {
                bool programs = tabs.SelectedTab == pagePrograms;
                search.Visible = programs;
                if (search.Parent != null) search.Parent.Height = programs ? 80 : 80 - search.Height;
                if (programs) Render();
                else if (tabs.SelectedTab == pageOrphans) status.Text = folderRep == null ? "남은 흔적: 아직 검사하지 않았습니다. [검사](F5)를 누르세요 — 아무것도 지우지 않습니다." : OrphanStatusLine();
                else if (tabs.SelectedTab == pageClean) status.Text = CleanStatusLine();
                else if (tabs.SelectedTab == pageStartup) { if (startupItems.Count == 0 && !NoAutoLoad) LoadStartup(); status.Text = StartupStatusLine(); }
                else status.Text = folderRep == null ? "폴더 분석: 아직 분석하지 않았습니다. [분석 시작](F5)을 누르세요." : FolderStatusLine();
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

        static Orphans.Item OrphanOf(ListViewItem it) { var tag = it.Tag as object[]; return tag != null && tag.Length > 7 ? tag[7] as Orphans.Item : null; }

        /// <summary>[주인 없는 흔적] 오른쪽 클릭 메뉴: 한 줄이면 기존처럼 열기·복사·흔적 검사, 체크나 여러 줄 선택이 있으면 묶음 정리.</summary>
        ContextMenuStrip OrphanMenu()
        {
            var m = new ContextMenuStrip();
            Func<string> path = () => fOrphan.SelectedItems.Count == 1 ? fOrphan.SelectedItems[0].Text : null;
            var open = new ToolStripMenuItem("탐색기에서 열기", null, (s, e) => OpenInExplorer(path()));
            var copy = new ToolStripMenuItem("경로 복사", null, (s, e) => { var p = path(); if (p != null) try { Clipboard.SetText(p); } catch { } });
            var trace = new ToolStripMenuItem("흔적 검사로 확인 (정리 판정)", null, async (s, e) => await TraceFromFolder(path()));
            var many = new ToolStripMenuItem("체크한(선택한) 흔적 정리…", null, async (s, e) => await TraceMany(OrphanTargets()));
            m.Items.AddRange(new ToolStripItem[] { open, copy, new ToolStripSeparator(), trace, many });
            m.Opening += (s, e) =>
            {
                var p = path(); int n = OrphanTargets().Count;
                e.Cancel = busy || (p == null && n == 0);
                open.Enabled = copy.Enabled = p != null; trace.Enabled = p != null && Directory.Exists(p);
                many.Text = "체크한(선택한) 흔적 " + n + "개 정리…"; many.Enabled = n > 0;
            };
            return m;
        }

        /// <summary>묶음 정리 대상: 체크한 항목, 체크가 없으면 선택한 줄.</summary>
        List<Orphans.Item> OrphanTargets()
        {
            var c = fOrphan.CheckedItems.Cast<ListViewItem>().Select(OrphanOf).Where(x => x != null).ToList();
            return c.Count > 0 ? c : fOrphan.SelectedItems.Cast<ListViewItem>().Select(OrphanOf).Where(x => x != null).ToList();
        }

        void UpdateOrphanInfo()
        {
            if (fOrphanInfo == null) return;
            int n = fOrphan.CheckedItems.Count, keep = fOrphan.CheckedItems.Cast<ListViewItem>().Count(x => { var o = OrphanOf(x); return o != null && o.Tier == Tier.Keep; });
            fOrphanInfo.Text = orphans.Count == 0 ? "[검사]를 누르면 이미 지운 프로그램이 남긴 폴더를 찾습니다. 색: 초록 정리 추천 · 노랑 직접 판단 · 빨강 유지 권장 · 회색 정리 불가"
                : "체크 " + n + "개" + (keep > 0 ? " (유지 권장 " + keep + "개 포함)" : "") + " — 바로 지우지 않고 흔적 검사 결과창에서 다시 고릅니다";
        }

        sealed class Prefixed : IProgress<string>
        {
            readonly IProgress<string> inner; readonly string prefix;
            public Prefixed(IProgress<string> inner, string prefix) { this.inner = inner; this.prefix = prefix; }
            public void Report(string value) { inner.Report(prefix + value); }
        }

        /// <summary>N12: 흔적마다 기존 흔적 검사(수동 검사와 같은 입력)를 차례로 돌리고 결과를 합칩니다. 취소하면 그때까지 결과만 돌려줍니다(삭제 없음).</summary>
        internal static Tuple<Report, bool> BatchScan(List<Orphans.Item> targets, System.Threading.CancellationToken t, IProgress<string> p)
        {
            var all = Engine.Desktop(t); var reports = new List<Report>(); bool partial = false; int k = 0;
            foreach (var o in targets)
            {
                k++;
                string path = o.Stat.Path, name = Path.GetFileName(path), parent = Path.GetDirectoryName(path);
                bool parentIsRoot = FolderAnalysis.DefaultRoots().Any(r => string.Equals(Engine.Canon(parent), r, StringComparison.OrdinalIgnoreCase));
                var app = new App { Name = name, Publisher = parentIsRoot || o.Ghost ? "" : Path.GetFileName(parent), Location = Engine.Canon(path), Manual = true, RecordsOnly = o.RecordsOnly };
                try { reports.Add(Engine.Scan(app, all, t, new Prefixed(p, k + "/" + targets.Count + " " + name + ": "), false)); }
                catch (OperationCanceledException) { partial = true; break; }
            }
            return Tuple.Create(Engine.MergeReports(reports), partial);
        }

        /// <summary>합친 결과의 추천 단계: 흔적 폴더 자체는 [주인 없는 흔적]의 단계를 물려받고, 대상 파일이 없는 바로가기는 정리 추천, 나머지는 직접 판단.</summary>
        internal static Dictionary<Hit, Tier> BatchTiers(Report merged, List<Orphans.Item> targets)
        {
            var map = new Dictionary<Hit, Tier>();
            foreach (var h in merged.Hits)
            {
                Tier t = Tier.Judge;
                if (!h.Allowed) t = Tier.Blocked;
                else if (h.Kind == "폴더")
                {
                    var o = targets.FirstOrDefault(x => string.Equals(Engine.Canon(x.Stat.Path), h.Path, StringComparison.OrdinalIgnoreCase));
                    if (o != null && o.Tier != Tier.Blocked) t = o.Tier;
                    else if (targets.Any(x => x.Tier == Tier.Keep && Engine.Overlap(h.Path, Engine.Canon(x.Stat.Path)))) t = Tier.Keep;
                }
                else if (h.Kind == "바로가기" && h.Target.Length > 3 && Engine.State(Engine.Canon(h.Target)) == "없음") t = Tier.Recommend;
                else if (Engine.IsRecordKind(h.Kind) || h.Reason == Engine.BrokenReason || h.Reason == Engine.AutorunReason) t = Tier.Recommend; // 1.1.0: 기록·끊어진 등록
                map[h] = t;
                Engine.MarkLoss(h);
            }
            Orphans.RaiseRegistry(map, merged.Hits, DateTime.Now); // I10
            return map;
        }

        /// <summary>N12 [선택한 흔적 정리…]: 여러 흔적 검사 → 결과창 하나 → 체크 → 백업 후 정리 → 같은 대상 재검사. 목록에서 바로 지우지 않습니다.</summary>
        async Task TraceMany(List<Orphans.Item> items)
        {
            if (busy) return;
            if (items.Count == 0) { Info("정리할 흔적을 체크하거나 여러 줄을 선택하세요."); return; }
            var skipped = new List<string>(); var targets = new List<Orphans.Item>();
            foreach (var o in items)
            {
                string path = o.Stat.Path;
                if (o.Verdict == Verdict.Blocked) skipped.Add(path + " — 정리 불가: " + o.Why);
                else if (!o.Ghost && Engine.Norm(Path.GetFileName(path)).Length < 5) skipped.Add(path + " — 폴더 이름이 너무 짧아(5글자 미만) 이름 기준 흔적 검사를 할 수 없음");
                else if (!o.Ghost && !Directory.Exists(path)) skipped.Add(path + " — 이미 없음(다시 분석해 주세요)");
                else targets.Add(o);
            }
            if (targets.Count > MaxBatch) { skipped.AddRange(targets.Skip(MaxBatch).Select(x => x.Stat.Path + " — 한 번에 최대 " + MaxBatch + "개까지 검사")); targets = targets.Take(MaxBatch).ToList(); }
            if (targets.Count == 0) { Info("검사할 수 있는 흔적이 없습니다.\r\n" + string.Join("\r\n", skipped.Take(15))); return; }
            bool cleaned = false;
            try
            {
                var res = await Run("여러 흔적 검사", true, (t, p) => BatchScan(targets, t, p));
                while (true)
                {
                    var tiers = BatchTiers(res.Item1, targets);
                    List<Hit> chosen;
                    using (var d = new ResultForm("남은 흔적 " + targets.Count + "개 묶음 검사", res.Item1, dark, tiers, skipped, res.Item2))
                    {
                        if (d.ShowDialog(this) != DialogResult.OK || d.Chosen.Count == 0) break;
                        chosen = d.Chosen;
                    }
                    int keep = chosen.Count(h => tiers.ContainsKey(h) && tiers[h] == Tier.Keep), svc = chosen.Count(h => h.Kind == "서비스");
                    if (!Ask("선택한 " + chosen.Count + "개 항목을 백업 후 정리할까요?" + Engine.LossNote(chosen) + (keep > 0 ? "\r\n주의: 유지 권장 항목 " + keep + "개(게임 저장·보안 모듈 등)가 포함되어 있습니다." : "") + (svc > 0 ? "\r\n서비스 " + svc + "개를 중지한 뒤 삭제합니다." : "") + "\r\n사용자 설정 또는 데이터가 포함될 수 있습니다.\r\n모든 항목은 백업 후 정리되며 [도구 → 백업 관리]으로 되돌릴 수 있습니다.")) break;
                    var result = await Run("백업 및 정리", false, (t, p) => Engine.Cleanup(chosen, Engine.Desktop(t), p));
                    cleaned = true;
                    result += await OfferEmpty(await Run("빈 제작사 폴더 확인", false, (t, p) => Engine.EmptyParents(chosen, Engine.Desktop(t))));
                    foreach (var g in targets.Where(x => x.Ghost)) cleanedGhosts.Add(g);
                    RemoveGoneOrphans();
                    res = await Run("정리 후 재검사", true, (t, p) => BatchScan(targets, t, p));
                    int left = res.Item1.Hits.Count(x => x.Allowed);
                    Info(result + "\r\n\r\n정리 후 재검사: 남은 후보 " + res.Item1.Hits.Count + "개 (정리 가능 " + left + "개)");
                    if (left == 0 || !Ask("정리 가능한 후보 " + left + "개가 남아 있습니다. 결과를 다시 볼까요?")) break;
                }
            }
            catch (OperationCanceledException) { Info("검사를 취소했습니다. 추가 삭제하지 않았습니다."); }
            catch (Exception e) { Engine.Log(e.ToString()); Info("묶음 검사 오류: " + e.Message); }
            if (cleaned) { await Reload(); if (folderRep != null) fSummary.Text = FolderSummary() + "\r\n정리한 폴더는 목록에서 뺐습니다. 다른 결과까지 새로 보려면 [분석 시작]을 다시 누르세요."; }
            OfferReboot();
        }

        /// <summary>N3: 정리 뒤 비게 된 제작사 폴더를 함께 정리할지 한 번 묻습니다(빈 폴더만, 백업 기록 후 정리 — 복원 가능).</summary>
        async Task<string> OfferEmpty(List<string> empties)
        {
            if (empties == null || empties.Count == 0) return "";
            if (!Ask("정리 후 비게 된 제작사 폴더 " + empties.Count + "개가 있습니다. 함께 정리할까요?\r\n" + string.Join("\r\n", empties.Take(10)) + (empties.Count > 10 ? "\r\n…" : "") + "\r\n\r\n파일이 하나도 없는 빈 폴더만 정리하며, 백업 기록이 남아 [도구 → 백업 관리]으로 다시 만들 수 있습니다."))
                return "\r\n비게 된 제작사 폴더 " + empties.Count + "개는 남겨 두었습니다.";
            return "\r\n\r\n" + await Run("빈 제작사 폴더 정리", false, (t, p) => Engine.CleanupEmptyFolders(empties, p));
        }

        /// <summary>정리되어 없어진 폴더를 [주인 없는 흔적] 목록에서 뺍니다(전체 재분석 없이).</summary>
        void RemoveGoneOrphans()
        {
            fOrphan.BeginUpdate();
            foreach (ListViewItem it in fOrphan.Items.Cast<ListViewItem>().ToList())
                { var o = OrphanOf(it); if (o != null ? (o.Ghost ? cleanedGhosts.Contains(o) : !Directory.Exists(o.Stat.Path)) : !Directory.Exists(it.Text)) { if (o != null) orphans.Remove(o); fOrphan.Items.Remove(it); } }
            fOrphan.EndUpdate();
            UpdateOrphanInfo();
            if (folderRep != null) fSummary.Text = FolderSummary();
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

        /// <summary>[남은 흔적] 목록 채우기(분석 결과·화면 확인용 시험 자료 공용).</summary>
        void FillOrphans()
        {
            fOrphan.BeginUpdate(); fOrphan.Items.Clear();
            foreach (var o in orphans)
            {
                var it = new ListViewItem(new[] { o.Stat.Path + (o.Ghost ? " (폴더 없음)" : ""), Tiers.Label(o.Tier) + (o.Why.Contains("⚠") ? " ⚠" : ""), o.Alias, o.Ghost ? "기록만" : FolderAnalysis.Size(o.Stat.Bytes), o.Stat.LastChange == DateTime.MinValue ? "" : o.Stat.LastChange.ToString("yyyy-MM-dd"), o.Verdict == Verdict.Blocked ? "정리 불가" : "확인 필요", o.Why })
                { Tag = new object[] { o.Stat.Path, ((int)o.Tier).ToString() + (long.MaxValue - o.Stat.Bytes).ToString("D19"), o.Alias, o.Stat.Bytes, o.Stat.LastChange, (o.Verdict == Verdict.Blocked ? "1" : "0") + (long.MaxValue - o.Stat.Bytes).ToString("D19"), o.Why, o },
                  ToolTipText = "추천: " + Tiers.Label(o.Tier) + (o.Alias.Length > 0 ? "\r\n원래 프로그램(추정): " + o.Alias : "") + "\r\n" + o.Why, ImageIndex = (int)o.Tier };
                it.ForeColor = o.Verdict == Verdict.Blocked ? Color.Gray : (dark ? Color.Orange : Color.DarkOrange);
                fOrphan.Items.Add(it);
            }
            var os = (Sorter)fOrphan.ListViewItemSorter; os.Col = 1; os.Desc = false; // 정리 추천 → 직접 판단 → 유지 권장 → 정리 불가, 같은 단계는 큰 순서
            fOrphan.Sort(); fOrphan.EndUpdate(); FitNow(fOrphan); oAll.Sync(); UpdateOrphanInfo();
        }

        string OrphanStatusLine()
        {
            return "남은 흔적 " + orphans.Count(x => x.Verdict != Verdict.Blocked) + "개 — 정리 추천 " + orphans.Count(x => x.Tier == Tier.Recommend) + " · 직접 판단 " + orphans.Count(x => x.Tier == Tier.Judge) + " · 유지 권장 " + orphans.Count(x => x.Tier == Tier.Keep) + " (정리 불가 " + orphans.Count(x => x.Tier == Tier.Blocked) + "개 별도)   ·   다음: [추천 항목 모두 선택] → [선택한 흔적 정리…]";
        }

        string FolderSummary()
        {
            var r = folderRep;
            return (r.Cancelled ? "분석 취소됨(일부 결과)" : "분석 완료") + " · " + r.Start.ToString("HH:mm") + " · " + Math.Max(1, (int)(r.End - r.Start).TotalSeconds) + "초 · 실제 " + FolderAnalysis.Size(r.TotalBytes) + " / 디스크 저장(추정) " + FolderAnalysis.Size(r.TotalStored) + "\r\n" +
                "큰 파일 " + r.Large.Count + "개 · 캐시 후보 " + r.Cache.Count + "개 · 남은 흔적 " + orphans.Count(x => x.Verdict != Verdict.Blocked) + "개(정리 추천 " + orphans.Count(x => x.Tier == Tier.Recommend) + " · 유지 권장 " + orphans.Count(x => x.Tier == Tier.Keep) + ", 정리 불가 " + orphans.Count(x => x.Verdict == Verdict.Blocked) + "개 별도, 주인 확인으로 제외 " + orphanExcluded.Count + "개) · 오류 " + r.Errors.ToString("N0") + "건 · 연결 경로 건너뜀 " + r.Skipped.ToString("N0") + "건" +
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
                    p.Report("남은 흔적 판별 중");
                    var owners = apps.ToList();
                    try { p.Report("스토어 앱 목록 확인 중"); owners.AddRange(Engine.Store()); } catch (Exception ex) { Engine.Log("주인 없는 흔적: 스토어 앱 목록 실패 " + ex.Message); }
                    List<Orphans.Excluded> excl = new List<Orphans.Excluded>();
                    try { orphans = rep.Cancelled ? new List<Orphans.Item>() : Orphans.Find(rep, owners, t, out excl); }
                    catch (OperationCanceledException) { orphans = new List<Orphans.Item>(); }
                    if (!rep.Cancelled)
                        try { p.Report("지운 프로그램 기록 확인 중"); var known = orphans.Select(x => x.Stat.Path).ToList(); orphans.AddRange(Orphans.Ghosts(owners, t).Where(g => !known.Any(k => Engine.Overlap(k, g.Stat.Path)))); }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { Engine.Log("기록으로 찾은 지운 프로그램: " + ex.Message); }
                    orphanExcluded = excl ?? new List<Orphans.Excluded>();
                    return rep;
                });
            }
            catch (Exception e) { Engine.Log("폴더 분석 오류: " + e); Info("폴더 분석 오류: " + e.Message); return; }
            var r = folderRep;
            foreach (var l in new[] { fTop, fSub, fLarge, fCache, fErrors }) { l.BeginUpdate(); l.Items.Clear(); }
            foreach (var root in r.Roots) foreach (var i in root.Items) fTop.Items.Add(StatItem(i, true));
            foreach (var root in r.Roots.Where(x => x.Unavailable)) fErrors.Items.Add(new ListViewItem(root.Path + " :: " + root.Note) { Tag = new object[] { root.Path } });
            foreach (var f in r.Large) fLarge.Items.Add(new ListViewItem(new[] { f.Path, FolderAnalysis.Size(f.Bytes), FolderAnalysis.Size(f.Stored), f.Modified.ToString("yyyy-MM-dd") }) { Tag = new object[] { f.Path, f.Bytes, f.Stored, f.Modified } });
            foreach (var c in r.Cache) fCache.Items.Add(StatItem(c, false));
            foreach (var e in r.Examples) fErrors.Items.Add(new ListViewItem(e) { Tag = new object[] { e } });
            var s = (Sorter)fTop.ListViewItemSorter; s.Col = 2; s.Desc = true;
            foreach (var l in new[] { fTop, fSub, fLarge, fCache, fErrors }) { l.Sort(); FitFirstColumn(l); l.EndUpdate(); }
            FillOrphans();
            if (tabs.SelectedTab == pageFolders) status.Text = FolderStatusLine();
            else if (tabs.SelectedTab == pageOrphans) status.Text = OrphanStatusLine();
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
                string path = FolderAnalysis.SaveReport(folderRep, apps, folder, orphans, orphanExcluded);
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
            fSummary.ForeColor = ForeColor; fOrphanInfo.ForeColor = ForeColor;
        }
    }
}
