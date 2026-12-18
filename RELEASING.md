# 릴리스 방법 (업데이트 버튼이 읽는 규칙)

[도움말 → 업데이트 확인]은 `GET https://api.github.com/repos/chowoon-apps/CleanUninstaller/releases/latest`를 읽습니다.

1. 버전 올리기: `CleanUninstaller.csproj`의 Version/AssemblyVersion/FileVersion, `Updater.cs`의 `AppInfo.Version`을 같은 값으로.
2. 릴리스 설명: `release-notes/v<버전>.md`
3. 커밋 후 태그 push: `git tag v0.2.2 && git push origin v0.2.2`
4. GitHub Actions(`.github/workflows/release.yml`)가 Windows 서버에서
   빌드 → 태그·버전 일치 확인 → `--self-test` → `--self-test-update`(교체·재시작) → `--self-test-update fail`(되돌리기) → **Draft 릴리스** 생성(설명 끝에 `SHA256:` 자동 추가).
5. 저장소 주인이 GitHub 릴리스 화면에서 Draft를 열어 **[Publish release]**. Draft·Pre-release는 업데이트 버튼에 잡히지 않습니다.

## 업데이트가 받아들이는 조건 (Updater.cs)
- 태그 `v0.2.2` 형식, EXE 어셈블리 이름 `CleanUninstaller`·버전이 태그와 같음
- 첨부 파일 이름이 정확히 `CleanUninstaller.exe`, 주소가 `https://github.com/chowoon-apps/CleanUninstaller/releases/download/...`
- 크기 일치, SHA256 일치(설명의 `SHA256:` 줄과 GitHub asset digest가 둘 다 있으면 서로도 같아야 함)

## 교체 흐름
확인 → 사용자 승인 → `CleanUninstaller.exe.download`로 받기·검사 → 단일 실행 잠금 해제 → 실행 중 EXE를 `.old`로 이름 변경 → 새 EXE 배치 →
`CleanUninstaller.exe --updated <이전PID>` 실행(관리자 권한 그대로) → 새 버전이 창을 띄우면 `Local\CleanUninstaller.UpdateReady.<PID>` 신호 → 이전 프로세스 종료 → 새 버전이 `.old` 삭제.
30초 안에 신호 없이 새 프로세스가 끝나면 이전 버전으로 되돌리고 잠금을 다시 잡습니다.
