using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>0.8.0 시험: C3 시작 프로그램, N2 끊어진 자동 실행, N2b 끊어진 연결 등록, N1 다른 드라이브, P2-B 잠긴 파일 재부팅 이동 예약.</summary>
    static partial class SelfTest
    {
        internal static List<StartupItem> StartupSample()
        {
            return new List<StartupItem>
            {
                new StartupItem { Name = "Brave 업데이트", Target = @"C:\Program Files\BraveSoftware\Update\BraveUpdate.exe", Command = "\"C:\\Program Files\\BraveSoftware\\Update\\BraveUpdate.exe\" /c", Where = "현재 사용자 레지스트리", Enabled = true },
                new StartupItem { Name = "Steam", Target = @"C:\Program Files (x86)\Steam\steam.exe", Command = "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", Where = "현재 사용자 레지스트리", Enabled = false },
                new StartupItem { Name = "OldTray", Target = @"C:\Program Files\OldTool\tray.exe", Command = "\"C:\\Program Files\\OldTool\\tray.exe\"", Where = "모든 사용자 레지스트리", Missing = true },
                new StartupItem { Name = "ShareX.lnk", Target = @"C:\Program Files\ShareX\ShareX.exe", Command = @"C:\Program Files\ShareX\ShareX.exe", Where = "현재 사용자 시작프로그램 폴더", Enabled = true },
            };
        }

        /// <summary>경로가 필요 없는 규칙(리눅스에서도).</summary>
        internal static void V080RuleTests(Action<string> ok)
        {
            foreach (var good in new[] { @"SOFTWARE\Classes\CLSID\{0A1B2C3D-0000-4000-8000-00000000AAAA}", @"SOFTWARE\Classes\*\shell\Zq9Menu", @"SOFTWARE\Classes\Directory\shell\Zq9", @"SOFTWARE\Classes\Directory\Background\shell\Zq9", @"Software\Classes\Zq9.Document" })
                Check(Engine.BrokenKeyShape(good), "정리 가능한 연결 등록 모양: " + good);
            foreach (var bad in new[] { @"SOFTWARE\Classes\CLSID", @"SOFTWARE\Classes\*\shell", @"SOFTWARE\Classes\.txt", @"SOFTWARE\Classes\exefile", @"SOFTWARE\Classes\Directory", @"SOFTWARE\Classes\CLSID\{0A1B2C3D-0000-4000-8000-00000000AAAA}\InprocServer32", @"SOFTWARE\Microsoft\Windows", @"SOFTWARE\Classes\Interface", @"SOFTWARE\Classes\WOW6432Node" })
                Check(!Engine.BrokenKeyShape(bad), "정리하면 안 되는 연결 등록 모양: " + bad);
            var old = new JavaScriptSerializer().Deserialize<List<Backup>>("[{\"Kind\":\"폴더\",\"Path\":\"C:\\\\X\",\"BackupName\":\"0123456789abcdef0123456789abcdef\",\"Hive\":\"\",\"View\":\"\",\"State\":\"moved\"}]");
            Check(old.Count == 1 && string.IsNullOrEmpty(old[0].Store) && Engine.StoredAt(old[0], "BK") == Path.Combine("BK", old[0].BackupName), "0.7 이전 백업 기록도 그대로 읽음(다른 드라이브 보관 정보 없음)");
            ok("N2b 연결 등록 모양 규칙(CLSID 하나·오른쪽 클릭 메뉴 하나·파일 형식 하나만, 예약 이름·확장자·상위 키 제외), 예전 백업 기록 호환");
        }

        static string RunKey { get { return Engine.RunKeys[0]; } }

        /// <summary>방금 만든 백업(같은 초에 여러 개가 생겨도 정확히 찾도록 이전 목록과 비교).</summary>
        static Engine.BackupInfo NewBackup(HashSet<string> before) { return Engine.Backups().First(b => !before.Contains(b.Dir)); }
        static HashSet<string> BackupDirs() { return new HashSet<string>(Engine.Backups().Select(b => b.Dir), StringComparer.OrdinalIgnoreCase); }

        /// <summary>Windows: 시작 프로그램 끄기·켜기, 끊어진 자동 실행 정리·복원, 흔적 검사의 끊어진 연결 등록, 다른 드라이브 보관, 잠긴 파일 재부팅 예약.</summary>
        internal static void V080Tests(Action<string> ok, StringBuilder log, List<App> apps)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6);
            string dir = Path.Combine(Local, "Zq9Start" + tag), gone = Path.Combine(dir, "gone.exe"), live = Path.Combine(dir, "live.exe");
            string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup), lnk = Path.Combine(startupDir, "Zq9Broken" + tag + ".lnk");
            string vBroken = "Zq9BrokenRun" + tag, vLive = "Zq9LiveRun" + tag;
            var cleanKeys = new List<Tuple<RegistryHive, string>>(); var cleanVals = new List<string> { vBroken, vLive };
            try
            {
                Directory.CreateDirectory(dir); File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), live); File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), gone);
                MakeShortcut(lnk, gone);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(RunKey))
                { k.SetValue(vBroken, "\"" + gone + "\" --tray", RegistryValueKind.String); k.SetValue(vLive, "\"" + live + "\"", RegistryValueKind.String); }
                File.Delete(gone);
                var items = Startup.List();
                var ib = items.FirstOrDefault(i => i.Name == vBroken); var il = items.FirstOrDefault(i => i.Name == vLive); var ik = items.FirstOrDefault(i => i.Lnk.Length > 0 && Engine.Canon(i.Lnk) == Engine.Canon(lnk));
                Check(ib != null && ib.Missing && il != null && !il.Missing && il.Enabled && ik != null && ik.Missing, "시작 프로그램 목록: 끊어짐·정상 구분");
                Startup.SetEnabled(il, false);
                Check(!Startup.ReadEnabled(il), "끄기 → 꺼짐으로 읽힘");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(il.Approved)) { var v = k.GetValue(vLive) as byte[]; Check(v != null && v.Length == 12 && v[0] == 3, "작업 관리자와 같은 값(03 + 시각)"); }
                Startup.SetEnabled(il, true);
                Check(Startup.ReadEnabled(il), "켜기 → 켜짐");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(RunKey)) Check(k.GetValue(vLive) != null, "끄기·켜기는 실행 항목을 지우지 않음");
                ok("C3 시작 프로그램: 끊어짐·정상 구분, 끄기·켜기(작업 관리자 방식 03/02 값, 항목은 그대로)");

                // N2: 끊어진 항목 백업 후 정리 → 복원
                var owner = new App { Name = "끊어진 시작 프로그램", Manual = true };
                var hits = new[] { ib, ik }.Select(i => Startup.ToHit(i, owner)).ToList();
                var ctx = Engine.Ctx.Build(owner, new List<App>()); string why;
                Check(hits.All(h => Engine.Judge(h, ctx, out why) != Verdict.Blocked), "끊어진 항목 판정: 정리 가능");
                Check(Engine.Judge(Startup.ToHit(il, owner), ctx, out why) == Verdict.Blocked && why.Contains("파일이 있음"), "정상 항목은 정리 대상 아님: " + why);
                var b0 = BackupDirs();
                var res = Engine.Cleanup(hits, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + res.Replace("\r\n", "\r\n     "));
                Check(res.StartsWith("정리 성공 2개 / 실패 0개"), "끊어진 항목 2개 정리");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(RunKey)) Check(k.GetValue(vBroken) == null && k.GetValue(vLive) != null && !File.Exists(lnk), "끊어진 것만 사라짐");
                var bk = NewBackup(b0);
                var rr = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                Check(rr.StartsWith("복원 성공 2개 / 실패 0개"), "복원: " + rr);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(RunKey)) Check((k.GetValue(vBroken) as string) == "\"" + gone + "\" --tray" && File.Exists(lnk), "자동 실행 값·바로가기 그대로 되돌림");
                Engine.DeleteBackup(bk.Dir);
                ok("N2 끊어진 자동 실행: 실행 파일 없는 값·시작프로그램 바로가기만 백업 후 정리, 값 내용까지 복원");
            }
            finally
            {
                try { File.Delete(lnk); } catch { }
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) { using (var k = b.OpenSubKey(RunKey, true)) if (k != null) foreach (var v in cleanVals) k.DeleteValue(v, false); using (var k = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true)) if (k != null) foreach (var v in cleanVals) k.DeleteValue(v, false); } } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
            BrokenLinkTests(ok, log);
            OtherDriveTests(ok, log);
            PendingTests(ok, log);
        }

        /// <summary>N2b: 흔적 검사에서 지운 프로그램 폴더를 가리키는 COM·오른쪽 클릭 메뉴·파일 형식·자동 실행(파일 없음)만 정리 후보.</summary>
        static void BrokenLinkTests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), name = "Zq9Linker " + tag, dir = Path.Combine(Local, "Programs", "Zq9Linker" + tag);
            string clsid = "{" + Guid.NewGuid().ToString().ToUpper() + "}", clsidSys = "{" + Guid.NewGuid().ToString().ToUpper() + "}", clsidOther = "{" + Guid.NewGuid().ToString().ToUpper() + "}";
            string prog = "Zq9Linker" + tag + ".Doc", menu = "Zq9Linker" + tag, runV = "Zq9Linker" + tag;
            var keys = new[] { @"Software\Classes\CLSID\" + clsid, @"Software\Classes\CLSID\" + clsidSys, @"Software\Classes\CLSID\" + clsidOther, @"Software\Classes\" + prog, @"Software\Classes\*\shell\" + menu, Engine.Uninstall + @"\Zq9Linker" + tag };
            try
            {
                Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "uninstall.log"), "x");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                {
                    using (var k = b.CreateSubKey(keys[5])) { k.SetValue("DisplayName", name); k.SetValue("Publisher", "Zq9 Linker"); k.SetValue("InstallLocation", dir); k.SetValue("UninstallString", Path.Combine(dir, "unins000.exe")); }
                    using (var k = b.CreateSubKey(keys[0] + @"\InprocServer32")) k.SetValue("", Path.Combine(dir, "ext64.dll"));
                    using (var k = b.CreateSubKey(keys[1] + @"\InprocServer32")) k.SetValue("", Path.Combine(Engine.Sys, "shell32.dll"));
                    using (var k = b.CreateSubKey(keys[2] + @"\InprocServer32")) k.SetValue("", Path.Combine(Local, "Zq9Elsewhere", "other.dll"));
                    using (var k = b.CreateSubKey(keys[3] + @"\shell\open\command")) k.SetValue("", "\"" + Path.Combine(dir, "app.exe") + "\" \"%1\"");
                    using (var k = b.CreateSubKey(keys[4] + @"\command")) k.SetValue("", "\"" + Path.Combine(dir, "app.exe") + "\" \"%1\"");
                    using (var k = b.CreateSubKey(RunKey)) k.SetValue(runV, "\"" + Path.Combine(dir, "tray.exe") + "\" /min");
                }
                var a = Engine.Desktop(CancellationToken.None).First(x => x.Name == name);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(keys[5], false);
                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false);
                var broken = rep.Hits.Where(h => h.Reason == Engine.BrokenReason || h.Reason == Engine.AutorunReason).ToList();
                foreach (var h in broken) log.AppendLine("     끊어진 연결 후보: " + h.Verdict + " | " + h.Kind + " | " + h.Hive + " " + h.Path + (h.Kind == "자동 실행 값" ? " [" + h.Target + "]" : "") + " | " + h.Why);
                Func<string, Hit> find = p => broken.FirstOrDefault(h => string.Equals(h.Path, p, StringComparison.OrdinalIgnoreCase) && h.Hive == RegistryHive.CurrentUser);
                Check(find(@"SOFTWARE\Classes\CLSID\" + clsid) != null && find(@"SOFTWARE\Classes\" + prog) != null && find(@"SOFTWARE\Classes\*\shell\" + menu) != null && broken.Any(h => h.Kind == "자동 실행 값" && h.Target == runV), "끊어진 COM·파일 형식·오른쪽 클릭 메뉴·자동 실행 모두 찾음: " + broken.Count);
                Check(broken.Where(h => h.Path.Contains(tag) || h.Path.Contains(clsid) || h.Target == runV).All(h => h.Verdict == Verdict.Safe), "모두 안전 판정(근거: 지운 프로그램 폴더의 파일 없음)");
                Check(find(@"SOFTWARE\Classes\CLSID\" + clsidSys) == null && find(@"SOFTWARE\Classes\CLSID\" + clsidOther) == null, "Windows 파일·다른 폴더를 가리키는 것은 후보 아님");
                Check(!rep.Hits.Any(h => h.Reason == "참조" && h.Path.Contains(clsid)), "정리 후보와 같은 조회 전용 줄이 중복되지 않음");
                var pick = broken.Where(h => h.Path.Contains(tag) || h.Path.Contains(clsid) || h.Target == runV).ToList();
                var b1 = BackupDirs();
                var res = Engine.Cleanup(pick, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                Check(res.StartsWith("정리 성공 " + pick.Count + "개 / 실패 0개"), "끊어진 연결 정리: " + res.Split('\r')[0]);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                {
                    Check(b.OpenSubKey(keys[0]) == null && b.OpenSubKey(keys[3]) == null && b.OpenSubKey(keys[4]) == null && b.OpenSubKey(keys[1]) != null && b.OpenSubKey(keys[2]) != null, "끊어진 것만 지움(Windows·다른 폴더 것은 남음)");
                }
                var bk = NewBackup(b1);
                var rr = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var k = b.OpenSubKey(keys[0] + @"\InprocServer32"))
                    Check(rr.StartsWith("복원 성공 " + pick.Count + "개 / 실패 0개") && k != null && (k.GetValue("") as string) == Path.Combine(dir, "ext64.dll"), "연결 등록 복원: " + rr.Split('\r')[0]);
                Engine.DeleteBackup(bk.Dir);
                ok("N2b 끊어진 연결: 지운 프로그램 폴더를 가리키고 파일이 없는 COM·파일 형식·오른쪽 클릭 메뉴·자동 실행만 안전 후보, Windows·다른 폴더 것은 제외, 백업·복원");
            }
            finally
            {
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                {
                    foreach (var k in keys) try { b.DeleteSubKeyTree(k, false); } catch { }
                    try { using (var k = b.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue(runV, false); } catch { }
                }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>N1: 다른 고정 디스크(시험 서버의 D:)의 흔적은 그 드라이브 안 보관 위치로 옮기고, 복원·영구 삭제도 그곳까지.</summary>
        static void OtherDriveTests(Action<string> ok, StringBuilder log)
        {
            var other = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == DriveType.Fixed && !string.Equals(d.Name, Path.GetPathRoot(Engine.BackupRoot), StringComparison.OrdinalIgnoreCase));
            if (other == null) { log.AppendLine("INFO 다른 고정 디스크 없음 — N1 시험 생략"); return; }
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), name = "Zq9Far " + tag, root = Path.Combine(other.Name, "Zq9N1" + tag), loc = Path.Combine(root, "Zq9Far" + tag);
            string key = Engine.Uninstall + @"\Zq9Far" + tag;
            try
            {
                Directory.CreateDirectory(loc); File.WriteAllText(Path.Combine(loc, "save.cfg"), "x");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(key)) { k.SetValue("DisplayName", name); k.SetValue("Publisher", "Zq9 Far"); k.SetValue("InstallLocation", loc); }
                var a = Engine.Desktop(CancellationToken.None).First(x => x.Name == name);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false);
                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false);
                var h = rep.Hits.FirstOrDefault(x => x.Kind == "폴더" && string.Equals(x.Path, Engine.Canon(loc), StringComparison.OrdinalIgnoreCase));
                Check(h != null && h.Allowed, "다른 드라이브 흔적도 정리 가능: " + (h == null ? "없음" : h.Verdict + " " + h.Why));
                var b2 = BackupDirs();
                var res = Engine.Cleanup(new List<Hit> { h }, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                var bk = NewBackup(b2);
                string store = Path.Combine(other.Name, Engine.StoreName, Path.GetFileName(bk.Dir));
                Check(res.StartsWith("정리 성공 1개") && !Directory.Exists(loc) && Directory.Exists(store) && Directory.EnumerateDirectories(store).Count() == 1, "그 드라이브 안 보관 위치로 이동: " + store);
                Check(bk.Bytes >= 1, "백업 크기에 다른 드라이브 보관분 포함");
                var rr = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                Check(rr.StartsWith("복원 성공 1개") && File.Exists(Path.Combine(loc, "save.cfg")), "다른 드라이브에서 복원");
                var b3 = BackupDirs();
                Engine.Cleanup(new List<Hit> { h }, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                var bk2 = NewBackup(b3); string store2 = Path.Combine(other.Name, Engine.StoreName, Path.GetFileName(bk2.Dir));
                Engine.DeleteBackup(bk2.Dir);
                Check(!Directory.Exists(store2) && !Directory.Exists(bk2.Dir), "영구 삭제하면 다른 드라이브 보관분도 지움");
                ok("N1 다른 드라이브(" + other.Name.TrimEnd('\\') + "): 그 드라이브 안으로 이동(복사 없음), 복원, 영구 삭제");
                Engine.DeleteBackup(bk.Dir);
            }
            finally
            {
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>P2-B: 사용 중인 바로가기는 재부팅 이동 예약 → 백업 관리에 "재부팅 대기", 예약 중 영구 삭제 거부, 복원하면 예약 취소.</summary>
        static void PendingTests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), name = "Zq9Locked " + tag, loc = Path.Combine(Local, "Programs", "Zq9Locked" + tag);
            string key = Engine.Uninstall + @"\Zq9Locked" + tag, lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name + ".lnk");
            try
            {
                Directory.CreateDirectory(loc); File.WriteAllText(Path.Combine(loc, "app.exe"), "x");
                MakeShortcut(lnk, Path.Combine(loc, "app.exe"));
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(key)) { k.SetValue("DisplayName", name); k.SetValue("Publisher", "Zq9 Locked"); k.SetValue("InstallLocation", loc); }
                var a = Engine.Desktop(CancellationToken.None).First(x => x.Name == name);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false);
                File.Delete(Path.Combine(loc, "app.exe"));
                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false);
                var h = rep.Hits.FirstOrDefault(x => x.Kind == "바로가기" && string.Equals(x.Path, Engine.Canon(lnk), StringComparison.OrdinalIgnoreCase));
                Check(h != null && h.Allowed, "시험 바로가기 후보");
                string res; var b4 = BackupDirs();
                using (new FileStream(lnk, FileMode.Open, FileAccess.Read, FileShare.None))
                    res = Engine.Cleanup(new List<Hit> { h }, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + res.Replace("\r\n", "\r\n     "));
                var bk = NewBackup(b4);
                bool pend = Engine.IsPending(Engine.Canon(lnk));
                if (!pend) log.AppendLine("     재부팅 예약 목록: " + string.Join(" | ", Engine.PendingList().Take(20)));
                Check(res.Contains("예약:") && File.Exists(lnk) && pend && bk.Pending == 1 && bk.State.StartsWith("재부팅 대기"), "사용 중 → 재부팅 이동 예약, 백업 관리에 재부팅 대기 표시: 파일 " + File.Exists(lnk) + ", 예약 목록 " + pend + ", 대기 " + bk.Pending + ", 상태 " + bk.State);
                ThrowsAny(() => Engine.DeleteBackup(bk.Dir), "예약이 남은 백업은 영구 삭제 거부");
                var rr = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                Check(rr.StartsWith("복원 성공 1개") && !Engine.IsPending(Engine.Canon(lnk)) && File.Exists(lnk), "복원 = 예약 취소(파일은 제자리): " + rr.Split('\r')[0]);
                Engine.DeleteBackup(bk.Dir);
                ok("P2-B 잠긴 파일: 사용 중이면 재부팅 때 백업으로 옮기도록 예약(삭제 예약 아님), 재부팅 대기 표시, 예약 중 영구 삭제 거부, 복원하면 예약 취소");
            }
            finally
            {
                try { Engine.CancelPending(Engine.Canon(lnk)); } catch { }
                try { File.Delete(lnk); } catch { }
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false); } catch { }
                try { Directory.Delete(loc, true); } catch { }
            }
        }
    }
}
