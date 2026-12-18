using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CleanUninstaller
{
    /// <summary>
    /// GitHub 빌드 서버(실제 Windows)에서 릴리스 전에 실행하는 자체 검사입니다. 사용자 PC에서 쓰는 기능이 아닙니다.
    /// 아무것도 제거·삭제하지 않습니다(읽기 전용 조회, 임시 폴더 안의 시험 파일만 만들고 지움).
    /// --self-test &lt;보고서&gt;                : 버전, 목록 조회, 잔여물 검사(가상 앱), 업데이트 정보 검사, 0.2.0 흔적 판별, 창 생성
    /// --self-test-update &lt;보고서&gt; [fail] : 실행 중 EXE 교체 → 새 버전 실행 → 시작 신호 → .old 정리 (fail이면 되돌리기 시험)
    /// </summary>
    static class SelfTest
    {
        public static int Run(string report)
        {
            var log = new StringBuilder();
            Action<string> ok = s => log.AppendLine("OK   " + s);
            try
            {
                var asm = Assembly.GetExecutingAssembly().GetName();
                Check(asm.Name == AppInfo.Name, "어셈블리 이름");
                Check(new Version(asm.Version.Major, asm.Version.Minor, asm.Version.Build) == new Version(AppInfo.Version), "버전 일치 " + asm.Version + " / " + AppInfo.Version);
                ok("버전 " + AppInfo.Version);

                Check(Engine.Norm("Google Play Games") == "googleplaygames", "Norm");
                Check(Engine.Under(@"C:\A\B", @"C:\A") && !Engine.Under(@"C:\AB", @"C:\A"), "Under");
                ok("경로·이름 비교");

                var sw = Stopwatch.StartNew();
                var apps = Engine.Desktop(CancellationToken.None);
                Check(apps.Count > 0, "설치 목록 조회 결과 0개");
                ok("설치 목록 조회 " + apps.Count + "개, " + sw.ElapsedMilliseconds + "ms");

                // 존재하지 않는 가상 앱으로 잔여물 검사 전체 경로 실행(읽기 전용). 정리 가능 후보가 나오면 안 됩니다.
                sw.Restart();
                var fake = new App { Name = "CleanUninstallerSelfTestZq9", Publisher = "NoSuchPublisherZq9", Location = "" };
                var rep = Engine.Scan(fake, apps, CancellationToken.None, new Progress<string>(_ => { }), false);
                Check(!rep.Hits.Any(h => h.Allowed), "가상 앱에서 정리 가능 후보 발견");
                ok("잔여물 검사(가상 앱) 후보 " + rep.Hits.Count + "개, 오류 " + rep.Errors + "개, " + sw.ElapsedMilliseconds + "ms" + (rep.Truncated ? ", 한도 도달" : ""));

                UpdateParseTests(ok);
                LeftoverTests(ok);

                using (var f = new MainForm()) { var h = f.Handle; Check(f.Text == AppInfo.Title, "창 제목"); }
                ok("메인 창 생성");

                try { var store = Engine.Store(); ok("스토어 앱 조회 " + store.Count + "개 (참고용)"); }
                catch (Exception e) { log.AppendLine("INFO 스토어 앱 조회 실패(참고용, 실패로 보지 않음): " + e.Message); }

                log.AppendLine("PASS");
                File.WriteAllText(report, log.ToString(), Encoding.UTF8);
                return 0;
            }
            catch (Exception e)
            {
                log.AppendLine("FAIL " + e);
                try { File.WriteAllText(report, log.ToString(), Encoding.UTF8); } catch { }
                return 1;
            }
        }

        static void Check(bool cond, string what) { if (!cond) throw new Exception("검사 실패: " + what); }

        static void Throws(Action a, string what)
        {
            try { a(); } catch (InvalidDataException) { return; }
            throw new Exception("검사 실패(거부되어야 함): " + what);
        }

        static string Release(string tag, string url, string digest, string body, long size = 1234)
        {
            return "{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://github.com/chowoon-apps/CleanUninstaller/releases/tag/" + tag + "\",\"body\":\"" + body + "\",\"assets\":[{\"name\":\"CleanUninstaller.exe\",\"size\":" + size +
                ",\"browser_download_url\":\"" + url + "\"" + (digest != null ? ",\"digest\":\"sha256:" + digest + "\"" : "") + "}]}";
        }

        internal static void UpdateParseTests(Action<string> ok)
        {
            string h1 = new string('a', 64), h2 = new string('b', 64);
            string good = "https://github.com/chowoon-apps/CleanUninstaller/releases/download/v9.9.9/CleanUninstaller.exe";
            bool strict = Updater.StrictUrl;
            Updater.StrictUrl = true;
            try
            {
                var info = Updater.Parse(Release("v9.9.9", good, h1, "변경\\nSHA256: " + h1));
                Check(info.Version == new Version(9, 9, 9) && info.Sha256 == h1 && info.Size == 1234 && Updater.IsNewer(info), "정상 릴리스 해석");
                Check(!Updater.IsNewer(Updater.Parse(Release("v" + AppInfo.Version, good.Replace("v9.9.9", "v" + AppInfo.Version), h1, ""))), "같은 버전은 새 버전 아님");
                Check(Updater.Parse(Release("v9.9.9", good, null, "SHA256: " + h2)).Sha256 == h2, "설명의 SHA256만 있는 경우");
                Throws(() => Updater.Parse(Release("v9.9.9", good, h1, "SHA256: " + h2)), "SHA256 값 불일치");
                Throws(() => Updater.Parse(Release("v9.9.9", good, null, "")), "SHA256 없음");
                Throws(() => Updater.Parse(Release("v9.9.9", "https://example.com/CleanUninstaller.exe", h1, "")), "다른 사이트 주소");
                Throws(() => Updater.Parse(Release("v9.9.9", "http://github.com/chowoon-apps/CleanUninstaller/releases/download/v9.9.9/CleanUninstaller.exe", h1, "")), "https 아님");
                Throws(() => Updater.Parse(Release("v9.9.9", "https://github.com/someone/CleanUninstaller/releases/download/v9.9.9/CleanUninstaller.exe", h1, "")), "다른 저장소");
                Throws(() => Updater.Parse(Release("v9.9.9", good, h1, "", 0)), "크기 정보 없음");
                Throws(() => Updater.Parse(Release("latest", good, h1, "")), "버전 형식 오류");
                Throws(() => Updater.Parse("{\"tag_name\":\"v9.9.9\",\"body\":\"\",\"assets\":[{\"name\":\"Other.exe\",\"size\":1,\"browser_download_url\":\"" + good + "\"}]}"), "EXE 첨부 없음");
                Throws(() => Updater.CheckAssembly(Assembly.GetExecutingAssembly().Location, new Version(9, 9, 9), "v9.9.9"), "버전이 다른 EXE");
                Updater.CheckAssembly(Assembly.GetExecutingAssembly().Location, new Version(AppInfo.Version), "v" + AppInfo.Version);
            }
            finally { Updater.StrictUrl = strict; }
            ok("업데이트 정보·파일 검사 13항목");
        }

        internal static void LeftoverTests(Action<string> ok)
        {
            string dir = Path.Combine(Path.GetTempPath(), "cu-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "build.log"), "");
                File.WriteAllText(Path.Combine(dir, "CleanUninstaller.App.exe"), "not a program");
                Check(Leftovers020.Find(dir).Count == 0, "0.2.0 흔적이 아닌 파일을 흔적으로 판별");
                File.WriteAllText(Path.Combine(dir, ".build-v2.txt"), new string('1', 64) + "\n" + new string('2', 64));
                Directory.CreateDirectory(Path.Combine(dir, ".cu-build-123"));
                var found = Leftovers020.Find(dir).Select(Path.GetFileName).OrderBy(x => x).ToList();
                Check(string.Join("|", found) == ".build-v2.txt|.cu-build-123|build.log", "0.2.0 흔적 판별: " + string.Join("|", found));
                Check(Leftovers020.Delete(Leftovers020.Find(dir)) == 3 && File.Exists(Path.Combine(dir, "CleanUninstaller.App.exe")), "0.2.0 흔적 삭제");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
            ok("0.2.0 흔적 판별·정리");
        }

        static string Hash(string file)
        {
            using (var s = File.OpenRead(file)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
        }

        /// <summary>업데이트 교체 시험(이전 버전 역할). 자기 자신을 "받은 새 버전"으로 복사해 실제 교체·재실행 과정을 거칩니다.</summary>
        public static int UpdateParent(string report, bool fail)
        {
            try
            {
                string exe = Updater.ExePath, original = Hash(exe);
                if (!Program.Acquire(0)) throw new Exception("단일 실행 잠금을 잡지 못함");
                File.Copy(exe, Updater.DownloadPath, true);
                Updater.CheckAssembly(Updater.DownloadPath, new Version(AppInfo.Version), "v" + AppInfo.Version);
                Program.ReleaseSingle();
                try
                {
                    Updater.ApplyAndLaunch(Updater.DownloadPath, "--selftest-child \"" + report + ".child\"" + (fail ? " fail" : ""));
                }
                catch (IOException e)
                {
                    if (!fail) throw;
                    bool restored = File.Exists(exe) && !File.Exists(Updater.OldPath) && !File.Exists(Updater.DownloadPath) && Hash(exe) == original;
                    File.WriteAllText(report, (restored ? "PASS-ROLLBACK " : "FAIL 되돌리기 ") + e.Message, Encoding.UTF8);
                    return restored ? 0 : 1;
                }
                if (fail) throw new Exception("실패해야 하는 새 버전이 성공으로 처리됨");
                File.WriteAllText(report, "PARENT-OK", Encoding.UTF8);
                return 0;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(report, "FAIL " + e, Encoding.UTF8); } catch { }
                return 1;
            }
        }

        /// <summary>업데이트 교체 시험(새 버전 역할). 잠금 획득 → 시작 신호 → 이전 프로세스 종료 대기 → .old 정리.</summary>
        public static int UpdateChild(int oldPid, string report, bool fail)
        {
            if (fail) return 3; // 시작 중 실패한 새 버전 흉내 → 이전 버전이 되돌려야 함
            try
            {
                if (!Program.Acquire(20000)) { File.WriteAllText(report, "FAIL 단일 실행 잠금을 잡지 못함", Encoding.UTF8); return 2; }
                Updater.SignalReady(oldPid);
                Updater.FinishAfterUpdate(oldPid);
                bool clean = !File.Exists(Updater.OldPath);
                Program.ReleaseSingle();
                File.WriteAllText(report, clean ? "PASS" : "FAIL .old 파일이 남음", Encoding.UTF8);
                return clean ? 0 : 1;
            }
            catch (Exception e)
            {
                try { File.WriteAllText(report, "FAIL " + e, Encoding.UTF8); } catch { }
                return 1;
            }
        }
    }
}
