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
                ResidueNameTests(ok);
                FolderAnalysisTests(ok, log);
                if (Environment.GetEnvironmentVariable("CU_SELFTEST_FIXTURES") == "1") { ResidueFixtureTests(ok, log); FalsePositiveSurvey(ok, log, apps); OrphanTests(ok, log, apps); }
                else log.AppendLine("INFO 정리·복원 시험 생략 (CU_SELFTEST_FIXTURES=1 일 때만 실행)");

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

        internal static void ResidueNameTests(Action<string> ok)
        {
            Check(Engine.Vendor("Google LLC") == "google", "제작사 Google LLC");
            Check(Engine.Vendor("Microsoft Corporation") == "microsoft", "제작사 Microsoft Corporation");
            Check(Engine.Vendor("Valve Corp.") == "valve", "제작사 Valve Corp.");
            Check(Engine.Vendor("주식회사 넥슨코리아") == "넥슨코리아", "제작사 주식회사");
            Check(Engine.Vendor("(주)카카오게임즈") == "카카오게임즈", "제작사 (주)");
            List<string> f, s;
            Engine.ProductKeys(new App { Name = "Google Play Games", Publisher = "Google LLC" }, out f, out s);
            Check(f.Contains("googleplaygames") && s.Contains("playgames"), "Google Play Games 제품명: " + string.Join(",", f.Concat(s)));
            Engine.ProductKeys(new App { Name = "Foo Studio 2.4.1 (x64)", Publisher = "" }, out f, out s);
            Check(f.Contains("foostudio241x64") && f.Contains("foostudio"), "버전·비트 표기 제거: " + string.Join(",", f));
            Check(Engine.BareName("Mozilla Firefox (x64 en-US)") == "Mozilla Firefox" && Engine.BareName("7-Zip 26.06 (x64)") == "7-Zip" && Engine.BareName("Foo (Beta) (64-bit)") == "Foo", "버전·괄호 표기 제거");
            Engine.ProductKeys(new App { Name = "Epic Games Launcher", Publisher = "Epic Games, Inc." }, out f, out s);
            Check(!s.Contains("launcher"), "일반 단어(launcher)는 제품명 근거에서 제외");
            ok("제작사·제품명 판별 9항목");

            Check(Engine.RefersTo("\"C:\\P\\Play Games\\svc.exe\" -run", @"C:\P\Play Games"), "경로 참조(따옴표)");
            Check(Engine.RefersTo(@"C:\P\Play Games\svc.exe", @"C:\P\Play Games"), "경로 참조");
            Check(Engine.RefersTo(@"\??\C:\P\Play Games\drv.sys", @"C:\P\Play Games"), "경로 참조(\\??\\)");
            Check(!Engine.RefersTo(@"C:\P\Play Games Beta\svc.exe", @"C:\P\Play Games"), "다른 폴더(Play Games Beta)와 구분");
            Check(!Engine.RefersTo(@"C:\P\Play GamesX\svc.exe", @"C:\P\Play Games"), "다른 폴더(Play GamesX)와 구분");
            Check(!Engine.RegisteredOk(Environment.GetFolderPath(Environment.SpecialFolder.System)), "Windows 폴더는 등록 경로 근거 아님");
            Check(!Engine.RegisteredOk(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)), "Program Files 자체는 등록 경로 근거 아님");
            Check(!Engine.RegisteredOk(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "X")), "Common Files는 등록 경로 근거 아님");
            ok("경로 단위 비교·등록 경로 필터 8항목");

            var vc = VersionComparer.Instance;
            Check(vc.Compare("10.0.1", "9.5") > 0 && vc.Compare("1.2.10", "1.2.9") > 0 && vc.Compare("1.0", "1.0") == 0 && vc.Compare("2.0 beta", "2.0") > 0, "버전 숫자 정렬");
            ok("버전 숫자 정렬");
        }

        // ── 시험용 가짜 프로그램(빌드 서버 전용) ──
        const string TVendor = "CUTestVendorZq9", TName = "CUTestVendorZq9 Residue Probe", TSvc = "CUTestSvcZq9";
        static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        static string F1 { get { return Path.Combine(Local, TVendor, "Residue Probe"); } }                       // 등록 경로 + 제작사\제품 → 안전
        static string F2 { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), TName); } } // 전체 이름 → 안전
        static string F3 { get { return Path.Combine(Local, "Residue Probe"); } }                                // 제품명 일부만 → 확인 필요
        static string F4 { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), TVendor, "Residue Probe"); } } // 사용자 데이터(제작사\제품) → 확인 필요
        static string LinkDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), TName); } }
        static string Lnk { get { return Path.Combine(LinkDir, "Residue Probe.lnk"); } }
        const string RegKey = @"SOFTWARE\" + TVendor + @"\Residue Probe";

        static bool IsAdmin()
        {
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        static int Sc(string args)
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Engine.Sys, "sc.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            { p.StandardOutput.ReadToEnd(); p.WaitForExit(); return p.ExitCode; }
        }

        static void Teardown()
        {
            foreach (var d in new[] { F1, F2, F3, F4, Path.Combine(Local, TVendor), Path.GetDirectoryName(F4), LinkDir }) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
            foreach (var h in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                try { using (var b = Engine.Base(h, Microsoft.Win32.RegistryView.Registry64)) b.DeleteSubKeyTree(@"SOFTWARE\" + TVendor, false); } catch { }
            try { Sc("delete " + TSvc); } catch { }
            try { using (var b = Engine.Base(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)) b.DeleteSubKeyTree(@"SYSTEM\CurrentControlSet\Services\" + TSvc, false); } catch { }
        }

        static void MakeShortcut(string lnk, string target)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        static bool KeyExists(Microsoft.Win32.RegistryHive h, string path)
        {
            using (var b = Engine.Base(h, Microsoft.Win32.RegistryView.Registry64)) using (var k = b.OpenSubKey(path)) return k != null;
        }

        /// <summary>가짜 프로그램 흔적을 만들고 실제 검사 → 판정 → 정리(백업) → 재검사 → 복원 → 재복원 거부까지 확인합니다.</summary>
        internal static void ResidueFixtureTests(Action<string> ok, StringBuilder log)
        {
            bool admin = IsAdmin();
            log.AppendLine("INFO 관리자 권한: " + admin + (admin ? "" : " (HKLM·서비스 시험 생략)"));
            Teardown();
            string backupDir = null;
            try
            {
                foreach (var d in new[] { F1, F2, F3, F4, LinkDir }) Directory.CreateDirectory(d);
                File.WriteAllText(Path.Combine(F4, "save.dat"), "s");
                File.WriteAllText(Path.Combine(F1, "probe.exe"), "probe");
                File.WriteAllText(Path.Combine(F1, "settings.ini"), "x=1");
                File.WriteAllText(Path.Combine(F2, "cache.dat"), "c");
                File.WriteAllText(Path.Combine(F3, "log.txt"), "l");
                MakeShortcut(Lnk, Path.Combine(F1, "probe.exe"));
                using (var b = Engine.Base(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64)) using (var k = b.CreateSubKey(RegKey)) k.SetValue("Probe", "1");
                if (admin)
                {
                    using (var b = Engine.Base(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)) using (var k = b.CreateSubKey(RegKey)) k.SetValue("Probe", "1");
                    Check(Sc("create " + TSvc + " binPath= \"\\\"" + Path.Combine(F1, "probe.exe") + "\\\"\" start= demand") == 0, "시험 서비스 생성");
                }
                var app = new App { Name = TName, Publisher = TVendor + " LLC", Location = Engine.Canon(F1), Icon = Path.Combine(F1, "probe.exe"), Hive = Microsoft.Win32.RegistryHive.CurrentUser, View = Microsoft.Win32.RegistryView.Registry64 };
                var apps = Engine.Desktop(CancellationToken.None);
                var none = new Progress<string>(_ => { });

                // 실행 중 프로세스가 있으면 차단
                string ping = Path.Combine(F3, "ping.exe");
                File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), ping);
                using (var p = Process.Start(new ProcessStartInfo(ping, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    Thread.Sleep(500);
                    string why; var v = Engine.JudgeFolder(Engine.Canon(F3), Engine.Ctx.Build(app, apps), out why);
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    Check(v == Verdict.Blocked && why.Contains("실행 중"), "실행 중 폴더 차단: " + v + " " + why);
                }
                Thread.Sleep(300); File.Delete(ping);
                ok("실행 중인 프로그램 폴더 차단");

                // 다른 프로그램이 쓰는 폴더는 차단
                {
                    var other = new App { Name = "Other Probe", Location = Engine.Canon(F2), Key = "X", Hive = Microsoft.Win32.RegistryHive.CurrentUser, View = Microsoft.Win32.RegistryView.Registry64 };
                    string why; var v = Engine.JudgeFolder(Engine.Canon(F2), Engine.Ctx.Build(app, apps.Concat(new[] { other }).ToList()), out why);
                    Check(v == Verdict.Blocked && why.Contains("다른 프로그램"), "공유 폴더 차단: " + v + " " + why);
                }
                ok("다른 프로그램이 쓰는 폴더 차단");

                // 등록이 남아 있으면 모두 차단
                {
                    var still = new App { Name = TName, Publisher = TVendor + " LLC", Location = Engine.Canon(F1), Key = "", Protected = true };
                    var rp = Engine.Scan(still, apps, CancellationToken.None, none, false);
                    Check(rp.Hits.Count > 0 && rp.Hits.All(h => !h.Allowed), "보호/조회 전용 항목은 모두 차단");
                }
                ok("조회 전용 검사는 모두 선택 불가");

                // N6 수동 흔적 검사: 이름만이 근거이므로 안전 판정 없이 확인 필요/정리 불가만
                {
                    var manual = new App { Name = TName, Publisher = TVendor + " LLC", Manual = true };
                    var rm = Engine.Scan(manual, apps, CancellationToken.None, none, false);
                    foreach (var h in rm.Hits) log.AppendLine("     수동 후보: " + h.Verdict + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                    Check(rm.Hits.All(h => h.Verdict != Verdict.Safe), "수동 검사에 안전 판정이 나옴");
                    Func<string, string, Verdict?> vm = (kind, path) => rm.Hits.Where(h => h.Kind == kind && string.Equals(h.Path, path, StringComparison.OrdinalIgnoreCase)).Select(h => (Verdict?)h.Verdict).FirstOrDefault();
                    Check(vm("폴더", Engine.Canon(F2)) == Verdict.Confirm && vm("폴더", Engine.Canon(F1)) == Verdict.Confirm && vm("폴더", Engine.Canon(F4)) == Verdict.Confirm, "수동: 폴더 확인 필요");
                    Check(vm("레지스트리", RegKey) == Verdict.Confirm, "수동: 레지스트리 확인 필요");
                    var lnkHit = vm("바로가기", Lnk);
                    Check(lnkHit == null || lnkHit == Verdict.Blocked, "수동: 대상 파일이 있는 바로가기는 정리 불가");

                    string vendorDir = Engine.Canon(Path.Combine(Local, TVendor)), why;
                    var wrong = new App { Name = TName, Publisher = TVendor + " LLC", Location = vendorDir, Manual = true };
                    Check(Engine.JudgeFolder(vendorDir, Engine.Ctx.Build(wrong, apps), out why) == Verdict.Blocked && why.Contains("폴더 이름"), "수동: 이름이 다른 입력 경로 차단: " + why);
                    var good = new App { Name = TName, Publisher = TVendor + " LLC", Location = Engine.Canon(F1), Manual = true };
                    Check(Engine.Judge(new Hit { Kind = "폴더", Path = Engine.Canon(F1), Owner = good }, Engine.Ctx.Build(good, apps), out why) == Verdict.Confirm, "수동: 이름이 맞는 입력 경로는 확인 필요: " + why);

                    var twin = new App { Name = TName, Key = "SelfTestTwin", Hive = Microsoft.Win32.RegistryHive.CurrentUser, View = Microsoft.Win32.RegistryView.Registry64 };
                    var rt = Engine.Scan(manual, apps.Concat(new[] { twin }).ToList(), CancellationToken.None, none, false);
                    Check(rt.Hits.Count > 0 && rt.Hits.All(h => !h.Allowed && h.Why.Contains("설치되어 있음")), "수동: 같은 이름 설치 시 모두 차단");
                }
                ok("수동 흔적 검사 판정(안전 없음·입력 경로 확인·같은 이름 설치 차단)");

                var r = Engine.Scan(app, apps, CancellationToken.None, none, false);
                foreach (var h in r.Hits) log.AppendLine("     후보: " + h.Verdict + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                Func<string, string, Hit> find = (kind, path) => r.Hits.FirstOrDefault(h => h.Kind == kind && string.Equals(h.Path, path, StringComparison.OrdinalIgnoreCase));
                Action<string, string, Verdict> expect = (kind, path, v) => { var h = find(kind, path); Check(h != null && h.Verdict == v, kind + " " + path + " → " + (h == null ? "없음" : h.Verdict.ToString()) + " (기대 " + v + ")"); };
                expect("폴더", Engine.Canon(F1), Verdict.Safe);
                expect("폴더", Engine.Canon(F2), Verdict.Safe);
                expect("폴더", Engine.Canon(F3), Verdict.Confirm);
                expect("폴더", Engine.Canon(F4), Verdict.Confirm);
                Check(find("폴더", Engine.Canon(F4)).Why.Contains("사용자 데이터"), "사용자 데이터 이유 표시");
                expect("바로가기", Lnk, Verdict.Safe);
                expect("레지스트리", RegKey, Verdict.Safe);
                var probe = find("파일", Path.Combine(F1, "probe.exe"));
                Check(probe == null || (!probe.Allowed && probe.Why.Contains("상위 폴더")), "폴더 안 파일은 따로 선택 안 됨");
                if (admin)
                {
                    Check(r.Hits.Count(h => h.Kind == "레지스트리" && h.Path == RegKey && h.Verdict == Verdict.Safe) == 2, "HKCU·HKLM 키 모두 안전");
                    expect("서비스", @"SYSTEM\CurrentControlSet\Services\" + TSvc, Verdict.Confirm);
                }
                Check(!r.Hits.Any(h => h.Allowed && h.Path.IndexOf(TVendor, StringComparison.OrdinalIgnoreCase) < 0 && h.Path.IndexOf("Residue Probe", StringComparison.OrdinalIgnoreCase) < 0 && h.Path.IndexOf(TSvc, StringComparison.OrdinalIgnoreCase) < 0), "시험 흔적이 아닌 항목이 정리 가능으로 나옴");
                ok("검사 판정 (안전·확인 필요·차단, 서비스·HKLM " + (admin ? "포함" : "생략") + ")");

                var chosen = r.Hits.Where(h => h.Allowed).ToList();
                string result = Engine.Cleanup(chosen, Engine.Desktop(CancellationToken.None), none);
                log.AppendLine("     " + result.Replace("\r\n", "\r\n     "));
                var m = System.Text.RegularExpressions.Regex.Match(result, @"백업: (.+)");
                backupDir = m.Success ? m.Groups[1].Value.Trim() : null;
                Check(result.StartsWith("정리 성공 " + chosen.Count + "개 / 실패 0개"), "정리 결과");
                Check(!Directory.Exists(F1) && !Directory.Exists(F2) && !Directory.Exists(F3) && !Directory.Exists(F4) && !File.Exists(Lnk) && !Directory.Exists(LinkDir), "정리 후 파일·폴더·바로가기 없음");
                Check(!KeyExists(Microsoft.Win32.RegistryHive.CurrentUser, RegKey) && (!admin || !KeyExists(Microsoft.Win32.RegistryHive.LocalMachine, RegKey)), "정리 후 레지스트리 없음");
                if (admin) Check(!KeyExists(Microsoft.Win32.RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + TSvc) || result.Contains("삭제 예약"), "정리 후 서비스 없음");
                ok("정리(백업 격리) " + chosen.Count + "개");

                var again = Engine.Scan(app, Engine.Desktop(CancellationToken.None), CancellationToken.None, none, false);
                Check(again.Hits.Count(h => h.Allowed) == 0, "재검사 후 정리 가능 후보 남음: " + string.Join(", ", again.Hits.Where(h => h.Allowed).Select(h => h.Path)));
                ok("정리 후 재검사");

                string manifest = Path.Combine(backupDir, "manifest.json");
                string restored = Engine.Restore(manifest, none);
                log.AppendLine("     " + restored.Replace("\r\n", "\r\n     "));
                Check(restored.StartsWith("복원 성공 ") && restored.Contains("/ 실패 0개"), "복원 결과");
                Check(File.Exists(Path.Combine(F1, "settings.ini")) && File.Exists(Path.Combine(F2, "cache.dat")) && File.Exists(Path.Combine(F3, "log.txt")) && File.Exists(Path.Combine(F4, "save.dat")) && File.Exists(Lnk), "복원 후 파일·바로가기");
                Check(KeyExists(Microsoft.Win32.RegistryHive.CurrentUser, RegKey) && (!admin || KeyExists(Microsoft.Win32.RegistryHive.LocalMachine, RegKey)), "복원 후 레지스트리");
                if (admin) Check(KeyExists(Microsoft.Win32.RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + TSvc), "복원 후 서비스 등록 정보");
                var second = Engine.Restore(manifest, none);
                Check(second.StartsWith("복원 성공 0개 / 실패 0개 / 이미 복원됨"), "두 번째 복원은 건너뜀: " + second);
                ok("백업 복원 및 중복 복원 방지");
            }
            finally
            {
                Teardown();
                try { if (backupDir != null && Engine.Under(Engine.Canon(backupDir), Engine.Canon(Engine.BackupRoot))) Directory.Delete(backupDir, true); } catch { }
            }
        }

        /// <summary>
        /// 오탐 조사: 실제 설치된 프로그램 하나하나를 "방금 제거됐다"고 가정하고(등록 키 없이) 검사해,
        /// 정리 가능 판정이 Windows·공용 폴더나 다른 프로그램 폴더에 나오지 않는지 확인합니다. 아무것도 지우지 않습니다.
        /// </summary>
        internal static void FalsePositiveSurvey(Action<string> ok, StringBuilder log, List<App> apps)
        {
            var sw = Stopwatch.StartNew(); int scanned = 0, safe = 0, confirm = 0, manualConfirm = 0, twinBlocked = 0; var bad = new List<string>();
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var real in apps.Where(x => !x.Protected && !x.Hidden).Take(80))
            {
                if (sw.Elapsed.TotalMinutes > 5) break;
                var pretend = new App { Name = real.Name, Publisher = real.Publisher, Version = real.Version, Location = real.Location, Icon = real.Icon, Command = real.Command, Hive = real.Hive, View = real.View, Key = "" };
                var others = apps.Where(x => x.Id != real.Id).ToList();
                var r = Engine.Scan(pretend, others, CancellationToken.None, new Progress<string>(_ => { }), false);
                scanned++;
                foreach (var h in r.Hits.Where(x => x.Allowed))
                {
                    if (h.Verdict == Verdict.Safe) safe++; else confirm++;
                    log.AppendLine("     모의 " + h.Verdict + " | " + real.Name + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                    bool underWin = h.Path.Length > 3 && Engine.Overlap(Engine.Canon(h.Path), win);
                    bool otherLoc = (h.Kind == "폴더" || h.Kind == "파일") && others.Any(o => o.Location.Length > 3 && Engine.Overlap(Engine.Canon(h.Path), o.Location));
                    if (underWin || otherLoc) bad.Add(real.Name + " → " + h.Kind + " " + h.Path + (underWin ? " (Windows 폴더)" : " (다른 프로그램 폴더)"));
                }
                // 수동 흔적 검사 모드(이름·제작사만): 제거된 것으로 가정 → 안전 판정 없어야 함 (입력 창과 같이 이름 5글자 이상만)
                if (Engine.Norm(real.Name).Length < 5) continue;
                var manual = new App { Name = real.Name, Publisher = real.Publisher, Manual = true };
                var rm = Engine.Scan(manual, others, CancellationToken.None, new Progress<string>(_ => { }), false);
                foreach (var h in rm.Hits.Where(x => x.Allowed))
                {
                    manualConfirm++;
                    log.AppendLine("     모의수동 " + h.Verdict + " | " + real.Name + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                    if (h.Verdict == Verdict.Safe) bad.Add(real.Name + " → 수동 검사에서 안전 판정: " + h.Path);
                    bool underWin2 = h.Path.Length > 3 && Engine.Overlap(Engine.Canon(h.Path), win);
                    bool otherLoc2 = (h.Kind == "폴더" || h.Kind == "파일") && others.Any(o => o.Location.Length > 3 && Engine.Overlap(Engine.Canon(h.Path), o.Location));
                    if (underWin2 || otherLoc2) bad.Add(real.Name + " → 수동 " + h.Kind + " " + h.Path + (underWin2 ? " (Windows 폴더)" : " (다른 프로그램 폴더)"));
                }
                // 아직 설치된 프로그램을 이름으로 수동 검사 → 모두 차단되어야 함
                var rt = Engine.Scan(manual, apps, CancellationToken.None, new Progress<string>(_ => { }), false);
                if (rt.Hits.Any(x => x.Allowed)) bad.Add(real.Name + " → 설치된 상태인데 수동 검사에서 정리 가능 항목: " + string.Join(", ", rt.Hits.Where(x => x.Allowed).Select(x => x.Path)));
                else twinBlocked++;
            }
            foreach (var b in bad) log.AppendLine("     오탐: " + b);
            Check(bad.Count == 0, "오탐 " + bad.Count + "건");
            ok("오탐 조사: 설치된 프로그램 " + scanned + "개를 제거된 것으로 가정 → 안전 " + safe + " · 확인 필요 " + confirm + "개, 수동 모드 확인 필요 " + manualConfirm + "개(안전 0), 설치된 상태 수동 검사 차단 " + twinBlocked + "개, Windows·다른 프로그램 폴더 0건, " + (int)sw.Elapsed.TotalSeconds + "초");
        }

        /// <summary>F10 폴더 분석: 알려진 가짜 폴더 구조로 합계·2단계·큰 파일·캐시 후보·연결 경로·보고서를 확인하고, 아무것도 지우지 않는지 봅니다.</summary>
        internal static void FolderAnalysisTests(Action<string> ok, StringBuilder log)
        {
            string root = Path.Combine(Path.GetTempPath(), "cu-fa-" + Guid.NewGuid().ToString("N"));
            string alpha = Path.Combine(root, "Alpha"), link = Path.Combine(root, "LinkToAlpha"), reports = Path.Combine(root + "-reports");
            Action<string, long> make = (f, n) => { Directory.CreateDirectory(Path.GetDirectoryName(f)); using (var fs = new FileStream(f, FileMode.CreateNew)) fs.SetLength(n); };
            try
            {
                make(Path.Combine(alpha, "a1.bin"), 1000000);
                make(Path.Combine(alpha, "Sub1", "b.bin"), 2000000);
                make(Path.Combine(alpha, "Sub1", "Deep", "d.bin"), 500000);
                make(Path.Combine(alpha, "cache", "c.tmp"), 300000);
                make(Path.Combine(root, "Beta", "big.bin"), 60L * 1024 * 1024);
                make(Path.Combine(root, "top.txt"), 10);
                bool junction = false;
                using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + alpha + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                { p.StandardOutput.ReadToEnd(); p.WaitForExit(); junction = p.ExitCode == 0 && Directory.Exists(link); }
                var before = Directory.GetFiles(root, "*", SearchOption.TopDirectoryOnly).Length + Directory.GetFiles(alpha, "*", SearchOption.AllDirectories).Length;

                var r = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), new List<string> { root });
                var rr = r.Roots.Single();
                long expect = 1000000 + 2000000 + 500000 + 300000 + 60L * 1024 * 1024 + 10;
                Check(rr.Total.Bytes == expect && rr.Total.Files == 6, "합계 " + rr.Total.Bytes + " / 파일 " + rr.Total.Files);
                var a = rr.Items.Single(x => x.Path.EndsWith("\\Alpha"));
                Check(a.Bytes == 3800000 && a.Files == 4 && a.Dirs == 3, "Alpha 집계 " + a.Bytes + "/" + a.Files + "/" + a.Dirs);
                var sub1 = a.Subs.Single(x => x.Path.EndsWith("\\Sub1"));
                Check(sub1.Bytes == 2500000 && sub1.Files == 2 && sub1.Dirs == 1, "2단계 Sub1 집계(깊은 폴더 포함) " + sub1.Bytes);
                Check(rr.Items.Single(x => x.Path.EndsWith("top.txt")).IsFile, "최상위 파일");
                Check(r.Large.Count == 1 && r.Large[0].Path.EndsWith("big.bin"), "큰 파일 목록");
                Check(r.Cache.Count == 1 && r.Cache[0].Path.EndsWith("\\cache"), "캐시 후보");
                Check(r.Errors == 0, "오류 " + r.Errors);
                if (junction) Check(r.Skipped >= 1 && rr.Items.Single(x => x.Path.EndsWith("LinkToAlpha")).Skipped, "연결 경로 건너뜀(중복 집계 없음)");
                else log.AppendLine("INFO 정션 생성 실패 — 연결 경로 시험 생략");
                ok("폴더 분석 집계 (합계·2단계·큰 파일·캐시 후보·연결 경로" + (junction ? "" : " 생략") + ")");

                string p1 = FolderAnalysis.SaveReport(r, new List<App> { new App { Name = "테스트 앱", Version = "1.0", Publisher = "Test" } }, reports);
                string p2 = FolderAnalysis.SaveReport(r, null, reports);
                string text = File.ReadAllText(p1);
                Check(p1 != p2 && p2.EndsWith(" (2).txt") && File.Exists(p1) && File.Exists(p2), "보고서 이름 겹침 방지");
                Check(text.Contains("조회 전용") && text.Contains("big.bin") && text.Contains("캐시·임시·로그 후보") && text.Contains("테스트 앱") && text.TrimEnd().EndsWith("보고서 끝"), "보고서 내용");
                ok("TXT 보고서 저장 (내용·이름 겹침 방지)");

                var cts = new CancellationTokenSource(); cts.Cancel();
                Check(FolderAnalysis.Analyze(cts.Token, new Progress<string>(_ => { }), new List<string> { root }).Cancelled, "취소");
                var after = Directory.GetFiles(root, "*", SearchOption.TopDirectoryOnly).Length + Directory.GetFiles(alpha, "*", SearchOption.AllDirectories).Length;
                Check(before == after && File.Exists(Path.Combine(root, "Beta", "big.bin")), "분석 후 파일 변화 없음");
                ok("분석 취소, 분석 전후 파일 변화 없음");

                // 고정 크기 속도 시험: 파일 5,000개 / 폴더 500개
                string perf = Path.Combine(root, "Perf");
                for (int d = 0; d < 500; d++)
                {
                    string dd = Path.Combine(perf, "D" + (d / 50), "S" + d);
                    Directory.CreateDirectory(dd);
                    for (int f = 0; f < 10; f++) File.WriteAllBytes(Path.Combine(dd, "f" + f + ".dat"), new byte[100]);
                }
                var sw = Stopwatch.StartNew();
                var pr = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), new List<string> { perf });
                sw.Stop();
                Check(pr.Roots[0].Total.Files == 5000 && pr.Roots[0].Total.Bytes == 500000 && pr.Errors == 0, "속도 시험 집계 " + pr.Roots[0].Total.Files);
                Check(sw.Elapsed.TotalSeconds < 15, "속도 시험이 15초 넘게 걸림: " + sw.Elapsed.TotalSeconds.ToString("N1") + "초");
                ok("속도 시험: 파일 5,000개·폴더 500개 " + sw.ElapsedMilliseconds + "ms (초당 " + (5000 / Math.Max(0.001, sw.Elapsed.TotalSeconds)).ToString("N0") + "개)");

                if (Environment.GetEnvironmentVariable("CU_SELFTEST_FIXTURES") == "1")
                {
                    FolderAnalysis.DiagStoredCalls = FolderAnalysis.DiagFiles = 0;
                    var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    var full = FolderAnalysis.Analyze(limit.Token, new Progress<string>(_ => { }));
                    log.AppendLine("INFO 실제 6곳 분석: " + (full.Cancelled ? "3분 한도로 중단, " : "") + (int)(full.End - full.Start).TotalSeconds + "초, 실제 " + FolderAnalysis.Size(full.TotalBytes) + ", 저장(추정) " + FolderAnalysis.Size(full.TotalStored) +
                        ", 파일 " + full.Roots.Sum(x => x.Total.Files).ToString("N0") + "개, 큰 파일 " + full.Large.Count + ", 캐시 후보 " + full.Cache.Count + ", 오류 " + full.Errors + ", 연결 경로 " + full.Skipped);
                    log.AppendLine("INFO 확인한 파일 " + FolderAnalysis.DiagFiles.ToString("N0") + "개(초당 " + (FolderAnalysis.DiagFiles / Math.Max(1, (full.End - full.Start).TotalSeconds)).ToString("N0") + "개), 저장 크기 API 호출 " + FolderAnalysis.DiagStoredCalls.ToString("N0") + "번(압축·스파스 파일만)");
                    foreach (var x in full.Roots) log.AppendLine("     " + x.Path + " | " + FolderAnalysis.Size(x.Total.Bytes) + " | 파일 " + x.Total.Files.ToString("N0") + " | 오류 " + x.Errors + (x.Unavailable ? " | " + x.Note : ""));
                    // 빌드 서버의 Program Files는 개발 도구로 매우 크고 디스크가 느려 끝까지 못 갈 수 있음 → 정보로만 기록
                    log.AppendLine(full.Cancelled ? "INFO 빌드 서버 실제 폴더는 너무 커서 시간 한도에서 멈춤(시험 기준 아님)" : "INFO 실제 6곳 분석 완료");
                }
            }
            finally
            {
                try { if (Directory.Exists(link)) Directory.Delete(link, false); } catch { }
                try { Directory.Delete(root, true); } catch { }
                try { Directory.Delete(reports, true); } catch { }
            }
        }

        /// <summary>
        /// N7 주인 없는 흔적: 가짜 흔적(오래된 폴더)은 확인 필요, 최근 폴더·설치된 프로그램 폴더·시스템 폴더는 목록에서 빠지거나 정리 불가인지 확인.
        /// 빌드 서버의 실제 폴더(설치된 프로그램 수백 개)로 오탐도 조사합니다. 아무것도 지우지 않습니다.
        /// </summary>
        internal static void OrphanTests(Action<string> ok, StringBuilder log, List<App> apps)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string oldDir = Path.Combine(local, "CUOrphanZq9 Old Tool"), freshDir = Path.Combine(local, "CUOrphanZq9 Fresh Tool");
            Action pathCleanup = null;
            try
            {
                Directory.CreateDirectory(oldDir); File.WriteAllText(Path.Combine(oldDir, "data.bin"), "x");
                Directory.CreateDirectory(freshDir); File.WriteAllText(Path.Combine(freshDir, "data.bin"), "x");
                string pathDir = Path.Combine(local, "CUOrphanZq9 Path Tool");
                Directory.CreateDirectory(Path.Combine(pathDir, "bin"));
                Directory.SetLastWriteTime(pathDir, DateTime.Now.AddDays(-40));
                string oldUserPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
                Environment.SetEnvironmentVariable("PATH", oldUserPath + ";" + Path.Combine(pathDir, "bin"), EnvironmentVariableTarget.User);
                pathCleanup = () => { Environment.SetEnvironmentVariable("PATH", oldUserPath, EnvironmentVariableTarget.User); try { Directory.Delete(pathDir, true); } catch { } };
                File.SetLastWriteTime(Path.Combine(oldDir, "data.bin"), DateTime.Now.AddDays(-40));
                Directory.SetLastWriteTime(oldDir, DateTime.Now.AddDays(-40));
                var rep = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), FolderAnalysis.DefaultRoots(), true);
                var sw = Stopwatch.StartNew();
                var list = Orphans.Find(rep, apps, CancellationToken.None);
                sw.Stop();
                Func<string, Orphans.Item> find = p => list.FirstOrDefault(x => string.Equals(x.Stat.Path, p, StringComparison.OrdinalIgnoreCase));
                var o1 = find(oldDir); var o2 = find(freshDir);
                Check(o1 != null && o1.Verdict == Verdict.Confirm, "오래된 가짜 흔적은 확인 필요: " + (o1 == null ? "없음" : o1.Verdict + " " + o1.Why));
                Check(o2 != null && o2.Verdict == Verdict.Blocked && o2.Why.Contains("최근"), "최근 폴더는 정리 불가: " + (o2 == null ? "없음" : o2.Verdict + " " + o2.Why));
                Check(list.All(x => x.Verdict != Verdict.Safe), "주인 없는 흔적에 안전 판정");
                var o3 = find(Path.Combine(local, "CUOrphanZq9 Path Tool"));
                Check(o3 != null && o3.Verdict == Verdict.Blocked && o3.Why.Contains("PATH"), "PATH에 등록된 폴더는 정리 불가: " + (o3 == null ? "없음" : o3.Verdict + " " + o3.Why));

                string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                var bad = new List<string>();
                foreach (var x in list)
                {
                    string p = Engine.Canon(x.Stat.Path);
                    var owner = apps.FirstOrDefault(a => a.Location.Length > 3 && Engine.Overlap(p, a.Location));
                    if (owner != null) bad.Add(p + " ← 설치된 " + owner.Name + " 위치와 겹침");
                    if (Engine.Overlap(p, win)) bad.Add(p + " ← Windows 폴더");
                    string n = Engine.Norm(Path.GetFileName(p));
                    if (n.StartsWith("microsoft") || n.StartsWith("windows") || n == "hyperv") bad.Add(p + " ← Windows 구성요소 이름");
                    if (x.Verdict != Verdict.Blocked) log.AppendLine("     흔적 후보: " + x.Verdict + " | " + p + " | " + FolderAnalysis.Size(x.Stat.Bytes) + " | " + x.Why);
                }
                foreach (var b in bad) log.AppendLine("     오탐: " + b);
                log.AppendLine("INFO 정리 불가로 표시된 흔적 " + list.Count(x => x.Verdict == Verdict.Blocked) + "개(예: " + string.Join(" / ", list.Where(x => x.Verdict == Verdict.Blocked).Take(5).Select(x => Path.GetFileName(x.Stat.Path) + ": " + x.Why)) + ")");
                foreach (var x in list.Where(x => x.Verdict == Verdict.Blocked)) log.AppendLine("     정리 불가 흔적: " + x.Stat.Path + " | " + x.Why);
                // 빌드 서버는 만든 지 얼마 안 되어 "최근 7일" 규칙에 대부분 걸립니다. 오래된 PC라면 확인 필요로 나올 후보를 따로 기록합니다.
                foreach (var x in list.Where(x => x.Why.StartsWith("최근 "))) log.AppendLine("     오래된 PC라면 확인 필요: " + x.Stat.Path);
                Check(bad.Count == 0, "주인 없는 흔적 오탐 " + bad.Count + "건");
                ok("주인 없는 흔적: 빌드 서버 실제 폴더에서 후보 " + list.Count(x => x.Verdict != Verdict.Blocked) + "개(가짜 흔적 포함), 정리 불가 " + list.Count(x => x.Verdict == Verdict.Blocked) + "개, 설치 프로그램·Windows 겹침 0건, 판별 " + sw.ElapsedMilliseconds + "ms");

                // R8: 실제 사용자 PC 보고서에서 발견된 오탐 유형을 가짜 폴더로 재현 — 모두 목록에서 빠지거나 정리 불가여야 함
                RealWorldOrphanCases(ok, log, apps, local);

                // 흔적 검사로 넘겼을 때(실제 정리 경로)도 같은 판정인지
                var app = new App { Name = Path.GetFileName(oldDir), Location = Engine.Canon(oldDir), Manual = true };
                var r = Engine.Scan(app, apps, CancellationToken.None, new Progress<string>(_ => { }), false);
                var h = r.Hits.FirstOrDefault(x => x.Kind == "폴더" && string.Equals(x.Path, Engine.Canon(oldDir), StringComparison.OrdinalIgnoreCase));
                Check(h != null && h.Verdict == Verdict.Confirm, "흔적 검사로 넘긴 뒤 판정: " + (h == null ? "없음" : h.Verdict + " " + h.Why));
                Check(Directory.Exists(oldDir) && Directory.Exists(freshDir), "판별 중 삭제 없음");
                ok("주인 없는 흔적 → 흔적 검사 연결, 삭제 없음");
            }
            finally
            {
                try { Directory.Delete(oldDir, true); } catch { }
                try { Directory.Delete(freshDir, true); } catch { }
                if (pathCleanup != null) pathCleanup();
            }
        }

        static void Age(string dir, int days)
        {
            var t = DateTime.Now.AddDays(-days);
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, t);
            foreach (var d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length)) Directory.SetLastWriteTime(d, t);
            Directory.SetLastWriteTime(dir, t);
        }

        /// <summary>사용자 PC 보고서(2026-12-18)에서 찾은 오탐 유형 재현: 법인 표기 Pte., 스토어 앱, 한글 이름 프로그램, 안쪽만 최근 변경, 이름 중간의 제작사, 시스템 이름, 게임 저장 파일.</summary>
        static void RealWorldOrphanCases(Action<string> ok, StringBuilder log, List<App> apps, string local)
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string citro = Path.Combine(local, "CUFakeCitro Labs"), storeData = Path.Combine(local, "CUFakeClaude-Data"), pot = Path.Combine(roaming, "CUFakePotPlayer64"),
                   zero = Path.Combine(local, "CUFake0install.net"), epic = Path.Combine(local, "com.cufakeepicgames.eglv2"), saves = Path.Combine(local, "CUFakeVisionsGame"), real = Path.Combine(local, "CUFakeTrulyGoneApp");
            var dirs = new[] { citro, storeData, pot, zero, epic, saves, real };
            try
            {
                foreach (var d in dirs) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "x.dat"), "x"); }
                Directory.CreateDirectory(Path.Combine(saves, "Saved")); File.WriteAllText(Path.Combine(saves, "Saved", "slot1.sav"), "s");
                Directory.CreateDirectory(Path.Combine(zero, "implementations"));
                foreach (var d in dirs) Age(d, 40);
                File.WriteAllText(Path.Combine(zero, "implementations", "new.bin"), "n"); // 안쪽 파일만 오늘 바뀜
                Directory.SetLastWriteTime(zero, DateTime.Now.AddDays(-40));

                var fake = new List<App>(apps)
                {
                    new App { Name = "CUFakeEgo (lite)", Publisher = "CUFakeCitro Labs Pte. Limited", Location = @"C:\Program Files\CUFakeCitro Labs\ego lite\Application", Key = "F1", Hive = Microsoft.Win32.RegistryHive.CurrentUser },
                    new App { Name = "CUFakeClaude", Publisher = "CN=CUFakeAnthropic, O=CUFakeAnthropic PBC, C=US", Store = true, Key = "F2", Hive = Microsoft.Win32.RegistryHive.CurrentUser },
                    new App { Name = "팟플레이어테스트-64비트", Publisher = "Kakao Corp.", Command = @"C:\Program Files\CUFakeDAUM\CUFakePotPlayer\uninstall.exe", Key = "F3", Hive = Microsoft.Win32.RegistryHive.CurrentUser },
                    new App { Name = "CUFake Launcher Zq", Publisher = "CUFakeEpicGames, Inc.", Key = "F4", Hive = Microsoft.Win32.RegistryHive.CurrentUser },
                };
                var rep = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), new List<string> { local, roaming }, true);
                // shallow 분석은 안쪽 파일 날짜를 안 보므로, 최근 변경 시험용으로 해당 폴더만 전체 분석 결과로 교체
                var deep = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), new List<string> { local });
                var z = deep.Roots[0].Items.First(x => string.Equals(x.Path, zero, StringComparison.OrdinalIgnoreCase));
                var root = rep.Roots.First(r => string.Equals(r.Path, Engine.Canon(local), StringComparison.OrdinalIgnoreCase));
                root.Items.RemoveAll(x => string.Equals(x.Path, zero, StringComparison.OrdinalIgnoreCase)); root.Items.Add(z);

                var list = Orphans.Find(rep, fake, CancellationToken.None);
                Func<string, Orphans.Item> find = p => list.FirstOrDefault(x => string.Equals(x.Stat.Path, p, StringComparison.OrdinalIgnoreCase));
                foreach (var d in dirs) { var it = find(d); log.AppendLine("     재현 " + Path.GetFileName(d) + " → " + (it == null ? "목록에 없음(주인 있음)" : it.Verdict + " | " + it.Why)); }
                Check(find(citro) == null, "법인 표기 Pte. 제작사 폴더가 주인 없음으로 나옴");
                Check(find(storeData) == null, "스토어 앱 데이터가 주인 없음으로 나옴");
                Check(find(pot) == null, "한글 이름 프로그램의 영문 폴더가 주인 없음으로 나옴");
                Check(find(epic) == null, "이름 중간에 제작사가 있는 폴더가 주인 없음으로 나옴");
                var zi = find(zero); Check(zi != null && zi.Verdict == Verdict.Blocked && zi.Why.Contains("최근"), "안쪽만 최근 바뀐 폴더가 정리 불가가 아님: " + (zi == null ? "없음" : zi.Why));
                var si = find(saves); Check(si != null && si.Verdict == Verdict.Confirm && si.Why.Contains("저장 파일"), "게임 저장 파일 경고 없음: " + (si == null ? "없음" : si.Why));
                var ri = find(real); Check(ri != null && ri.Verdict == Verdict.Confirm, "진짜 흔적은 확인 필요로 나와야 함");
                foreach (var n in new[] { "Whesvc", "CrossDevice", "IsolatedStorage", "speech", "ToastNotificationManagerCompat", "Common", "Backup", "Hyper-V", "Package Cache", "My Games" })
                    Check(Orphans.IsSystem(n), "시스템·일반 이름 제외: " + n);
                Check(!Orphans.IsSystem("VisionsofMana") && !Orphans.IsSystem("Piriform"), "일반 프로그램 이름을 시스템으로 봄");
                ok("실사용 보고서 오탐 유형 재현 7종 + 시스템 이름 10종 (주인 있음 4·최근 변경 차단·저장 파일 경고·진짜 흔적 확인 필요)");

                string reports = Path.Combine(Path.GetTempPath(), "cu-orph-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var txt = File.ReadAllText(FolderAnalysis.SaveReport(rep, fake, reports, list));
                    Check(txt.Contains("주인 없는 흔적") && txt.Contains("CUFakeTrulyGoneApp") && txt.Contains("[확인 필요]"), "보고서에 주인 없는 흔적 목록");
                }
                finally { try { Directory.Delete(reports, true); } catch { } }
                ok("보고서에 주인 없는 흔적 목록 포함");
            }
            finally { foreach (var d in dirs) try { Directory.Delete(d, true); } catch { } }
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
