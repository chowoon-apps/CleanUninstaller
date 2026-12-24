using System;
using System.Drawing;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>1.0.0 [도움말 → 사용 방법](F1): 탭마다 무엇을 하는지, 지우는 방식과 되돌리는 방법을 한 화면에.</summary>
    static class HelpText
    {
        internal const string Guide =
"CleanUninstaller 사용 방법\r\n" +
"\r\n" +
"■ 원칙\r\n" +
"• 정리하기 전에 항상 무엇을 왜 지우는지 보여 주고, 고른 것만 정리합니다.\r\n" +
"• 프로그램 흔적은 지우지 않고 백업으로 옮깁니다 → [도구 → 백업 관리]에서 되돌릴 수 있습니다.\r\n" +
"• 임시 파일·캐시처럼 다시 생기는 파일만 영구 삭제하고, 다운로드 설치 파일은 휴지통으로 옮깁니다.\r\n" +
"• Windows·공용 구성요소(Visual C++, .NET, 드라이버 등)는 보호합니다. 상주하지 않고, 예약 정리도 하지 않습니다.\r\n" +
"\r\n" +
"■ [프로그램] 탭\r\n" +
"• 두 번 클릭·Enter·Delete: 바로 정밀 제거. 제거 프로그램을 실행한 뒤 남은 파일·레지스트리·바로가기·서비스·끊어진 연결을 검사해 보여 줍니다.\r\n" +
"• 결과창에서 [선택 항목 정리]를 누르면 바로 백업 후 정리하고 결과는 아래 상태 줄에 나옵니다. 잃는 것이 있는 항목(⚠)이나 추천이 아닌 항목을 골랐을 때만 한 번 더 묻습니다.\r\n" +
"• 오른쪽 클릭 → [일반 제거]: 제거 프로그램만 실행하고 흔적은 검사하지 않습니다.\r\n" +
"• 여러 개를 골라 제거하면 차례로 지운 뒤 남은 흔적을 결과창 하나로 모아 보여 줍니다.\r\n" +
"• 오른쪽 클릭 → [삭제해도 될까?](Ctrl+I): 게시자·서명·마지막 실행 같은 근거로 결론 한 줄. [AI에게 물어볼 질문 복사]도 있습니다.\r\n" +
"• 오른쪽 클릭 → [강제 제거](Shift+Delete): 제거 프로그램이 없거나 고장 난 프로그램을 직접 정리합니다. 마지막에 목록 등록 정보를 지웁니다.\r\n" +
"• 오른쪽 클릭 → [창 없이 자동 제거](여러 개는 제거 방식 창의 체크 상자): Inno Setup·NSIS·MSI로 만든 프로그램은 묻는 창 없이 기본값으로 제거합니다. 그동안 PC를 계속 쓸 수 있습니다. 종류를 모르는 제거 프로그램은 창이 뜹니다.\r\n" +
"• Steam 게임도 목록에 나옵니다. Steam이 확인 창을 띄우면 거기서 [제거]를 누르세요. 끝나면 남은 게임 폴더·셰이더 캐시·저장 폴더(⚠)를 보여 줍니다.\r\n" +
"• Ctrl+F 찾기, F5 새로 고침, 열 머리글을 누르면 정렬([마지막 실행]으로 오래 안 쓴 프로그램 찾기).\r\n" +
"\r\n" +
"■ 설치 전 상태로 되돌리기\r\n" +
"• [도구 → 기록하면서 설치]: 설치 파일을 고르면 설치 전후를 비교해 새로 생긴 파일·레지스트리·서비스와 바뀐 값(예: 파일 연결)을 저장합니다. 상주하지 않고 그 설치 동안만 기록합니다.\r\n" +
"• 목록에 [기록]이 붙은 프로그램을 [정밀 제거]하면 기록에 있는 것을 모두 찾고, 설치가 바꾼 값은 원래 값으로 되돌립니다.\r\n" +
"• 같은 시각 다른 프로그램이 만들었을 수 있는 것과 Windows 폴더의 새 파일은 미리 체크하지 않습니다(직접 판단). 공용 런타임(Visual C++ 등)은 남깁니다.\r\n" +
"• [도구 → 설치 기록 관리]: 다른 방법으로 이미 지운 프로그램이나 목록에 없는 프로그램의 흔적도 기록으로 검사합니다.\r\n" +
"\r\n" +
"■ 결과창의 색\r\n" +
"• 초록 정리 추천 · 노랑 직접 판단 · 빨강 유지 권장(다른 프로그램과 함께 쓰는 보안 모듈 등, 고를 때 한 번 더 물음) · 회색 정리 불가(근거 부족·보호).\r\n" +
"• 레지스트리 흔적도 90일 넘게 바뀌지 않고 가리키는 파일·폴더가 없으면 정리 추천입니다. [기본값]은 체크를 창이 처음 열렸을 때로 되돌립니다.\r\n" +
"• 목표는 '원래 없었던 것처럼': 지운 프로그램의 흔적은 게임 저장·직접 만든 파일까지 정리 추천으로 미리 체크합니다. ⚠는 지우면 잃는 것이 있다는 표시이고, 정리 직전에 한 번 모아서 알려 줍니다.\r\n" +
"• '(폴더 없음)' 줄: 프로그램 폴더는 이미 없는데 Windows 기록(호환성·실행 기록, 프리페치, 최근 항목, 작업 표시줄 기록, 방화벽 규칙, 예약 작업, PATH 등)이 남은 것입니다. 지워도 Windows 동작에 영향이 없습니다.\r\n" +
"• 목록 맨 위 체크 상자: 누르면 모두 체크, 다시 누르면 모두 해제(회색 정리 불가는 제외). 목록에서 오른쪽 클릭 → [검사 범위 보기]로 어디까지 검사했는지 볼 수 있습니다.\r\n" +
"\r\n" +
"■ [남은 흔적] 탭\r\n" +
"• [검사]: 이미 지운 프로그램이 남긴 폴더를 찾습니다. 아무것도 지우지 않습니다. 체크한 것만 [정리]로 백업 후 정리합니다.\r\n" +
"\r\n" +
"■ [PC 정리] 탭\r\n" +
"• [검사]로 크기만 셉니다. 임시 파일·오류 보고·썸네일·브라우저·프로그램 캐시·Windows 업데이트 남은 파일·휴지통·다운로드 설치 파일.\r\n" +
"• 켜져 있는 브라우저·프로그램의 캐시와 사용 중인 파일은 건너뜁니다. 셰이더 캐시·휴지통·다운로드는 처음에 체크되어 있지 않습니다.\r\n" +
"• [기본값]: 정리 추천 항목만 체크된 처음 상태로 되돌립니다([자세히]에서 뺀 파일도 다시 포함).\r\n" +
"\r\n" +
"■ [시작 프로그램] 탭\r\n" +
"• [끄기]·[켜기]: 작업 관리자와 같은 방식이라 항목을 지우지 않습니다. 실행 파일이 없어진 '끊어짐' 항목은 [끊어진 항목 정리]로 백업 후 정리합니다.\r\n" +
"• [되돌리기]: 이번에 이 창에서 끄거나 켠 항목만 원래대로 돌립니다.\r\n" +
"\r\n" +
"■ [폴더 분석] 탭\r\n" +
"• AppData·ProgramData·Program Files의 폴더 크기와 큰 파일을 보여 줍니다(보기 전용). [보고서 저장(TXT)]으로 결과를 저장합니다.\r\n" +
"\r\n" +
"■ 되돌리기\r\n" +
"• [도구 → 백업 관리]: 날짜별 백업, 복원, 오래된 백업(30일+) 영구 삭제. 사용 중이라 재부팅 때 옮기기로 예약한 항목은 '재부팅 대기'로 보입니다.\r\n" +
"• D: 같은 다른 드라이브의 흔적은 그 드라이브의 숨김 폴더(CleanUninstaller-Backup)에 보관합니다. 램디스크처럼 보관할 수 없는 곳의 제거 프로그램 임시 복사본만 백업 없이 지우고, 정리 전에 알려 줍니다.\r\n" +
"\r\n" +
"■ 재부팅 안내\r\n" +
"• 사용 중인 파일 예약 이동·서비스 삭제 예약처럼 재부팅해야 끝나는 정리를 하면 이유와 함께 [지금 재부팅]·[나중에]를 묻습니다(자동 재부팅 안 함). 오른쪽 클릭 메뉴 정리는 [탐색기만 다시 시작]으로 충분합니다.\r\n" +
"• [나중에]를 고르면 재부팅할 때까지 상태 줄에 '재부팅 대기'가 보입니다. [도움말 → 재부팅 안내]로 다시 볼 수 있습니다.\r\n" +
"• [보기 → 화면 설정 기본값]: 정렬·열 너비·색·어두운 화면·창 크기를 처음 값으로 돌립니다.\r\n" +
"\r\n" +
"■ 업데이트\r\n" +
"• [도움말 → 업데이트 확인]: GitHub에서 새 버전을 받아 크기·SHA256을 확인한 뒤 바꿉니다. 새 버전이 시작하지 못하면 이전 버전으로 되돌립니다.";

        internal const string Limits =
"실행 파일 하나(설치 없음), 상주하지 않음, 관리자 권한으로 실행.\r\n" +
"설치 전 상태로 완전히 되돌리는 것은 [기록하면서 설치]로 설치한 프로그램만 가능합니다. 기록이 없으면 이름·경로로 추정합니다.\r\n" +
"흔적 검사는 등록 위치·주요 앱 폴더·시작 메뉴·바탕 화면·레지스트리 제품/제작사 키·서비스·자동 실행·연결 등록 범위이며 전체 디스크 검사는 아닙니다.\r\n" +
"드라이버 서비스, 예약 작업, MSI 프로그램 강제 제거, 이동식·네트워크 드라이브는 조회·안내만 합니다.\r\n" +
"레지스트리 클리너·메모리 정리·드라이버 업데이트 기능은 넣지 않습니다(효과가 작거나 위험).";
    }

    class HelpForm : Form
    {
        public HelpForm(bool dark)
        {
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = "사용 방법 — " + AppInfo.Title; Size = new Size(720, 620); MinimumSize = new Size(480, 360); StartPosition = FormStartPosition.CenterParent; Font = new Font("Segoe UI", 9.5f);
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Text = HelpText.Guide, BackColor = SystemColors.Window, TabStop = false };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 8, 4) }; pad.Controls.Add(box);
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var close = new Button { Text = "닫기", Width = 90, DialogResult = DialogResult.Cancel };
            flow.Controls.Add(close); Controls.Add(pad); Controls.Add(flow); CancelButton = close; AcceptButton = close;
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; box.BackColor = Color.FromArgb(30, 30, 30); box.ForeColor = Color.Gainsboro; }
            Shown += (s, e) => { box.SelectionStart = 0; box.SelectionLength = 0; };
            Ui.Fit(this, true);
        }
    }
}
