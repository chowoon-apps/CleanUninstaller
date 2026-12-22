using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class SelfTest
    {
        // ───────────────────────── 1.2.0 ─────────────────────────

        /// <summary>1.2.0 규칙(Windows 없이도 도는 것).</summary>
        internal static void V120RuleTests(Action<string> ok)
        {
            // R1 보는 레지스트리 범위
            Check(InstallSnapshot.RegArea(@"VideoLAN\VLC") == 2 && InstallSnapshot.RegArea(@"Classes\CLSID\{X}") == 2 && InstallSnapshot.RegArea(@"WOW6432Node\Vendor") == 2, "제작사·연결 등록은 봄");
            Check(InstallSnapshot.RegArea(@"Microsoft") == 1 && InstallSnapshot.RegArea(@"Microsoft\Windows") == 1 && InstallSnapshot.RegArea(@"Microsoft\Windows\CurrentVersion\Run") == 2 && InstallSnapshot.RegArea(@"Microsoft\Windows\CurrentVersion\App Paths\x.exe") == 2, "Microsoft 아래는 허용 자리만");
            Check(InstallSnapshot.RegArea(@"Microsoft\Windows\CurrentVersion\Explorer\RunMRU") == 0 && InstallSnapshot.RegArea(@"Policies\X") == 0 && InstallSnapshot.RegArea(@"Classes\Local Settings\X") == 0 && InstallSnapshot.RegArea(@"Microsoft\Windows Defender") == 0, "Windows가 계속 바꾸는 곳은 안 봄");
            // R2 정리·복원 허용 위치
            Func<string, bool, bool> key = (p, whole) => Engine.InstallKeyOk(RegistryHive.LocalMachine, RegistryView.Registry64, p, whole);
            Check(key(@"SOFTWARE\VideoLAN", true) && key(@"SOFTWARE\Classes\VLC.mp4", true) && key(@"SOFTWARE\Classes\CLSID\{X}", true) && key(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\vlc.exe", true), "제품 키는 정리 위치");
            Check(!key(@"SOFTWARE\Microsoft", true) && !key(@"SOFTWARE\Classes", true) && !key(@"SOFTWARE\Classes\CLSID", true) && !key(@"SOFTWARE\Classes\*", true) && !key(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true) && !key(@"SOFTWARE\WOW6432Node", true) && !key(@"SYSTEM\CurrentControlSet\Services\x", true), "묶음 키·Windows 키는 통째로 못 지움");
            Check(key(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false) && !key(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies", false), "값 위치");
            Check(Engine.SameValue("String\nAA==\nQQ==", "String\nBB==\nQQ==") && !Engine.SameValue("String\n\nQQ==", "ExpandString\n\nQQ==") && !Engine.SameValue("String\n\nQQ==", null), "값 비교(종류·내용)");
            Check(Engine.SharedRuntime(@"C:\Windows\System32\msvcp140.dll") && Engine.SharedRuntime(@"C:\Windows\System32\vcruntime140_1.dll") && !Engine.SharedRuntime(@"C:\Windows\System32\zq9hook.dll"), "공용 런타임은 설치 기록에서 제외");
            // R5
            Check(Silent.Append("\"C:\\P\\unins000.exe\"", "/VERYSILENT /NORESTART") == "\"C:\\P\\unins000.exe\" /VERYSILENT /NORESTART" && Silent.Append("\"C:\\P\\u.exe\" /S", "/S") == "\"C:\\P\\u.exe\" /S" && Silent.Append("C:\\P x\\u.exe /norestart", "/VERYSILENT /NORESTART") == "C:\\P x\\u.exe /norestart /VERYSILENT", "조용한 옵션 붙이기(중복 없음)");
            string kind; Check(Silent.Command(new App { Name = "X", Msi = true }, out kind) == "/qn" && kind == "MSI" && Silent.Command(new App { Name = "X", Steam = "10" }, out kind) == null && Silent.Command(new App { Name = "X", Msi = true, Protected = true }, out kind) == null, "MSI는 무인 가능, Steam·보호 항목은 아님");
            string tmp = Path.Combine(Path.GetTempPath(), "zq9sil" + Guid.NewGuid().ToString("N").Substring(0, 6)); Directory.CreateDirectory(tmp);
            try
            {
                File.WriteAllText(Path.Combine(tmp, "unins000.exe"), "MZ"); Check(Silent.KindOf(Path.Combine(tmp, "unins000.exe"), "") == "", "unins000.exe만으로는 Inno로 보지 않음");
                File.WriteAllText(Path.Combine(tmp, "unins000.dat"), "x"); Check(Silent.KindOf(Path.Combine(tmp, "unins000.exe"), "") == "Inno Setup", "unins000.exe + .dat → Inno Setup");
                File.WriteAllBytes(Path.Combine(tmp, "uninstall.exe"), new byte[] { 0x4D, 0x5A }.Concat(new byte[600]).Concat(new byte[] { 0xEF, 0xBE, 0xAD, 0xDE }).Concat(Encoding.ASCII.GetBytes("NullsoftInst")).Concat(new byte[50]).ToArray()); Check(Silent.KindOf(Path.Combine(tmp, "uninstall.exe"), "") == "NSIS", "NSIS 표시 → NSIS");
                File.WriteAllText(Path.Combine(tmp, "setup.exe"), "MZ other"); Check(Silent.KindOf(Path.Combine(tmp, "setup.exe"), "") == "", "모르는 종류 → 창을 띄움");
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
            // R6
            var g = Steam.Parse("\"AppState\"\n{\n\t\"appid\"\t\t\"427520\"\n\t\"name\"\t\t\"Factorio\"\n\t\"installdir\"\t\t\"Factorio\"\n\t\"SizeOnDisk\"\t\t\"3221225472\"\n\t\"LastUpdated\"\t\t\"1790000000\"\n}", @"D:\SteamLibrary");
            Check(g != null && g.Id == "427520" && g.Name == "Factorio" && g.Size == 3221225472L && g.Updated.Year == 2026, "Steam 게임 정보 읽기");
            Check(Steam.Parse("\"appid\" \"1\"\n\"name\" \"X\"\n\"installdir\" \"..\"", @"D:\S") == null && Steam.Parse("\"name\" \"X\"", @"D:\S") == null, "이상한 Steam 정보는 거부");
            Check(new App { Steam = "10" }.Id == "steam|10", "Steam 게임 식별자");
            Check(HelpText.Guide.Contains("기록하면서 설치") && HelpText.Guide.Contains("창 없이") && HelpText.Guide.Contains("Steam"), "사용 방법에 1.2.0 기능 안내");
            ok("1.2.0 규칙: 설치 기록 범위·정리 허용 위치, 무인 제거 종류 판별, Steam 정보 읽기");
        }

        static readonly Progress<string> Quietly = new Progress<string>(_ => { });

        /// <summary>R1·R2 왕복: 상태 기록 → 가짜 설치 → 비교 → 제거 프로그램 흉내(일부만 지움) → 기록으로 정리 → 설치 전과 차이 0 → 복원.</summary>
        internal static void V120RecordTests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), V = "Zq9Vend" + tag, A = "Zq9App" + tag, guid = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), app = Path.Combine(pf, V, A), exe = Path.Combine(app, A + ".exe"), dll = Path.Combine(app, "shell.dll");
            string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), V), pd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), V), dot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "." + A.ToLowerInvariant());
            string existing = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Zq9Existing" + tag), otherNew = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zq9Unrelated" + tag);
            string lnkDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), A), ext = @"Software\Classes\.zq9" + tag, oldId = "OldZq9" + tag + ".doc", newId = A + ".doc", svc = "Zq9Svc" + tag;
            string unKey = Engine.Uninstall + "\\" + A, handler = @"SOFTWARE\Classes\*\shellex\ContextMenuHandlers\" + A, sysFile = Path.Combine(Engine.Sys, "zq9" + tag + ".dll");
            string hosts = @"Software\Zq9Hosts" + tag; InstallRecord rec = null; InstallSnapshot snap = null; Engine.BackupInfo bk = null;
            Action<RegistryHive, RegistryView, string, string, object> set = (h, v, k, n, x) => { using (var b = Engine.Base(h, v)) using (var kk = b.CreateSubKey(k)) kk.SetValue(n, x); };
            Func<string, string, string> cu = (k, n) => { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var kk = b.OpenSubKey(k)) return kk == null ? null : kk.GetValue(n) as string; };
            Func<RegistryHive, RegistryView, string, bool> has = (h, v, k) => { using (var b = Engine.Base(h, v)) using (var kk = b.OpenSubKey(k)) return kk != null; };
            try
            {
                // 설치 전부터 있던 것
                Directory.CreateDirectory(existing); set(RegistryHive.CurrentUser, RegistryView.Registry64, ext, "", oldId); set(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Classes\" + oldId, "", "old");
                var sw = Stopwatch.StartNew(); snap = InstallSnapshot.Take(Quietly, CancellationToken.None); long t1 = sw.ElapsedMilliseconds; Thread.Sleep(2500);
                // ── 가짜 설치 ──
                foreach (var d in new[] { app, common, pd, lnkDir, dot, otherNew }) Directory.CreateDirectory(d);
                File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A }); File.WriteAllBytes(dll, new byte[] { 0x4D, 0x5A }); File.WriteAllText(Path.Combine(common, "shared.txt"), "x"); File.WriteAllText(Path.Combine(pd, "data.db"), "x"); File.WriteAllText(Path.Combine(dot, "config"), "x"); File.WriteAllText(Path.Combine(otherNew, "a.txt"), "x"); File.WriteAllText(Path.Combine(existing, "noise.txt"), "x"); File.WriteAllText(sysFile, "MZ");
                MakeShortcut(Path.Combine(lnkDir, A + ".lnk"), exe);
                set(RegistryHive.LocalMachine, RegistryView.Registry64, unKey, "DisplayName", A); set(RegistryHive.LocalMachine, RegistryView.Registry64, unKey, "Publisher", V); set(RegistryHive.LocalMachine, RegistryView.Registry64, unKey, "InstallLocation", app); set(RegistryHive.LocalMachine, RegistryView.Registry64, unKey, "UninstallString", "\"" + exe + "\"");
                set(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\" + V + "\\" + A, "Path", app); set(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\" + V, "Lang", "ko");
                set(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\CLSID\" + guid + @"\InprocServer32", "", dll); set(RegistryHive.LocalMachine, RegistryView.Registry64, handler, "", guid);
                set(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\RegisteredApplications", A, @"Software\" + V + "\\" + A + @"\Capabilities");
                set(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Classes\" + newId + @"\shell\open\command", "", "\"" + exe + "\" \"%1\""); set(RegistryHive.CurrentUser, RegistryView.Registry64, ext, "", newId);
                set(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Zq9Noise" + tag, "x", "y");
                set(RegistryHive.CurrentUser, RegistryView.Registry64, hosts + @"\Hosts\" + A, "", exe); // 여러 프로그램이 함께 쓰는 묶음 키를 이 프로그램이 처음 만든 경우
                Check(Sc("create " + svc + " binPath= \"\\\"" + exe + "\\\" -svc\" start= demand") == 0, "가짜 서비스 만들기");
                // ── 비교 ──
                sw.Restart(); rec = snap.Compare("", Quietly, CancellationToken.None); long t2 = sw.ElapsedMilliseconds;
                log.AppendLine("     R1 걸린 시간: 기록 " + t1 + "ms, 비교 " + t2 + "ms / 항목 " + rec.Items.Count + "개, 제외 " + rec.Dropped + "개");
                foreach (var i in rec.Items) log.AppendLine("     R1 " + (i.Sure ? "확실" : "불확실") + " " + i.Kind + " " + i.Hive + " " + i.Path + (i.Kind == "폴더" ? "" : " [" + i.Value + "]") + " — " + i.Why);
                Func<string, string, string, InstallItem> find = (k, p, v) => rec.Items.FirstOrDefault(i => i.Kind == k && string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase) && (v == null || i.Value == v));
                Action<string, string, string> sure = (k, p, v) => { var i = find(k, p, v); Check(i != null && i.Sure, "설치 기록에 확실한 항목으로: " + k + " " + p + (i == null ? " — 없음" : " — 불확실")); };
                sure("폴더", Path.Combine(pf, V), null); sure("폴더", common, null); sure("폴더", pd, null); sure("폴더", dot, null); sure("폴더", lnkDir, null);
                sure(Engine.InstallKey, @"SOFTWARE\" + V, null); Check(rec.Items.Count(i => i.Path.Equals(@"SOFTWARE\" + V, StringComparison.OrdinalIgnoreCase)) == 2, "32비트 키도 따로 기록");
                sure(Engine.InstallKey, @"SOFTWARE\Classes\CLSID\" + guid, null); sure(Engine.InstallKey, handler, null); sure(Engine.InstallKey, @"Software\Classes\" + newId, null);
                sure(Engine.InstallValue, @"SOFTWARE\RegisteredApplications", A); sure(Engine.InstallRevert, ext, ""); sure(Engine.InstallKey, hosts, null); sure("서비스", @"SYSTEM\CurrentControlSet\Services\" + svc, null);
                var u = find("폴더", otherNew, null); Check(u != null && !u.Sure, "관계없는 새 폴더는 불확실로"); u = find(Engine.InstallKey, @"Software\Zq9Noise" + tag, null); Check(u != null && !u.Sure, "관계없는 새 키는 불확실로");
                u = find(Engine.SysFile, sysFile, null); Check(u != null && !u.Sure, "System32의 새 파일은 불확실로(직접 판단)");
                Check(!rec.Items.Any(i => i.Path.StartsWith(existing, StringComparison.OrdinalIgnoreCase)), "있던 폴더 안의 관계없는 변화는 빠짐");
                Check(!rec.Items.Any(i => i.Path.Equals(@"SOFTWARE\Clients", StringComparison.OrdinalIgnoreCase) || i.Path.Equals(@"SOFTWARE\RegisteredApplications", StringComparison.OrdinalIgnoreCase) && i.Kind == Engine.InstallKey), "32비트 연결 키를 새 키로 보지 않음");
                Check(!rec.Items.Any(i => i.Path.IndexOf(@"\Uninstall\", StringComparison.OrdinalIgnoreCase) >= 0), "프로그램 목록 등록은 기록 항목이 아님");
                Engine.SaveInstall(rec);
                var a = Engine.Desktop(CancellationToken.None).First(x => x.Name == A);
                Check(Engine.InstallsFor(a).Count == 1 && Engine.InstallsFor(a)[0].Items.Count == rec.Items.Count, "기록 저장·불러오기");
                // 설치되어 있는 동안에는 아무것도 정리할 수 없음
                var present = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); Check(!present.Hits.Any(h => h.Allowed), "설치되어 있으면 기록 항목도 정리 불가");
                // ── 제거 프로그램 흉내: 등록과 exe만 지움 ──
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64)) b.DeleteSubKeyTree(unKey); File.Delete(exe);
                // 기록 없이 찾는 것과 비교
                Engine.InstallsOff = true; Report guess; try { guess = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); } finally { Engine.InstallsOff = false; }
                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); var tiers = Orphans.TiersFor(rep);
                foreach (var h in rep.Hits) log.AppendLine("     R2 후보: " + h.Verdict + " | " + Tiers.Label(tiers[h]) + " | " + h.Kind + " | " + (Engine.IsInstallKind(h.Kind) ? Engine.InstallText(h) : h.Path) + " | " + h.Why);
                log.AppendLine("     R2 정리 추천: 기록 없이 " + guess.Hits.Count(h => h.Allowed) + "개 / 기록 있을 때 " + tiers.Count(t => t.Value == Tier.Recommend) + "개");
                foreach (var h in rep.Hits.Where(h => h.Path.IndexOf("Zq9Noise", StringComparison.OrdinalIgnoreCase) >= 0 || h.Path.Equals(otherNew, StringComparison.OrdinalIgnoreCase) || h.Path.Equals(sysFile, StringComparison.OrdinalIgnoreCase))) Check(tiers[h] == Tier.Judge, "불확실한 기록은 직접 판단(미리 체크 안 함): " + h.Path);
                var pick = rep.Hits.Where(h => tiers[h] == Tier.Recommend).ToList(); var before = BackupDirs();
                var res = Engine.Cleanup(pick, Engine.Desktop(CancellationToken.None), Quietly); log.AppendLine("     R2 정리: " + res.Replace("\r\n", " | "));
                Check(res.StartsWith("정리 성공 " + pick.Count + "개 / 실패 0개"), "기록으로 정리"); bk = NewBackup(before);
                Check(cu(ext, "") == oldId, "바뀐 파일 연결이 설치 전 값으로 돌아옴: " + cu(ext, ""));
                Check(cu(@"Software\Zq9Noise" + tag, "x") == "y" && Directory.Exists(otherNew) && File.Exists(sysFile), "불확실한 것은 그대로");
                var left = snap.Compare("", Quietly, CancellationToken.None, rec).Items.Where(i => i.Sure).ToList();
                Check(left.Count == 0, "설치 전 상태와 남은 차이 0개: " + string.Join(" / ", left.Select(i => i.Kind + " " + i.Path + " " + i.Value)));
                // ── 복원 ──
                var back = Engine.Restore(bk.Manifest, Quietly); log.AppendLine("     R2 복원: " + back.Replace("\r\n", " | ")); Check(back.Contains(" / 실패 0개"), "복원 결과");
                Check(Directory.Exists(app) && Directory.Exists(common) && Directory.Exists(dot) && cu(ext, "") == newId && has(RegistryHive.LocalMachine, RegistryView.Registry64, handler) && has(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\" + V), "복원: 폴더·키·바뀐 값이 정리 전으로 돌아옴");
                // 설치 뒤 사용자가 연결을 다른 것으로 바꿨으면 되돌리지 않음
                set(RegistryHive.CurrentUser, RegistryView.Registry64, ext, "", "UserChoice.doc");
                var rep2 = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); var rv = rep2.Hits.First(h => h.Kind == Engine.InstallRevert); Check(rv.Verdict == Verdict.Blocked, "설치 뒤 사용자가 바꾼 값은 그대로 둠: " + rv.Why);
                File.WriteAllText(Path.Combine(pf, V, "later.txt"), "x"); set(RegistryHive.CurrentUser, RegistryView.Registry64, hosts + @"\Hosts\OtherApp", "", "x");
                rep2 = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); var vf = rep2.Hits.First(h => h.Kind == "폴더" && h.Path.Equals(Path.Combine(pf, V), StringComparison.OrdinalIgnoreCase)); Check(vf.Verdict == Verdict.Confirm && Orphans.ForHit(vf) == Tier.Judge, "제작사 폴더에 나중에 다른 것이 생겼으면 직접 판단: " + vf.Why); var vh = rep2.Hits.First(h => h.Kind == Engine.InstallKey && h.Path.Equals(hosts, StringComparison.OrdinalIgnoreCase)); Check(vh.Verdict == Verdict.Confirm && Orphans.ForHit(vh) == Tier.Judge, "묶음 키에 나중에 다른 프로그램이 등록했으면 직접 판단: " + vh.Why);
                ok("R1·R2 설치 기록 왕복: 기록(" + t1 / 1000 + "초) → 비교(" + t2 / 1000 + "초) → 정리 " + pick.Count + "개 → 설치 전과 남은 차이 0개 → 복원, 바뀐 값 되돌리기, 불확실·사용자가 바꾼 값 보호");
            }
            finally
            {
                if (snap != null) snap.Dispose(); if (rec != null && rec.File != null) Engine.DeleteInstall(rec);
                Sc("delete " + svc);
                foreach (var d in new[] { Path.Combine(pf, V), common, pd, lnkDir, dot, otherNew, existing }) try { Directory.Delete(d, true); } catch { }
                try { File.Delete(sysFile); } catch { }
                foreach (var v in new[] { RegistryView.Registry64, RegistryView.Registry32 }) using (var b = Engine.Base(RegistryHive.LocalMachine, v)) foreach (var k in new[] { unKey, @"SOFTWARE\" + V, @"SOFTWARE\Classes\CLSID\" + guid, handler }) try { b.DeleteSubKeyTree(k, false); } catch { }
                try { using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(@"SOFTWARE\RegisteredApplications", true)) k.DeleteValue(A, false); } catch { }
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) foreach (var k in new[] { hosts, ext, @"Software\Classes\" + oldId, @"Software\Classes\" + newId, @"Software\Zq9Noise" + tag }) try { b.DeleteSubKeyTree(k, false); } catch { }
                if (bk != null) try { Engine.DeleteBackup(bk.Dir); } catch { }
            }
            using (var us = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)) Check(!us.GetSubKeyNames().Any(n => n.StartsWith(InstallSnapshot.HivePrefix)), "비교용 레지스트리 사본이 남지 않음");
        }

        /// <summary>R6: 가짜 Steam 라이브러리로 목록·제거 뒤 흔적·다른 게임 보호.</summary>
        internal static void V120SteamTests(Action<string> ok)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zq9Steam" + Guid.NewGuid().ToString("N").Substring(0, 6)), sa = Path.Combine(root, "steamapps"); string dir = null;
            Func<string, string, string, string> acf = (id, name, d) => "\"AppState\"\n{\n\"appid\" \"" + id + "\"\n\"name\" \"" + name + "\"\n\"installdir\" \"" + d + "\"\n\"SizeOnDisk\" \"2048000\"\n}";
            try
            {
                foreach (var d in new[] { @"common\Zq9 Game", @"common\Zq9 Other", @"shadercache\990001", @"workshop\content\990001", @"shadercache\990002" }) { Directory.CreateDirectory(Path.Combine(sa, d)); File.WriteAllText(Path.Combine(sa, d, "x.bin"), "x"); }
                string ud = Path.Combine(root, @"userdata\1234\990001"); Directory.CreateDirectory(Path.Combine(ud, "remote")); File.WriteAllText(Path.Combine(ud, @"remote\save1.sav"), "x");
                File.WriteAllText(Path.Combine(sa, "appmanifest_990001.acf"), acf("990001", "Zq9 Game", "Zq9 Game")); File.WriteAllText(Path.Combine(sa, "appmanifest_990002.acf"), acf("990002", "Zq9 Other", "Zq9 Other")); File.WriteAllText(Path.Combine(sa, "appmanifest_228980.acf"), acf("228980", "Steamworks Common Redistributables", "Steamworks Shared"));
                Steam.Override = root;
                var apps = Engine.Desktop(CancellationToken.None); var a = apps.FirstOrDefault(x => x.Steam == "990001");
                Check(a != null && a.Size == 2000 && Engine.Present(a) && a.Id == "steam|990001" && apps.First(x => x.Steam == "228980").Protected, "Steam 게임이 목록에 나오고 공용 구성요소는 보호");
                Check(!Engine.Scan(a, apps, CancellationToken.None, Quietly, false).Hits.Any(h => h.Allowed), "설치되어 있는 Steam 게임은 정리 불가");
                File.Delete(Path.Combine(sa, "appmanifest_990001.acf")); // Steam이 제거한 뒤
                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, Quietly, false); var can = rep.Hits.Where(h => h.Allowed && h.Reason == Steam.Reason).ToList();
                Check(can.Count == 4 && can.All(h => h.Verdict == Verdict.Safe), "제거 뒤 남은 게임 폴더·셰이더·창작마당·저장 폴더를 찾음: " + string.Join(" / ", rep.Hits.Select(h => h.Verdict + " " + h.Path + " " + h.Why)));
                Check(!rep.Hits.Any(h => h.Allowed && h.Path.Contains("990002") || h.Allowed && h.Path.EndsWith("Zq9 Other")), "다른 게임 폴더는 건드리지 않음");
                Orphans.TiersFor(rep); Check(can.First(h => h.Path.StartsWith(Path.Combine(root, "userdata"), StringComparison.OrdinalIgnoreCase)).Loss == 2, "게임 저장 폴더는 ⚠ 표시");
                var before = BackupDirs(); var res = Engine.Cleanup(can, Engine.Desktop(CancellationToken.None), Quietly); Check(res.StartsWith("정리 성공 4개 / 실패 0개"), "Steam 흔적 정리: " + res); dir = NewBackup(before).Dir;
                Check(!Directory.Exists(Path.Combine(sa, "common", "Zq9 Game")) && Directory.Exists(Path.Combine(sa, "common", "Zq9 Other")), "정리 뒤 다른 게임은 그대로");
                ok("R6 Steam 게임: 목록 표시, 제거 뒤 남은 폴더 4종류 정리, 다른 게임·공용 구성요소 보호(가짜 라이브러리)");
            }
            finally { Steam.Override = null; try { Directory.Delete(root, true); } catch { } if (dir != null) try { Engine.DeleteBackup(dir); } catch { } }
        }

        // ───────────────────────── B2 실제 설치 프로그램 시험 (시험 서버 전용) ─────────────────────────

        /// <summary>
        /// CleanUninstaller.exe --self-test-install 보고서 목록파일. 목록 한 줄: 이름|설치 파일|설치 옵션.
        /// 상태 기록 → 실제 설치 → 비교 → 한 번 실행 → 무인 제거 → 흔적 검사·정리(정리 추천만) → 설치 전과 남은 차이, 없어진 것(잘못 지운 것)을 셉니다.
        /// </summary>
        internal static int RealInstall(string report, string list)
        {
            var log = new StringBuilder(); int fail = 0, done = 0; Action save = () => { try { File.WriteAllText(report, log.ToString(), Encoding.UTF8); } catch { } };
            Action<string> say = s => { log.AppendLine(s); save(); };
            foreach (var line in File.ReadAllLines(list).Where(x => x.Trim().Length > 0))
            {
                var f = line.Split('|'); InstallSnapshot snap = null; InstallRecord rec = null;
                try
                {
                    say("── " + f[0] + " (" + Path.GetFileName(f[1]) + ")");
                    var sw = Stopwatch.StartNew(); snap = InstallSnapshot.Take(Quietly, CancellationToken.None, true); say("   상태 기록 " + sw.ElapsedMilliseconds + "ms, 파일·폴더 " + snap.Names.Count + "개"); Thread.Sleep(2500);
                    var limit = Stopwatch.StartNew(); int code = Engine.RunInstaller(f[1], f[2], () => limit.Elapsed.TotalMinutes > 5, snap.Images); say("   설치 종료 코드 " + code + ", " + limit.ElapsedMilliseconds + "ms");
                    sw.Restart(); rec = snap.Compare(f[1], Quietly, CancellationToken.None); say("   비교 " + sw.ElapsedMilliseconds + "ms: " + rec.Name + " — 확실 " + rec.Items.Count(i => i.Sure) + "개, 불확실 " + rec.Items.Count(i => !i.Sure) + "개, 제외 " + rec.Dropped + "개 (" + MainForm.Summary(rec) + ")");
                    foreach (var i in rec.Items.Where(i => !i.Sure || i.Kind == Engine.InstallRevert).Take(40)) say("     " + (i.Sure ? "되돌릴 값" : "불확실") + ": " + i.Kind + " " + i.Path + (i.Value != null && i.Kind != "폴더" ? " [" + i.Value + "]" : ""));
                    if (rec.Apps.Count == 0) { say("   결과: 건너뜀 — 설치 목록에 등록되지 않음(설치 실패로 보임)"); continue; }
                    Engine.SaveInstall(rec); done++;
                    var a = Engine.Desktop(CancellationToken.None).First(x => rec.Apps.Any(y => y.Key == x.Key && y.Name == x.Name) && x.Name == rec.Name);
                    // 한 번 실행
                    var exe = ShortcutExe(rec); if (exe != null) { say("   한 번 실행: " + exe); try { using (var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { Thread.Sleep(9000); } } catch (Exception e) { say("   실행 실패: " + e.Message); } foreach (var x in Engine.ProcessesUnder(rec.Dirs)) try { using (var p = Process.GetProcessById(x.Item1)) { p.Kill(); p.WaitForExit(5000); } } catch { } Thread.Sleep(1000); }
                    // 무인 제거
                    string kind; bool can = Silent.Command(a, out kind) != null; say("   무인 제거 종류: " + (can ? kind : "모름")); if (!can) { say("   결과: 실패 — 창 없이 제거할 수 없음"); fail++; continue; }
                    var trace = UninstallTrace.Begin(); Engine.Tracing = trace; limit.Restart(); try { code = Engine.Remove(a, true); } finally { Engine.Tracing = null; trace.Finish(); } say("   제거 종료 코드 " + code + ", " + limit.ElapsedMilliseconds + "ms, 목록에 " + (Engine.Present(a) ? "남아 있음" : "없음"));
                    if (Engine.Present(a)) { say("   결과: 실패 — 무인 제거가 끝나지 않음"); fail++; continue; }
                    // 제거 프로그램이 남긴 것
                    var c0 = snap.Compare(f[1], Quietly, CancellationToken.None, rec); var raw = c0.Items.Where(i => i.Sure).ToList(); var missing0 = Missing(snap);
                    say("   제거 프로그램만 돌렸을 때 남은 차이: " + raw.Count + "개"); foreach (var i in raw.Take(60)) say("     남음: " + i.Kind + " " + i.Hive + " " + i.Path + (i.Kind == "폴더" || i.Kind == Engine.InstallKey ? "" : " [" + i.Value + "]"));
                    var apps = Engine.Desktop(CancellationToken.None);
                    Engine.InstallsOff = true; Report guess; try { guess = Engine.Scan(a, apps, CancellationToken.None, Quietly, false, trace.Hits(a)); } finally { Engine.InstallsOff = false; }
                    int covered = raw.Count(i => guess.Hits.Any(h => h.Allowed && (string.Equals(h.Path, i.Path, StringComparison.OrdinalIgnoreCase) || Engine.Under(i.Path, h.Path) || Engine.Under(h.Path, i.Path))));
                    say("   기록 없이(이름·경로 추정) 찾은 것: " + covered + "/" + raw.Count + ", 추정 후보 " + guess.Hits.Count(h => h.Allowed) + "개");
                    var rep = Engine.Scan(a, apps, CancellationToken.None, Quietly, false, trace.Hits(a)); var tiers = Orphans.TiersFor(rep); var pick = rep.Hits.Where(h => tiers[h] == Tier.Recommend).ToList();
                    foreach (var h in rep.Hits) say("     후보: " + Tiers.Label(tiers[h]) + " | " + h.Kind + " | " + (Engine.IsInstallKind(h.Kind) ? Engine.InstallText(h) : Engine.IsRecordKind(h.Kind) ? Engine.RecordText(h) : h.Path) + " | " + h.Why);
                    if (pick.Count > 0) { var res = Engine.Cleanup(pick, apps, Quietly); say("   정리: " + res.Split('\n')[0].Trim() + " " + string.Join(" / ", res.Split('\n').Where(x => x.StartsWith("실패") || x.StartsWith("알림")).Select(x => x.Trim()))); }
                    var c1 = snap.Compare(f[1], Quietly, CancellationToken.None, rec); var left = c1.Items.Where(i => i.Sure).ToList();
                    var gone = Missing(snap).Except(missing0).Where(x => !Noise(x)).ToList();
                    foreach (var i in left) say("     정리 뒤에도 남음: " + i.Kind + " " + i.Hive + " " + i.View + " " + i.Path + " [" + i.Value + "] " + i.Why); foreach (var x in gone.Take(30)) say("     정리하면서 없어진 원래 항목: " + x);
                    bool good = left.Count == 0 && gone.Count == 0; if (!good) fail++;
                    say("   결과: " + (good ? "통과" : "실패") + " — " + f[0] + " " + kind + ": 제거 프로그램만 " + raw.Count + "개 남음 → 정리 후 " + left.Count + "개, 잘못 지운 것 " + gone.Count + "개");
                }
                catch (Exception e) { fail++; say("   결과: 실패 — " + e); }
                finally { if (snap != null) snap.Dispose(); if (rec != null && rec.File != null) Engine.DeleteInstall(rec); }
            }
            say(done == 0 ? "SKIP 설치된 프로그램 없음" : fail == 0 ? "PASS 실제 설치 프로그램 " + done + "개" : "FAIL " + fail + "개"); return fail == 0 ? 0 : 1;
        }

        static string ShortcutExe(InstallRecord r)
        {
            foreach (var d in Engine.ShortcutDirs()) try { foreach (var l in Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories)) { var t = Engine.Canon(Engine.LinkTarget(l)); if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && r.Dirs.Any(x => Engine.Under(t, x)) && !Regex.IsMatch(Path.GetFileName(t), @"unins|setup|update", RegexOptions.IgnoreCase) && File.Exists(t)) return t; } } catch { }
            return null;
        }

        static List<string> Missing(InstallSnapshot s) { return s.Names.Where(p => !File.Exists(p) && !Directory.Exists(p)).Concat(s.MissingKeys).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        static bool Noise(string p) { return Regex.IsMatch(p, @"\.(tmp|log|etl|lock|pf|json|db-wal|db-shm)$|\\(Temp|Cache|Caches|CrashDumps|WindowsUpdate|Docker|containerd|Google\\Update|GitHub|Actions?Runner|runner|runneradmin\\\.)", RegexOptions.IgnoreCase); }
    }
}
