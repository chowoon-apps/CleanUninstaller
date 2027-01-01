#!/bin/sh
# 시험용 EXE도 이름·버전이 같아야 자체 검사의 "프로그램 이름·버전 확인" 항목을 그대로 쓸 수 있습니다.
# 개발 환경(리눅스 + Mono)용 업데이트 모듈 시험. 저장소 최상위 폴더에서 실행: sh tests/run-local-tests.sh
set -e
dotnet build -c Release -nologo -v q
EXE=bin/Release/net48/CleanUninstaller.exe
SHA=$(sha256sum "$EXE" | cut -d' ' -f1 | tr a-f A-F)
mkdir -p tests/out
VER=$(sed -n 's:.*<AssemblyVersion>\(.*\)</AssemblyVersion>.*:\1:p' CleanUninstaller.csproj)
echo "[assembly: System.Reflection.AssemblyVersion(\"$VER\")]" > tests/out/AssemblyInfo.cs
mcs -nologo -langversion:7 -sdk:4.8 -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Web.Extensions.dll -r:System.ServiceProcess.dll \
    -main:CleanUninstaller.LocalTests -out:tests/out/CleanUninstaller.exe tests/out/AssemblyInfo.cs Main.cs Residue.cs FolderAnalysis.cs FolderTab.cs Orphans.cs ResultForm.cs Updater.cs SelfTest.cs Programs.cs Advice.cs Trace.cs Remove.cs SelfTest062.cs Columns.cs Clean.cs CleanTab.cs SelfTest070.cs Startup.cs StartupTab.cs SelfTest080.cs Force.cs SelfTest090.cs Help.cs Polish.cs PolishUi.cs SelfTest101.cs Records.cs Clean110.cs SelfTest110.cs Snapshot.cs InstallRec.cs Silent.cs Steam.cs InstallUi.cs SelfTest120.cs Quick.cs HeaderCheck.cs SelfTest121.cs SelfTest123.cs tests/LocalTests.cs
python3 -I tests/fake_github.py 8765 "$EXE" &
PID=$!
trap 'kill $PID 2>/dev/null' EXIT
sleep 1
no_proxy=127.0.0.1 NO_PROXY=127.0.0.1 http_proxy= HTTP_PROXY= mono tests/out/CleanUninstaller.exe http://127.0.0.1:8765 "$EXE" "$SHA"
