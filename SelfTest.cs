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
    static partial class SelfTest
    {
        public static int Run(string report)
        {
            Environment.SetEnvironmentVariable("CU_REPORT", report);
            var log = new StringBuilder();
            // 항목마다 보고서를 바로 저장: 시간 초과로 멈춰도 어디까지 했는지 시험 기록에 남깁니다.
            Action<string> ok = s => { log.AppendLine("OK   " + s); try { File.WriteAllText(report, log.ToString() + "(진행 중)", Encoding.UTF8); } catch { } };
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
                V060RuleTests(ok);
                V062RuleTests(ok);
                V070RuleTests(ok);
                V071RuleTests(ok);
                V080RuleTests(ok);
                V090RuleTests(ok);
                V101RuleTests(ok);
                V110RuleTests(ok);
                V120RuleTests(ok);
                V121RuleTests(ok);
                if (Environment.GetEnvironmentVariable("CU_SELFTEST_FIXTURES") == "1") { V123Tests(ok, log); ResidueFixtureTests(ok, log); FalsePositiveSurvey(ok, log, apps); OrphanTests(ok, log, apps); V060FixtureTests(ok, log, apps); V060BatchTests(ok, log); V062FixtureTests(ok, log, apps); ok("(시작) U4 제거 중 흔적 시험"); V062TraceTests(ok, log); ok("(시작) B1 정확도 시험"); BenchTests(ok, log); ok("(시작) PC 정리 시험"); V070CleanTests(ok, log); ok("(시작) 캐시 정리 시험"); V071CacheTests(ok, log); ok("(시작) 0.8.0 시험"); V080Tests(ok, log, apps); ok("(시작) 강제 제거 시험"); V090ForceTests(ok, log); ok("(시작) 1.0.1 시험"); V101RegistryTests(ok, log); V101TempDriveTests(ok, log); ok("(시작) 1.1.0 시험"); V110LossTests(ok); V110GhostTests(ok, log, apps); ok("(시작) 1.2.0 설치 기록 시험"); V120RecordTests(ok, log); V120SteamTests(ok); ok("(시작) 1.2.1 간단한 제거 흐름 시험"); V121FlowTests(ok, log); }
                else log.AppendLine("INFO 정리·복원 시험 생략 (CU_SELFTEST_FIXTURES=1 일 때만 실행)");

                using (var f = new MainForm()) { var h = f.Handle; Check(f.Text == AppInfo.Title, "창 제목"); }
                var shots = Environment.GetEnvironmentVariable("CU_SCREENS");
                if (!string.IsNullOrEmpty(shots)) { ok("(시작) 화면 캡처"); Screens(shots, ok, log); }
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

        static InstallRecord SampleRecord(string name, int apps)
        {
            var r = new InstallRecord { Name = name, Date = new DateTime(2026, 12, 22, 10, 30, 0) }; if (apps > 0) r.Apps.Add(new InstallApp { Hive = "LocalMachine", View = "Registry64", Key = Engine.Uninstall + "\\Zq9None", Name = name });
            foreach (var k in new[] { "폴더", "폴더", "바로가기", Engine.InstallKey, Engine.InstallKey, Engine.InstallKey, Engine.InstallValue, Engine.InstallRevert }) r.Items.Add(new InstallItem { Kind = k, Path = "x", Sure = true }); return r;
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

        internal static bool IsAdmin()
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

        // ───────────────────────── 0.6.0 시험 ─────────────────────────

        /// <summary>0.6.0 규칙 시험(파일 시스템은 임시 폴더만 사용). 리눅스 로컬 시험과 Windows 자체 검사 양쪽에서 실행합니다.</summary>
        internal static void V060RuleTests(Action<string> ok)
        {
            // N12 결과 합치기: 같은 항목은 더 엄격한 판정, 정리 가능한 폴더 안의 항목은 "상위 폴더 정리에 포함됨"
            var ownerA = new App { Name = "흔적A" }; var ownerB = new App { Name = "흔적B" };
            var a1 = new Hit { Kind = "폴더", Path = @"C:\X\Shared", Verdict = Verdict.Confirm, Allowed = true, Why = "확인 필요", Owner = ownerA };
            var b1 = new Hit { Kind = "폴더", Path = @"C:\X\Shared", Verdict = Verdict.Blocked, Allowed = false, Why = "다른 프로그램이 사용 중", Owner = ownerB };
            var a2 = new Hit { Kind = "폴더", Path = @"C:\X\Gone", Verdict = Verdict.Confirm, Allowed = true, Why = "확인 필요", Owner = ownerA };
            var b2 = new Hit { Kind = "파일", Path = @"C:\X\Gone\u.exe", Verdict = Verdict.Confirm, Allowed = true, Why = "확인 필요", Owner = ownerB };
            var r1 = new Report(); r1.Hits.Add(a1); r1.Hits.Add(a2); r1.Errors = 1;
            var r2 = new Report(); r2.Hits.Add(b1); r2.Hits.Add(b2); r2.Truncated = true;
            var m = Engine.MergeReports(new[] { r1, r2 });
            Check(m.Hits.Count == 3, "합친 결과 수 " + m.Hits.Count);
            var shared = m.Hits.Single(h => h.Path == @"C:\X\Shared");
            Check(shared.Verdict == Verdict.Blocked && !shared.Allowed && shared.Why.Contains("다른 프로그램"), "같은 항목은 엄격한 판정: " + shared.Verdict + " " + shared.Why);
            var inner = m.Hits.Single(h => h.Path == @"C:\X\Gone\u.exe");
            Check(!inner.Allowed && inner.Why.Contains("상위 폴더"), "정리 가능한 폴더 안 항목은 따로 선택 안 함");
            Check(m.Errors == 1 && m.Truncated, "오류 수·한도 합치기");
            ok("N12 결과 합치기: 같은 항목은 더 엄격한 판정, 상위 폴더 포함 규칙, 오류·한도 합산");

            // N13 upc_r2.ini: SavePath·SaveExtension만 읽음
            string sp, se;
            Orphans.ParseUpc("[Settings]\r\nUsername =someone\r\nEmail = a@b.c\r\nUserId = 1234\r\nSaveType = 0\r\nSavePath =\r\nSaveExtension = .save\r\n[DLC]\r\n4557\r\n", out sp, out se);
            Check(sp == "" && se == ".save", "upc_r2.ini 기본 위치: [" + sp + "] [" + se + "]");
            Orphans.ParseUpc("SavePath = \"D:\\Saves\\Anno\"\nSaveExtension=.sav", out sp, out se);
            Check(sp == @"D:\Saves\Anno" && se == ".sav", "upc_r2.ini SavePath 지정: " + sp);
            Check(Orphans.KnownUbisoft.ContainsKey("4553") && Orphans.KnownUbisoft["4553"] == "anno1800.exe", "확인된 번호표 4553 = Anno1800.exe");
            Check(Orphans.SaveRoots.ContainsKey(Engine.Norm("Goldberg UplayEmu Saves")) && Orphans.SaveRoots.ContainsKey(Engine.Norm("Goldberg SteamEmu Saves")), "세이브 루트 이름");
            ok("N13 Ubisoft 에뮬레이터 설정: SavePath·SaveExtension만 읽기, 번호표 4553, 세이브 루트 이름");

            // N14a 원래 프로그램 이름 표
            foreach (var pair in new[] { new[] { "Piriform", "CCleaner" }, new[] { "BSXCache", "BlueStacks" }, new[] { "NemuServer", "MuMu" }, new[] { "UnrealEngineLauncher", "Epic Games Launcher" } })
            {
                var al = Orphans.AliasOf(Engine.Norm(pair[0]));
                Check(al != null && al.Program.Contains(pair[1]), "이름 표 " + pair[0]);
            }
            Check(Orphans.AliasOf(Engine.Norm("CUFakeNothingZq9")) == null, "이름 표에 없는 폴더");
            ok("N14a 원래 프로그램 이름 표 4개");

            // N8 UserAssist 이름 풀기
            Check(Orphans.Rot13(Orphans.Rot13(@"D:\Tools\QtScrcpy\QtScrcpy.exe")) == @"D:\Tools\QtScrcpy\QtScrcpy.exe" && Orphans.Rot13("P:\\Gbbyf\\N.rkr") == "C:\\Tools\\A.exe", "ROT13");
            ok("N8 실행 기록(UserAssist) 이름 풀기");

            // N14 캐시·로그·임시 판단과 추천 단계(임시 폴더)
            Check(Orphans.IsCacheFile(@"logs\a.txt") && Orphans.IsCacheFile(@"x\GPUCache\data_1") && Orphans.IsCacheFile("run.log") && Orphans.IsCacheFile("run.log.3") && Orphans.IsCacheFile(@"Code Cache\js\x"), "캐시·로그 파일 판단");
            Check(!Orphans.IsCacheFile("settings.ini") && !Orphans.IsCacheFile(@"profile\data.db") && !Orphans.IsCacheFile("slot1.sav"), "설정·저장 파일은 캐시 아님");
            string tmp = Path.Combine(Path.GetTempPath(), "cu060-" + Guid.NewGuid().ToString("N"));
            try
            {
                Func<string, string> mk = n => { var d = Path.Combine(tmp, n); Directory.CreateDirectory(d); return d; };
                string empty = mk("EmptyTool"), logs = mk("OldLogs"), mix = mk("MixedTool"), young = mk("YoungLogs"), drm = mk("FasooAgent");
                Directory.CreateDirectory(Path.Combine(empty, "sub"));
                Directory.CreateDirectory(Path.Combine(logs, "logs")); File.WriteAllText(Path.Combine(logs, "logs", "a.txt"), "l"); File.WriteAllText(Path.Combine(logs, "crash.dmp"), "d");
                File.WriteAllText(Path.Combine(mix, "a.log"), "l"); File.WriteAllText(Path.Combine(mix, "settings.ini"), "s");
                File.WriteAllText(Path.Combine(young, "a.log"), "l"); File.WriteAllText(Path.Combine(drm, "x.dat"), "x");
                DateTime old = DateTime.Now.AddDays(-200), mid = DateTime.Now.AddDays(-40); string note;
                Check(Orphans.TierOf(Verdict.Confirm, empty, "emptytool", mid, false, false, out note) == Tier.Recommend && note.Contains("빈 폴더"), "빈 폴더 → 정리 추천");
                Check(Orphans.TierOf(Verdict.Confirm, logs, "oldlogs", old, false, false, out note) == Tier.Recommend && note.Contains("6개월"), "6개월 넘은 로그만 → 정리 추천");
                Check(Orphans.TierOf(Verdict.Confirm, mix, "mixedtool", old, false, false, out note) == Tier.Recommend && note.Contains("90일"), "0.6.1 T1: 90일 넘게 안 바뀐 설정 폴더 → 정리 추천: " + note);
                Check(Orphans.TierOf(Verdict.Confirm, mix, "mixedtool", mid, false, false, out note) == Tier.Judge, "최근 90일 안에 바뀐 설정 폴더 → 직접 판단");
                Check(Orphans.TierOf(Verdict.Confirm, mix, "mixedtool", mid, false, false, out note, true) == Tier.Recommend && note.Contains("실행 파일"), "0.6.1 T1: 예전 실행 파일이 없어진 프로그램 → 정리 추천");
                Check(Orphans.TierOf(Verdict.Confirm, young, "younglogs", mid, false, false, out note) == Tier.Judge, "6개월 안 된 로그 → 직접 판단");
                Check(Orphans.TierOf(Verdict.Confirm, drm, "fasooagent", old, false, false, out note) == Tier.Recommend, "0.6.1 T2: 보안 모듈 이름만으로 유지 권장하지 않음(오래됨 → 정리 추천)");
                string docs = mk("DocsTool"); File.WriteAllText(Path.Combine(docs, "report.pdf"), "p"); File.WriteAllText(Path.Combine(docs, "a.ini"), "x");
                Check(Orphans.TierOf(Verdict.Confirm, docs, "docstool", old, false, false, out note, true) == Tier.Recommend && note.Contains("⚠ 지우면: 직접 만든 파일 1개"), "1.1.0 R7: 사용자 파일(PDF)이 있어도 정리 추천 + ⚠ 표시: " + note);
                string pics = mk("PicsTool"); File.WriteAllBytes(Path.Combine(pics, "icon.png"), new byte[1000]);
                Check(Orphans.TierOf(Verdict.Confirm, pics, "picstool", old, false, false, out note) == Tier.Recommend, "작은 그림(아이콘)은 사용자 파일로 보지 않음");
                File.WriteAllBytes(Path.Combine(pics, "photo.jpg"), new byte[Orphans.PhotoMin + 1]);
                Check(Orphans.TierOf(Verdict.Confirm, pics, "picstool", old, false, false, out note) == Tier.Recommend && note.Contains("직접 만든 파일"), "500KB 넘는 사진은 사용자 파일(⚠ 표시)");
                // T7 결과창 한 줄 추천 단계
                Directory.CreateDirectory(Path.Combine(drm, "Saved"));
                { var gh = new Hit { Kind = "폴더", Path = drm, Verdict = Verdict.Confirm, Allowed = true }; Engine.MarkLoss(gh); Check(Orphans.ForHit(gh) == Tier.Recommend && gh.Loss == 2 && gh.LossText.Contains("게임 저장"), "1.1.0 결과창: 게임 저장 폴더 → 정리 추천 + ⚠ 진행 기록: " + gh.LossText); }
                Check(Orphans.ForHit(new Hit { Kind = "폴더", Path = empty, Verdict = Verdict.Confirm, Allowed = true }) == Tier.Recommend, "결과창: 제거한 프로그램의 폴더 → 정리 추천");
                { var dh = new Hit { Kind = "폴더", Path = docs, Verdict = Verdict.Confirm, Allowed = true }; Engine.MarkLoss(dh); Check(Orphans.ForHit(dh) == Tier.Recommend && dh.Loss == 2, "1.1.0 결과창: 사용자 파일 있는 폴더 → 정리 추천 + ⚠: " + dh.LossText); }
                Check(Orphans.ForHit(new Hit { Kind = "레지스트리", Path = @"SOFTWARE\X", Verdict = Verdict.Safe, Allowed = true }) == Tier.Recommend, "결과창: 안전 → 정리 추천");
                Check(Orphans.ForHit(new Hit { Kind = "레지스트리", Path = @"SOFTWARE\X", Verdict = Verdict.Confirm, Allowed = true }) == Tier.Judge, "결과창: 확인 필요 레지스트리 → 직접 판단");
                Check(Orphans.ForHit(new Hit { Kind = "폴더", Path = empty, Verdict = Verdict.Blocked, Allowed = false }) == Tier.Blocked, "결과창: 정리 불가");
                Check(Orphans.TierOf(Verdict.Confirm, logs, "oldlogs", old, true, false, out note) == Tier.Recommend && note.Contains("게임 저장"), "1.1.0 게임 저장 → 정리 추천 + ⚠: " + note);
                Check(Orphans.TierOf(Verdict.Blocked, empty, "emptytool", old, false, false, out note) == Tier.Blocked, "정리 불가 → 정리 불가");
                Check(Orphans.TierOf(Verdict.Confirm, Path.Combine(tmp, "NoSuchDir"), "nosuchdir", old, false, false, out note) == Tier.Judge, "읽을 수 없는 폴더 → 직접 판단(추천 아님)");
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
            ok("N14·0.6.1 추천 단계: 빈 폴더·오래된 로그·90일+·실행 파일 없어짐 → 정리 추천, 최근 변경 → 직접 판단, 게임 저장·사용자 파일 → 정리 추천 + ⚠(1.1.0), 결과창 한 줄 판정");
            // T4 포터블 이름 연결
            Check(!Orphans.KeyMatch("origin", "divinityoriginalsin2"), "T4: 이름 중간에만 있으면 연결 안 함(Origin ↔ Divinity Original Sin 2)");
            Check(Orphans.KeyMatch("qtscrcpy", "scrcpy") && Orphans.KeyMatch("mumuvmm", "mumuvmmheadless") && Orphans.KeyMatch("smartcontroldata", "smartcontrol") && Orphans.KeyMatch("audiorelay", "audiorelay"), "T4: 같거나 앞·뒤가 같으면 연결");
            ok("T4 포터블 이름 연결: 앞·뒤 일치만 인정(Origin 오탐 재현)");
        }

        static void SetUserAssist(string exe, DateTime last, bool remove)
        {
            const string key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{C0FAC0DE-0000-4000-8000-00000000ZQ99}\Count";
            using (var b = Engine.Base(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64))
            {
                if (remove) { b.DeleteSubKeyTree(Path.GetDirectoryName(key), false); return; }
                var data = new byte[72]; BitConverter.GetBytes(last.ToFileTime()).CopyTo(data, 60);
                using (var k = b.CreateSubKey(key)) k.SetValue(Orphans.Rot13(exe), data, Microsoft.Win32.RegistryValueKind.Binary);
            }
        }

        static void SetMuiCache(string exe, string friendly, bool remove)
        {
            using (var b = Engine.Base(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64))
            using (var k = b.CreateSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache"))
            {
                if (remove) k.DeleteValue(exe + ".FriendlyAppName", false);
                else k.SetValue(exe + ".FriendlyAppName", friendly);
            }
        }

        /// <summary>0.6.0 실제 폴더·레지스트리 시험(가짜 흔적만 만들고 지움). 실사용 PC 사례 재현: Anno 1800 Ubisoft 에뮬레이터 세이브, NemuServer(MuMu), UnrealEngineLauncher(Epic), 포터블 프로그램.</summary>
        internal static void V060FixtureTests(Action<string> ok, StringBuilder log, List<App> apps)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string ubiRoot = Path.Combine(roaming, "Goldberg UplayEmu Saves"), steamRoot = Path.Combine(roaming, "Goldberg SteamEmu Saves");
            bool ubiExisted = Directory.Exists(ubiRoot), steamExisted = Directory.Exists(steamRoot);
            string game = Path.Combine(local, "CUFakeGameZq9 Anno"), game2 = Path.Combine(local, "CUFakeGameZq9 Custom"), customSave = Path.Combine(local, "CUFakeCustomSaveZq9"), steamGame = Path.Combine(local, "CUFakeSteamGameZq9");
            string nemu = Path.Combine(local, "NemuServer"), unreal = Path.Combine(local, "UnrealEngineLauncher");
            bool nemuExisted = Directory.Exists(nemu), unrealExisted = Directory.Exists(unreal);
            string port = Path.Combine(home, "CUPortableZq9"), exe1 = Path.Combine(port, "CUFakeScrcpyZq9.exe"), exe2 = Path.Combine(port, "cuarhostzq9.exe"), exe3 = Path.Combine(port, "CUFakeRapidZq9.exe");
            string set1 = Path.Combine(roaming, "CUFakeScrcpyZq9"), set2 = Path.Combine(roaming, "CUFakeAudioRelayZq9"), set3 = Path.Combine(roaming, "CUFakeRapidZq9");
            string lnk = Path.Combine(desktop, "CUFakeScrcpyZq9.lnk");
            string tEmpty = Path.Combine(local, "CUTierEmptyZq9"), tLogs = Path.Combine(local, "CUTierOldLogZq9"), tFasoo = Path.Combine(local, "CUFasooTierZq9");
            var made = new List<string> { game, game2, customSave, steamGame, port, set1, set2, set3, tEmpty, tLogs, tFasoo };
            if (!nemuExisted) made.Add(nemu); if (!unrealExisted) made.Add(unreal);
            var saveDirs = new[] { Path.Combine(ubiRoot, "94553"), Path.Combine(ubiRoot, "94554"), Path.Combine(steamRoot, "94480"), Path.Combine(steamRoot, "94481") };
            try
            {
                // N13 가짜 게임: 실행 파일 옆 upc_r2.ini(SavePath 비움, 확장자 .save, 개인 정보 줄 포함)
                var bin = Path.Combine(game, @"Bin\Win64"); Directory.CreateDirectory(bin);
                File.WriteAllText(Path.Combine(bin, "CUFakeAnnoZq9.exe"), "x");
                File.WriteAllText(Path.Combine(bin, "upc_r2.ini"), "[Settings]\r\nUsername =cufakeuserzq9\r\nEmail = cufakeuserzq9@example.invalid\r\nUserId = cufakeidzq9\r\nSavePath =\r\nSaveExtension = .save\r\n[DLC]\r\n94557\r\n");
                Directory.CreateDirectory(game2); File.WriteAllText(Path.Combine(game2, "CUFakeCustomZq9.exe"), "x");
                File.WriteAllText(Path.Combine(game2, "upc_r2.ini"), "[Settings]\r\nSavePath = " + customSave + "\r\nSaveExtension = .save\r\n");
                Directory.CreateDirectory(customSave); File.WriteAllText(Path.Combine(customSave, "0.save"), "s");
                Directory.CreateDirectory(steamGame); File.WriteAllText(Path.Combine(steamGame, "steam_appid.txt"), "94480");
                foreach (var d in saveDirs) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, d.EndsWith("94480") || d.EndsWith("94481") ? "slot.sav" : "0.save"), "s"); }
                Orphans.KnownUbisoft["94553"] = "cufakeannozq9.exe";
                // N14a 별칭 폴더
                foreach (var d in new[] { nemu, unreal }) if (!Directory.Exists(d)) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "cfg.dat"), "x"); }
                // N8 포터블: 실행 파일 + 설정 폴더, 근거는 바탕 화면 바로가기 / MuiCache 표시 이름 / UserAssist 실행 기록
                Directory.CreateDirectory(port); foreach (var e in new[] { exe1, exe2, exe3 }) File.WriteAllText(e, "x");
                foreach (var d in new[] { set1, set2, set3 }) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "config.ini"), "x"); }
                MakeShortcut(lnk, exe1);
                SetMuiCache(exe2, "CUFakeAudioRelayZq9", false);
                SetUserAssist(exe3, DateTime.Now.AddDays(-3), false);
                // N14 추천 단계용
                Directory.CreateDirectory(tEmpty);
                Directory.CreateDirectory(Path.Combine(tLogs, "logs")); File.WriteAllText(Path.Combine(tLogs, "logs", "a.log"), "l");
                Directory.CreateDirectory(tFasoo); File.WriteAllText(Path.Combine(tFasoo, "x.dat"), "x");
                foreach (var d in made.Concat(saveDirs).Where(Directory.Exists)) Age(d, d == tLogs || d == tFasoo ? 200 : 40);

                var gameApp = new App { Name = "CUFake Anno Zq9", Location = Engine.Canon(game), Key = "G1", Hive = Microsoft.Win32.RegistryHive.CurrentUser };
                var game2App = new App { Name = "CUFake Custom Zq9", Location = Engine.Canon(game2), Key = "G2", Hive = Microsoft.Win32.RegistryHive.CurrentUser };
                var steamApp = new App { Name = "CUFake Steam Game Zq9", Location = Engine.Canon(steamGame), Key = "G3", Hive = Microsoft.Win32.RegistryHive.CurrentUser };
                var withAlias = new List<App>(apps) { gameApp, game2App, steamApp,
                    new App { Name = "MuMu Player 12", Publisher = "Netease", Key = "G4", Hive = Microsoft.Win32.RegistryHive.CurrentUser },
                    new App { Name = "Epic Games Launcher", Publisher = "Epic Games, Inc.", Key = "G5", Hive = Microsoft.Win32.RegistryHive.CurrentUser } };
                var rep = FolderAnalysis.Analyze(CancellationToken.None, new Progress<string>(_ => { }), new List<string> { local, roaming }, true);
                List<Orphans.Excluded> ex;
                var sw = Stopwatch.StartNew();
                var list = Orphans.Find(rep, withAlias, CancellationToken.None, out ex);
                sw.Stop();
                Func<List<Orphans.Item>, string, Orphans.Item> find = (l, p) => l.FirstOrDefault(x => string.Equals(x.Stat.Path, p, StringComparison.OrdinalIgnoreCase));
                Func<string, Orphans.Excluded> exOf = p => ex.FirstOrDefault(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase));
                foreach (var p in saveDirs.Concat(new[] { customSave, nemu, unreal, set1, set2, set3, tEmpty, tLogs, tFasoo }))
                {
                    var it = find(list, p); var x = exOf(p);
                    log.AppendLine("     0.6.0 재현 " + p.Substring(Math.Min(p.Length, local.Length - 20)) + " → " + (it != null ? Tiers.Label(it.Tier) + " | " + it.Why : x != null ? "제외: " + x.Why : "목록에 없음(주인 있음)"));
                }
                // N13
                Check(find(list, saveDirs[0]) == null && exOf(saveDirs[0]) != null && exOf(saveDirs[0]).Why.Contains("CUFake Anno Zq9"), "Ubisoft 에뮬레이터 세이브(번호표 일치)가 설치된 게임과 연결 안 됨");
                var u2 = find(list, saveDirs[1]); Check(u2 != null && u2.Tier == Tier.Keep && u2.Why.Contains("CUFake Anno Zq9"), "번호표에 없는 Ubisoft 세이브는 유지 권장 + 후보 게임 이름: " + (u2 == null ? "없음" : u2.Why));
                Check(find(list, saveDirs[2]) == null && exOf(saveDirs[2]) != null && exOf(saveDirs[2]).Why.Contains("94480"), "steam_appid.txt 게임 세이브 연결 안 됨");
                var s2 = find(list, saveDirs[3]); Check(s2 != null && s2.Tier == Tier.Keep && s2.Why.Contains("설치되지 않은 게임"), "설치 안 된 Steam 게임 세이브는 유지 권장: " + (s2 == null ? "없음" : s2.Why));
                Check(find(list, customSave) == null, "SavePath로 지정한 세이브 폴더가 주인 없음으로 나옴");
                ok("N13 게임 세이브: Ubisoft 번호표+upc_r2.ini 연결, steam_appid.txt 연결, SavePath 지정 폴더 연결, 모르는 번호는 유지 권장");
                // N14a
                if (!nemuExisted) Check(find(list, nemu) == null && exOf(nemu) != null && exOf(nemu).Why.Contains("MuMu"), "MuMu 설치 시 NemuServer 제외");
                if (!unrealExisted) Check(find(list, unreal) == null && exOf(unreal) != null && exOf(unreal).Why.Contains("Epic"), "Epic 설치 시 UnrealEngineLauncher 제외");
                ok("N14a 원래 프로그램 이름 표: NemuServer(MuMu)·UnrealEngineLauncher(Epic) — 원래 프로그램이 설치되어 있으면 제외");
                // N8
                foreach (var d in new[] { set1, set2, set3 })
                {
                    var x = exOf(d);
                    Check(find(list, d) == null && x != null && x.Why.Contains("포터블"), "포터블 설정 폴더 제외: " + Path.GetFileName(d) + " " + (x == null ? "(제외 기록 없음)" : x.Why));
                }
                Check(exOf(set1).Why.Contains("바로가기") && exOf(set2).Why.Contains("실행 기록") && exOf(set3).Why.Contains("실행 기록"), "포터블 근거 표시");
                ok("N8 포터블 프로그램: 바탕 화면 바로가기·MuiCache·UserAssist 근거로 설정 폴더 제외");
                // N14
                var te = find(list, tEmpty); var tl = find(list, tLogs); var tf = find(list, tFasoo);
                Check(te != null && te.Tier == Tier.Recommend, "빈 폴더 → 정리 추천: " + (te == null ? "없음" : te.Tier + " " + te.Why));
                Check(tl != null && tl.Tier == Tier.Recommend, "6개월 넘은 로그만 → 정리 추천: " + (tl == null ? "없음" : tl.Tier + " " + tl.Why));
                Check(tf != null && tf.Tier == Tier.Recommend, "0.6.1: 보안 모듈 이름만으로 유지 권장하지 않음(지운 프로그램 흔적 → 정리 추천): " + (tf == null ? "없음" : tf.Tier + " " + tf.Why));
                Check(list.All(x => x.Verdict != Verdict.Safe) && list.Where(x => x.Verdict == Verdict.Blocked).All(x => x.Tier == Tier.Blocked), "추천 단계와 판정 일관성");
                ok("N14 추천 단계: 실제 폴더에서 정리 추천·유지 권장, 보안 이름 폴더도 정리 추천(0.6.1), 정리 불가 일관성 (판별 " + sw.ElapsedMilliseconds + "ms)");
                // 보고서: 제외 절, 개인 정보 줄 없음
                string reports = Path.Combine(Path.GetTempPath(), "cu-060-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var txt = File.ReadAllText(FolderAnalysis.SaveReport(rep, withAlias, reports, list, ex));
                    Check(txt.Contains("주인 확인으로 목록에서 뺀 폴더") && txt.Contains("94553") && txt.Contains("[정리 추천]"), "보고서에 제외 목록·추천 단계");
                    Check(!txt.Contains("cufakeuserzq9") && !txt.Contains("cufakeidzq9"), "보고서에 에뮬레이터 설정의 개인 정보가 들어감");
                }
                finally { try { Directory.Delete(reports, true); } catch { } }
                ok("보고서: 주인 확인으로 뺀 폴더 절, 추천 단계 표시, 에뮬레이터 개인 정보 줄 없음");

                // 원래 프로그램이 없으면 별칭은 표시만, 포터블 실행 파일이 없어지면 다시 후보(보조 근거 표시)
                File.Delete(exe1);
                var list2 = Orphans.Find(rep, new List<App>(apps) { gameApp, game2App, steamApp }, CancellationToken.None);
                if (!nemuExisted) { var n2 = find(list2, nemu); Check(n2 != null && n2.Alias.Contains("MuMu"), "원래 프로그램이 없으면 이름 표는 표시만: " + (n2 == null ? "없음" : n2.Alias)); }
                var p1 = find(list2, set1); Check(p1 != null && p1.Verdict == Verdict.Confirm && p1.Why.Contains("파일 없음") && p1.Tier == Tier.Recommend, "포터블 실행 파일이 없어지면 후보 + 예전 실행 위치 + 정리 추천: " + (p1 == null ? "없음" : p1.Tier + " " + p1.Why));
                ok("원래 프로그램 미설치 시 이름 표는 표시만, 지운 포터블 프로그램의 설정 폴더는 다시 후보(예전 실행 위치 표시)");
            }
            finally
            {
                Orphans.KnownUbisoft.Remove("94553");
                try { SetMuiCache(exe2, null, true); } catch { }
                try { SetUserAssist(exe3, DateTime.Now, true); } catch { }
                try { File.Delete(lnk); } catch { }
                foreach (var d in made.Concat(saveDirs)) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
                if (!ubiExisted) try { Directory.Delete(ubiRoot, true); } catch { }
                if (!steamExisted) try { Directory.Delete(steamRoot, true); } catch { }
            }
        }

        static string BackupOf(string result) { var m = System.Text.RegularExpressions.Regex.Match(result, @"백업: (.+)"); return m.Success ? Path.Combine(m.Groups[1].Value.Trim(), "manifest.json") : null; }

        /// <summary>N12 묶음 검사 → 합친 결과 → 정리(백업 1개) → N3 비게 된 제작사 폴더 정리 → 복원.</summary>
        internal static void V060BatchTests(Action<string> ok, StringBuilder log)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string vendor = Path.Combine(local, "CUN3VendorZq9"), product = Path.Combine(vendor, "CUN3ProductZq9"), two = Path.Combine(local, "CUBatchTwoZq9");
            try
            {
                Directory.CreateDirectory(product); File.WriteAllText(Path.Combine(product, "data.bin"), "p");
                Directory.CreateDirectory(Path.Combine(vendor, "EmptySub"));
                Directory.CreateDirectory(two); File.WriteAllText(Path.Combine(two, "data.bin"), "t");
                Age(vendor, 40); Age(two, 40);
                var targets = new List<Orphans.Item> {
                    new Orphans.Item { Stat = new FolderStat { Path = product }, Verdict = Verdict.Confirm, Tier = Tier.Recommend, Why = "시험" },
                    new Orphans.Item { Stat = new FolderStat { Path = two }, Verdict = Verdict.Confirm, Tier = Tier.Judge, Why = "시험" } };
                var res = MainForm.BatchScan(targets, CancellationToken.None, new Progress<string>(_ => { }));
                Check(!res.Item2, "취소하지 않았는데 일부만 검사");
                var tiers = MainForm.BatchTiers(res.Item1, targets);
                var hp = res.Item1.Hits.FirstOrDefault(h => h.Kind == "폴더" && string.Equals(h.Path, Engine.Canon(product), StringComparison.OrdinalIgnoreCase));
                var ht = res.Item1.Hits.FirstOrDefault(h => h.Kind == "폴더" && string.Equals(h.Path, Engine.Canon(two), StringComparison.OrdinalIgnoreCase));
                Check(hp != null && hp.Allowed && hp.Verdict == Verdict.Confirm && tiers[hp] == Tier.Recommend, "묶음 결과: 제품 폴더 확인 필요 + 정리 추천 물려받음: " + (hp == null ? "없음" : hp.Verdict + " " + hp.Why));
                Check(ht != null && ht.Allowed && tiers[ht] == Tier.Judge, "묶음 결과: 두 번째 흔적");
                Check(res.Item1.Hits.All(h => h.Verdict != Verdict.Safe), "묶음 결과에 안전 판정(수동 검사는 확인 필요까지만)");
                Check(Directory.Exists(product) && Directory.Exists(two), "묶음 검사 중 삭제 없음");
                ok("N12 묶음 검사: 흔적 2개 → 결과 하나, 추천 단계 물려받기, 검사 중 삭제 없음");

                var apps = Engine.Desktop(CancellationToken.None);
                var result = Engine.Cleanup(new List<Hit> { hp, ht }, apps, new Progress<string>(_ => { }));
                log.AppendLine("     묶음 정리: " + result.Split('\n')[0].Trim());
                Check(!Directory.Exists(product) && !Directory.Exists(two) && result.Contains("성공 2개"), "묶음 정리 결과: " + result);
                var manifest1 = BackupOf(result); Check(manifest1 != null && File.Exists(manifest1), "묶음 정리 백업 1개");
                var empties = Engine.EmptyParents(new List<Hit> { hp, ht }, apps);
                Check(empties.Count == 1 && string.Equals(empties[0], Engine.Canon(vendor), StringComparison.OrdinalIgnoreCase), "비게 된 제작사 폴더 찾기: " + string.Join(", ", empties));
                var r2 = Engine.CleanupEmptyFolders(empties, new Progress<string>(_ => { }));
                Check(!Directory.Exists(vendor) && r2.Contains("성공 1개"), "빈 제작사 폴더 정리: " + r2);
                var manifest2 = BackupOf(r2); Check(manifest2 != null && File.Exists(manifest2), "빈 폴더 백업 기록");
                ok("N12 묶음 정리(백업 1개) + N3 비게 된 제작사 폴더 정리");

                var s1 = Engine.Restore(manifest2, new Progress<string>(_ => { }));
                Check(Directory.Exists(Path.Combine(vendor, "EmptySub")), "빈 제작사 폴더 복원: " + s1);
                var s2 = Engine.Restore(manifest1, new Progress<string>(_ => { }));
                Check(File.Exists(Path.Combine(product, "data.bin")) && File.Exists(Path.Combine(two, "data.bin")), "묶음 정리 복원: " + s2);
                ok("복원: 빈 제작사 폴더(하위 빈 폴더 포함) → 묶음 정리 항목 순서로 원래 위치 복원");

                // N4 백업 관리: 목록·복원 상태·영구 삭제·보호
                var infos = Engine.Backups();
                var b1 = infos.FirstOrDefault(x => string.Equals(Engine.Canon(x.Manifest), Engine.Canon(manifest1), StringComparison.OrdinalIgnoreCase));
                Check(b1 != null && b1.Count == 2 && b1.State == "모두 복원" && b1.Bytes > 0 && b1.Date > DateTime.Now.AddHours(-1), "백업 목록: 항목 수·복원 상태·크기·날짜 " + (b1 == null ? "없음" : b1.Count + " " + b1.State + " " + b1.Bytes));
                ThrowsAny(() => Engine.DeleteBackup(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "백업 폴더가 아닌 곳 영구 삭제 거부");
                ThrowsAny(() => Engine.DeleteBackup(Engine.BackupRoot), "백업 최상위 폴더 영구 삭제 거부");
                Engine.DeleteBackup(Path.GetDirectoryName(manifest1)); Engine.DeleteBackup(Path.GetDirectoryName(manifest2));
                Check(!Directory.Exists(Path.GetDirectoryName(manifest1)) && !Engine.Backups().Any(x => string.Equals(Engine.Canon(x.Manifest), Engine.Canon(manifest1), StringComparison.OrdinalIgnoreCase)), "백업 영구 삭제");
                ok("N4 백업 관리: 목록(항목 수·크기·복원 상태), 영구 삭제, 백업 폴더 밖·최상위 삭제 거부");

                // 파일이 있는 제작사 폴더, 주요 위치 바로 아래가 아닌 폴더는 대상이 아님
                File.WriteAllText(Path.Combine(vendor, "keep.txt"), "k");
                var keepHit = new Hit { Kind = "폴더", Path = Engine.Canon(Path.Combine(vendor, "GoneZq9")) };
                Check(Engine.EmptyParents(new List<Hit> { keepHit }, apps).Count == 0, "파일이 있는 제작사 폴더를 빈 폴더로 봄");
                ok("N3 보호: 파일이 남은 제작사 폴더는 정리 제안 안 함");
            }
            finally
            {
                foreach (var d in new[] { vendor, two }) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
            }
        }

        static void ThrowsAny(Action a, string what)
        {
            try { a(); } catch (Exception) { return; }
            throw new Exception("검사 실패(거부되어야 함): " + what);
        }

        // ───────────────────────── I4 화면 자동 확인 ─────────────────────────
        static void Pump() { for (int i = 0; i < 6; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(60); } }

        static void Snap(System.Windows.Forms.Form f, string path)
        {
            Pump();
            using (var b = new System.Drawing.Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            // 1.2.2: 목록 화면은 실제로 보이는 모습도 저장(위 방식은 머리글 체크 상자를 그리지 못함)
            string n = Path.GetFileName(path);
            if (n.StartsWith("2-") || n.StartsWith("3b-") || n.StartsWith("4-"))
            {
                f.TopMost = true; Pump();
                using (var b = new System.Drawing.Bitmap(f.Width, f.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(b)) g.CopyFromScreen(f.Location, System.Drawing.Point.Empty, f.Size);
                    b.Save(Path.Combine(Path.GetDirectoryName(path), "real-" + n), System.Drawing.Imaging.ImageFormat.Png);
                }
                f.TopMost = false;
            }
        }

        /// <summary>
        /// 시험 서버에서 주요 화면을 그림 파일로 저장합니다(배율 100%, 150% 흉내). 글자 잘림·겹침을 릴리스 전에 사람이 확인하는 용도입니다.
        /// 시험 자료만 쓰고 아무것도 지우지 않습니다. CU_SCREENS 환경 변수가 있을 때만 실행합니다.
        /// </summary>
        internal static void Screens(string dir, Action<string> ok, StringBuilder log)
        {
            Directory.CreateDirectory(dir);
            // 화면 시험이 멈추면(90초 동안 다음 단계로 못 가면) 어느 단계인지 보고서에 남기고 끝냅니다(시험 서버가 10분 동안 기다리지 않게).
            int len = log.Length; var watch = Stopwatch.StartNew(); bool finished = false;
            var dog = new Thread(() => { while (!finished) { Thread.Sleep(2000); if (log.Length != len) { len = log.Length; watch.Restart(); } else if (watch.Elapsed.TotalSeconds > 90) { try { File.AppendAllText(Environment.GetEnvironmentVariable("CU_REPORT") ?? Path.Combine(dir, "stuck.txt"), "\r\nFAIL 화면 시험이 90초 동안 멈춤(마지막 단계 위 줄)\r\n", Encoding.UTF8); } catch { } Environment.Exit(3); } } }) { IsBackground = true };
            dog.Start();
            try { ScreensBody(dir, ok, log); } finally { finished = true; }
        }

        static void ScreensBody(string dir, Action<string> ok, StringBuilder log)
        {
            ok("(시작) 1.0.1 화면 동작 시험"); V101UiTests(ok);
            var apps = new List<App> {
                new App { Name = "Brave", Publisher = "Brave Software Inc", Version = "159.1.101.67", Date = "20261026", Size = 1140000, Key = "S1", LastRun = DateTime.Now.AddDays(-1), LastRunSource = "실행 기록" },
                new App { Name = "Total War WARHAMMER III MULTi13 - ElAmigos 버전 7.2.0", Publisher = "SEGA", Version = "7.2.0", Date = "20261206", Size = 98000000, Key = "S2" },
                new App { Name = "팟플레이어-64비트", Publisher = "Kakao Corp.", Version = "26.10.21.0", Date = "20261017", Size = 210000, Key = "S3", LastRun = DateTime.Now.AddDays(-230), LastRunSource = "프리페치(PotPlayerMini64.exe)" },
                new App { Name = "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211", Publisher = "Microsoft Corporation", Version = "14.44.35211.0", Size = 20000, Key = "S4", Protected = true },
                new App { Name = "Old Tool", Publisher = "Nobody", Version = "1.0", Date = "20250101", Key = "S5", Orphan = true } };
            Func<string, long, int, Verdict, Tier, string, string, Orphans.Item> item = (p, kb, days, v, t, why, alias) =>
                new Orphans.Item { Stat = new FolderStat { Path = p, Bytes = kb * 1024, Modified = DateTime.Now.AddDays(-days) }, Verdict = v, Tier = t, Why = why, Alias = alias };
            var items = new List<Orphans.Item> {
                item(@"C:\Users\Woon\AppData\Local\AudioRelay", 199, 225, Verdict.Confirm, Tier.Recommend, "확인 필요: 지금 설치된 프로그램과 연결되지 않는 폴더(이름 기준 판정) — 정리 추천: 90일 넘게 바뀌지 않음 — 지운 프로그램의 남은 설정·로그", ""),
                item(@"C:\ProgramData\Piriform", 3400, 270, Verdict.Confirm, Tier.Recommend, "확인 필요: 지금 설치된 프로그램과 연결되지 않는 폴더 — 정리 추천: 6개월 넘게 바뀌지 않았고 캐시·로그·임시 파일만 있음", "CCleaner"),
                item(@"C:\Users\Woon\AppData\Local\EBWebView", 131000, 40, Verdict.Confirm, Tier.Judge, "확인 필요: 지금 설치된 프로그램과 연결되지 않는 폴더 — 직접 판단: 최근 90일 안에 바뀜", ""),
                item(@"C:\Users\Woon\AppData\Local\VisionsofMana", 7100, 380, Verdict.Confirm, Tier.Recommend, "확인 필요 — ⚠ 지우면: 게임 저장(진행 기록)이 사라짐", ""),
                new Orphans.Item { Stat = new FolderStat { Path = @"C:\Games\Factorio" }, Verdict = Verdict.Confirm, Tier = Tier.Recommend, Ghost = true, Alias = "Factorio", Why = "폴더는 이미 없음 — 지운 프로그램을 가리키는 Windows 기록·등록만 남음 · 기록 6개(호환성 기록·프리페치·주소창 입력 기록·그래픽 드라이버 게임 기록(AMD)) · 지워도 Windows 동작에 영향 없음" },
                new Orphans.Item { Stat = new FolderStat { Path = @"C:\Program Files\Everything" }, Verdict = Verdict.Confirm, Tier = Tier.Recommend, Ghost = true, Alias = "Everything", Why = "폴더는 이미 없음 — 지운 프로그램을 가리키는 Windows 기록·등록만 남음 · 기록 3개(호환성 기록·파일 연결 기록) · 지워도 Windows 동작에 영향 없음" },
                item(@"C:\Users\Woon\AppData\Local\0install.net", 778000, 0, Verdict.Blocked, Tier.Blocked, "실행 중인 프로세스: DeepL.exe", "") };
            var rep = new Report();
            var owner = new App { Name = "Total War WARHAMMER III" };
            rep.Hits.Add(new Hit { Kind = "폴더", Path = @"C:\Games\Total War WARHAMMER III", Verdict = Verdict.Safe, Allowed = true, Why = "안전: 제거 전 등록 경로, 제품명 일치, 설치 등록 없음", Reason = "등록 경로", Owner = owner });
            rep.Hits.Add(new Hit { Kind = "폴더", Path = @"C:\Users\Woon\AppData\Roaming\The Creative Assembly\Warhammer3", Verdict = Verdict.Confirm, Allowed = true, Why = "확인 필요: 제작사\\제품 폴더 — 사용자 데이터 폴더(설정·저장 파일이 있을 수 있음)", Reason = "이름 일치", Owner = owner });
            rep.Hits.Add(new Hit { Kind = "레지스트리", Path = @"SOFTWARE\SEGA\Total War WARHAMMER III", Hive = Microsoft.Win32.RegistryHive.CurrentUser, Verdict = Verdict.Safe, Allowed = true, Why = "안전: 제작사\\제품 키, 설치 등록 없음", Reason = "이름 일치", Owner = owner });
            rep.Hits.Add(new Hit { Kind = "바로가기", Path = @"C:\Users\Woon\Desktop\Total War WARHAMMER III.lnk", Verdict = Verdict.Blocked, Allowed = false, Why = "대상 파일이 있음 — 다른 프로그램일 수 있음", Reason = "이름 일치", Owner = owner });
            rep.Hits[1].Loss = 2; rep.Hits[1].LossText = "게임 저장(진행 기록)이 사라짐"; rep.Hits[2].Loss = 1; rep.Hits[2].LossText = "프로그램 설정 — 다시 깔면 새로 설정";
            rep.Hits.Add(new Hit { Kind = Engine.RecordValue, Path = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", Target = @"C:\Games\Total War WARHAMMER III\Warhammer3.exe", Hive = Microsoft.Win32.RegistryHive.CurrentUser, Verdict = Verdict.Safe, Allowed = true, Why = "안전: 호환성 기록 — 가리키는 파일·폴더가 이제 없음(C:\\Games\\Total War WARHAMMER III\\Warhammer3.exe). 지워도 Windows 동작에 영향 없음", Reason = Engine.RecordReason, Src = "호환성 기록", Owner = owner });
            rep.Hits.Add(new Hit { Kind = Engine.RecordFile, Path = @"C:\Users\Woon\AppData\Roaming\Microsoft\Windows\Recent\Total war warhammer iii.iso.lnk", Verdict = Verdict.Safe, Allowed = true, Why = "안전: 최근 항목 — 가리키는 파일·폴더가 이제 없음. 지워도 Windows 동작에 영향 없음", Reason = Engine.RecordReason, Src = "최근 항목", Owner = owner });
            var tiers = new Dictionary<Hit, Tier> { { rep.Hits[0], Tier.Recommend }, { rep.Hits[1], Tier.Recommend }, { rep.Hits[2], Tier.Recommend }, { rep.Hits[3], Tier.Blocked }, { rep.Hits[4], Tier.Recommend }, { rep.Hits[5], Tier.Recommend } };
            int n = 0;
            var clipped = new List<string>();
            Action<System.Windows.Forms.Form, string> clipCheck = (f, name) => { System.Windows.Forms.Application.DoEvents(); foreach (var b in Ui.Clipped(f)) clipped.Add(name + ": " + b); };
            foreach (var scale in new[] { 1f, 1.5f })
            {
                string sfx = scale > 1 ? "-150" : "-100";
                Action<System.Windows.Forms.Form, string> shot = (f, name) =>
                {
                    ok("(진행) 화면 " + name + sfx);
                    if (scale > 1) Ui.Emulate(f, scale);
                    f.StartPosition = System.Windows.Forms.FormStartPosition.Manual; f.Location = new System.Drawing.Point(0, 0);
                    f.Show(); ok("(진행) 표시됨 " + name + sfx); Snap(f, Path.Combine(dir, name + sfx + ".png")); n++;
                    clipCheck(f, name + sfx); ok("(진행) 저장·확인 " + name + sfx);
                };
                using (var f = new MainForm { NoAutoLoad = true })
                {
                    shot(f, "1-main-programs");
                    f.ShotData(apps, items);
                    Snap(f, Path.Combine(dir, "1-main-programs" + sfx + ".png"));
                    f.ShowTab(1); Snap(f, Path.Combine(dir, "2-main-orphans" + sfx + ".png")); n++; clipCheck(f, "2-main-orphans" + sfx);
                    f.ShowTab(4); Snap(f, Path.Combine(dir, "3-main-folders" + sfx + ".png")); n++; clipCheck(f, "3-main-folders" + sfx);
                    f.ShowTab(3); f.LoadStartup(StartupSample()); Snap(f, Path.Combine(dir, "3c-main-startup" + sfx + ".png")); n++; clipCheck(f, "3c-main-startup" + sfx);
                    f.ShowCleanSample(); f.ShowTab(2); Snap(f, Path.Combine(dir, "3b-main-clean" + sfx + ".png")); n++; clipCheck(f, "3b-main-clean" + sfx);
                    f.Close();
                }
                using (var f = new ResultForm(owner, rep, true, false, tiers)) { shot(f, "4-result-single"); f.Close(); }
                using (var f = new ResultForm("주인 없는 흔적 3개 묶음 검사", rep, false, tiers, new List<string> { @"C:\X — 정리 불가: 시험" }, false)) { shot(f, "5-result-batch"); f.Close(); }
                using (var f = new BackupForm(false)) { shot(f, "6-backups"); f.Close(); }
                ok("(진행) 백업 창 닫음");
                var card = Advisor.Make(apps[2], apps, DateTime.Now, new List<string>(), "유효", "Kakao Corp.", new List<string>());
                ok("(진행) 판단 카드 내용");
                using (var f = new AdviceForm(card, false)) { ok("(진행) 판단 카드 창 만듦"); shot(f, "7-advice"); f.Close(); }
                var card2 = Advisor.Make(new App { Name = "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211", Publisher = "Microsoft Corporation", Version = "14.44.35211.0", Protected = true }, apps, DateTime.Now, new List<string>(), "유효", "Microsoft Corporation", new List<string>());
                using (var f = new AdviceForm(card2, false)) { shot(f, "8-advice-keep"); f.Close(); }
                using (var f = new HelpForm(false)) { shot(f, "10-help"); f.Close(); }
                using (var f = MainForm.RebootDialog(new List<string> { "사용 중이던 파일을 재부팅 때 백업으로 옮기도록 예약: Total War WARHAMMER III.lnk", "서비스 삭제 예약: ZqUpdateSvc", "오른쪽 클릭 메뉴·COM 등록 정리: 탐색기를 다시 시작하면 적용" }, true, false, new System.Drawing.Font("Segoe UI", 9f), false)) { shot(f, "11-reboot"); f.Close(); }
                using (var f = MainForm.ModeForm(new List<App> { new App { Name = "VLC media player", Msi = true }, new App { Name = "Notepad++", Msi = true }, new App { Name = "이름 모를 프로그램" } }, true, new System.Drawing.Font("Segoe UI", 9f), false)) { shot(f, "12-mode"); f.Close(); }
                using (var f = MainForm.WaitForm("npp.Installer.x64.exe", new System.Drawing.Font("Segoe UI", 9f), false)) { shot(f, "13-record-wait"); f.Close(); }
                using (var f = new InstallsForm(new List<InstallRecord> { SampleRecord("VLC media player", 1), SampleRecord("Notepad++ (64-bit x64)", 0) }, false)) { shot(f, "14-installs"); f.Close(); }
                var batchRep = Engine.MergeReports(new[] { rep });
                using (var f = new ResultForm("프로그램 2개 정밀 제거 완료 — 남은 흔적 (제외 1개)", batchRep, false, tiers, new List<string> { "Old Tool — 제거 종료 코드 1602(취소 또는 실패): 흔적 검사 안 함" })) { shot(f, "9-result-uninstall-many"); f.Close(); }
            }
            if (clipped.Count > 0) throw new InvalidDataException("창 밖으로 잘린 버튼: " + string.Join(" / ", clipped));
            log.AppendLine("INFO 화면 캡처 " + n + "장: " + dir);
            ok("I4 화면 자동 확인: 주요 화면 " + n + "장 저장(배율 100%·150% 흉내), 잘린 버튼 0개");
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
