using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>0.6.2 시험: I5 아이콘, U2 마지막 실행, U4 제거 중 생긴 흔적, U5 판단 카드, U1 일괄 정밀 제거, B1 정확도 시험.</summary>
    static partial class SelfTest
    {
        /// <summary>경로가 필요 없는 규칙 시험(리눅스 개발 환경에서도 실행).</summary>
        internal static void V062RuleTests(Action<string> ok)
        {
            // I5
            Check(AppIcons.Px(1f) == 16 && AppIcons.Px(1.25f) == 20 && AppIcons.Px(1.5f) == 24 && AppIcons.Px(2f) == 32, "아이콘 크기(배율별)");
            Check(AppIcons.PackedGuid("{23170F69-40C1-2702-1900-000001000000}") == "96F071321C0420729100000010000000", "MSI 압축 GUID: " + AppIcons.PackedGuid("{23170F69-40C1-2702-1900-000001000000}"));
            Check(AppIcons.PackedGuid("notaguid") == "", "MSI 압축 GUID(형식 오류)");
            ok("I5 아이콘 규칙: 배율별 크기 16·20·24·32, MSI 제품 코드 → Installer 키 이름");

            // U4
            foreach (var n in new[] { "is-AB12C.tmp", "_iu14D2N.tmp", "~nsuA.tmp", "~nsu.tmp", "nsa1B2c.tmp" }) Check(UninstallTrace.KnownTemp.IsMatch(n), "제거 프로그램 임시 폴더 이름: " + n);
            foreach (var n in new[] { "chrome_drag123", "{0A1B2C3D-0000-0000-0000-000000000000}", "is-AB12.tmp", "notes.tmp", "Low" }) Check(!UninstallTrace.KnownTemp.IsMatch(n), "제거 프로그램 임시 폴더로 잘못 봄: " + n);
            ok("U4 제거 프로그램 임시 폴더 이름(Inno·NSIS) 5종 인식, 다른 이름 5종 제외");

            // U5
            var now = new DateTime(2026, 12, 20);
            var none = new List<string>();
            Func<App, Advice> make = a => Advisor.Make(a, new List<App>(), now, none, "없음", "", none);
            Func<App, Advice> makeWith = a => Advisor.Make(a, new List<App> { new App { Name = "Python 3.12.1 (64-bit)" } }, now, none, "없음", "", none);
            var vc = make(new App { Name = "Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211", Publisher = "Microsoft Corporation", Protected = true });
            Check(vc.Level == AdviceLevel.Keep && vc.Headline.Contains("재배포"), "VC++ → 그대로 두기 권장");
            Check(make(new App { Name = "Microsoft XNA Framework Redistributable 4.0", Publisher = "Microsoft Corporation" }).Level == AdviceLevel.Keep, "XNA → 그대로 두기 권장");
            Check(make(new App { Name = "Microsoft Windows Application Compatibility Fix Database", Publisher = "Microsoft Corporation" }).Level == AdviceLevel.Keep, "호환성 구성요소 → 그대로 두기 권장");
            Check(make(new App { Name = "Microsoft Windows Desktop Runtime - 8.0.11 (x64)", Publisher = "Microsoft Corporation" }).Level == AdviceLevel.Keep, ".NET Desktop Runtime → 그대로 두기 권장");
            var fake = make(new App { Name = "Microsoft Visual C++ 2015 Redistributable", Publisher = "Free Tools Ltd" });
            Check(fake.Reasons.Any(r => r.StartsWith("주의") && r.Contains("게시자")), "Microsoft 이름인데 게시자가 다르면 주의");
            Check(make(new App { Name = "AMD Chipset Software", Publisher = "Advanced Micro Devices, Inc." }).Level == AdviceLevel.Never, "칩셋 드라이버 → 지우면 안 됨");
            Check(make(new App { Name = "Driver Booster 12", Publisher = "IObit" }).Level == AdviceLevel.IfUnused, "드라이버 업데이트 프로그램은 드라이버로 보지 않음");
            Check(make(new App { Name = "Python Launcher", Publisher = "Python Software Foundation" }).Level == AdviceLevel.IfUnused, "Python 없으면 Launcher는 안 쓰면 지워도 됨");
            Check(makeWith(new App { Name = "Python Launcher", Publisher = "Python Software Foundation" }).Level == AdviceLevel.Keep, "Python 있으면 Launcher 유지");
            Check(make(new App { Name = "Java 8 Update 431 (64-bit)", Publisher = "Oracle Corporation" }).Level == AdviceLevel.IfUnused, "Java → 안 쓰면 지워도 됨");
            Check(make(new App { Name = "Some Core Thing", Protected = true }).Level == AdviceLevel.Never, "보호 항목 → 지우면 안 됨");
            Check(make(new App { Name = "Old Tool", Publisher = "Nobody", Orphan = true }).Level == AdviceLevel.Remove, "삭제 의심(파일 없음) → 지워도 됨");
            Check(make(new App { Name = "Sub Part", Publisher = "X", Hidden = true }).Level == AdviceLevel.Keep, "하위 구성요소 → 유지");
            Check(make(new App { Name = "Mystery" }).Level == AdviceLevel.Unknown, "정보 없음 → 판단 근거 부족");
            var old = make(new App { Name = "IrfanView 4.76 (64-bit)", Publisher = "Irfan Skiljan", LastRun = now.AddDays(-200), LastRunSource = "실행 기록" });
            Check(old.Level == AdviceLevel.IfUnused && old.Reasons.Any(r => r.Contains("200일 전")), "오래 안 쓴 프로그램 이유");
            var recent = make(new App { Name = "Brave", Publisher = "Brave Software Inc", LastRun = now.AddDays(-2), LastRunSource = "실행 기록" });
            Check(recent.Reasons.Any(r => r.Contains("최근 2일 전")), "최근 사용 이유");
            Check(recent.Reasons.Any(r => r.Contains("서명이 없음")), "서명 없음 안내");
            var signed = Advisor.Make(new App { Name = "Brave", Publisher = "Brave Software Inc" }, new List<App>(), now, none, "유효", "Brave Software, Inc.", none);
            Check(signed.Facts.Any(f => f.Key == "디지털 서명" && f.Value.StartsWith("유효")) && !signed.Reasons.Any(r => r.Contains("서명한 회사")), "서명 유효·회사 이름 같음");
            Check(Advisor.SameCompany("Microsoft Corporation", "Microsoft Corp.") && !Advisor.SameCompany("Valve", "Microsoft Corporation"), "회사 이름 비교");
            foreach (var l in new[] { AdviceLevel.Remove, AdviceLevel.IfUnused, AdviceLevel.Keep, AdviceLevel.Never, AdviceLevel.Unknown }) Check(Advice.LevelText(l).Length > 0, "결론 문구");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var withHome = make(new App { Name = "Zq9 Prompt Probe", Publisher = "P", Location = home + Path.DirectorySeparatorChar + "AppData" + Path.DirectorySeparatorChar + "Probe" });
            var prompt = Advisor.Prompt(withHome);
            Check(prompt.Contains("Zq9 Prompt Probe") && prompt.Contains("결론") && (home.Length < 4 || (!prompt.Contains(home) && prompt.Contains("%USERPROFILE%"))), "AI 질문: 이름 포함, 사용자 폴더 숨김");
            ok("U5 판단 카드 규칙 22항목(공용 구성요소·보호·삭제 의심·하위·근거 부족·마지막 실행·서명·AI 질문의 사용자 폴더 숨김)");
        }

        /// <summary>Windows에서만: 실제 파일·레지스트리로 아이콘·실행 기록·서명·제거 중 흔적 확인.</summary>
        internal static void V062FixtureTests(Action<string> ok, StringBuilder log, List<App> apps)
        {
            string dir = Path.Combine(Local, "Zq9IconProbe"); string packed = AppIcons.PackedGuid("{C0FAC0DE-1111-4000-8000-0000000000AA}");
            string uaKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{C0FAC0DE-0000-4000-8000-0000000062AA}\Count";
            try
            {
                // I5 ─ 아이콘 찾는 순서
                Directory.CreateDirectory(dir);
                string shell32 = Path.Combine(Engine.Sys, "shell32.dll");
                var b16 = AppIcons.Extract(shell32, 4, 16); var b24 = AppIcons.Extract(shell32, 4, 24);
                Check(b16 != null && b16.Width == 16 && b24 != null && b24.Width == 24, "아이콘 번호·크기대로 꺼내기");
                b16.Dispose(); b24.Dispose();
                var def = AppIcons.Default(20); Check(def != null && def.Width == 20, "기본 아이콘"); def.Dispose();
                string f; int i;
                var withIndex = new App { Name = "Zq9 Icon Index", Icon = "\"" + shell32 + "\",4" };
                Check(AppIcons.Source(withIndex, out f, out i) == "DisplayIcon" && i == 4, "DisplayIcon 번호 해석");
                var negative = new App { Name = "Zq9 Icon Neg", Icon = shell32 + ",-16769" };
                Check(AppIcons.ParseSpec(negative.Icon, out f, out i) && i == -16769, "음수(리소스 번호) 해석");
                string ico = Path.Combine(dir, "product.ico");
                using (var fs = File.Create(ico)) SystemIcons.Information.Save(fs);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(@"Software\Microsoft\Installer\Products\" + packed)) k.SetValue("ProductIcon", ico);
                var msi = new App { Name = "Zq9 Msi Probe", Msi = true, Key = Engine.Uninstall + @"\{C0FAC0DE-1111-4000-8000-0000000000AA}", Command = "MsiExec.exe /X{C0FAC0DE-1111-4000-8000-0000000000AA}" };
                Check(AppIcons.Source(msi, out f, out i) == "MSI 제품 아이콘" && string.Equals(f, Engine.Canon(ico), StringComparison.OrdinalIgnoreCase), "MSI 제품 아이콘: " + AppIcons.Source(msi, out f, out i) + " " + f);
                var mb = AppIcons.For(msi, 24); Check(mb != null && mb.Width == 24, "MSI 제품 아이콘 그림"); mb.Dispose();
                File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), Path.Combine(dir, "unins000.exe"), true);
                File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), Path.Combine(dir, "Zq9IconProbe.exe"), true);
                var folder = new App { Name = "Zq9IconProbe 1.0", Location = Engine.Canon(dir), Command = Path.Combine(dir, "unins000.exe") };
                Check(AppIcons.Source(folder, out f, out i) == "설치 폴더 실행 파일" && f.EndsWith("Zq9IconProbe.exe", StringComparison.OrdinalIgnoreCase), "설치 폴더 대표 실행 파일(제거기 제외): " + f);
                var nothing = new App { Name = "Zq9 Nothing", Command = "MsiExec.exe /X{00000000-0000-0000-0000-000000000000}" };
                Check(AppIcons.Source(nothing, out f, out i) == "기본 아이콘" && AppIcons.For(nothing, 16) == null, "못 찾으면 기본 아이콘(빈칸 대신)");
                var counts = new Dictionary<string, int>(); int got = 0;
                foreach (var a in apps) { var s = AppIcons.Source(a, out f, out i); int c; counts.TryGetValue(s, out c); counts[s] = c + 1; using (var bmp = AppIcons.For(a, 16)) if (bmp != null) got++; }
                log.AppendLine("INFO 이 서버의 설치 프로그램 " + apps.Count + "개 아이콘: " + string.Join(", ", counts.Select(kv => kv.Key + " " + kv.Value)) + " / 그림 " + got + "개, 나머지는 기본 아이콘(빈칸 0개)");
                ok("I5 아이콘: 번호·크기, MSI 제품 아이콘, 설치 폴더 실행 파일, 기본 아이콘(빈칸 없음)");

                // U2 ─ 실행 기록(UserAssist)
                string exe = Path.Combine(dir, "Zq9IconProbe.exe"), un = Path.Combine(dir, "unins000.exe");
                var when = new DateTime(2026, 3, 4, 5, 6, 7);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(uaKey))
                {
                    var data = new byte[72]; BitConverter.GetBytes(when.ToFileTime()).CopyTo(data, 60); k.SetValue(Orphans.Rot13(exe), data, RegistryValueKind.Binary);
                    var later = new byte[72]; BitConverter.GetBytes(when.AddDays(100).ToFileTime()).CopyTo(later, 60); k.SetValue(Orphans.Rot13(un), later, RegistryValueKind.Binary);
                }
                var ix = LastRun.Build(); string why;
                var last = LastRun.For(folder, ix, out why);
                Check(Math.Abs((last - when).TotalSeconds) < 2 && why == "실행 기록", "마지막 실행(제거 프로그램 실행은 빼고): " + last + " " + why);
                Check(LastRun.For(new App { Name = "Zq9 None", Location = Engine.Canon(Path.Combine(Local, "Zq9NoSuchDir")) }, ix, out why) == DateTime.MinValue, "기록 없으면 빈칸");
                Check(LastRun.ExpandKnownFolder(@"{6D809377-6AF0-444B-8957-A3773F02200E}\X\a.exe").StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)), "알려진 폴더 번호 풀기");
                log.AppendLine("INFO 실행 기록: 경로 " + ix.ByPath.Count + "개, 프리페치 " + ix.ByName.Count + "개");
                ok("U2 마지막 실행: 실행 기록 날짜, 제거 프로그램 실행은 사용으로 안 봄, 기록 없으면 빈칸");

                // U5 ─ 디지털 서명
                string signer;
                Check(Advisor.Signature(exe, out signer) != "유효", "서명 없는 복사본을 유효로 봄");
                string dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
                if (File.Exists(dotnet)) { var st = Advisor.Signature(dotnet, out signer); Check(st == "유효" && signer.Length > 0, "서명 확인(dotnet.exe): " + st + " " + signer); log.AppendLine("INFO 서명 확인 dotnet.exe: " + st + " — " + signer); }
                else log.AppendLine("INFO dotnet.exe 없음 — 서명 유효 시험 생략");
                ok("(진행) U5 판단 카드 만들기");
                var card = Advisor.Make(folder, apps, DateTime.Now);
                Check(card.Facts.Any(x => x.Key == "디지털 서명") && card.Facts.Any(x => x.Key == "마지막 실행"), "판단 카드 근거");
                ok("U5 판단 카드: 디지털 서명 확인(서명 없음·Microsoft 서명), 근거 표시");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) { b.DeleteSubKeyTree(@"Software\Microsoft\Installer\Products\" + packed, false); b.DeleteSubKeyTree(Path.GetDirectoryName(uaKey), false); } } catch { }
            }
        }

        /// <summary>U4: 실제 하위 프로세스 기록 + 임시 폴더 새 항목 → 판정 → 정리.</summary>
        internal static void V062TraceTests(Action<string> ok, StringBuilder log)
        {
            string temp = UninstallTrace.TempDir(), tag = Guid.NewGuid().ToString("N").Substring(0, 6);
            string before = Path.Combine(temp, "is-ZQ" + tag.Substring(0, 3) + ".tmp"), pattern = Path.Combine(temp, "is-Z" + tag.Substring(0, 4) + ".tmp");
            string run = Path.Combine(temp, "cu-trace-run-" + tag), weak = Path.Combine(temp, "cu-trace-exe-" + tag), plain = Path.Combine(temp, "cu-trace-plain-" + tag);
            var made = new[] { before, pattern, run, weak, plain };
            try
            {
                Directory.CreateDirectory(before);
                var trace = UninstallTrace.Begin();
                Thread.Sleep(50);
                Directory.CreateDirectory(pattern); File.WriteAllText(Path.Combine(pattern, "_unins.tmp"), "x");
                Directory.CreateDirectory(run); string ping = Path.Combine(run, "Un_A.exe"); File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), ping);
                Directory.CreateDirectory(weak); File.WriteAllText(Path.Combine(weak, "helper.dll"), "x");
                Directory.CreateDirectory(plain); File.WriteAllText(Path.Combine(plain, "notes.txt"), "x");
                ok("(진행) U4 하위 프로세스 실행");
                Engine.Tracing = trace;
                int code;
                try { code = Engine.RunTracked(new ProcessStartInfo(ping, "-n 3 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }, new App { Name = "Zq9 Trace Probe" }); }
                finally { Engine.Tracing = null; }
                trace.Finish();
                Check(code == 0, "시험 프로세스 종료 코드");
                Check(trace.Images.Contains(Engine.Canon(ping)), "제거 중 하위 프로세스 위치 기록: " + string.Join(", ", trace.Images));
                Func<string, string> ev = p => trace.Found.Where(x => string.Equals(x.Item1, Engine.Canon(p), StringComparison.OrdinalIgnoreCase)).Select(x => x.Item3).FirstOrDefault();
                Check(ev(run) == "실행" && ev(pattern) == "이름" && ev(weak) == "실행 파일", "새 항목 근거: " + ev(run) + "/" + ev(pattern) + "/" + ev(weak));
                Check(ev(before) == null && ev(plain) == null, "제거 전부터 있던 것·실행 파일 없는 새 폴더는 넣지 않음");

                ok("(진행) U4 흔적 검사");
                var owner = new App { Name = "Zq9 Trace Probe", Publisher = "Zq9" };
                var rep = Engine.Scan(owner, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false, trace.Hits(owner));
                Func<string, Hit> hit = p => rep.Hits.FirstOrDefault(h => string.Equals(h.Path, Engine.Canon(p), StringComparison.OrdinalIgnoreCase));
                foreach (var p in new[] { run, pattern, weak }) { var h = hit(p); log.AppendLine("     제거 중 생성 후보: " + (h == null ? "없음 " + p : h.Verdict + " | " + h.Path + " | " + h.Why)); }
                Check(hit(run) != null && hit(run).Verdict == Verdict.Safe && hit(pattern).Verdict == Verdict.Safe && hit(weak).Verdict == Verdict.Confirm, "제거 중 생성 판정(실행·이름 → 안전, 실행 파일만 → 확인 필요)");
                Check(Orphans.ForHit(hit(run)) == Tier.Recommend && Orphans.ForHit(hit(weak)) == Tier.Judge, "제거 중 생성 → 정리 추천(근거 약하면 직접 판단)");
                string why;
                var ctx = Engine.Ctx.Build(owner, new List<App>());
                Check(Engine.Judge(new Hit { Kind = "폴더", Path = Engine.Canon(Path.Combine(run)), Reason = UninstallTrace.Reason, Owner = owner, Target = DateTime.Now.AddHours(1).Ticks + "|실행" }, ctx, out why) == Verdict.Blocked && why.Contains("제거 시작 전"), "제거 시작 전에 있던 것 차단: " + why);
                string deep = Path.Combine(run, "inner"); Directory.CreateDirectory(deep);
                Check(Engine.Judge(new Hit { Kind = "폴더", Path = Engine.Canon(deep), Reason = UninstallTrace.Reason, Owner = owner, Target = trace.Since.Ticks + "|실행" }, ctx, out why) == Verdict.Blocked, "임시 폴더 바로 아래가 아니면 차단: " + why);
                var mineOnly = new[] { run, pattern, weak }.Select(Engine.Canon).ToList();
                var chosen = rep.Hits.Where(h => h.Reason == UninstallTrace.Reason && h.Allowed && mineOnly.Any(m => string.Equals(m, h.Path, StringComparison.OrdinalIgnoreCase))).ToList();
                var result = Engine.Cleanup(chosen, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + result.Replace("\r\n", "\r\n     "));
                Check(result.StartsWith("정리 성공 " + chosen.Count + "개 / 실패 0개") && !Directory.Exists(run) && !Directory.Exists(pattern), "제거 중 생성 항목 정리(백업)");
                ok("U4 제거 중 생긴 흔적: 하위 프로세스 실행 위치·Inno/NSIS 이름 → 안전, 실행 파일만 → 확인 필요, 제거 전 항목·깊은 경로 차단, 백업 정리");
            }
            finally { Engine.Tracing = null; foreach (var d in made) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }
        }

        // ───────────────────────── B1 정확도 시험 ─────────────────────────
        const string BV = "Zq9Bench";

        /// <summary>
        /// B1: 흔한 설치 방식 5가지를 흉내 낸 가짜 프로그램을 설치 등록 → "제거 프로그램이 남기는 흔적"만 남기고 지움 → U1 일괄 정밀 제거와 같은 검사(ScanMany) →
        /// 찾은 흔적 수(목표: 전부)와 잘못 고를 수 있게 된 것(목표: 0개)을 셉니다. 실제 설치 프로그램을 내려받지 않으므로 결과는 "흉내 설치 기준"입니다.
        /// </summary>
        internal static void BenchTests(Action<string> ok, StringBuilder log)
        {
            bool admin = IsAdmin();
            string roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), progs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), temp = UninstallTrace.TempDir();
            string tag = Guid.NewGuid().ToString("N").Substring(0, 4);
            var cleanupDirs = new List<string>(); var cleanupKeys = new List<Tuple<RegistryHive, string>>(); var cleanupFiles = new List<string>();
            Func<string, string> mk = d => { Directory.CreateDirectory(d); cleanupDirs.Add(d); return d; };
            Action<string, string> put = (p, text) => { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, text); };
            Action<RegistryHive, string> key = (h, k) => { using (var b = Engine.Base(h, RegistryView.Registry64)) using (var x = b.CreateSubKey(k)) x.SetValue("Bench", "1"); cleanupKeys.Add(Tuple.Create(h, k)); };
            Action<string, string, string, string> register = (id, name, publisher, loc) =>
            {
                string k = Engine.Uninstall + @"\" + id;
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var x = b.CreateSubKey(k))
                { x.SetValue("DisplayName", name); x.SetValue("Publisher", publisher); x.SetValue("InstallLocation", loc); x.SetValue("DisplayIcon", Path.Combine(loc, "app.exe")); x.SetValue("UninstallString", "\"" + Path.Combine(loc, "unins000.exe") + "\""); }
                cleanupKeys.Add(Tuple.Create(RegistryHive.CurrentUser, k));
            };
            var expected = new List<Tuple<string, string, Tier?>>(); // 종류, 경로, 기대 추천 단계(없으면 확인 안 함)
            var decoys = new List<string>();
            try
            {
                // 1) Inno 방식 사용자 설치(Local\Programs) + Roaming 제작사\제품 설정 + HKCU 키 + 바탕 화면 바로가기
                string n1 = BV + "1 Quillnote", l1 = mk(Path.Combine(Local, "Programs", n1));
                put(Path.Combine(l1, "app.exe"), "x"); put(Path.Combine(l1, "unins000.exe"), "x"); put(Path.Combine(l1, "logs", "app.log"), "l"); put(Path.Combine(l1, "config.json"), "{}");
                string r1 = Path.Combine(mk(Path.Combine(roam, BV + "1")), "Quillnote"); put(Path.Combine(r1, "settings.json"), "{}");
                key(RegistryHive.CurrentUser, @"SOFTWARE\" + BV + @"1\Quillnote");
                string lnk1 = Path.Combine(desk, n1 + ".lnk"); MakeShortcut(lnk1, Path.Combine(l1, "app.exe")); cleanupFiles.Add(lnk1);
                register(BV + "1Quillnote_is1", n1, BV + "1 Inc.", Engine.Canon(l1));
                // 같은 제작사의 설치된 다른 프로그램(지우면 안 됨)
                string draw = Path.Combine(roam, BV + "1", "Draw"); put(Path.Combine(draw, "draw.ini"), "x"); key(RegistryHive.CurrentUser, @"SOFTWARE\" + BV + @"1\Draw");
                register(BV + "1Draw", BV + "1 Draw", BV + "1 Inc.", Engine.Canon(draw));
                decoys.Add(Engine.Canon(draw)); decoys.Add(@"SOFTWARE\" + BV + @"1\Draw");
                string mine = Path.Combine(mk(Path.Combine(docs, n1)), "my notes.docx"); put(mine, "d"); decoys.Add(Engine.Canon(Path.GetDirectoryName(mine)));
                string guide = Path.Combine(mk(Path.Combine(progs, BV + "1")), "Quillnote.lnk"); MakeShortcut(guide, Path.Combine(Engine.Sys, "notepad.exe")); decoys.Add(Engine.Canon(guide));
                expected.Add(Tuple.Create("폴더", Engine.Canon(l1), (Tier?)Tier.Recommend));
                expected.Add(Tuple.Create("폴더", Engine.Canon(r1), (Tier?)null));
                expected.Add(Tuple.Create("레지스트리", @"SOFTWARE\" + BV + @"1\Quillnote", (Tier?)null));
                expected.Add(Tuple.Create("바로가기", Engine.Canon(lnk1), (Tier?)Tier.Recommend));

                // 2) NSIS 방식(관리자: Program Files\제작사\제품) + ProgramData 전체 이름 + HKLM 키 + 시작 메뉴 폴더
                string n2 = BV + "2 Tunebox", l2 = admin ? Path.Combine(pf, BV + "2", "Tunebox") : Path.Combine(Local, "Programs", n2);
                mk(admin ? Path.Combine(pf, BV + "2") : l2); put(Path.Combine(l2, "app.exe"), "x"); put(Path.Combine(l2, "unins000.exe"), "x"); put(Path.Combine(l2, "plugins", "readme.txt"), "r");
                string p2 = mk(Path.Combine(pd, n2)); put(Path.Combine(p2, "license.dat"), "x");
                string sm2 = mk(Path.Combine(progs, n2)), lnk2 = Path.Combine(sm2, n2 + ".lnk"); MakeShortcut(lnk2, Path.Combine(l2, "app.exe"));
                if (admin) key(RegistryHive.LocalMachine, @"SOFTWARE\" + BV + @"2\Tunebox");
                register(BV + "2Tunebox", n2, BV + "2 LLC", Engine.Canon(l2));
                expected.Add(Tuple.Create("폴더", Engine.Canon(l2), (Tier?)Tier.Recommend));
                expected.Add(Tuple.Create("폴더", Engine.Canon(p2), (Tier?)Tier.Recommend));
                expected.Add(Tuple.Create("바로가기", Engine.Canon(lnk2), (Tier?)Tier.Recommend));
                if (admin) expected.Add(Tuple.Create("레지스트리", @"SOFTWARE\" + BV + @"2\Tunebox", (Tier?)null));

                // 3) 제거 프로그램이 임시 폴더에 자기 복사본을 남기는 방식(U4) + Local 전체 이름 캐시
                string n3 = BV + "3 Synkro", l3 = mk(Path.Combine(Local, "Programs", n3)); put(Path.Combine(l3, "app.exe"), "x"); put(Path.Combine(l3, "unins000.exe"), "x");
                string c3 = mk(Path.Combine(Local, n3)); put(Path.Combine(c3, "cache", "blob.bin"), "c");
                register(BV + "3Synkro", n3, BV + "3", Engine.Canon(l3));
                expected.Add(Tuple.Create("폴더", Engine.Canon(c3), (Tier?)null));

                // 4) 게임: 저장 파일(유지 권장이어야 함)
                string n4 = BV + "4 Questa", l4 = mk(Path.Combine(Local, "Programs", n4)); put(Path.Combine(l4, "app.exe"), "x");
                string s4 = mk(Path.Combine(Local, n4)); put(Path.Combine(s4, "Saved", "SaveGames", "slot1.sav"), "s");
                register(BV + "4Questa", n4, BV + "4", Engine.Canon(l4));
                expected.Add(Tuple.Create("폴더", Engine.Canon(s4), (Tier?)Tier.Keep));

                // 5) Electron 방식: Roaming\제품명(제작사 없음)
                string n5 = BV + "5 Studiox", l5 = mk(Path.Combine(Local, "Programs", n5)); put(Path.Combine(l5, "app.exe"), "x");
                string r5 = mk(Path.Combine(roam, n5)); put(Path.Combine(r5, "Preferences"), "{}");
                register(BV + "5Studiox", n5, BV + "5 Inc", Engine.Canon(l5));
                expected.Add(Tuple.Create("폴더", Engine.Canon(r5), (Tier?)null));

                ok("(진행) B1 흉내 설치 완료");
                var before = Engine.Desktop(CancellationToken.None);
                Func<string, App> appOf = n => before.First(a => a.Name == n);
                var targets = new[] { n1, n2, n3, n4, n5 }.Select(appOf).ToList();

                // "제거": 제거 프로그램이 지우는 것(실행 파일·설치 등록)만 지우고 흔적은 남김. 3번은 임시 폴더 복사본을 남김.
                var done = new List<Tuple<App, UninstallTrace>>();
                foreach (var a in targets)
                {
                    foreach (var exe in new[] { "app.exe", "unins000.exe" }) try { File.Delete(Path.Combine(a.Location, exe)); } catch { }
                    using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(a.Key, false);
                    UninstallTrace trace = null;
                    if (a.Name == n3)
                    {
                        trace = UninstallTrace.Begin(); Thread.Sleep(50);
                        string copy = mk(Path.Combine(temp, "is-B" + tag + ".tmp")); put(Path.Combine(copy, "_unins.tmp"), "x");
                        expected.Add(Tuple.Create("폴더", Engine.Canon(copy), (Tier?)Tier.Recommend));
                        string runDir = mk(Path.Combine(temp, "cu-bench-" + tag)); string un = Path.Combine(runDir, "Au_.exe"); File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), un);
                        Engine.Tracing = trace;
                        try { Engine.RunTracked(new ProcessStartInfo(un, "-n 2 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }, a); } finally { Engine.Tracing = null; }
                        trace.Finish();
                        expected.Add(Tuple.Create("폴더", Engine.Canon(runDir), (Tier?)Tier.Recommend));
                        string old = Path.Combine(temp, "is-OLD" + tag.Substring(0, 2) + ".tmp"); // 제거 전부터 있던 것처럼: Before에 넣음
                        mk(old); trace.Before.Add(Path.GetFileName(old)); trace.Finish(); decoys.Add(Engine.Canon(old));
                    }
                    done.Add(Tuple.Create(a, trace));
                }

                ok("(진행) B1 흉내 제거 완료");
                var rep = MainForm.ScanMany(done, CancellationToken.None, new Progress<string>(_ => { }));
                ok("(진행) B1 검사 완료");
                var tiers = Orphans.TiersFor(rep);
                foreach (var h in rep.Hits) log.AppendLine("     B1 후보: " + h.Verdict + " | " + (tiers.ContainsKey(h) ? Tiers.Label(tiers[h]) : "") + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                Func<string, string, Hit> find = (k, p) => rep.Hits.FirstOrDefault(h => h.Kind == k && string.Equals(h.Path, p, StringComparison.OrdinalIgnoreCase) && h.Allowed);
                var missed = expected.Where(e => find(e.Item1, e.Item2) == null).ToList();
                var wrongTier = expected.Where(e => e.Item3 != null && find(e.Item1, e.Item2) != null && tiers[find(e.Item1, e.Item2)] != e.Item3.Value).ToList();
                Func<Hit, bool> ours = h => h.Path.IndexOf(BV, StringComparison.OrdinalIgnoreCase) >= 0 || h.Path.IndexOf("cu-bench-", StringComparison.OrdinalIgnoreCase) >= 0 || h.Path.IndexOf("is-B" + tag, StringComparison.OrdinalIgnoreCase) >= 0;
                // 잘못 고를 수 있게 된 것: 지우면 안 되는 미끼가 선택 가능, 또는 시험과 무관한 항목이 "안전"·"정리 추천"(미리 체크·한 번에 선택 대상)
                var falsePos = rep.Hits.Where(h => h.Allowed && (decoys.Any(d => string.Equals(d, h.Path, StringComparison.OrdinalIgnoreCase) || Engine.Under(h.Path, d)) || (!ours(h) && (h.Verdict == Verdict.Safe || tiers[h] == Tier.Recommend)))).ToList();
                int unrelatedJudge = rep.Hits.Count(h => h.Allowed && !ours(h) && !falsePos.Contains(h));
                string summary = "B1 정확도(흉내 설치 5개, " + (admin ? "관리자" : "일반 사용자") + "): 남은 흔적 " + (expected.Count - missed.Count) + "/" + expected.Count + "개 찾음, 잘못 고를 수 있게 된 것 " + falsePos.Count + "개, 추천 단계 다름 " + wrongTier.Count + "개" + (unrelatedJudge > 0 ? ", 같은 시각 생긴 무관한 임시 항목 " + unrelatedJudge + "개는 직접 판단으로만 표시" : "");
                log.AppendLine("INFO " + summary);
                Check(missed.Count == 0, "못 찾은 흔적: " + string.Join(" / ", missed.Select(m => m.Item1 + " " + m.Item2)));
                Check(falsePos.Count == 0, "잘못 고를 수 있게 된 것: " + string.Join(" / ", falsePos.Select(h => h.Kind + " " + h.Path + " " + h.Why)));
                Check(wrongTier.Count == 0, "추천 단계 다름: " + string.Join(" / ", wrongTier.Select(m => m.Item2 + " 기대 " + m.Item3 + " 실제 " + tiers[find(m.Item1, m.Item2)])));

                // 정리: 유지 권장을 뺀 정리 가능 항목 → 재검사하면 정리 가능한 것은 유지 권장만 남아야 함
                var pick = rep.Hits.Where(h => h.Allowed && ours(h) && tiers[h] != Tier.Keep).ToList();
                var result = Engine.Cleanup(pick, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + result.Replace("\r\n", "\r\n     "));
                Check(result.StartsWith("정리 성공 " + pick.Count + "개 / 실패 0개"), "B1 정리 결과");
                var again = MainForm.ScanMany(done, CancellationToken.None, new Progress<string>(_ => { }));
                var left = again.Hits.Where(h => h.Allowed && ours(h)).ToList();
                Check(left.All(h => string.Equals(h.Path, Engine.Canon(s4), StringComparison.OrdinalIgnoreCase)), "정리 후 남은 정리 가능 항목(유지 권장 빼고): " + string.Join(" / ", left.Select(h => h.Path)));
                Check(Directory.Exists(draw) && File.Exists(mine) && File.Exists(guide), "지우면 안 되는 것(같은 제작사 설치 프로그램·문서·대상 있는 바로가기)이 남아 있음");
                ok(summary + ", 정리 후 남은 것은 유지 권장(게임 저장)뿐");
            }
            finally
            {
                Engine.Tracing = null;
                foreach (var f in cleanupFiles) try { File.Delete(f); } catch { }
                foreach (var d in cleanupDirs.OrderByDescending(x => x.Length)) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
                foreach (var d in new[] { Path.Combine(roam, BV + "1"), Path.Combine(pf, BV + "2") }) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
                foreach (var k in cleanupKeys) try { using (var b = Engine.Base(k.Item1, RegistryView.Registry64)) b.DeleteSubKeyTree(k.Item2, false); } catch { }
                foreach (var h in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine }) foreach (var v in new[] { "1", "2" }) try { using (var b = Engine.Base(h, RegistryView.Registry64)) b.DeleteSubKeyTree(@"SOFTWARE\" + BV + v, false); } catch { }
            }
        }
    }
}
