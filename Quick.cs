using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>
    /// 1.2.1 간단한 제거 흐름(긱언인스톨러처럼): 두 번 클릭 → 제거 → 남은 흔적 창 → 정리 → 상태 줄.
    /// 묻는 창은 꼭 필요할 때만: 제거 프로그램이 스스로 묻지 않을 때, 되살리기 어려운 것·직접 판단 항목을 골랐을 때, 실패했을 때.
    /// </summary>
    partial class MainForm
    {
        static readonly Regex SilentFlag = new Regex(@"(^|\s)(/S|/silent|/verysilent|/quiet|/q|/qn|--silent|--quiet|-s|-q|--force-uninstall)(\s|$)", RegexOptions.IgnoreCase);

        /// <summary>제거 프로그램이 스스로 "제거할까요?"를 묻는 종류인지. 아니면(모르면) 실수로 지우지 않게 우리가 한 번 묻습니다.</summary>
        internal static bool AsksItself(App a)
        {
            if (a.Store) return false;
            if (a.Steam.Length > 0 || a.Msi) return true;
            if (SilentFlag.IsMatch(a.Command)) return false;
            var exe = Engine.Exe(a.Command); return exe.Length > 0 && System.IO.File.Exists(exe) && Silent.KindOf(exe, a.Key).Length > 0;
        }

        /// <summary>정리 직전에 물어야 할 때만 문장, 아니면 null. 추천 항목만 골랐고 잃는 것이 없으면 묻지 않습니다(모두 백업됨).</summary>
        internal static string CleanQuestion(List<Hit> chosen, Dictionary<Hit, Tier> tiers)
        {
            Tier t; int judge = chosen.Count(h => !tiers.TryGetValue(h, out t) || t != Tier.Recommend);
            string note = Engine.NoBackupNote(chosen) + Engine.LossNote(chosen);
            if (judge == 0 && note.Length == 0) return null;
            return "선택한 " + chosen.Count + "개 항목을 백업 후 정리할까요?" + (judge > 0 ? "\r\n추천이 아닌 항목(직접 판단·유지 권장) " + judge + "개가 포함되어 있습니다." : "") + note + "\r\n\r\n[도구 → 백업 관리]에서 되돌릴 수 있습니다.";
        }

        internal static string HitId(Hit h) { return h.Kind + "|" + h.Hive + "|" + h.View + "|" + h.Path + "|" + h.Target; }

        /// <summary>정리 결과에 사용자가 봐야 할 것(실패·예약·알림)이 있는지.</summary>
        internal static bool NeedsAttention(string result) { return !Regex.IsMatch(result, @"^정리 성공 \d+개 / 실패 0개") || Regex.IsMatch(result, @"(?m)^(실패|예약|알림|남겨 둠)"); }

        // 시험용
        internal string TestStatus { get { return status.Text; } }
        internal async System.Threading.Tasks.Task<bool> TestPick(string name) { await Reload(); foreach (ListViewItem it in lv.Items) it.Selected = ((App)it.Tag).Name == name; return Selected().Count == 1; }

        string doneText = "";
        /// <summary>끝난 일은 창 대신 상태 줄에. 목록을 다시 그려도 이번 작업이 끝날 때 마지막에 보이게 합니다.</summary>
        void Done(string text) { doneText = text; status.Text = text; Engine.Log("완료: " + text); }
        void ShowDone() { if (doneText.Length > 0) status.Text = doneText + RebootSuffix(); }

        /// <summary>
        /// 정리 뒤 처리(단일·일괄 공통): 문제가 있으면 창으로, 없으면 상태 줄로. 처음 검사에 없던 새 추천 항목이 생겼을 때만 결과창을 다시 엽니다(true).
        /// 사용자가 체크를 뺀 항목은 다시 묻지 않습니다.
        /// </summary>
        bool AfterClean(string name, string result, int cleaned, Report before, Report after)
        {
            if (NeedsAttention(result)) Info(result);
            var old = new HashSet<string>(before.Hits.Select(HitId), StringComparer.OrdinalIgnoreCase);
            var left = after.Hits.Where(x => x.Allowed).ToList(); var fresh = left.Where(x => !old.Contains(HitId(x)) && Orphans.ForHit(x) == Tier.Recommend).ToList();
            var m = Regex.Match(result, @"^정리 성공 (\d+)개"); if (m.Success) cleaned = int.Parse(m.Groups[1].Value);
            Done("✔ " + name + ": 흔적 " + cleaned + "개 정리" + (left.Count > 0 ? ", 남겨 둔 항목 " + left.Count + "개" : ", 남은 흔적 없음") + " — [도구 → 백업 관리]에서 되돌릴 수 있음");
            return fresh.Count > 0 && Ask("정리하고 나서 새로 드러난 흔적 " + fresh.Count + "개가 있습니다. 결과를 볼까요?");
        }
    }
}
