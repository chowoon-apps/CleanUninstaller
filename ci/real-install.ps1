# B2 (1.2.0): 실제 무료 프로그램을 시험 서버에 설치하고 CleanUninstaller로 지운 뒤, 설치 전 상태와 남은 차이를 셉니다. 사용자 PC에서는 실행하지 않습니다.
# 받기에 실패한 프로그램은 건너뜁니다(인터넷 문제로 빌드가 실패하지 않게).
param([string]$Exe = 'bin/Release/net48/CleanUninstaller.exe')
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
$dir = Join-Path $env:RUNNER_TEMP 'real'; New-Item -ItemType Directory $dir -Force | Out-Null
$lines = @()
function Get-GitHub($repo, $pattern) {
  $h = @{ 'User-Agent' = 'cu-test' }; if ($env:GH_TOKEN) { $h['Authorization'] = "Bearer $env:GH_TOKEN" }
  $r = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers $h
  return ($r.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1).browser_download_url
}
$apps = @(
  @{ Name = 'Notepad++ (NSIS)'; Args = '/S'; Url = { Get-GitHub 'notepad-plus-plus/notepad-plus-plus' '^npp\..*Installer\.x64\.exe$' } },
  @{ Name = 'WinMerge (Inno Setup)'; Args = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'; Url = { Get-GitHub 'WinMerge/winmerge' '^WinMerge-.*-x64-Setup\.exe$' } },
  @{ Name = 'KeePassXC (MSI)'; Args = '/qn /norestart'; Url = { Get-GitHub 'keepassxreboot/keepassxc' '(Win64|x64|amd64|x86_64)\.msi$' } },
  @{ Name = 'Neovim (MSI)'; Args = '/qn /norestart'; Url = { Get-GitHub 'neovim/neovim' '^nvim-win(64|-x86_64)\.msi$' } },
  @{ Name = 'ShareX (Inno Setup)'; Args = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NORUN'; Url = { Get-GitHub 'ShareX/ShareX' '^ShareX-.*setup.*\.exe$' } },
  @{ Name = 'Everything (NSIS)'; Args = '/S'; Url = { $p = (Invoke-WebRequest 'https://www.voidtools.com/downloads/' -UseBasicParsing).Content; 'https://www.voidtools.com/' + [regex]::Match($p, 'Everything-[\d.]+\.x64-Setup\.exe').Value } },
  @{ Name = 'VLC (NSIS)'; Args = '/L=1042 /S'; Url = { $b = 'https://download.videolan.org/pub/videolan/vlc/last/win64/'; $p = (Invoke-WebRequest $b -UseBasicParsing).Content; $b + [regex]::Match($p, 'vlc-[\d.]+-win64\.exe').Value } }
)
$i = 0
foreach ($a in $apps) {
  $i++
  try {
    $u = & $a.Url; if (-not $u) { throw '내려받기 주소를 찾지 못함' }
    $f = Join-Path $dir ("$i-" + [IO.Path]::GetFileName(([uri]$u).AbsolutePath)); Invoke-WebRequest $u -OutFile $f -UseBasicParsing -UserAgent 'Mozilla/5.0'
    if ((Get-Item $f).Length -lt 500KB) { throw '파일이 너무 작음' }
    Write-Host "받음: $($a.Name) $([math]::Round((Get-Item $f).Length/1MB,1)) MB / 서명 $((Get-AuthenticodeSignature $f).Status)"; $lines += "$($a.Name)|$f|$($a.Args)"
  } catch { Write-Host "건너뜀(받기 실패): $($a.Name) — $_" }
}
if (-not ($lines -match "\(MSI\)")) { Write-Host "INFO MSI 프로그램을 받지 못해 MSI 방식은 이번에 확인하지 못함" }
if ($lines.Count -eq 0) { Write-Host 'INFO 받은 프로그램이 없어 실제 설치 시험 생략'; exit 0 }
$list = Join-Path $dir 'list.txt'; [IO.File]::WriteAllLines($list, $lines); $report = Join-Path $dir 'report.txt'
$env:CU_SELFTEST_FIXTURES = '1'
$copy = Join-Path $dir 'CleanUninstaller.exe'; Copy-Item $Exe $copy -Force
$p = Start-Process -FilePath $copy -ArgumentList "--self-test-install `"$report`" `"$list`"" -PassThru; $null = $p.Handle
$ok = $p.WaitForExit(1500000); if (-not $ok) { $p.Kill() }
if (Test-Path $report) { Get-Content $report -Raw -Encoding utf8 | Write-Host }
if (-not $ok) { throw '시간 초과: 실제 설치 시험' }
if ($p.ExitCode -ne 0) { throw '실제 설치 프로그램 시험 실패' }
