using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class SelfTest
    {
        /// <summary>1.2.1 규칙: 언제 묻고 언제 묻지 않는지.</summary>
        internal static void V121RuleTests(Action<string> ok)
        {
            Check(MainForm.AsksItself(new App { Name = "X", Msi = true }) && MainForm.AsksItself(new App { Name = "X", Steam = "10" }), "MSI·Steam은 스스로 물음 → 바로 시작");
            Check(!MainForm.AsksItself(new App { Name = "X", Store = true }) && !MainForm.AsksItself(new App { Name = "X", Command = "\"C:\\Zq9None\\Update.exe\" --uninstall -s" }) && !MainForm.AsksItself(new App { Name = "X", Command = "\"C:\\Zq9None\\u.exe\"" }), "스토어 앱·조용한 옵션·모르는 종류는 우리가 먼저 물음");
            var a = new Hit { Kind = "폴더", Path = "a" }; var b = new Hit { Kind = "폴더", Path = "b" }; var tiers = new Dictionary<Hit, Tier> { { a, Tier.Recommend }, { b, Tier.Judge } };
            Check(MainForm.CleanQuestion(new List<Hit> { a }, tiers) == null, "추천 항목만이면 정리 전에 묻지 않음");
            Check((MainForm.CleanQuestion(new List<Hit> { a, b }, tiers) ?? "").Contains("1개가 포함"), "직접 판단 항목이 있으면 물음");
            a.Loss = 2; a.LossText = "게임 저장(진행 기록)이 사라짐"; Check((MainForm.CleanQuestion(new List<Hit> { a }, tiers) ?? "").Contains("⚠"), "되살리기 어려운 항목이 있으면 물음");
            Check(!MainForm.NeedsAttention("정리 성공 2개 / 실패 0개\r\n백업: x\r\n성공: 폴더 a") && MainForm.NeedsAttention("정리 성공 1개 / 실패 1개\r\n백업: x\r\n실패: 폴더 a") && MainForm.NeedsAttention("정리 성공 1개 / 실패 0개\r\n백업: x\r\n예약: 파일 a"), "실패·예약이 있을 때만 결과 창");
            Check(HeaderCheck.StateOf(3, 0) == CheckState.Unchecked && HeaderCheck.StateOf(3, 1) == CheckState.Indeterminate && HeaderCheck.StateOf(3, 3) == CheckState.Checked && HeaderCheck.StateOf(0, 0) == CheckState.Unchecked, "1.2.2 머리글 체크 상자 상태");
            var sh = ResultForm.Shorten(@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Store [C:\Games\X\game.exe]", x => x.Length <= 40); Check(sh.Length <= 40 && sh.StartsWith("HKCU") && sh.EndsWith(@"game.exe]"), "1.2.2 긴 경로는 끝이 보이게: " + sh);
            ok("1.2.1 규칙: 제거·정리 전에 꼭 필요할 때만 묻기");
        }

        /// <summary>가짜 제거 프로그램(시험용): 자기 등록만 지우고 폴더는 남김.</summary>
        internal static int FakeUninstall(string name)
        {
            using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(Engine.Uninstall + "\\" + name, false); return 0;
        }

        /// <summary>실제 화면으로 처음부터 끝까지: [제거] → (모르는 종류라 한 번 물음) → 가짜 제거 프로그램 실행 → 결과창 [선택 항목 정리] → 더 묻지 않고 정리 → 상태 줄.</summary>
        internal static void V121FlowTests(Action<string> ok, StringBuilder log)
        {
            string name = "Zq9Quick" + Guid.NewGuid().ToString("N").Substring(0, 6), dir = Path.Combine(Local, name), data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), name), exe = Path.Combine(dir, "remove.exe");
            var asked = new List<string>(); var said = new List<string>(); int windows = 0, modes = 0; string status = "", error = null; var before = BackupDirs();
            try
            {
                Directory.CreateDirectory(dir); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "cache.log"), "x"); File.Copy(Application.ExecutablePath, exe);
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(Engine.Uninstall + "\\" + name)) { k.SetValue("DisplayName", name); k.SetValue("Publisher", "Zq9"); k.SetValue("InstallLocation", dir); k.SetValue("UninstallString", "\"" + exe + "\" --self-test-uninstall " + name); }
                lock (Engine.RebootReasons) { log.AppendLine("     앞선 시험이 남긴 재부팅 이유 " + Engine.RebootReasons.Count + "개 비움"); Engine.RebootReasons.Clear(); } Engine.ExplorerRestart = false;
                using (var f = new MainForm { NoAutoLoad = true })
                {
                    f.AskHook = t => { asked.Add(t); return true; }; f.InfoHook = t => said.Add(t);
                    var click = new Timer { Interval = 300 }; click.Tick += (s, e) => { foreach (var o in Application.OpenForms.Cast<Form>().ToList()) { if (o is ResultForm) { windows++; ((ResultForm)o).TestClean(); } else if (o.Text == "제거 방식") { modes++; o.Close(); } } };
                    var guard = new Timer { Interval = 80000 }; guard.Tick += (s, e) => { error = "시간 초과 — 열린 창: " + string.Join(", ", Application.OpenForms.Cast<Form>().Select(o => o.Text)); foreach (var o in Application.OpenForms.Cast<Form>().ToList()) o.Close(); };
                    f.Shown += async (s, e) =>
                    {
                        try { click.Start(); guard.Start(); if (!await f.TestPick(name)) { error = "목록에서 찾지 못함"; return; } await f.RemoveSelected(false, false); status = f.TestStatus; }
                        catch (Exception x) { error = x.ToString(); }
                        finally { click.Dispose(); guard.Dispose(); f.Close(); }
                    };
                    Application.Run(f);
                }
                log.AppendLine("     1.2.1 물은 창 " + asked.Count + "개: " + string.Join(" / ", asked.Select(x => x.Replace("\r\n", " "))) + " | 알림 창 " + said.Count + "개: " + string.Join(" / ", said.Select(x => x.Replace("\r\n", " "))) + " | 결과창 " + windows + "번 | 상태 줄: " + status);
                Check(error == null, "제거 흐름 오류: " + error);
                Check(modes == 0, "하나를 제거할 때 제거 방식 창이 뜨지 않음"); Check(asked.Count == 1 && asked[0].StartsWith("제거할까요?"), "물은 창은 제거 확인 한 번뿐");
                Check(windows == 1 && said.Count == 0, "결과창 한 번, 끝난 뒤 알림 창 없음"); Check(status.StartsWith("✔ " + name) && status.Contains("남은 흔적 없음"), "상태 줄에 결과: " + status);
                Check(!Directory.Exists(dir) && !Directory.Exists(data), "남은 폴더까지 정리됨");
                ok("1.2.1 화면 흐름: 제거 → 결과창 → 정리까지 중간 창 없이, 결과는 상태 줄에");
            }
            finally
            {
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(Engine.Uninstall + "\\" + name, false); } catch { }
                foreach (var d in new[] { dir, data }) try { Directory.Delete(d, true); } catch { }
                foreach (var d in Engine.Backups().Where(x => !before.Contains(x.Dir)).ToList()) try { Engine.DeleteBackup(d.Dir); } catch { }
            }
        }
    }
}
