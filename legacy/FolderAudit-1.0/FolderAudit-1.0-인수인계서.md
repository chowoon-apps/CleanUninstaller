# FolderAudit 1.0 개발 인수인계서

작성 기준: 현재 대화에서 실제 배포된 `FolderAudit-1.0.zip` 및 사용자 PC에서 생성된 2026-12-06 / 2026-12-07 검사 보고서. 이 문서는 기존 구현을 설명하며 소스를 수정하거나 새로운 버전을 제작한 것이 아니다. 다른 프로그램(StrokeDesk, ZipEasy, CleanUninstaller)의 규칙이나 설정 구조를 혼용하지 않는다.

## 1. 프로그램 이름, 목적, 기술 및 빌드·실행 방법

- 이름 및 확인된 배포 버전: **FolderAudit 1.0**.
- 목적: Windows 11의 앱 데이터 및 프로그램 설치 폴더를 읽기 전용으로 조사하여 디스크 사용량, 대용량 파일, 캐시·임시·로그 후보, 설치 프로그램 정보를 TXT 보고서로 제공한다. 사용자는 이 보고서를 AI에 전달하여 삭제 후보를 판단한다. 실제 삭제나 정리 작업은 하지 않는다.
- 주 언어: Windows PowerShell 스크립트(`Scan.ps1`), Windows CMD 배치(`Run.cmd`).
- 보조 언어: `Scan.ps1`의 here-string에 내장된 C#. `Add-Type`으로 런타임에 컴파일하여 Win32 `kernel32.dll`의 `GetCompressedFileSizeW` API를 P/Invoke한다. 별도 C# 프로젝트, EXE, GUI 프레임워크는 없다.
- 런타임: Windows PowerShell 5.1 및 해당 환경의 .NET Framework/Win32 API. 외부 패키지, NuGet, Python, .NET SDK, 설치 과정은 필요하지 않다. API 로드 실패 시 논리 크기만 계속 집계한다.
- 빌드: 별도 빌드 없음. 원본 파일 세 개를 `FolderAudit` 폴더에 넣고 이 폴더 자체를 ZIP으로 압축한다. 원본 `Scan.ps1`/한국어 안내 파일은 인코딩을 그대로 유지하는 것을 권장한다(원본 ZIP이 기준).
- 실행: ZIP 압축 해제 → `FolderAudit/Run.cmd` 더블클릭 → 검사 → 같은 폴더에 `FolderAudit-report-yyyyMMdd-HHmmss.txt` 생성. `Run.cmd`는 작업 디렉터리를 자기 위치로 변경하고 Windows PowerShell의 절대 경로를 사용해 `-NoLogo -NoProfile -ExecutionPolicy Bypass -File`로 스크립트를 실행하며 `pause`로 콘솔을 유지한다. 실행 정책 인수는 해당 프로세스에 적용되는 것으로 시스템의 영구 실행 정책을 변경하지 않는다. 관리자 권한을 자동으로 요청하지 않는다.
- 직접 실행 예시(압축 해제한 FolderAudit 폴더에서 CMD): `"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File ".\Scan.ps1"`
- 보고서 생성 위치는 쓰기 가능한 폴더여야 한다. 보고서는 UTF-8 BOM 형식이다.

## 2. 현재 구현된 기능 전체 목록

| 기능 | 실제 구현 상세 |
|---|---|
| 검사 범위 | `%LOCALAPPDATA%`, `%USERPROFILE%\AppData\LocalLow`, `%APPDATA%`, `%ProgramData%`, `%ProgramFiles%`, `%ProgramFiles(x86)%`의 최대 6개 루트. 빈 값 제외 및 중복 제거. |
| 파일·폴더 탐색 | .NET `DirectoryInfo.GetFileSystemInfos()`로 열거. 명시적 Stack으로 하위 폴더 순회. 숨김·시스템 파일도 열거 범위에 포함될 수 있으나 권한 제한은 적용된다. |
| 논리 크기 | `FileInfo.Length`를 바이트 및 GiB로 집계. |
| 저장 크기 추정 | Win32 `GetCompressedFileSizeW`의 상·하위 32비트 결과를 결합. API 실패 시 -1을 내부값으로 사용. 정확한 NTFS 할당량은 아님. |
| 저장 크기 미확인 수 | API 실패 또는 미지원 시 `Unknown`에 기록. 해당 파일은 stored 합계에는 넣지 않지만 logical 및 files에는 포함. |
| 루트 요약 | 루트별 logical, stored, unknown files, files, errors, reparse skipped 출력. |
| 최상위 목록 | 각 루트의 모든 최상위 항목(파일 포함) 목록, stored 내림차순 및 logical 보조 정렬. 재분석 지점은 `REPARSE SKIPPED` 표시. |
| 2단계 목록 | 최상위 폴더의 직접 하위 디렉터리별 재귀 합계. 최상위 항목마다 저장 크기/논리 크기 상위 20개 표시. |
| 폴더 메타데이터 | 파일 수, 하위 디렉터리 수, 항목 자체의 최종 수정 날짜(하위 파일 전체의 최신 날짜가 아님) 기록. |
| 캐시/임시/로그 후보 | 최상위 항목과 모든 직접 하위 디렉터리의 이름을 정규식으로 검사. temp, tmp, cache, caches, *cache, crashdumps, crashpad, log/logs, *.log, installer, *installer, *cleanup. 삭제 허용 목록은 아니다. 더 깊은 위치에 대한 별도 후보 탐색은 구현되지 않음. |
| 대용량 파일 | 논리 또는 저장 크기가 50 MiB 이상인 파일. 전체 검사 경로 통합 상위 최대 200개. 저장 크기가 알려지면 저장 크기, 아니면 논리 크기 기준 정렬. 후보 리스트가 400개가 되면 200개로 축소하여 메모리 사용 제한. |
| 설치 프로그램 목록 | HKLM 64비트/32비트(명시적 WOW6432Node), HKCU의 Uninstall 레지스트리에서 DisplayName이 있는 항목 조회. 이름/버전/게시자/설치 위치 출력. 모든 설치 유형을 보장하지 않음. |
| 재분석 지점 제외 | 루트, 최상위 및 하위 항목의 ReparsePoint 속성을 확인하여 건너뜀. 링크 순환 및 외부 경로 접근 방지 목적. |
| 오류 기록 | 열거/파일 검사 오류를 가능한 한 기록하고 계속 진행. 오류 카운트 및 최대 100개 예시 저장. 루트 열기 실패 시 ROOT UNAVAILABLE, 루트 재분석 지점은 별도 안내. |
| 보고서 출력 | 파일명에 검사 시작 시각 포함. UTF-8 BOM TXT. 루트 검사 후 Flush, 마지막에 제한 사항/오류 예시/END OF REPORT 기록. 치명적 예외는 FATAL 기록 및 콘솔 경고 시도. |
| 콘솔 안내 | 현재 검사 루트(Cyan), 완료 시 보고서 경로(Green), CMD pause. |
| 읽기 전용 | 원본 파일 내용은 읽지 않고 이름·경로·메타데이터 및 설치 프로그램 레지스트리만 조회. 보고서 파일 생성 외 삭제·설정 수정·프로그램 종료·네트워크 전송 없음. |

**현재 구현되지 않은 기능:** GUI, 체크박스 삭제, 실제 잔여 폴더 자동 판정(설치 목록과의 자동 대조), 복구/격리, 전체 디스크 검사, 사용자 지정 검사 범위, 파일 내용 검색, 서비스/작업 스케줄러 조회, 자동 업데이트, settings.xml, EXE 빌드. 과거 채팅에서 AI가 보고서를 분석하여 삭제 후보를 판정했지만 이는 프로그램 자체 기능이 아니다.

## 3. 설정 파일 구조 및 각 항목의 의미

`settings.xml`, JSON, INI 등 별도의 설정 파일이 없다. 사용자 옵션을 저장하거나 로드하는 코드도 없다. 다음 값은 `Scan.ps1` 또는 `Run.cmd`에 하드코딩되어 있다.

| 위치/항목 | 기본값/의미 |
|---|---|
| `$ErrorActionPreference` | `Stop`: PowerShell 오류를 예외로 처리하도록 설정. 개별 try/catch로 복구를 시도. |
| `$ProgressPreference` | `SilentlyContinue`: PowerShell 기본 진행 표시 억제. |
| `$report` | `$PSScriptRoot`와 `FolderAudit-report-yyyyMMdd-HHmmss.txt` 결합. |
| `$utf8` | `System.Text.UTF8Encoding($true)`: BOM 포함. |
| `$writer` | `StreamWriter($report, $false, $utf8)`: 추가 기록이 아니라 새로 작성/덮어쓰기. |
| `$script:errors`, `$script:skipped` | 스캔 오류 및 재분석 지점 제외 횟수. |
| `$script:examples` | 오류 경로/메시지 목록. 최대 100개. |
| `$script:large` | 대용량 파일 후보 목록. 400개에 도달하면 상위 200개로 축소. 최종 최대 200개. |
| `$script:allocOK` | 내장 C# API 로딩 성공 여부. |
| `$roots` | 환경 변수로 결정한 검사 루트 배열. 사용자 프로필 이름을 고정하지 않음. |
| `NewStat` 구조 | `Path` 경로, `Modified` 항목 수정 시각, `Bytes` 논리 크기, `Stored` 저장 크기 추정, `Unknown` 저장 크기 미확인 파일 수, `Files` 파일 수, `Dirs` 하위 디렉터리 수. |
| `ScanTop` 반환 구조 | `Top` 최상위 집계, `Subs` 직접 하위 폴더 집계 목록, `Skipped` 재분석 지점 여부. |
| `ScanTop` 스택 노드 | `Dir` 조사할 디렉터리, `Sub` 소속 2단계 집계 객체, `First` 최상위 폴더를 직접 순회하는지 여부. |
| 대용량 후보 객체 | `Path`, `Bytes`, `Stored`, `Modified`. |
| `50MB`, `200`, `400` | PowerShell 이진 단위 기준 50 MiB 최소 크기, 최종 출력 한도, 후보 리스트 축소 시점. |
| `Select-Object -First 20` | 최상위 항목당 2단계 디렉터리 출력 최대 개수. |
| 캐시 후보 정규식 | `^(temp|tmp|cache|caches|.*cache|crashdumps|crashpad|logs?|.*\.log|installer|.*installer|.*cleanup)$` |
| `$keys` | 세 개의 Uninstall 레지스트리 조회 경로. |
| `Run.cmd`의 `PS` | `%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe`. 폴더명 v1.0은 실행 파일 설치 경로이며 PowerShell 1.0을 의미하지 않는다. |

## 4. 확정된 규칙 및 현행 배포 상태

- 읽기 전용 분석 도구로 유지한다. 파일 삭제, 레지스트리 수정, 다른 프로그램 종료는 기존 승인 범위 밖이다.
- 사용자가 별도로 요청하지 않은 관리자 권한 상승을 강제하지 않는다. 접근 불가능한 항목은 오류를 기록하고 건너뛴다.
- 파일 내용을 읽지 않는다. 경로·파일명·설치 정보는 개인정보가 될 수 있으므로 공유 전 확인을 안내한다.
- ZIP 압축 해제 시 프로그램명 최상위 폴더 하나가 나오도록 한다(사용자의 공통 배포 규칙). 기존 FolderAudit 1.0 ZIP 구조는 아래와 같다.

```text
FolderAudit-1.0.zip
└── FolderAudit/
    ├── Run.cmd
    ├── Scan.ps1
    └── 사용안내.txt
```

- 무설치 실행, `Run.cmd` 더블클릭으로 사용, 결과 TXT는 같은 폴더에 생성. 원본 ZIP에는 개인 검사 보고서를 넣지 않는다.
- 현재 언어: 한국어 사용안내, 영어 콘솔과 영어 보고서. 사용자가 한국어 대화를 선호하지만 FolderAudit의 모든 UI/보고서를 한글화한다는 별도 확정은 확인되지 않는다. 다른 프로그램의 한글 UI 및 `EXE + settings.xml` 배포 규칙을 여기로 가져오지 않는다.
- 삭제 후보는 이름에 근거한 참고용이다. 실제 삭제 가능 여부를 자동 확정하지 않는다.
- 논리 크기와 저장 크기 추정치를 명확히 구분한다. 표시 단위 GiB를 일반 GB와 혼동하지 않도록 한다.

## 5. 알려진 버그, 미해결 문제 및 검증 상태

### 실제 검증
- 원본 ZIP 내부 3개 파일 및 CRC 검사 통과. 배포 당시 제작 환경에서 Windows 실행 테스트는 하지 못했다.
- 이후 사용자가 실제 Windows PC에서 실행해 2026-12-06 23:24:19와 2026-12-07 00:24:41 두 보고서를 생성했다. 두 보고서 모두 `Stored-size API available: True`, 6개 루트 검사, `END OF REPORT`로 종료되며 FATAL 항목이 없다.
- 두 보고서 모두 scan errors 133건(Local 1, ProgramData 130, Program Files 2), reparse points skipped 54건이다. 권한 제한 등으로 결과가 완전하지 않다. 실제 재분석 지점 제외는 의도된 동작이다.
- Local stored 추정치가 31.63 GiB에서 10.32 GiB로 감소했고 Google Play Games 데이터 정리가 반영되었다. 이는 사용자가 정리한 결과로, FolderAudit 자체 삭제 기능의 결과가 아니다.
- 사용자가 보고한 별도의 실행 실패/크래시 수정 이력은 이 대화에서 확인되지 않는다. 모든 Windows 환경에 대한 검증은 하지 못했다.

### 코드에서 확인되는 한계와 잠재 문제(재현 확인된 버그와 구분)
1. `GetCompressedFileSizeW`는 정확한 디스크 할당 크기가 아니다. 클러스터 반올림, 하드링크, 파일 시스템 메타데이터 등의 차이와 중복 집계 가능성이 있다. API가 반환하지 못한 크기는 stored 합계에서 제외된다.
2. 검사 권한, 긴 경로 및 잠긴 파일 등으로 일부 항목을 읽지 못할 수 있다. 최대 100개 오류 예시만 보존한다. 레지스트리 조회의 `SilentlyContinue` 오류는 스캔 오류 카운트에 반영되지 않을 수 있다.
3. 설치 프로그램 목록은 레지스트리 Uninstall 항목 기반이다. MS Store 앱, 포터블 프로그램, 서비스, 작업 스케줄러 등은 포괄하지 않는다. 등록이 없다고 잔여 파일로 확정하면 안 된다.
4. 캐시 후보는 이름 기반이라 오탐/누락이 있다. 특히 직접 하위 디렉터리보다 깊은 캐시 경로를 별도 후보로 보여주지 않는다. 폴더 자체 수정 날짜는 마지막 실제 사용 날짜를 뜻하지 않는다.
5. 모든 깊이의 디렉터리를 순회하나 개별 집계 출력은 최상위 및 2단계까지만 제공한다. 2단계 표는 상위 20개, 대용량 표는 200개로 제한된다.
6. 실제 진행률, 취소·재개, 검사 시간 예측, 전체 C 드라이브 검사, 상세 파일 목록 내보내기가 없다.
7. 저장 크기 API를 사용할 수 없을 때 stored 값이 0으로 나타날 수 있다. `unknown files`와 logical을 함께 확인해야 한다. 이 경우 0은 실제 파일 사용량이 0이라는 뜻이 아니다.
8. 보고서 이름의 시간 단위가 초이며 `StreamWriter` 덮어쓰기 방식이라 같은 초에 같은 위치에서 중복 실행하면 충돌/덮어쓰기 가능성이 있다. 동시 실행 방지 없음.
9. 보고서 writer 생성이 주요 try 블록보다 앞에 있다. 실행 폴더 쓰기 권한이 없거나 파일을 열지 못하면 정상적인 FATAL 보고서 생성 경로를 거치지 못할 수 있다.
10. 최상위 catch가 치명적 예외를 기록한 뒤 명시적인 `exit 1`을 실행하지 않는다. 따라서 CMD의 `if errorlevel 1`만으로 모든 실패를 식별할 수 없다. 사용자는 `FATAL`/`END OF REPORT` 확인이 필요하다.
11. 재분석 지점을 전부 건너뛰므로 링크/클라우드 placeholder 등에 해당하는 실제 사용량이 누락될 수 있다. 사용자 개인정보 가림 기능은 없다.

## 6. 다음 개선 사항

### 대화에서 제안된 사항
- 보고서에 나온 삭제 후보를 체크박스로 선택하고 예상 확보 용량을 계산한 뒤 정리할 수 있는 전용 정리 프로그램을 제안했다. 사용자가 제작을 승인하거나 구현을 완료한 기록은 이 대화에 없다. 기존 FolderAudit 1.0은 분석 전용이며 삭제 기능을 추가할 때는 별도 사용자 승인이 필요하다.
- GoogleUpdater 서비스/작업 스케줄러 존재 여부는 기존 보고서에서 확인할 수 없으므로 추가 읽기 전용 진단이 필요하다고 안내했다. 이 역시 구현 확정 사항은 아니다.

### 인수인계 시 권장하는 후속 검토(새 제안, 승인된 작업 아님)
- 우선 오류 종료코드와 보고서 생성 오류 처리, 동시 실행/파일명 충돌 방지 개선.
- API 미지원/미확인 크기 표시를 강화하고 저장 용량 추정의 정확성 검증. 하드링크 중복 집계 대응 가능성 검토.
- 권한 오류 종류별 집계, 선택적 검사 루트, 상세 캐시 검사, 서비스/작업 스케줄러 및 설치 목록 대조 등 읽기 전용 분석 확장.
- 한국어 콘솔/보고서, 진행률, 취소 기능, 개인정보 마스킹, CSV/JSON 내보내기는 사용자의 요청에 맞추어 별도 협의.
- 삭제 기능이 필요해지면 분석 기능과 구분하여 안전한 기본값, 명시적 선택 및 최종 확인, 보호 경로 차단, 재분석 지점 검증, 복구 가능성, 삭제 로그를 설계. 기존 승인 없이 자동 삭제를 구현하지 않는다.
- Windows PowerShell 5.1/Windows 11 환경에서 테스트하고 기존 보고서 형식/배포 구조와의 호환성을 확인한 후 버전 갱신.

## 7. 최신 확인 버전 전체 원본 소스(파일별, 생략 없음)

다음 세 파일은 원본 `FolderAudit-1.0.zip`에서 직접 읽어 가져왔다. 문서 내 코드 블록은 텍스트 내용의 완전한 사본이며, 원본 바이트/인코딩/줄바꿈까지 보존해야 한다면 원본 ZIP을 그대로 사용한다. 별도 프로젝트 파일, 바이너리 및 settings.xml은 원본 ZIP에 없다.

### 7.1. `FolderAudit/Run.cmd`

원본 크기: 232 bytes. SHA-256: `c8367ec8a95257afd33b203c93d3195169398fb5bc642ff5364e10dceee57cbc`.

```bat
@echo off
cd /d "%~dp0"
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
"%PS%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Scan.ps1"
if errorlevel 1 echo Scan exited with an error.
echo.
pause
```

### 7.2. `FolderAudit/Scan.ps1`

원본 크기: 9,462 bytes. SHA-256: `4ae47b2a044fa5c04e9b6f50ae66dd371906db3e281bbecd7dcff04ec28299d1`.

```powershell
# FolderAudit 1.0 - Windows PowerShell 5.1, read-only scan
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$report = Join-Path $PSScriptRoot ('FolderAudit-report-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
$utf8 = New-Object System.Text.UTF8Encoding($true)
$writer = New-Object System.IO.StreamWriter($report, $false, $utf8)
$script:errors = 0
$script:skipped = 0
$script:examples = New-Object 'System.Collections.Generic.List[string]'
$script:large = New-Object 'System.Collections.Generic.List[object]'
$script:allocOK = $false
try {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FolderAuditNative {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);
    public static long StoredBytes(string path) {
        uint high;
        uint low = GetCompressedFileSizeW(path, out high);
        if (low == 0xffffffff && Marshal.GetLastWin32Error() != 0) return -1;
        return (long)(((ulong)high << 32) | low);
    }
}
'@
    $script:allocOK = $true
} catch { }
function LogLine([string]$line) { $writer.WriteLine($line) }
function SizeText([long]$n) { return ('{0:N0} B ({1:N2} GiB)' -f $n, ($n / 1GB)) }
function NoteError([string]$path, [string]$message) {
    $script:errors++
    if ($script:examples.Count -lt 100) { $script:examples.Add("$path :: $message") }
}
function NewStat([string]$path, [datetime]$modified) {
    return [pscustomobject]@{Path=$path; Modified=$modified; Bytes=[long]0; Stored=[long]0; Unknown=[long]0; Files=[long]0; Dirs=[long]0}
}
function AddStat($stat, [long]$bytes, [long]$stored) {
    $stat.Bytes += $bytes; $stat.Files++
    if ($stored -ge 0) { $stat.Stored += $stored } else { $stat.Unknown++ }
}
function Describe($stat) {
    return ('{0} | logical={1} | stored={2} | stored unknown files={3} | files={4} | subdirs={5} | modified={6:yyyy-MM-dd HH:mm:ss}' -f $stat.Path, (SizeText $stat.Bytes), (SizeText $stat.Stored), $stat.Unknown, $stat.Files, $stat.Dirs, $stat.Modified)
}
function FileStat($item, $top, $sub) {
    try {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $script:skipped++; return }
        $len = [long]$item.Length
        $stored = [long]-1
        if ($script:allocOK) { try { $stored = [FolderAuditNative]::StoredBytes($item.FullName) } catch {} }
        AddStat $top $len $stored
        if ($null -ne $sub) { AddStat $sub $len $stored }
        if ($len -ge 50MB -or $stored -ge 50MB) {
            $script:large.Add([pscustomobject]@{Path=$item.FullName; Bytes=$len; Stored=$stored; Modified=$item.LastWriteTime})
            if ($script:large.Count -ge 400) {
                $keep = @($script:large | Sort-Object @{Expression={if ($_.Stored -ge 0) {$_.Stored} else {$_.Bytes}};Descending=$true} | Select-Object -First 200)
                $script:large.Clear(); foreach ($k in $keep) { $script:large.Add($k) }
            }
        }
    } catch { NoteError $item.FullName $_.Exception.Message }
}
function ScanTop($item) {
    $top = NewStat $item.FullName $item.LastWriteTime
    $subs = New-Object 'System.Collections.Generic.List[object]'
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $script:skipped++; return [pscustomobject]@{Top=$top; Subs=$subs; Skipped=$true} }
    if (-not ($item -is [IO.DirectoryInfo])) { FileStat $item $top $null; return [pscustomobject]@{Top=$top; Subs=$subs; Skipped=$false} }
    $stack = New-Object 'System.Collections.Generic.Stack[object]'
    $stack.Push([pscustomobject]@{Dir=$item; Sub=$null; First=$true})
    while ($stack.Count -gt 0) {
        $node = $stack.Pop()
        try { $children = $node.Dir.GetFileSystemInfos() } catch { NoteError $node.Dir.FullName $_.Exception.Message; continue }
        foreach ($child in $children) {
            try {
                if (($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $script:skipped++; continue }
                if ($child -is [IO.DirectoryInfo]) {
                    $top.Dirs++
                    $sub = $node.Sub
                    if ($node.First) { $sub = NewStat $child.FullName $child.LastWriteTime; $subs.Add($sub) }
                    elseif ($null -ne $sub) { $sub.Dirs++ }
                    $stack.Push([pscustomobject]@{Dir=$child; Sub=$sub; First=$false})
                } else { FileStat $child $top $node.Sub }
            } catch { NoteError $child.FullName $_.Exception.Message }
        }
    }
    return [pscustomobject]@{Top=$top; Subs=$subs; Skipped=$false}
}
try {
    LogLine 'FolderAudit 1.0 | READ ONLY | No cleanup or deletion performed'
    LogLine ('Date: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz'))
    LogLine 'Logical = file length; stored = GetCompressedFileSizeW estimate, NOT exact allocated disk size; excludes unknown files, may differ due to clusters, hard links, deduplication or filesystem metadata. Reparse points skipped. Access errors cause partial results.'
    LogLine 'File names and paths are included; review for privacy before sharing. File contents are not read.'
    LogLine ('Stored-size API available: ' + $script:allocOK)
    $roots = @($env:LOCALAPPDATA, (Join-Path $env:USERPROFILE 'AppData\LocalLow'), $env:APPDATA, $env:ProgramData, $env:ProgramFiles, ${env:ProgramFiles(x86)}) | Where-Object { $_ } | Select-Object -Unique
    foreach ($root in $roots) {
        Write-Host "Scanning: $root" -ForegroundColor Cyan
        LogLine "`r`n===== ROOT: $root ====="
        $beforeErrors = $script:errors; $beforeSkipped = $script:skipped
        $rows = New-Object 'System.Collections.Generic.List[object]'
        try {
            $ri = New-Object IO.DirectoryInfo($root)
            if (($ri.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $script:skipped++; LogLine 'Root is a reparse point; skipped.'; continue }
            $items = $ri.GetFileSystemInfos()
        } catch { NoteError $root $_.Exception.Message; LogLine 'ROOT UNAVAILABLE'; continue }
        foreach ($item in $items) {
            try { $rows.Add((ScanTop $item)) } catch { NoteError $item.FullName $_.Exception.Message }
        }
        $sorted = @($rows | Sort-Object @{Expression={$_.Top.Stored};Descending=$true}, @{Expression={$_.Top.Bytes};Descending=$true})
        $totalBytes = [long]0; $totalStored = [long]0; $totalUnknown = [long]0; $totalFiles = [long]0
        foreach ($r in $sorted) { $totalBytes += $r.Top.Bytes; $totalStored += $r.Top.Stored; $totalUnknown += $r.Top.Unknown; $totalFiles += $r.Top.Files }
        LogLine ('TOTAL logical={0}; stored={1}; unknown files={2}; files={3}; errors={4}; reparse skipped={5}' -f (SizeText $totalBytes), (SizeText $totalStored), $totalUnknown, $totalFiles, ($script:errors-$beforeErrors), ($script:skipped-$beforeSkipped))
        LogLine '-- ALL TOP-LEVEL ITEMS --'
        foreach ($r in $sorted) { if ($r.Skipped) { LogLine ($r.Top.Path + ' | REPARSE SKIPPED') } else { LogLine (Describe $r.Top) } }
        LogLine '-- SECOND-LEVEL DIRECTORIES (largest 20 per top-level item) --'
        foreach ($r in $sorted) {
            foreach ($sub in @($r.Subs | Sort-Object Stored,Bytes -Descending | Select-Object -First 20)) { LogLine (Describe $sub) }
        }
        LogLine '-- NAME-BASED CACHE / TEMP / LOG CANDIDATES (NOT APPROVED FOR DELETION) --'
        foreach ($r in $sorted) {
            foreach ($stat in @($r.Top) + @($r.Subs.ToArray())) {
                if ([IO.Path]::GetFileName($stat.Path) -match '^(temp|tmp|cache|caches|.*cache|crashdumps|crashpad|logs?|.*\.log|installer|.*installer|.*cleanup)$') { LogLine (Describe $stat) }
            }
        }
        $writer.Flush()
    }
    LogLine "`r`n===== LARGE FILES (up to 200, 50 MiB or larger; metadata only) ====="
    foreach ($f in @($script:large | Sort-Object @{Expression={if ($_.Stored -ge 0) {$_.Stored} else {$_.Bytes}};Descending=$true} | Select-Object -First 200)) {
        $storedText = if ($f.Stored -ge 0) { SizeText $f.Stored } else { 'unknown' }
        LogLine ('{0} | logical={1} | stored={2} | modified={3:yyyy-MM-dd HH:mm:ss}' -f $f.Path, (SizeText $f.Bytes), $storedText, $f.Modified)
    }
    LogLine "`r`n===== REGISTERED INSTALLED PROGRAMS (registry; not exhaustive) ====="
    $keys = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*')
    foreach ($key in $keys) {
        $apps = @(Get-ItemProperty -Path $key -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName } | Sort-Object DisplayName)
        foreach ($app in $apps) { LogLine ('{0} | version={1} | publisher={2} | location={3}' -f $app.DisplayName,$app.DisplayVersion,$app.Publisher,$app.InstallLocation) }
    }
    LogLine "`r`n===== SCAN LIMITATIONS ====="
    LogLine ('Total scan errors: {0}; reparse points skipped: {1}' -f $script:errors,$script:skipped)
    foreach ($e in $script:examples) { LogLine $e }
    LogLine 'END OF REPORT'
} catch {
    LogLine ('FATAL: ' + $_.Exception.ToString())
    Write-Warning $_.Exception.Message
} finally { $writer.Dispose() }
Write-Host "`nReport: $report" -ForegroundColor Green
```

### 7.3. `FolderAudit/사용안내.txt`

원본 크기: 964 bytes. SHA-256: `3037cca330021cea8c5d7267ad049b2fb2cd0e1bfd34a2575776e630b39eb784`.

```text
FolderAudit 1.0

1. ZIP을 풀고 FolderAudit 폴더의 Run.cmd를 더블클릭합니다.
2. 검사 완료 후 같은 폴더에 FolderAudit-report-날짜.txt가 생깁니다.
3. 보고서를 확인한 후 채팅에 첨부해 주세요.

삭제, 레지스트리 수정, 프로그램 종료 기능은 없습니다. 보고서만 생성합니다.
관리자 권한 없이 실행하며 권한 제한 및 링크/재분석 지점은 건너뜁니다.
파일 내용은 읽지 않으나 이름과 경로, 설치 프로그램 정보는 보고서에 포함됩니다. 공유 전 개인 정보 확인을 권장합니다.
저장 크기는 Windows API 기반 추정치로 탐색기의 디스크 할당 크기와 다를 수 있습니다. 하드링크 등 중복 집계 가능성이 있습니다.
캐시 후보는 이름 기반이며 삭제 안전성을 보장하지 않습니다.
Windows PowerShell 5.1 대상. 실제 Windows 실행 검증은 하지 못했습니다.
```

원본 ZIP SHA-256: `e6ead5a02d659cd527db5903d686f1ba505fb47a289fca62cacb65c8a5644b96`.
