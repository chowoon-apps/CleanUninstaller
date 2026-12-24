# GitHub의 Windows 서버에서 실행하는 시험. 빌드된 EXE로
#  1) 자체 검사(목록 조회·판정·가짜 프로그램 흔적으로 실제 정리·복원), 2) 업데이트 교체 시험, 3) 되돌리기 시험을 합니다.
# 실제 프로그램은 제거하지 않습니다. 정리·복원 시험은 이 스크립트가 만든 가짜 흔적(CUTestVendorZq9)만 대상으로 합니다.
param([string]$Exe = 'bin/Release/net48/CleanUninstaller.exe')
$ErrorActionPreference = 'Stop'

function Start-Test($dir, $arguments, $timeoutMs) {
  New-Item -ItemType Directory $dir -Force | Out-Null
  $copy = Join-Path $dir 'CleanUninstaller.exe'; Copy-Item $Exe $copy -Force
  $p = Start-Process -FilePath $copy -ArgumentList $arguments -PassThru
  $null = $p.Handle
  if (-not $p.WaitForExit($timeoutMs)) {
    $p.Kill(); $rep = Join-Path $dir 'report.txt'
    if (Test-Path $rep) { Write-Host "── 시간 초과 전 보고서 ──"; Get-Content $rep -Raw -Encoding utf8 | Write-Host }
    throw "시간 초과: $arguments" }
  return @{ Process = $p; Exe = $copy }
}
function Read-Report($path) { if (Test-Path $path) { Get-Content $path -Raw -Encoding utf8 } else { '(보고서 없음)' } }

# 1) 자체 검사
# 1.2.2: 실제 화면·마우스 시험을 가리는 시험 서버의 터미널 창을 최소화
Add-Type -Namespace CuCi -Name Win -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t); [DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);'
foreach ($c in 'CASCADIA_HOSTING_WINDOW_CLASS', 'ConsoleWindowClass') { $h = [CuCi.Win]::FindWindow($c, [NullString]::Value); if ($h -ne [IntPtr]::Zero) { [void][CuCi.Win]::ShowWindow($h, 6); Write-Host "최소화: $c" } }
$d = Join-Path $env:RUNNER_TEMP 'selftest'; $report = Join-Path $d 'report.txt'
$env:CU_SELFTEST_FIXTURES = '1'
$env:CU_SCREENS = Join-Path $env:RUNNER_TEMP 'screens'   # 0.6.1 I4: 주요 화면 그림(배율 100%·150% 흉내)
$t = Start-Test $d "--self-test `"$report`"" 900000
$env:CU_SELFTEST_FIXTURES = $null
$env:CU_SCREENS = $null
$r = Read-Report $report
Write-Host "자체 검사 종료 코드: $($t.Process.ExitCode)"; Write-Host $r
if ($t.Process.ExitCode -ne 0 -or ($r.Trim() -split "`n")[-1].Trim() -ne 'PASS') { throw '자체 검사 실패' }

# 화면 캡처를 시험 기록에도 남김(그림 보관소에 접근할 수 없는 환경에서 확인용). SCRN <이름> <base64 조각> 형식.
$shots = Join-Path $env:RUNNER_TEMP 'screens'
if (Test-Path $shots) {
  foreach ($f in Get-ChildItem $shots -Filter *.png) {
    $b = [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName))
    for ($i = 0; $i -lt $b.Length; $i += 4000) { Write-Host ("SCRN " + $f.Name + " " + $b.Substring($i, [Math]::Min(4000, $b.Length - $i))) }
  }
}

# 2) 업데이트 교체 시험
$d = Join-Path $env:RUNNER_TEMP 'update'; $report = Join-Path $d 'report.txt'
$t = Start-Test $d "--self-test-update `"$report`"" 120000
$h = (Get-FileHash $Exe -Algorithm SHA256).Hash
$child = "$report.child"
for ($i = 0; $i -lt 120 -and -not (Test-Path $child); $i++) { Start-Sleep -Milliseconds 500 }
Start-Sleep -Seconds 1
$r = Read-Report $report; $c = Read-Report $child
Write-Host "이전 버전 역할: 종료 코드 $($t.Process.ExitCode) / $r"; Write-Host "새 버전 역할: $c"
if ($t.Process.ExitCode -ne 0 -or $r.Trim() -ne 'PARENT-OK' -or $c.Trim() -ne 'PASS') { throw '업데이트 교체 시험 실패' }
if (Test-Path "$($t.Exe).old") { throw '.old 파일이 남음' }
if (Test-Path "$($t.Exe).download") { throw '.download 파일이 남음' }
if ((Get-FileHash $t.Exe -Algorithm SHA256).Hash -ne $h) { throw '교체된 EXE가 다름' }
Write-Host '업데이트 교체 시험 통과'

# 3) 되돌리기 시험
$d = Join-Path $env:RUNNER_TEMP 'rollback'; $report = Join-Path $d 'report.txt'
$t = Start-Test $d "--self-test-update `"$report`" fail" 120000
$r = Read-Report $report
Write-Host "종료 코드 $($t.Process.ExitCode) / $r"
if ($t.Process.ExitCode -ne 0 -or -not $r.StartsWith('PASS-ROLLBACK')) { throw '되돌리기 시험 실패' }
if (-not (Test-Path $t.Exe) -or (Test-Path "$($t.Exe).old")) { throw '되돌린 뒤 파일 상태 이상' }
Write-Host '되돌리기 시험 통과'
