using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class SelfTest
    {
        // ───────────────────────── 1.0.1 ─────────────────────────

        /// <summary>1.0.1 규칙(Windows 없이도 도는 것): I12 백업 없이 지우는 안내, I9 재부팅 대기 저장, I11 안내 문구, I7 도움말.</summary>
        internal static void V101RuleTests(Action<string> ok)
        {
            // I12: 제거 중 생긴 임시 항목이 백업 보관 안 되는 드라이브면 확인 창에 알림
            var trace = new Hit { Kind = "폴더", Path = @"R:\Temp\is-AB12C.tmp", Reason = UninstallTrace.Reason, Allowed = true, Verdict = Verdict.Safe };
            var normal = new Hit { Kind = "폴더", Path = @"R:\Games\Old", Reason = "등록 경로", Allowed = true, Verdict = Verdict.Safe };
            var keep = Engine.MovableTest;
            try
            {
                Engine.MovableTest = p => false;
                Check(Engine.NoBackupTrace(trace) && !Engine.NoBackupTrace(normal), "백업 없이 지우는 것은 '제거 중 생성' 항목뿐");
                var note = Engine.NoBackupNote(new[] { trace, normal });
                Check(note.Contains("1개") && note.Contains("백업 없이"), "확인 창 안내: " + note);
                Engine.MovableTest = p => true;
                Check(Engine.NoBackupNote(new[] { trace, normal }) == "", "보관 가능한 드라이브면 안내 없음");
            }
            finally { Engine.MovableTest = keep; }

            // I9: [나중에] 저장 → 같은 부팅이면 그대로, 재부팅했으면 지움
            string file = Path.Combine(Engine.Data, "reboot-pending.txt"); string saved = File.Exists(file) ? File.ReadAllText(file) : null;
            try
            {
                var boot = new DateTime(2026, 12, 20, 8, 30, 0);
                Engine.SaveReboot(new[] { "서비스 삭제 예약: Zq9Svc", "사용 중이던 파일 예약: a.lnk" }, boot);
                var same = Engine.LoadReboot(boot.AddMinutes(1));
                Check(same.Count == 2 && same[0].Contains("Zq9Svc"), "같은 부팅이면 재부팅 대기 이유 유지: " + same.Count);
                var after = Engine.LoadReboot(boot.AddHours(5));
                Check(after.Count == 0 && !File.Exists(file), "재부팅한 뒤에는 대기 표시를 지움");
                Check(Engine.LoadReboot(boot).Count == 0, "파일이 없으면 빈 목록");
                lock (Engine.RebootReasons)
                {
                    int n = Engine.RebootReasons.Count;
                    Engine.NeedReboot("Zq9 시험 이유"); Engine.NeedReboot("Zq9 시험 이유");
                    Check(Engine.RebootReasons.Count == n + 1, "같은 이유는 한 번만");
                    Engine.RebootReasons.Remove("Zq9 시험 이유");
                }
            }
            finally { try { if (saved != null) File.WriteAllText(file, saved); else File.Delete(file); } catch { } }

            // I11: 고르지 않고 누르면 무엇을 해야 하는지 알림
            Check(MainForm.NoSelection.Contains("Ctrl+클릭") && MainForm.NoSelection.Contains("Shift+클릭"), "선택 안내 문구");
            // I7: 도움말에 기본값 안내
            Check(HelpText.Guide.Contains("기본값") && HelpText.Guide.Contains("재부팅"), "사용 방법에 기본값·재부팅 안내");
            ok("1.0.1 규칙: I12 백업 없이 지우는 안내, I9 재부팅 대기 저장·재부팅 뒤 해제, I11 선택 안내, 도움말");
        }

        [DllImport("ntdll.dll")] static extern int NtSetInformationKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, int cls, ref long time, int len);

        /// <summary>키와 그 아래 키의 마지막 변경 시각을 옛날로(시험용).</summary>
        static void Backdate(RegistryKey k, DateTime when)
        {
            foreach (var n in k.GetSubKeyNames()) using (var s = k.OpenSubKey(n, true)) Backdate(s, when);
            long ft = when.ToFileTimeUtc();
            int st = NtSetInformationKey(k.Handle, 0, ref ft, 8);
            if (st != 0) throw new Exception("NtSetInformationKey 실패 0x" + st.ToString("X8"));
        }

        /// <summary>I10: 확인 필요 레지스트리 → 90일 넘게 안 바뀌고 가리키는 파일·폴더가 없으면 정리 추천. 최근 키·있는 경로를 가리키는 키·같은 주인 폴더가 보류된 키는 그대로.</summary>
        internal static void V101RegistryTests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), root = @"SOFTWARE\Zq9Reg" + tag, live = Path.Combine(Local, "Zq9Live" + tag);
            try
            {
                Directory.CreateDirectory(live);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64))
                {
                    using (var k = b.CreateSubKey(root + @"\Old")) { k.SetValue("Theme", "dark"); using (var s = k.CreateSubKey("Window")) s.SetValue("X", 10); }
                    using (var k = b.CreateSubKey(root + @"\Recent")) k.SetValue("Theme", "dark");
                    using (var k = b.CreateSubKey(root + @"\Live")) k.SetValue("InstallDir", live);
                    using (var k = b.CreateSubKey(root + @"\Gone")) k.SetValue("InstallDir", Path.Combine(Local, "Zq9Gone" + tag, "app.exe"));
                    var old = DateTime.Now.AddDays(-200);
                    foreach (var n in new[] { "Old", "Live", "Gone" }) using (var k = b.OpenSubKey(root + @"\" + n, true)) Backdate(k, old);
                }
                var owner = new App { Name = "Zq9Reg " + tag };
                Func<string, Hit> reg = n => new Hit { Kind = "레지스트리", Path = root + @"\" + n, Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64, Allowed = true, Verdict = Verdict.Confirm, Owner = owner, Why = "확인 필요: 시험" };
                string note; var now = DateTime.Now;
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.OpenSubKey(root + @"\Old"))
                    Check(Orphans.KeyChanged(k) < now.AddDays(-150), "키 변경 시각 읽기(하위 키 포함): " + Orphans.KeyChanged(k));
                Check(Orphans.RegStale(reg("Old"), now, out note), "오래되고 경로 없는 키 → 정리 추천: " + note);
                Check(!Orphans.RegStale(reg("Recent"), now, out note) && note.Contains("최근"), "최근에 바뀐 키 → 직접 판단: " + note);
                Check(!Orphans.RegStale(reg("Live"), now, out note) && note.Contains("지금 있는"), "있는 폴더를 가리키는 키 → 직접 판단: " + note);
                Check(Orphans.RegStale(reg("Gone"), now, out note), "없는 경로만 가리키는 키 → 정리 추천: " + note);
                log.AppendLine("     I10 판정: " + note);

                var h1 = reg("Old"); var folder = new Hit { Kind = "폴더", Path = @"C:\Zq9", Allowed = true, Verdict = Verdict.Confirm, Owner = owner };
                var map = new Dictionary<Hit, Tier> { { h1, Tier.Judge }, { folder, Tier.Recommend } };
                Orphans.RaiseRegistry(map, new[] { h1, folder }, now);
                Check(map[h1] == Tier.Recommend && h1.Why.Contains("90일"), "같은 주인 폴더가 정리 추천이면 레지스트리도 정리 추천");
                var h2 = reg("Old"); var map2 = new Dictionary<Hit, Tier> { { h2, Tier.Judge }, { folder, Tier.Judge } };
                Orphans.RaiseRegistry(map2, new[] { h2, folder }, now);
                Check(map2[h2] == Tier.Judge, "같은 주인 폴더를 직접 판단할 때는 레지스트리도 직접 판단으로 둠");
                var h3 = reg("Old"); h3.Verdict = Verdict.Safe; var map3 = new Dictionary<Hit, Tier> { { h3, Tier.Keep } };
                Orphans.RaiseRegistry(map3, new[] { h3 }, now);
                Check(map3[h3] == Tier.Keep, "직접 판단이 아닌 단계는 건드리지 않음");
                ok("I10 레지스트리 정리 추천: 오래된 키·없는 경로 → 추천, 최근 키·있는 경로·보류 폴더 → 직접 판단");
            }
            finally
            {
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(root, false); } catch { }
                try { Directory.Delete(live, true); } catch { }
            }
        }

        /// <summary>I12: 임시 폴더가 다른 드라이브(램디스크 등)여도 제거 중 생긴 흔적을 정리 — 보관 가능하면 그 드라이브에 백업, 불가능하면 백업 없이 삭제.</summary>
        internal static void V101TempDriveTests(Action<string> ok, StringBuilder log)
        {
            var other = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == DriveType.Fixed && !string.Equals(d.Name, Path.GetPathRoot(Engine.BackupRoot), StringComparison.OrdinalIgnoreCase));
            if (other == null) { log.AppendLine("INFO 다른 고정 디스크 없음 — I12 시험 생략"); return; }
            string tag = Guid.NewGuid().ToString("N").Substring(0, 5), temp = Path.Combine(other.Name, "Zq9Tmp" + tag);
            var keepMove = Engine.MovableTest;
            try
            {
                Directory.CreateDirectory(temp);
                UninstallTrace.TempOverride = temp;
                var owner = new App { Name = "Zq9 Ram " + tag, Publisher = "Zq9" };
                foreach (bool movable in new[] { false, true })
                {
                    Engine.MovableTest = movable ? (Func<string, bool>)null : p => false;
                    var trace = UninstallTrace.Begin(); Thread.Sleep(50);
                    string work = Path.Combine(temp, "is-Z" + (movable ? "M" : "N") + tag.Substring(0, 3) + ".tmp");
                    Directory.CreateDirectory(work); File.WriteAllText(Path.Combine(work, "_unins.tmp"), "x");
                    trace.Finish();
                    var rep = Engine.Scan(owner, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), false, trace.Hits(owner));
                    var h = rep.Hits.FirstOrDefault(x => string.Equals(x.Path, Engine.Canon(work), StringComparison.OrdinalIgnoreCase));
                    string why; var v = h == null ? Verdict.Blocked : Engine.Judge(h, Engine.Ctx.Build(owner, new List<App>()), out why);
                    Check(h != null && h.Allowed && v == Verdict.Safe, "다른 드라이브 임시 폴더 흔적도 정리 가능: " + (h == null ? "없음" : h.Verdict + " " + h.Why));
                    Check(movable ? !h.Why.Contains("백업 없이") : h.Why.Contains("백업 없이"), "보관 불가 드라이브 설명: " + h.Why);
                    var before = BackupDirs();
                    var res = Engine.Cleanup(new List<Hit> { h }, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                    log.AppendLine("     I12(" + (movable ? "보관 가능" : "보관 불가") + "): " + res.Replace("\r\n", " | "));
                    Check(res.StartsWith("정리 성공 1개") && !Directory.Exists(work), "정리됨: " + res);
                    if (movable)
                    {
                        var bk = NewBackup(before); string store = Path.Combine(other.Name, Engine.StoreName, Path.GetFileName(bk.Dir));
                        Check(Directory.Exists(store), "그 드라이브 안 보관 위치에 백업: " + store);
                        Engine.DeleteBackup(bk.Dir);
                    }
                    else Check(res.Contains("삭제(백업 없음)"), "백업 없이 삭제했다고 표시");
                }
                ok("I12 다른 드라이브 임시 폴더(" + other.Name.TrimEnd('\\') + "): 보관 가능 → 그 드라이브에 백업, 보관 불가(램디스크 흉내) → 백업 없이 삭제");
            }
            finally
            {
                UninstallTrace.TempOverride = null; Engine.MovableTest = keepMove;
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>I7·I8·I11 화면 동작: 선택 안내, 화면 설정 기본값, PC 정리 기본값, 결과창 기본값, 설명 열 채우기.</summary>
        internal static void V101UiTests(Action<string> ok)
        {
            string prefs = Path.Combine(Engine.Data, "view-v2.txt"); string saved = File.Exists(prefs) ? File.ReadAllText(prefs) : null;
            try
            {
                using (var f = new MainForm { NoAutoLoad = true })
                {
                    f.StartPosition = System.Windows.Forms.FormStartPosition.Manual; f.Location = new System.Drawing.Point(0, 0);
                    f.Show(); System.Windows.Forms.Application.DoEvents();
                    var said = f.TestReady();
                    Check(said.Count == 3 && said[0] == MainForm.NoSelection && said[1].StartsWith("다른 작업이 진행 중입니다: 남은 흔적 검사 중") && said[2] == "결과=False/False", "I11 조용히 끝나지 않음: " + string.Join(" / ", said));
                    var view = f.TestResetView();
                    Check(view == "False,False,False,True,False,False,0,False,True", "I7 화면 설정 기본값: " + view);
                    f.ShowTab(2); System.Windows.Forms.Application.DoEvents();
                    var clean = f.TestCleanDefaults();
                    Check(clean == "True/True", "I7 PC 정리 기본값(체크·뺀 파일 복원): " + clean);
                    Check(f.TestFill(), "I8 설명 열이 남는 너비를 채움");
                    f.Close();
                }
                var owner = new App { Name = "Zq9 Default" };
                var rep = new Report();
                rep.Hits.Add(new Hit { Kind = "폴더", Path = @"C:\Zq9\A", Verdict = Verdict.Safe, Allowed = true, Why = "안전", Reason = "등록 경로", Owner = owner });
                rep.Hits.Add(new Hit { Kind = "폴더", Path = @"C:\Zq9\B", Verdict = Verdict.Confirm, Allowed = true, Why = "확인 필요", Reason = "이름 일치", Owner = owner });
                rep.Hits.Add(new Hit { Kind = "폴더", Path = @"C:\Zq9\C", Verdict = Verdict.Blocked, Allowed = false, Why = "보호", Reason = "이름 일치", Owner = owner });
                using (var r = new ResultForm(owner, rep, false, false, null))
                {
                    r.Show(); System.Windows.Forms.Application.DoEvents();
                    int first = r.CheckedCount;
                    r.TestUncheck(); int none = r.CheckedCount; r.ResetDefault();
                    // 1.2.2 Q5: 체크 1/2(일부) → 모두 체크 → 모두 해제, 정리 불가는 제외
                    var hc = r.HeadCheck; bool part = hc.CheckState == System.Windows.Forms.CheckState.Indeterminate; hc.Toggle(); int allOn = r.CheckedCount; hc.Toggle(); int allOff = r.CheckedCount; r.ResetDefault();
                    Check(part && allOn == 2 && allOff == 0, "1.2.2 머리글 체크 상자: 일부 " + part + ", 모두 " + allOn + ", 해제 " + allOff); Check(r.ColumnsFit, "1.2.2 결과창 열이 창 너비 안에 들어옴(가로 스크롤 없음)");
                    r.TopMost = true; Pump(); var seen = hc.TestOnScreen(); Check(seen == "", "1.2.2 머리글 체크 상자가 화면에 보임: " + seen);
                    hc.TestMouse(); int m1 = r.CheckedCount; hc.TestMouse(); int m2 = r.CheckedCount; r.ResetDefault();
                    Check(m1 == 2 && m2 == 0, "1.2.2 마우스로 눌러 모두 선택 " + m1 + " → 해제 " + m2);
                    ok("1.2.2 머리글 체크 상자: 실제 화면에 보임, 마우스로 모두 선택 → 모두 해제(정리 불가 제외)");
                    Check(first == 1 && none == 0 && r.CheckedCount == 1, "I7 결과창 기본값: 처음 체크 " + first + "개 → " + r.CheckedCount + "개");
                    r.Close();
                }
                ok("1.0.1 화면: 선택 안내·작업 중 안내, 화면 설정 기본값, PC 정리 기본값, 결과창 기본값, 설명 열 채우기");
            }
            finally { try { if (saved != null) File.WriteAllText(prefs, saved); else File.Delete(prefs); } catch { } }
        }
    }
}
