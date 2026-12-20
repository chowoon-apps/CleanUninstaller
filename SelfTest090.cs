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
    /// <summary>0.9.0 시험: P2-F 강제 제거.</summary>
    static partial class SelfTest
    {
        internal static void V090RuleTests(Action<string> ok)
        {
            Check(Engine.ForceBlock(new App { Name = "x", Protected = true }) != null, "보호 항목 강제 제거 막음");
            Check(Engine.ForceBlock(new App { Name = "x", Store = true }) != null, "스토어 앱 강제 제거 막음");
            Check(Engine.ForceBlock(new App { Name = "x", Hidden = true }) != null, "하위 구성요소 강제 제거 막음");
            Check((Engine.ForceBlock(new App { Name = "x", Msi = true }) ?? "").Contains("문제 해결사"), "MSI는 막고 대안 안내");
            foreach (var tab in new[] { "[프로그램]", "[남은 흔적]", "[PC 정리]", "[시작 프로그램]", "[폴더 분석]", "백업 관리", "삭제해도 될까?", "강제 제거", "업데이트 확인" })
                Check(HelpText.Guide.Contains(tab), "사용 방법에 " + tab + " 설명");
            ok("P2-F 강제 제거 대상 규칙: 보호 항목·스토어 앱·하위 구성요소·MSI는 막음(MSI는 대안 안내) / 1.0.0 사용 방법이 탭 5개·백업·판단 카드·강제 제거·업데이트를 모두 설명");
        }

        /// <summary>Windows: 제거 프로그램이 없는 가짜 프로그램(실행 중 프로세스·서비스·바로가기 포함)을 강제 제거 → 복원, 실패하면 등록 정보는 남김.</summary>
        internal static void V090ForceTests(Action<string> ok, StringBuilder log)
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 6), name = "Zq9Force " + tag, loc = Path.Combine(Local, "Programs", "Zq9Force" + tag);
            string key = Engine.Uninstall + @"\Zq9Force" + tag, svc = "Zq9ForceSvc" + tag, lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name + ".lnk");
            string app = Path.Combine(loc, "app.exe"); Process run = null; var made = new List<string>();
            try
            {
                Directory.CreateDirectory(loc);
                File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), app); File.Copy(Path.Combine(Engine.Sys, "PING.EXE"), Path.Combine(loc, "svc.exe")); File.WriteAllText(Path.Combine(loc, "data.cfg"), "cfg");
                using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) using (var k = b.CreateSubKey(key))
                { k.SetValue("DisplayName", name); k.SetValue("Publisher", "Zq9 Force"); k.SetValue("InstallLocation", loc); k.SetValue("DisplayIcon", app); k.SetValue("UninstallString", "\"" + Path.Combine(loc, "unins000.exe") + "\""); }
                MakeShortcut(lnk, app);
                Check(Sc("create " + svc + " binPath= \"" + Path.Combine(loc, "svc.exe") + "\" start= demand") == 0, "시험 서비스 만들기");
                run = Process.Start(new ProcessStartInfo(app, "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
                Thread.Sleep(500);

                var a = Engine.Desktop(CancellationToken.None).First(x => x.Name == name);
                Check(Engine.ForceBlock(a) == null, "강제 제거 가능 대상");
                var normal = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), true);
                var nf = normal.Hits.FirstOrDefault(h => h.Kind == "폴더" && string.Equals(h.Path, Engine.Canon(loc), StringComparison.OrdinalIgnoreCase));
                Check(nf != null && !nf.Allowed && nf.Why.Contains("강제 제거"), "강제 제거 모드가 아니면 등록이 남은 프로그램 폴더는 막고 [강제 제거] 안내: " + (nf == null ? "없음" : nf.Why));
                var procs = Engine.ProcessesUnder(Engine.ForceDirs(a));
                Check(procs.Any(p => p.Item1 == run.Id), "그 폴더에서 실행 중인 프로세스 찾기: " + procs.Count);
                a.ForceMode = true;
                var busyRep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), true);
                var bf = busyRep.Hits.First(h => h.Kind == "폴더" && string.Equals(h.Path, Engine.Canon(loc), StringComparison.OrdinalIgnoreCase));
                Check(!bf.Allowed && bf.Why.Contains("실행 중"), "실행 중이면 폴더는 막음: " + bf.Why);
                foreach (var p in procs) using (var pr = Process.GetProcessById(p.Item1)) { pr.Kill(); pr.WaitForExit(5000); }
                run.Dispose(); run = null;

                var rep = Engine.Scan(a, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), true);
                foreach (var h in rep.Hits) log.AppendLine("     강제 제거 후보: " + h.Verdict + " | " + h.Kind + " | " + h.Path + " | " + h.Why);
                Func<string, Hit> kind = k => rep.Hits.FirstOrDefault(h => h.Kind == k && h.Allowed);
                Check(kind("폴더") != null && kind("등록 정보") != null && kind("바로가기") != null && rep.Hits.Any(h => h.Kind == "서비스" && h.Allowed && h.Path.EndsWith(svc)), "강제 제거 후보: 폴더·서비스·바로가기·등록 정보");
                Check(kind("등록 정보").Verdict == Verdict.Safe && kind("폴더").Verdict == Verdict.Safe, "폴더·등록 정보는 안전(미리 체크)");
                var pick = rep.Hits.Where(h => h.Allowed).ToList();
                var b0 = BackupDirs();
                var res = Engine.Cleanup(pick, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + res.Replace("\r\n", "\r\n     "));
                var lines = res.Split(new[] { "\r\n" }, StringSplitOptions.None).Where(x => x.StartsWith("성공:")).ToList();
                Check(res.StartsWith("정리 성공 " + pick.Count + "개 / 실패 0개") && lines.Last().Contains("등록 정보"), "모두 정리, 등록 정보는 마지막");
                Check(!Engine.Present(a) && !Directory.Exists(loc) && !File.Exists(lnk) && Sc("query " + svc) != 0, "목록·폴더·바로가기·서비스 모두 사라짐");
                var bk = NewBackup(b0);
                var rr = Engine.Restore(bk.Manifest, new Progress<string>(_ => { }));
                log.AppendLine("     " + rr.Split('\r')[0]);
                Check(Engine.Present(a) && File.Exists(Path.Combine(loc, "data.cfg")) && File.Exists(lnk), "복원: 목록·폴더·바로가기 되돌림");
                ok("P2-F 강제 제거: 제거 프로그램 없이 실행 중 프로세스 확인·종료 → 폴더·서비스·바로가기 정리 → 마지막에 목록 등록 정보 제거, 모두 복원 가능");

                // 앞 항목이 실패하면 등록 정보는 남김
                var a2 = Engine.Desktop(CancellationToken.None).First(x => x.Name == name); a2.ForceMode = true;
                var rep2 = Engine.Scan(a2, Engine.Desktop(CancellationToken.None), CancellationToken.None, new Progress<string>(_ => { }), true);
                var pick2 = rep2.Hits.Where(h => h.Allowed && (h.Kind == "폴더" || h.Kind == "등록 정보")).ToList();
                string res2; var b1 = BackupDirs();
                using (new FileStream(Path.Combine(loc, "data.cfg"), FileMode.Open, FileAccess.Read, FileShare.None))
                    res2 = Engine.Cleanup(pick2, Engine.Desktop(CancellationToken.None), new Progress<string>(_ => { }));
                log.AppendLine("     " + res2.Replace("\r\n", "\r\n     "));
                Check(res2.Contains("남겨 둠: 등록 정보") && Engine.Present(a2) && Directory.Exists(loc), "폴더 정리가 실패하면 등록 정보는 남겨 다시 시도 가능");
                var nb = Engine.Backups().FirstOrDefault(x => !b1.Contains(x.Dir)); if (nb != null) Engine.DeleteBackup(nb.Dir);
                Engine.DeleteBackup(bk.Dir);
                ok("P2-F 강제 제거: 앞 항목이 실패하면 등록 정보는 남김(목록에 남아 다시 시도 가능)");
            }
            finally
            {
                try { if (run != null) { run.Kill(); run.WaitForExit(); } } catch { }
                try { Sc("delete " + svc); } catch { }
                try { File.Delete(lnk); } catch { }
                try { using (var b = Engine.Base(RegistryHive.CurrentUser, RegistryView.Registry64)) b.DeleteSubKeyTree(key, false); } catch { }
                try { using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64)) b.DeleteSubKeyTree(@"SYSTEM\CurrentControlSet\Services\" + svc, false); } catch { }
                try { Directory.Delete(loc, true); } catch { }
            }
        }
    }
}
