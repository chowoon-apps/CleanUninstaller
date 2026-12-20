using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CleanUninstaller
{
    /// <summary>0.7.0 시험: I6 열 너비, U5b 판단 카드 보강, C1 [PC 정리].</summary>
    static partial class SelfTest
    {
        internal static void V070RuleTests(Action<string> ok)
        {
            // I6
            var w = MainForm.AutoWidths(900, new[] { 0, 90, 90, 110, 95 }, 200);
            Check(w[0] == 900 - 385 - 4 && w.Skip(1).SequenceEqual(new[] { 90, 90, 110, 95 }), "이름 열이 남는 너비를 채움: " + string.Join(",", w));
            Check(MainForm.AutoWidths(500, new[] { 0, 90, 90, 110, 95 }, 200)[0] == 200, "좁은 창에서도 이름 열 최소 200");
            ok("I6 열 너비: 이름 열이 남는 너비를 채우고 최소 너비 유지");

            // U5b
            var none = new List<string>(); var now = new DateTime(2026, 12, 20);
            Func<App, Advice> make = a => Advisor.Make(a, new List<App>(), now, none, "확인할 실행 파일 없음", "", none);
            var compat = make(new App { Name = "Microsoft Windows Application Compatibility Fix Database" });
            Check(compat.Level == AdviceLevel.Keep && compat.Headline.StartsWith("이름으로 보면") && compat.Reasons.Any(r => r.StartsWith("주의") && r.Contains("게시자 정보가 없어")), "게시자 없는 공용 구성요소 → 이름만으로 판단했다고 밝힘");
            var java = make(new App { Name = "Java 8 Update 431", Publisher = "Free Java Tools" });
            Check(java.Reasons.Any(r => r.Contains("Oracle") && r.Contains("게시자")), "Java 게시자가 Oracle이 아니면 주의");
            var py = make(new App { Name = "Python Launcher", Publisher = "Python Software Foundation" });
            Check(!py.Reasons.Any(r => r.StartsWith("주의")), "정상 게시자는 주의 없음");
            var vc = make(new App { Name = "Microsoft Visual C++ 2015-2022 Redistributable (x64)", Publisher = "Microsoft Corporation" });
            Check(!vc.Reasons.Any(r => r.StartsWith("주의")) && !vc.Headline.StartsWith("이름으로"), "Microsoft 게시자 VC++는 주의 없음");
            Check(Advisor.MsiPackage(new App { Name = "x", Key = "" }) == "", "MSI 보관 설치 파일: 키 없으면 없음");
            ok("U5b 판단 카드: 게시자 없음·다른 게시자 주의, 정상 게시자는 주의 없음");

            // C1 규칙
            var cats = Cleaner.Categories();
            Check(cats.Select(c => c.Id).SequenceEqual(new[] { "usertemp", "wintemp", "dumps", "thumbs", "browser", "shader", "appcache", "wu", "recycle", "downloads" }), "PC 정리 항목 10개(0.7.1 캐시 4개 포함): " + string.Join(",", cats.Select(c => c.Id)));
            Check(!cats.First(c => c.Id == "recycle").DefaultOn && !cats.First(c => c.Id == "downloads").DefaultOn && cats.First(c => c.Id == "downloads").ToRecycle, "휴지통·다운로드는 기본 체크 안 함, 다운로드는 휴지통으로");
            var apps = new List<App> { new App { Name = "ShareX" }, new App { Name = "Brave" }, new App { Name = "Zq9Dl Tool 2.1" }, new App { Name = "Hidden Part", Hidden = true } };
            Func<string, string> owner = f => { var a = Cleaner.InstalledFor(f, apps); return a == null ? "" : a.Name; };
            Check(owner("ShareX-18.0.1-setup.exe") == "ShareX", "설치 파일 ↔ ShareX: " + owner("ShareX-18.0.1-setup.exe"));
            Check(owner("Brave_installer-x64.exe") == "Brave", "설치 파일 ↔ Brave: " + owner("Brave_installer-x64.exe"));
            Check(owner("Zq9DlTool-2.1-setup.msi") == "Zq9Dl Tool 2.1", "설치 파일 ↔ 버전 붙은 이름: " + owner("Zq9DlTool-2.1-setup.msi"));
            Check(owner("random_driver_pack.exe") == "" && owner("setup.exe") == "" && owner("HiddenPart.exe") == "", "관계없는 설치 파일·하위 구성요소는 표시 안 함");
            ok("C1 PC 정리 규칙: 항목 10개, 휴지통·다운로드 기본 해제, 설치 파일 ↔ 설치된 프로그램 이름 맞추기");
        }

        static void AgeC(string p, int days)
        {
            var t = DateTime.Now.AddDays(-days);
            if (Directory.Exists(p)) { Directory.SetCreationTime(p, t); Directory.SetLastWriteTime(p, t); }
            else { File.SetCreationTime(p, t); File.SetLastWriteTime(p, t); }
        }

        /// <summary>Windows에서만: 가짜 임시 폴더·다운로드 폴더로 검사·정리·건너뜀·휴지통 확인 + 이 서버의 실제 항목 검사(지우지 않음).</summary>
        internal static void V070CleanTests(Action<string> ok, StringBuilder log)
        {
            string root = Path.Combine(Local, "Zq9CleanProbe"), temp = Path.Combine(root, "Temp"), outside = Path.Combine(root, "Outside"), dl = Path.Combine(root, "Downloads");
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.CreateDirectory(temp); Directory.CreateDirectory(outside); Directory.CreateDirectory(dl);
                string old1 = Path.Combine(temp, "old.tmp"), fresh = Path.Combine(temp, "new.tmp"), sub = Path.Combine(temp, "sub"), old2 = Path.Combine(sub, "old2.log"), locked = Path.Combine(temp, "locked.tmp"), own = Path.Combine(temp, "CleanUninstaller-update.tmp"), ro = Path.Combine(temp, "readonly.tmp");
                Directory.CreateDirectory(sub);
                foreach (var f in new[] { old1, fresh, old2, locked, own, ro }) File.WriteAllText(f, new string('x', 1000));
                string outFile = Path.Combine(outside, "keep.tmp"); File.WriteAllText(outFile, "keep");
                foreach (var f in new[] { old1, old2, locked, own, ro, outFile }) AgeC(f, 3);
                AgeC(sub, 3);
                File.SetAttributes(ro, FileAttributes.ReadOnly); // 나이를 바꾼 뒤에(읽기 전용이면 시각 변경 불가)
                string link = Path.Combine(temp, "link");
                var mk = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true }); mk.WaitForExit();
                Check(Directory.Exists(link), "시험용 연결 경로(정션) 만들기");

                var c = new CleanCat { Id = "usertemp", Title = "시험 임시", Roots = new List<string> { Engine.Canon(temp) } };
                Cleaner.Scan(c, new List<App>(), CancellationToken.None, DateTime.Now);
                var names = c.Files.Select(f => Path.GetFileName(f.Path)).OrderBy(x => x).ToList();
                log.AppendLine("     PC 정리 후보: " + string.Join(", ", names));
                Check(names.SequenceEqual(new[] { "locked.tmp", "old.tmp", "old2.log", "readonly.tmp" }), "임시 파일 후보(24시간 넘은 것만, 자기 파일·연결 경로 안 제외): " + string.Join(", ", names));
                Check(c.Bytes == 4000 && c.Count == 4, "후보 크기·개수");
                Result r;
                using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                    r = ToResult(Cleaner.Clean(new[] { c }, CancellationToken.None, new Progress<string>(_ => { }), DateTime.Now));
                Check(r.Done == 3 && r.Skipped == 1, "정리 3개·사용 중 1개 건너뜀: " + r.Done + "/" + r.Skipped);
                Check(!File.Exists(old1) && !File.Exists(old2) && !File.Exists(ro) && File.Exists(fresh) && File.Exists(locked) && File.Exists(own), "지울 것만 지움(새 파일·사용 중·자기 파일 남음)");
                Check(File.Exists(outFile) && Directory.Exists(outside), "연결 경로 너머 파일은 건드리지 않음");
                Check(!Directory.Exists(sub) && Directory.Exists(temp), "비게 된 오래된 하위 폴더만 지움(정리 위치는 남김)");
                var moved = new CleanFile { Path = outFile, Bytes = 4 };
                Check(!Cleaner.StillOk(c, moved, DateTime.Now), "정리 위치 밖 파일은 정리 직전 확인에서 거부");
                ok("C1 임시 파일: 24시간 넘은 것만, 사용 중 건너뜀, 읽기 전용도 정리, 연결 경로 따라가지 않음, 빈 하위 폴더 정리");

                // 다운로드 → 휴지통
                string inst = Path.Combine(dl, "Zq9DlTool-2.1-setup.exe"), newer = Path.Combine(dl, "fresh-setup.exe"), doc = Path.Combine(dl, "report.pdf");
                foreach (var f in new[] { inst, newer, doc }) File.WriteAllText(f, "x");
                AgeC(inst, 40); AgeC(doc, 40);
                var d = new CleanCat { Id = "downloads", Title = "시험 다운로드", ToRecycle = true, Roots = new List<string> { Engine.Canon(dl) } };
                Cleaner.Scan(d, new List<App> { new App { Name = "Zq9Dl Tool 2.1" } }, CancellationToken.None, DateTime.Now);
                Check(d.Files.Count == 1 && d.Files[0].Path.EndsWith("Zq9DlTool-2.1-setup.exe") && d.Files[0].Note == "설치됨: Zq9Dl Tool 2.1", "다운로드 후보: 30일 넘은 설치 파일만, 설치된 프로그램 표시");
                var rb = new CleanCat { Id = "recycle", Title = "휴지통" };
                var r2 = ToResult(Cleaner.Clean(new[] { d }, CancellationToken.None, new Progress<string>(_ => { }), DateTime.Now));
                Check(r2.Recycled == 1 && !File.Exists(inst) && File.Exists(newer) && File.Exists(doc), "설치 파일을 휴지통으로(새 파일·문서는 남음)");
                Cleaner.Scan(rb, new List<App>(), CancellationToken.None, DateTime.Now);
                Check(rb.Count >= 1, "휴지통에 들어감: " + rb.Count + "개");
                ToResult(Cleaner.Clean(new[] { rb }, CancellationToken.None, new Progress<string>(_ => { }), DateTime.Now));
                Cleaner.Scan(rb, new List<App>(), CancellationToken.None, DateTime.Now);
                Check(rb.Count == 0, "휴지통 비우기: 남은 " + rb.Count + "개");
                ok("C1 다운로드 설치 파일: 휴지통으로 옮김(되살릴 수 있음), 휴지통 크기 확인·비우기");

                // 이 서버의 실제 항목: 검사만(지우지 않음)
                var real = Cleaner.Categories();
                foreach (var x in real) Cleaner.Scan(x, Engine.Desktop(CancellationToken.None), CancellationToken.None, DateTime.Now);
                log.AppendLine("INFO 이 서버의 PC 정리 검사(지우지 않음): " + string.Join(", ", real.Select(x => x.Title + " " + FolderAnalysis.Size(x.Bytes) + "(" + x.Count + ")" + (x.Error.Length > 0 ? " 오류:" + x.Error : ""))));
                Check(real.Where(x => x.Id != "recycle").All(x => x.Files.All(f => x.Roots.Any(rt => Engine.Under(Engine.Canon(f.Path), rt)))), "실제 검사 후보가 모두 정해진 위치 안");
                ok("C1 실제 위치 검사: 후보가 모두 정해진 위치 안(이 서버에서는 지우지 않음)");
            }
            finally
            {
                try { var j = Path.Combine(temp, "link"); if (Directory.Exists(j)) Directory.Delete(j); } catch { }
                try { foreach (var f in Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : new string[0]) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>0.7.1 규칙: 브라우저는 캐시 폴더만, 프로그램 캐시는 이름 표의 캐시 폴더만.</summary>
        internal static void V071RuleTests(Action<string> ok)
        {
            var sensitive = new[] { "Cookies", "History", "Login Data", "Web Data", "Local Storage", "Session Storage", "IndexedDB", "Network", "Bookmarks", "Preferences", "Extensions", "Sessions" };
            Check(!Cleaner.ChromiumProfileCaches.Concat(Cleaner.ChromiumRootCaches).Any(x => sensitive.Contains(x, StringComparer.OrdinalIgnoreCase)), "브라우저 정리 대상에 로그인·기록·쿠키 폴더가 없음");
            Check(Cleaner.ChromiumProfileCaches.All(x => System.Text.RegularExpressions.Regex.IsMatch(x, "Cache$")), "브라우저 정리 대상은 모두 …Cache 폴더");
            Check(Cleaner.AppCaches.All(x => System.Text.RegularExpressions.Regex.IsMatch(x.Item2, @"(?i)\\(cache|code cache|gpucache|cacheddata|htmlcache|webcache(_\d+)?)$")), "프로그램 캐시 이름 표는 캐시 폴더만");
            Check(Cleaner.AppCaches.All(x => x.Item3.Length > 0), "프로그램 캐시마다 실행 중 확인할 프로세스가 있음");
            var cats = Cleaner.Categories();
            Check(cats.First(c => c.Id == "browser").DefaultOn && !cats.First(c => c.Id == "shader").DefaultOn && cats.First(c => c.Id == "wu").Admin, "브라우저 기본 체크, 셰이더 기본 해제(게임 첫 실행 끊김), 업데이트는 관리자");
            ok("C2 캐시 규칙: 브라우저는 캐시 폴더만(로그인·기록·쿠키 제외), 프로그램 캐시는 이름 표의 캐시 폴더만, 실행 중 확인 대상 있음");
        }

        /// <summary>0.7.1 Windows: 가짜 브라우저 프로세스가 켜져 있으면 건너뛰고, 꺼지면 캐시만 정리.</summary>
        internal static void V071CacheTests(Action<string> ok, StringBuilder log)
        {
            string root = Path.Combine(Local, "Zq9CacheProbe"), prof = Path.Combine(root, "User Data", "Default"), cache = Path.Combine(prof, "Cache"), cookies = Path.Combine(prof, "Cookies");
            string exe = Path.Combine(root, "Zq9FakeBrowser.exe"); Process p = null;
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.CreateDirectory(Path.Combine(cache, "Cache_Data"));
                File.WriteAllText(Path.Combine(cache, "Cache_Data", "data_1"), new string('c', 2000)); File.WriteAllText(Path.Combine(cache, "index"), "i"); File.WriteAllText(cookies, "login");
                File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), exe);
                Func<CleanCat> make = () => { var c = new CleanCat { Id = "browser", Title = "시험 브라우저", Generic = true }; c.Roots.Add(Engine.Canon(cache)); c.Busy[Engine.Canon(cache)] = new[] { "Zq9FakeBrowser" }; c.RootName[Engine.Canon(cache)] = "Zq9 브라우저"; return c; };
                p = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
                Thread.Sleep(500);
                var c1 = make(); Cleaner.Scan(c1, new List<App>(), CancellationToken.None, DateTime.Now);
                Check(c1.Files.Count == 0 && c1.Skips.Any(x => x.Contains("Zq9 브라우저 실행 중")), "브라우저가 켜져 있으면 검사에서 건너뜀: " + string.Join(",", c1.Skips));
                p.Kill(); p.WaitForExit(); p.Dispose(); p = null; Thread.Sleep(300);
                var c2 = make(); Cleaner.Scan(c2, new List<App>(), CancellationToken.None, DateTime.Now);
                Check(c2.Files.Count == 2 && c2.Bytes == 2001, "꺼지면 캐시 파일만 후보: " + c2.Files.Count + "개 " + c2.Bytes);
                p = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }); Thread.Sleep(500);
                var r1 = Cleaner.Clean(new[] { c2 }, CancellationToken.None, new Progress<string>(_ => { }), DateTime.Now);
                Check(r1.Done == 0 && r1.Skipped == 2 && r1.Notes.Any(x => x.Contains("실행 중")) && File.Exists(Path.Combine(cache, "index")), "검사 뒤 브라우저를 켜면 정리 직전 확인에서 건너뜀");
                p.Kill(); p.WaitForExit(); p.Dispose(); p = null; Thread.Sleep(300);
                var r2 = Cleaner.Clean(new[] { c2 }, CancellationToken.None, new Progress<string>(_ => { }), DateTime.Now);
                Check(r2.Done == 2 && !File.Exists(Path.Combine(cache, "index")) && Directory.Exists(cache) && File.Exists(cookies), "꺼진 뒤 정리: 캐시만 지우고 캐시 폴더·쿠키 파일은 남김");
                var sh = new CleanCat { Id = "shader", Title = "시험 셰이더", Generic = true, MinAgeMinutes = 60 }; sh.Roots.Add(Engine.Canon(root)); sh.Busy[Engine.Canon(root)] = new string[0];
                string fresh = Path.Combine(root, "fresh.bin"), old = Path.Combine(root, "old.bin"); File.WriteAllText(fresh, "f"); File.WriteAllText(old, "o"); AgeC(old, 1);
                Cleaner.Scan(sh, new List<App>(), CancellationToken.None, DateTime.Now);
                Check(sh.Files.Any(f => f.Path.EndsWith("old.bin")) && !sh.Files.Any(f => f.Path.EndsWith("fresh.bin")), "나이 조건(60분) 지킴");
                log.AppendLine("INFO Windows 업데이트 작업 중 여부(이 서버): " + Cleaner.UpdateBusy());
                ok("C2 캐시: 프로그램이 켜져 있으면 검사·정리 모두 건너뜀, 꺼지면 캐시 폴더 안만 정리(쿠키 등 옆 파일 보존), 나이 조건");
            }
            finally
            {
                try { if (p != null) { p.Kill(); p.WaitForExit(); } } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        sealed class Result { public int Done, Skipped, Recycled; }
        static Result ToResult(Cleaner.Result r) { return new Result { Done = r.Done, Skipped = r.Skipped, Recycled = r.Recycled }; }
    }
}
