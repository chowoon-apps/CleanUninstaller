using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class SelfTest
    {
        // ───────────────────────── 1.1.0 ─────────────────────────

        /// <summary>1.1.0 규칙(Windows 없이도 도는 것): 기록 위치 허용 목록, 이름 기준 기록 판단, ⚠ 안내 문구.</summary>
        internal static void V110RuleTests(Action<string> ok)
        {
            Func<string, RegistryHive, string, string, bool> place = (kind, hive, key, value) => Engine.RecordPlaceOk(new Engine.Rec { Kind = kind, Hive = hive, Key = key, Value = value });
            Check(place(Engine.RecordValue, RegistryHive.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", @"C:\Games\X\x.exe"), "호환성 기록 값은 정리 위치");
            Check(place(Engine.RecordValue, RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count", "abc"), "UserAssist 값은 정리 위치");
            Check(place(Engine.RecordValue, RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.efu\OpenWithProgids", "Everything.FileList"), "파일 연결 기록 값은 정리 위치");
            Check(!place(Engine.RecordValue, RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "x"), "자동 실행 키는 기록 값으로 지울 수 없음");
            Check(!place(Engine.RecordValue, RegistryHive.LocalMachine, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", "x"), "HKLM의 같은 이름 키는 허용 안 함");
            Check(!place(Engine.RecordValue, RegistryHive.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", ""), "기본값은 지우지 않음");
            Check(place(Engine.RecordKey, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Tracing\OneCommander_RASAPI32", ""), "네트워크 추적 키는 정리 위치");
            Check(!place(Engine.RecordKey, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Tracing\OneCommander", ""), "추적 키 이름 모양이 아니면 안 됨");
            Check(!place(Engine.RecordKey, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Tracing", ""), "추적 키 전체는 안 됨");
            Check(!place(Engine.RecordKey, RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Tracing\X_RASAPI32", ""), "추적 키는 HKLM만");
            Check(place(Engine.RecordKey, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\x.exe", ""), "App Paths 키 하나는 정리 위치");
            Check(!place(Engine.RecordKey, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\x.exe\sub", ""), "App Paths 하위 키는 안 됨");
            Check(place(Engine.PathKind, RegistryHive.CurrentUser, "Environment", @"C:\Tools\Gone\bin") && !place(Engine.PathKind, RegistryHive.CurrentUser, "Volatile Environment", @"C:\x"), "PATH 항목 위치");

            Check(Engine.Aumid("OneCommander.V3") == "onecommander", "작업 표시줄 앱 ID → 이름");
            Check(Engine.Aumid("Microsoft.Windows.Explorer") == "", "Windows 앱 ID는 이름으로 쓰지 않음");
            var names = new HashSet<string> { "onecommander", "mountandbladeiibannerlord" };
            var none = new HashSet<string>();
            Check(Engine.RecordMatches(new Engine.Rec { Kind = Engine.RecordValue, Ref = "name:onecommander" }, new string[0], names, none), "이름 기준 기록: 지운 프로그램 이름이면 대상");
            Check(!Engine.RecordMatches(new Engine.Rec { Kind = Engine.RecordValue, Ref = "name:onecommander" }, new string[0], names, new HashSet<string> { "onecommander" }), "같은 이름 실행 파일이 살아 있으면 대상 아님");
            Check(Engine.RecordMatches(new Engine.Rec { Kind = Engine.RecordFile, Ref = "prefix:mountandbladeiibannerlord" }, new string[0], names, none), "29자로 잘린 프리페치 이름도 대상(Bannerlord)");
            Check(!Engine.RecordMatches(new Engine.Rec { Kind = Engine.RecordFile, Ref = "prefix:mount" }, new string[0], names, none), "너무 짧게 잘린 이름은 대상 아님");
            Check(!Engine.RecordMatches(new Engine.Rec { Kind = Engine.RecordValue, Ref = "name:notepad" }, new string[0], names, none), "다른 이름은 대상 아님");

            var lost = new List<Hit> { new Hit { Path = @"C:\Users\A\AppData\Roaming\Game\Saves", Loss = 2, LossText = "게임 저장(진행 기록)이 사라짐" }, new Hit { Path = @"C:\x", Loss = 1, LossText = "설정" } };
            var note = Engine.LossNote(lost);
            Check(note.Contains("⚠") && note.Contains("1개") && note.Contains("Saves") && !note.Contains(@"C:\x"), "정리 직전 안내는 되살리기 어려운 항목만: " + note);
            Check(Engine.LossNote(new[] { lost[1] }) == "", "다시 하면 되는 것만 있으면 안내 없음");
            Check(HelpText.Guide.Contains("⚠") && HelpText.Guide.Contains("폴더 없음"), "사용 방법에 ⚠·기록만 남은 프로그램 안내");
            ok("1.1.0 규칙: 기록 위치 허용 목록, 이름 기준 기록(살아 있는 실행 파일 보호·잘린 프리페치 이름), ⚠ 정리 직전 안내");
        }

        static void SetVal(RegistryHive h, string key, string name, object v, RegistryValueKind k)
        {
            using (var b = Engine.Base(h, RegistryView.Registry64)) using (var x = b.CreateSubKey(key)) x.SetValue(name, v, k);
        }
        static bool HasVal(RegistryHive h, string key, string name)
        {
            using (var b = Engine.Base(h, RegistryView.Registry64)) using (var x = b.OpenSubKey(key)) return x != null && x.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// B3 회귀 시험: 사용자 PC에서 Uninstalr가 찾은 남은 흔적(Call of Duty·Everything·Factorio·OneCommander·Bannerlord·Ready or Not)을 그대로 흉내 낸 뒤,
        /// [남은 흔적]의 "기록으로 찾은 지운 프로그램" → 묶음 검사 → 정리 → 재검사 0개 → 복원 → 옮긴 경우(기록만)까지 확인합니다.
        /// </summary>
        internal static void V110GhostTests(Action<string> ok, StringBuilder log, List<App> apps)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), T = tag.ToUpperInvariant();
            string games = @"C:\Zq9G" + tag, gname = "Zq9Ghost" + tag, ghost = Path.Combine(games, gname), exe = Path.Combine(ghost, @"Bin\x64\" + gname + ".exe");
            string liveDir = Path.Combine(games, "Live"), liveExe = Path.Combine(liveDir, "Zq9Live" + tag + ".exe"), deadLive = Path.Combine(ghost, "Zq9Live" + tag + ".exe");
            string fake = Path.Combine(Path.GetTempPath(), "Zq9Rec" + tag), pf = Path.Combine(fake, "Prefetch"), gr = Path.Combine(fake, "GameReport"), rc = Path.Combine(fake, "Recent");
            string ua = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{11111111-2222-3333-4444-5555" + tag.PadLeft(8, '0') + @"}\Count";
            const string store = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", layers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
            const string mui = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", launch = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppLaunch";
            const string typed = @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths", ufh = @"Software\Microsoft\Windows\CurrentVersion\UFH\SHC", wer = @"Software\Microsoft\Windows\Windows Error Reporting\RuntimeExceptionHelperModules";
            const string fw = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
            string ext = ".zq9" + tag, owp = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\OpenWithProgids";
            string appPath = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + gname + ".exe", tracing = @"SOFTWARE\Microsoft\Tracing\" + gname + "_RASAPI32";
            string verb = @"Software\Classes\Folder\shell\Zq9 검색" + tag, vendor = @"Software\Zq9Vendor" + tag, task = @"\Zq9Task" + tag;
            string oldPath;
            using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey("Environment")) oldPath = k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            int typedBefore;
            using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(typed)) typedBefore = k.GetValueNames().Count(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^url\d+$"));
            try
            {
                Directory.CreateDirectory(liveDir); File.WriteAllBytes(liveExe, new byte[] { 0x4D, 0x5A });
                foreach (var d in new[] { pf, gr, rc }) Directory.CreateDirectory(d);
                Engine.PrefetchOverride = pf; Engine.GameReportOverride = gr; Engine.RecentOverride = rc; Engine.ResetLive();
                // ── 사용자 PC 사례를 흉내 낸 기록 ──
                SetVal(RegistryHive.CurrentUser, store, exe, new byte[] { 1, 2, 3 }, RegistryValueKind.Binary);          // Factorio·Ready or Not: 호환성 기록
                SetVal(RegistryHive.CurrentUser, store, deadLive, new byte[] { 1 }, RegistryValueKind.Binary);           // 같은 이름 실행 파일이 다른 곳에 살아 있는 경우(이름 기준 보호)
                SetVal(RegistryHive.CurrentUser, store, liveExe, new byte[] { 1 }, RegistryValueKind.Binary);            // 살아 있는 실행 파일 기록(건드리면 안 됨)
                SetVal(RegistryHive.CurrentUser, layers, exe, "~ WIN8RTM", RegistryValueKind.String);
                SetVal(RegistryHive.CurrentUser, mui, exe + ".FriendlyAppName", gname, RegistryValueKind.String);
                SetVal(RegistryHive.CurrentUser, ua, Orphans.Rot13(exe), new byte[72], RegistryValueKind.Binary);
                SetVal(RegistryHive.CurrentUser, launch, gname + ".V3", 3, RegistryValueKind.DWord);                     // OneCommander: 작업 표시줄 기록(앱 ID)
                SetVal(RegistryHive.CurrentUser, typed, "url" + (typedBefore + 1), ghost, RegistryValueKind.String);     // Factorio: 주소창 입력 기록
                SetVal(RegistryHive.CurrentUser, typed, "url" + (typedBefore + 2), @"C:\Windows", RegistryValueKind.String);
                SetVal(RegistryHive.CurrentUser, ufh, "Zq9" + tag, new[] { exe, Path.Combine(ghost, "x.ini") }, RegistryValueKind.MultiString); // Bannerlord·Ready or Not: UFH\SHC
                SetVal(RegistryHive.CurrentUser, wer, Path.Combine(ghost, @"Plugins\crashpad_wer.dll"), 0, RegistryValueKind.DWord); // Ready or Not: 오류 보고 모듈
                SetVal(RegistryHive.CurrentUser, owp, gname + ".FileList", new byte[0], RegistryValueKind.None);           // Everything: .efu 연결 기록
                SetVal(RegistryHive.LocalMachine, fw, "Zq9-" + tag, "v2.30|Action=Allow|Active=FALSE|Dir=In|App=" + exe + "|Name=Zq9 " + tag + "|", RegistryValueKind.String);
                SetVal(RegistryHive.CurrentUser, appPath, "", exe, RegistryValueKind.String);
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.CreateSubKey(tracing)) k.SetValue("EnableFileTracing", 0); // OneCommander: Tracing
                SetVal(RegistryHive.CurrentUser, verb + @"\command", "", "\"" + exe + "\" -s \"%1\"", RegistryValueKind.String); // Everything: 폴더 오른쪽 클릭 메뉴
                SetVal(RegistryHive.CurrentUser, vendor + "\\" + gname, "InstallPath", ghost, RegistryValueKind.String);  // Call of Duty: Software\Activision\Call of duty
                SetVal(RegistryHive.CurrentUser, "Environment", "Path", (oldPath ?? "").TrimEnd(';') + ";" + Path.Combine(ghost, "Bin"), RegistryValueKind.ExpandString);
                File.WriteAllBytes(Path.Combine(pf, gname.ToUpperInvariant() + ".EXE-1A2B3C4D.pf"), new byte[100]);        // Factorio·Bannerlord: 프리페치
                File.WriteAllBytes(Path.Combine(pf, ("ZQ9LIVE" + T) + ".EXE-11111111.pf"), new byte[100]);               // 살아 있는 이름 → 남아야 함
                Directory.CreateDirectory(Path.Combine(gr, gname + ".exe_x64"));                                         // Factorio: AMD GameReport
                MakeShortcut(Path.Combine(rc, gname + " setup.iso.lnk"), Path.Combine(ghost, "setup.iso"));             // Call of Duty·Bannerlord: 최근 항목
                MakeShortcut(Path.Combine(rc, "Zq9Live" + tag + ".lnk"), liveExe);                                       // 대상 있는 최근 항목 → 남아야 함
                bool taskOk = Engine_Run("schtasks.exe", "/Create /TN \"" + task + "\" /TR \"\\\"" + exe + "\\\" --update\" /SC ONCE /ST 23:59 /SD 01/01/2030 /F") == 0;
                log.AppendLine("     B3 흉내 예약 작업 만들기: " + (taskOk ? "성공" : "실패(건너뜀)"));
                Engine.ResetLive();

                // ① [남은 흔적] 기록으로 찾은 지운 프로그램
                var ghosts = Orphans.Ghosts(apps, CancellationToken.None);
                var g = ghosts.FirstOrDefault(x => string.Equals(x.Stat.Path, ghost, StringComparison.OrdinalIgnoreCase));
                log.AppendLine("     B3 기록으로 찾은 지운 프로그램: " + string.Join(" / ", ghosts.Select(x => x.Stat.Path + (x.RecordsOnly ? "(기록만)" : "") + " — " + x.Why)));
                Check(g != null && !g.RecordsOnly && g.Tier == Tier.Recommend && g.Ghost, "폴더 없이 기록만 남은 지운 프로그램을 찾음: " + (g == null ? "없음" : g.Why));
                Check(!ghosts.Any(x => Engine.Overlap(x.Stat.Path, liveDir) || string.Equals(x.Stat.Path, games, StringComparison.OrdinalIgnoreCase)), "살아 있는 폴더·상위 폴더는 지운 프로그램으로 보지 않음");

                // ② 묶음 검사 → 기대한 흔적이 모두 정리 추천으로
                var res = MainForm.BatchScan(new List<Orphans.Item> { g }, CancellationToken.None, new Progress<string>(_ => { }));
                var tiers = MainForm.BatchTiers(res.Item1, new List<Orphans.Item> { g });
                foreach (var h in res.Item1.Hits) log.AppendLine("     B3 후보: " + h.Verdict + " | " + Tiers.Label(tiers[h]) + " | " + h.Kind + " | " + ResultFormText(h) + " | " + h.Why);
                Func<string, Func<Hit, bool>, Hit> want = (what, pred) => { var h = res.Item1.Hits.FirstOrDefault(x => pred(x) && x.Allowed); Check(h != null && tiers[h] == Tier.Recommend, "정리 추천으로 찾음: " + what + (h == null ? " — 못 찾음" : " — " + Tiers.Label(tiers[h]) + " " + h.Why)); return h; };
                Func<Hit, string, string, bool> val = (x, key, name) => x.Kind == Engine.RecordValue && string.Equals(x.Path, key, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Target, name, StringComparison.OrdinalIgnoreCase);
                want("호환성 기록", x => val(x, store, exe));
                want("호환성 설정", x => val(x, layers, exe));
                want("실행 기록(MuiCache)", x => val(x, mui, exe + ".FriendlyAppName"));
                want("실행 기록(UserAssist)", x => val(x, ua, Orphans.Rot13(exe)));
                want("작업 표시줄 기록(앱 ID)", x => val(x, launch, gname + ".V3"));
                want("주소창 입력 기록", x => val(x, typed, "url" + (typedBefore + 1)));
                want("UFH 최근 사용 기록", x => val(x, ufh, "Zq9" + tag));
                want("오류 보고 모듈", x => val(x, wer, Path.Combine(ghost, @"Plugins\crashpad_wer.dll")));
                want("파일 연결 기록(.efu 흉내)", x => val(x, owp, gname + ".FileList"));
                want("방화벽 규칙", x => val(x, fw, "Zq9-" + tag));
                want("App Paths", x => x.Kind == Engine.RecordKey && string.Equals(x.Path, appPath, StringComparison.OrdinalIgnoreCase));
                want("네트워크 추적 키(Tracing)", x => x.Kind == Engine.RecordKey && string.Equals(x.Path, tracing, StringComparison.OrdinalIgnoreCase));
                want("폴더 오른쪽 클릭 메뉴(Folder\\shell)", x => x.Kind == "연결 등록" && x.Path.EndsWith(@"Folder\shell\Zq9 검색" + tag, StringComparison.OrdinalIgnoreCase));
                want("모르는 제작사 아래 제품 키(Activision 흉내)", x => x.Kind == "레지스트리" && x.Path.EndsWith("Zq9Vendor" + tag + "\\" + gname, StringComparison.OrdinalIgnoreCase));
                want("PATH 항목", x => x.Kind == Engine.PathKind && string.Equals(x.Target, Path.Combine(ghost, "Bin"), StringComparison.OrdinalIgnoreCase));
                want("프리페치", x => x.Kind == Engine.RecordFile && x.Path.EndsWith(".EXE-1A2B3C4D.pf", StringComparison.OrdinalIgnoreCase));
                want("AMD 게임 기록 폴더", x => x.Kind == Engine.RecordFile && x.Path.EndsWith(gname + ".exe_x64", StringComparison.OrdinalIgnoreCase));
                want("최근 항목 바로가기", x => x.Kind == Engine.RecordFile && x.Path.EndsWith(" setup.iso.lnk", StringComparison.OrdinalIgnoreCase));
                if (taskOk) want("예약 작업", x => x.Kind == Engine.TaskKind && x.Path.EndsWith("Zq9Task" + tag, StringComparison.OrdinalIgnoreCase));
                var wrong = res.Item1.Hits.Where(x => x.Allowed && (x.Path.IndexOf("Zq9Live" + tag, StringComparison.OrdinalIgnoreCase) >= 0 || string.Equals(x.Target, liveExe, StringComparison.OrdinalIgnoreCase) || x.Ref.IndexOf(liveDir, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                Check(wrong.Count == 0, "살아 있는 실행 파일 이름·대상 있는 기록은 고르지 않음: " + string.Join(" / ", wrong.Select(x => x.Kind + " " + x.Path + " " + x.Target)));
                Check(res.Item1.Hits.Where(x => x.Allowed).All(x => x.Ref.Length == 0 || x.Ref.StartsWith("name:") || x.Ref.StartsWith("prefix:") || x.Ref.Split('|').Any(p => Engine.Overlap(p, ghost))), "기록은 모두 지운 프로그램 폴더를 가리키는 것");

                // ③ 정리 → 재검사 0개
                var before = BackupDirs();
                var pick = res.Item1.Hits.Where(x => x.Allowed && tiers[x] == Tier.Recommend).ToList();
                var result = Engine.Cleanup(pick, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     B3 정리: " + result.Replace("\r\n", " | "));
                Check(result.StartsWith("정리 성공 " + pick.Count + "개 / 실패 0개"), "기록 정리 결과");
                Check(!HasVal(RegistryHive.CurrentUser, store, exe) && !HasVal(RegistryHive.CurrentUser, store, deadLive) && HasVal(RegistryHive.CurrentUser, store, liveExe), "지운 폴더를 가리키는 기록은 모두 정리, 살아 있는 실행 파일 기록은 남음");
                Check(File.Exists(Path.Combine(pf, "ZQ9LIVE" + T + ".EXE-11111111.pf")) && File.Exists(Path.Combine(rc, "Zq9Live" + tag + ".lnk")), "살아 있는 이름의 프리페치·대상 있는 최근 항목은 남음");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(typed))
                {
                    var nums = k.GetValueNames().Select(n => System.Text.RegularExpressions.Regex.Match(n, @"^url(\d+)$")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).OrderBy(x => x).ToList();
                    Check(nums.SequenceEqual(Enumerable.Range(1, nums.Count)) && nums.Count == typedBefore + 1 && Engine.S(k, "url" + (typedBefore + 1)) == @"C:\Windows", "주소창 기록은 빈틈없이 다시 번호 매김: " + string.Join(",", nums));
                }
                string pathNow; using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey("Environment")) pathNow = k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                Check((pathNow ?? "").TrimEnd(';') == (oldPath ?? "").TrimEnd(';'), "PATH에서 그 항목만 빠짐");
                var again = MainForm.BatchScan(new List<Orphans.Item> { g }, CancellationToken.None, new Progress<string>(_ => { }));
                var left = again.Item1.Hits.Where(x => x.Allowed && (x.Ref.Length > 0 || x.Path.IndexOf(gname, StringComparison.OrdinalIgnoreCase) >= 0 || x.Path.IndexOf("Zq9 검색", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                Check(left.Count == 0, "정리 후 재검사: 남은 흔적 0개 — " + string.Join(" / ", left.Select(x => x.Kind + " " + x.Path + " " + x.Target)));
                Engine.ResetLive();
                Check(!Orphans.Ghosts(apps, CancellationToken.None).Any(x => string.Equals(x.Stat.Path, ghost, StringComparison.OrdinalIgnoreCase)), "정리 후 [남은 흔적]에서도 사라짐");

                // ④ 복원
                var bk = NewBackup(before);
                var restored = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                log.AppendLine("     B3 복원: " + restored.Replace("\r\n", " | "));
                Check(restored.StartsWith("복원 성공 " + pick.Count + "개 / 실패 0개"), "기록 복원 결과");
                Check(HasVal(RegistryHive.CurrentUser, store, exe) && HasVal(RegistryHive.CurrentUser, ua, Orphans.Rot13(exe)) && HasVal(RegistryHive.CurrentUser, owp, gname + ".FileList") && KeyExists(RegistryHive.LocalMachine, tracing) && KeyExists(RegistryHive.CurrentUser, verb) && File.Exists(Path.Combine(pf, gname.ToUpperInvariant() + ".EXE-1A2B3C4D.pf")) && Directory.Exists(Path.Combine(gr, gname + ".exe_x64")), "복원: 값·키·파일·폴더가 돌아옴");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey("Environment"))
                    Check(((k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string) ?? "").Split(';').Any(x => string.Equals(x, Path.Combine(ghost, "Bin"), StringComparison.OrdinalIgnoreCase)), "복원: PATH 항목이 돌아옴");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(ua))
                    Check(k.GetValueKind(Orphans.Rot13(exe)) == RegistryValueKind.Binary && ((byte[])k.GetValue(Orphans.Rot13(exe))).Length == 72, "복원: 이진 값 종류·내용 그대로");
                if (taskOk) Check(Engine_Run("schtasks.exe", "/Query /TN \"" + task + "\"") == 0, "복원: 예약 작업이 돌아옴");

                // ⑤ 옮긴 경우: 같은 이름 실행 파일이 다른 곳에 살아 있으면 예전 위치 기록만(이름 기준 정리 안 함)
                string moved = Path.Combine(games, "Moved\\" + gname + ".exe"); Directory.CreateDirectory(Path.GetDirectoryName(moved)); File.WriteAllBytes(moved, new byte[] { 0x4D, 0x5A });
                SetVal(RegistryHive.CurrentUser, store, moved, new byte[] { 1 }, RegistryValueKind.Binary);
                Engine.ResetLive();
                var g2 = Orphans.Ghosts(apps, CancellationToken.None).FirstOrDefault(x => string.Equals(x.Stat.Path, ghost, StringComparison.OrdinalIgnoreCase));
                Check(g2 != null && g2.RecordsOnly, "옮긴 프로그램은 '예전 위치 기록만'으로 표시: " + (g2 == null ? "없음" : g2.Why));
                var res2 = MainForm.BatchScan(new List<Orphans.Item> { g2 }, CancellationToken.None, new Progress<string>(_ => { }));
                var bad = res2.Item1.Hits.Where(x => x.Allowed && (x.Ref.StartsWith("name:") || x.Ref.StartsWith("prefix:") || x.Kind == "레지스트리")).ToList();
                Check(bad.Count == 0, "옮긴 경우 이름 기준 기록·제품 키는 고르지 않음: " + string.Join(" / ", bad.Select(x => x.Kind + " " + x.Path)));
                Check(res2.Item1.Hits.Any(x => x.Allowed && x.Kind == Engine.RecordValue && string.Equals(x.Target, exe, StringComparison.OrdinalIgnoreCase)), "옮긴 경우에도 예전 위치를 가리키는 기록은 정리 대상");
                Check(!res2.Item1.Hits.Any(x => x.Allowed && string.Equals(x.Target, moved, StringComparison.OrdinalIgnoreCase)), "새 위치 기록은 그대로");
                Engine.DeleteBackup(bk.Dir);
                ok("B3 회귀(사용자 PC 사례): 폴더 없이 기록만 남은 지운 프로그램 찾기 → 기록 " + pick.Count + "종류 정리 → 재검사 0개 → 복원, 살아 있는 이름·옮긴 프로그램 보호");
            }
            finally
            {
                Engine.PrefetchOverride = null; Engine.GameReportOverride = null; Engine.RecentOverride = null; Engine.ResetLive();
                Action<RegistryHive, string, string> dv = (h, k, n) => { try { using (var b = Engine.Base(h, RegistryView.Registry64)) using (var x = b.OpenSubKey(k, true)) if (x != null) x.DeleteValue(n, false); } catch { } };
                foreach (var n in new[] { exe, deadLive, liveExe, Path.Combine(games, "Moved\\" + gname + ".exe") }) dv(RegistryHive.CurrentUser, store, n);
                dv(RegistryHive.CurrentUser, layers, exe); dv(RegistryHive.CurrentUser, mui, exe + ".FriendlyAppName"); dv(RegistryHive.CurrentUser, launch, gname + ".V3");
                dv(RegistryHive.CurrentUser, ufh, "Zq9" + tag); dv(RegistryHive.CurrentUser, wer, Path.Combine(ghost, @"Plugins\crashpad_wer.dll")); dv(RegistryHive.LocalMachine, fw, "Zq9-" + tag);
                try
                {
                    using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(typed, true))
                        if (k != null) foreach (var n in k.GetValueNames()) { var v = Engine.S(k, n); if (Engine.Overlap(v, ghost) || (v == @"C:\Windows" && int.Parse(n.Substring(3)) > typedBefore)) k.DeleteValue(n, false); }
                }
                catch { }
                foreach (var k in new[] { ua.Substring(0, ua.Length - 6), @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext, appPath, verb, vendor })
                    try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(k, false); } catch { }
                try { using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64)) b.DeleteSubKeyTree(tracing, false); } catch { }
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey("Environment")) { if (oldPath == null) k.DeleteValue("Path", false); else k.SetValue("Path", oldPath, RegistryValueKind.ExpandString); } } catch { }
                Engine_Run("schtasks.exe", "/Delete /TN \"" + task + "\" /F");
                try { Directory.Delete(games, true); } catch { }
                try { Directory.Delete(fake, true); } catch { }
            }
        }

        static string ResultFormText(Hit h) { return Engine.IsRecordKind(h.Kind) ? Engine.RecordText(h) : h.Path; }

        static int Engine_Run(string exe, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Engine.Sys, exe), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(30000); return p.ExitCode; }
            }
            catch { return -1; }
        }

        /// <summary>R7: ⚠ 판정(폴더 내용·레지스트리 라이선스 이름).</summary>
        internal static void V110LossTests(Action<string> ok)
        {
            string root = Path.Combine(Path.GetTempPath(), "Zq9Loss" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Func<string, Hit> mark = d => { var h = new Hit { Kind = "폴더", Path = d, Allowed = true, Verdict = Verdict.Confirm }; Engine.MarkLoss(h); return h; };
                string saves = Path.Combine(root, "Game\\Saves"); Directory.CreateDirectory(saves); File.WriteAllText(Path.Combine(saves, "slot1.sav"), "x");
                var h1 = mark(Path.Combine(root, "Game")); Check(h1.Loss == 2 && h1.LossText.Contains("게임 저장"), "게임 저장 → ⚠ 진행 기록: " + h1.LossText);
                string lic = Path.Combine(root, "Tool"); Directory.CreateDirectory(lic); File.WriteAllText(Path.Combine(lic, "product.lic"), "x"); File.WriteAllText(Path.Combine(lic, "settings.ini"), "x");
                var h2 = mark(lic); Check(h2.Loss == 2 && h2.LossText.Contains("라이선스"), "라이선스 파일 → ⚠ 재인증: " + h2.LossText);
                string cfg = Path.Combine(root, "App"); Directory.CreateDirectory(cfg); File.WriteAllText(Path.Combine(cfg, "settings.json"), "{}");
                var h3 = mark(cfg); Check(h3.Loss == 1 && h3.LossText.Contains("설정"), "설정 파일 → 다시 하면 됨: " + h3.LossText);
                string logs = Path.Combine(root, "Logs\\logs"); Directory.CreateDirectory(logs); File.WriteAllText(Path.Combine(logs, "a.log"), "x");
                var h4 = mark(Path.Combine(root, "Logs")); Check(h4.Loss == 0, "로그만 → 표시 없음: " + h4.LossText);
                var h5 = mark(Path.Combine(root, "Empty")); Directory.CreateDirectory(Path.Combine(root, "Empty")); h5 = mark(Path.Combine(root, "Empty")); Check(h5.Loss == 0, "빈 폴더 → 표시 없음");
                string key = @"Software\Zq9Loss" + Path.GetFileName(root);
                try
                {
                    SetVal(RegistryHive.CurrentUser, key + @"\Main", "LicenseKey", "x", RegistryValueKind.String);
                    var r1 = new Hit { Kind = "레지스트리", Path = key, Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64, Allowed = true }; Engine.MarkLoss(r1);
                    Check(r1.Loss == 2 && r1.LossText.Contains("라이선스"), "레지스트리 라이선스 값 → ⚠: " + r1.LossText);
                    using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false);
                    SetVal(RegistryHive.CurrentUser, key, "Theme", "dark", RegistryValueKind.String);
                    var r2 = new Hit { Kind = "레지스트리", Path = key, Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64, Allowed = true }; Engine.MarkLoss(r2);
                    Check(r2.Loss == 1, "레지스트리 설정 → 다시 하면 됨");
                }
                finally { try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false); } catch { } }
                ok("R7 ⚠ 판정: 게임 저장·라이선스 → 잃는 것 있음, 설정 → 다시 하면 됨, 로그·빈 폴더 → 표시 없음");
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        }
    }
}
