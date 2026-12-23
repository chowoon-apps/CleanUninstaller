// 개발 환경(리눅스 + Mono)에서 돌리는 업데이트 모듈 시험. 가짜 GitHub 서버(tests/fake_github.py)가 필요합니다.
// 빌드: tests/run-local-tests.sh 참고. 실제 Windows 교체·재실행 시험은 GitHub 빌드 서버의 --self-test-update에서 합니다.
using System;
using System.IO;
using System.Net;
using System.Threading;

namespace CleanUninstaller
{
    static class LocalTests
    {
        static int pass, fail;
        static void T(string name, Action a)
        {
            try { a(); pass++; Console.WriteLine("PASS " + name); }
            catch (Exception e) { fail++; Console.WriteLine("FAIL " + name + " : " + e.GetType().Name + " " + e.Message); }
        }
        static void Expect<TEx>(Action a) where TEx : Exception
        {
            try { a(); } catch (TEx) { return; }
            throw new Exception("예외 " + typeof(TEx).Name + " 가 나와야 함");
        }

        static int Main(string[] args)
        {
            string server = args[0];          // 예: http://127.0.0.1:8765
            string goodExe = args[1];         // 이번에 빌드한 CleanUninstaller.exe (0.2.1)
            string goodSha = args[2], otherSha = new string('0', 64);
            long goodSize = new FileInfo(goodExe).Length;
            string work = Path.Combine(Path.GetTempPath(), "cu-localtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string target = Path.Combine(work, "CleanUninstaller.exe.download");

            T("자체 검사의 업데이트 정보 13항목", () => SelfTest.UpdateParseTests(_ => { }));
            T("자체 검사의 0.2.0 흔적 판별", () => SelfTest.LeftoverTests(_ => { }));
            T("0.6.0 규칙(결과 합치기·upc_r2.ini·이름 표·ROT13·추천 단계)", () => SelfTest.V060RuleTests(x => Console.WriteLine("     " + x)));
            T("0.6.2 규칙(아이콘 크기·MSI 키·제거 중 임시 폴더 이름·삭제 판단 카드)", () => SelfTest.V062RuleTests(x => Console.WriteLine("     " + x)));
            T("0.7.0 규칙(열 너비·판단 카드 보강·PC 정리)", () => SelfTest.V070RuleTests(x => Console.WriteLine("     " + x)));
            T("0.7.1 규칙(브라우저·프로그램 캐시 범위)", () => SelfTest.V071RuleTests(x => Console.WriteLine("     " + x)));
            T("0.8.0 규칙(연결 등록 모양·예전 백업 호환)", () => SelfTest.V080RuleTests(x => Console.WriteLine("     " + x)));
            T("0.9.0 규칙(강제 제거 대상)", () => SelfTest.V090RuleTests(x => Console.WriteLine("     " + x)));
            T("1.0.1 규칙(백업 없이 삭제 안내·재부팅 대기)", () => SelfTest.V101RuleTests(x => Console.WriteLine("     " + x)));
            T("1.1.0 규칙(기록 위치·이름 기준 기록·⚠ 안내)", () => SelfTest.V110RuleTests(x => Console.WriteLine("     " + x)));
            T("1.2.0 규칙(설치 기록·무인 제거·Steam)", () => SelfTest.V120RuleTests(x => Console.WriteLine("     " + x)));
            T("1.2.1 규칙(묻는 창)", () => SelfTest.V121RuleTests(x => Console.WriteLine("     " + x)));
            T("제작사·제품명·버전 정렬 판별", () =>
            {
                // 경로 관련 항목(RegisteredOk 등)은 Windows 폴더 구조가 필요해 빌드 서버에서만 확인합니다.
                if (Engine.Vendor("Google LLC") != "google" || Engine.Vendor("주식회사 넥슨코리아") != "넥슨코리아") throw new Exception("제작사");
                System.Collections.Generic.List<string> f, s; Engine.ProductKeys(new App { Name = "Google Play Games", Publisher = "Google LLC" }, out f, out s);
                if (!f.Contains("googleplaygames") || !s.Contains("playgames")) throw new Exception("제품명");
                if (!Engine.RefersTo(@"C:\P\Play Games\a.exe", @"C:\P\Play Games") || Engine.RefersTo(@"C:\P\Play Games Beta\a.exe", @"C:\P\Play Games")) throw new Exception("경로 경계");
                if (VersionComparer.Instance.Compare("10.0", "9.5") <= 0) throw new Exception("버전 정렬");
            });

            Updater.StrictUrl = false; // 가짜 서버가 http://127.0.0.1 이므로
            Updater.ApiBase = server + "/ok";
            T("최신 릴리스 조회", () =>
            {
                var i = Updater.CheckLatest();
                if (i.Tag != "v0.2.1" || i.Sha256 != goodSha || i.Size != goodSize) throw new Exception("해석 값 다름");
                if (Updater.IsNewer(i)) throw new Exception("같은 버전을 새 버전으로 봄");
            });
            Updater.ApiBase = server + "/none";
            T("릴리스 없음(404) → null", () => { if (Updater.CheckLatest() != null) throw new Exception("null 아님"); });
            Updater.ApiBase = server + "/limit";
            T("조회 제한(403) → 안내 문구", () =>
            {
                try { Updater.CheckLatest(); throw new Exception("예외 없음"); }
                catch (IOException e) { if (!e.Message.Contains("조회 횟수 제한")) throw; }
            });
            Updater.ApiBase = "http://127.0.0.1:1";
            T("서버 연결 실패 → 안내 문구", () =>
            {
                try { Updater.CheckLatest(); throw new Exception("예외 없음"); }
                catch (IOException e) { if (!e.Message.Contains("연결하지 못했습니다")) throw; }
            });

            Func<string, string, long, UpdateInfo> info = (path, sha, size) => new UpdateInfo { Version = new Version(AppInfo.Version), Tag = "v" + AppInfo.Version, Url = server + path, Sha256 = sha, Size = size };
            T("정상 다운로드·검사 통과", () =>
            {
                int last = -1;
                Updater.Download(info("/files/good.exe", goodSha, goodSize), target, p => last = p, CancellationToken.None);
                if (!File.Exists(target) || last != 100) throw new Exception("파일 없음 또는 진행률 " + last);
                File.Delete(target);
            });
            T("SHA256 다르면 거부·파일 삭제", () =>
            {
                Expect<InvalidDataException>(() => Updater.Download(info("/files/good.exe", otherSha, goodSize), target, null, CancellationToken.None));
                if (File.Exists(target)) throw new Exception("받은 파일이 남음");
            });
            T("크기 다르면 거부(작게 알려진 경우)", () => Expect<InvalidDataException>(() => Updater.Download(info("/files/good.exe", goodSha, goodSize - 10), target, null, CancellationToken.None)));
            T("크기 다르면 거부(크게 알려진 경우)", () => Expect<InvalidDataException>(() => Updater.Download(info("/files/good.exe", goodSha, goodSize + 10), target, null, CancellationToken.None)));
            T("다른 프로그램 파일 거부", () =>
            {
                string other = Path.Combine(work, "other.bin");
                File.WriteAllBytes(other, new byte[] { 1, 2, 3 }); // 서버가 같은 내용을 줌
                Expect<InvalidDataException>(() => Updater.Download(info("/files/junk.bin", "039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81", 3), target, null, CancellationToken.None));
                if (File.Exists(target)) throw new Exception("받은 파일이 남음");
            });
            T("버전이 다른 프로그램 거부", () =>
            {
                var i = info("/files/good.exe", goodSha, goodSize); i.Version = new Version(9, 9, 9); i.Tag = "v9.9.9";
                Expect<InvalidDataException>(() => Updater.Download(i, target, null, CancellationToken.None));
                if (File.Exists(target)) throw new Exception("받은 파일이 남음");
            });
            T("다운로드 취소", () =>
            {
                var cts = new CancellationTokenSource();
                Expect<OperationCanceledException>(() => Updater.Download(info("/files/slow.exe", goodSha, goodSize), target, p => { if (p >= 1) cts.Cancel(); }, cts.Token));
                if (File.Exists(target)) throw new Exception("받은 파일이 남음");
            });

            try { Directory.Delete(work, true); } catch { }
            Console.WriteLine("결과: 통과 " + pass + " / 실패 " + fail);
            return fail == 0 ? 0 : 1;
        }
    }
}
