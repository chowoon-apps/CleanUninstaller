# CleanUninstaller

Windows 11 x64용 한글 프로그램 제거 도구입니다. Geek Uninstaller처럼 간결한 목록 화면, 일반·정밀·일괄 제거, 잔여물 검사와 백업 후 정리를 목표로 합니다.

- 포터블: **`CleanUninstaller.exe` 파일 하나**를 원하는 폴더에 두고 실행합니다(설치 없음).
- 관리자 권한으로 실행됩니다(UAC 확인 창이 뜹니다).
- 설정·로그·백업: `%LOCALAPPDATA%\CleanUninstaller`
- 업데이트: **[도움말 → 업데이트 확인]** (누를 때만 확인, 백그라운드 실행 없음)
- [폴더 분석] 탭: 폴더별 용량·큰 파일·캐시 후보 조회와 TXT 보고서(조회 전용)
- [남은 흔적] 탭: 이미 지운 프로그램의 찌꺼기를 추천 단계(정리 추천·직접 판단·유지 권장·정리 불가)와 함께 보여 주고, 여러 개를 골라 흔적 검사 → 백업 후 정리
- [도구 → 백업 관리]: 정리할 때 만든 백업 목록·복원·영구 삭제
- 프로그램 오른쪽 클릭 → **[삭제해도 될까?]**(Ctrl+I): 이 PC에서 확인한 근거(게시자·서명·마지막 실행 등)로 결론 한 줄, AI에게 물어볼 질문 복사
- 여러 프로그램 정밀 제거: 차례로 제거한 뒤 남은 흔적(제거 중 임시 폴더에 생긴 것 포함)을 결과창 하나로
- [시작 프로그램] 탭: 작업 관리자와 같은 방식으로 끄기·켜기, 실행 파일이 없어진 항목은 백업 후 정리
- [PC 정리] 탭: 임시 파일·오류 보고·썸네일 캐시·브라우저·셰이더·프로그램 캐시·Windows 업데이트 남은 다운로드·휴지통·다운로드 폴더의 오래된 설치 파일(휴지통으로)을 검사하고 골라서 정리
- 필요 환경: Windows 11 x64, .NET Framework 4.8 (Windows 11 기본 포함)

## 내려받기
[Releases](https://github.com/chowoon-apps/CleanUninstaller/releases)에서 최신 `CleanUninstaller.exe`를 받습니다.

## 폴더 구성
| 경로 | 내용 |
|---|---|
| `Main.cs` | 프로그램 본체(목록, 제거, 메인 화면) |
| `Residue.cs` | 잔여물 검사·판정(안전/확인 필요/정리 불가)·정리·복원, 제거 프로그램 대기 |
| `ResultForm.cs` | 잔여물 검사 결과 창(단일 검사·여러 흔적 묶음 검사) |
| `Orphans.cs` | 주인 없는 흔적 판별: 게임 세이브 연결·원래 프로그램 이름 표·포터블 감지·추천 단계 |
| `Programs.cs` | 프로그램 아이콘(DisplayIcon 번호·MSI 제품 아이콘·배율 크기), 마지막 실행 날짜(실행 기록·프리페치) |
| `Advice.cs` | [삭제해도 될까?] 판단 카드(내장 설명표·디지털 서명·AI 질문 복사) |
| `Trace.cs` | 제거하는 동안 임시 폴더에 새로 생긴 흔적 찾기 |
| `Remove.cs` | 제거 흐름(제거 방식 창, 일괄 정밀 제거) |
| `Clean.cs`, `CleanTab.cs` | [PC 정리] 탭: 정리 항목 검사·정리(휴지통 이동 포함) |
| `Columns.cs` | 목록 열 너비 자동 맞춤 |
| `Force.cs` | 강제 제거(제거 프로그램 없이, 실행 중 프로세스 종료·마지막에 등록 정보 제거) |
| `Startup.cs`, `StartupTab.cs` | [시작 프로그램] 탭(끄기·켜기), 끊어진 자동 실행·연결 등록 찾기, 재부팅 이동 예약 |
| `FolderAnalysis.cs` | 폴더 분석(조회 전용): 용량·큰 파일·캐시 후보·TXT 보고서 |
| `FolderTab.cs` | [폴더 분석] 탭 화면, 바탕 화면 바로가기 |
| `assets/` | 프로그램 아이콘 |
| `Updater.cs` | 버전 정보, GitHub 업데이트, 0.2.0 실행 파일 흔적 정리 |
| `SelfTest.cs`, `SelfTest062.cs` | GitHub 빌드 서버에서 릴리스 전에 실행하는 자체 검사(0.6.2: 정확도 시험 B1 포함) |
| `tests/` | 개발 환경용 업데이트 모듈 시험(가짜 GitHub 서버) |
| `ci/windows-test.ps1` | GitHub Windows 서버 시험(가짜 흔적으로 정리·복원, 업데이트 교체) |
| `release-notes/` | 릴리스 설명(버전별) |
| `docs/` | 인수인계 문서, 개선 목록 |
| `legacy/` | 0.2.0 Go 런처 원본, 0.1.4 배포본(0.1.x 백업 복원용), FolderAudit 1.0 원본(개발 종료) |

## 빌드
```
dotnet build -c Release
```
결과: `bin/Release/net48/CleanUninstaller.exe`. 릴리스 방법은 [RELEASING.md](RELEASING.md)를 보세요.

## 이전 버전 백업
- 0.2.0 백업(`BackupsV2`)은 그대로 복원할 수 있습니다(도구 → 백업 복원).
- 0.1.x 백업(`Backups`)은 `legacy/CleanUninstaller-0.1.4.zip`의 0.1.4로만 복원할 수 있습니다.
