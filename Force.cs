using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CleanUninstaller
{
    static partial class Engine
    {
        /// <summary>P2-F: 이 폴더들 안에서 실행 중인 프로세스(번호·실행 파일). Windows 폴더는 제외.</summary>
        internal static List<Tuple<int, string>> ProcessesUnder(List<string> dirs)
        {
            var r = new List<Tuple<int, string>>();
            if (dirs == null || dirs.Count == 0) return r;
            string win = Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    try
                    {
                        if (p.Id == Process.GetCurrentProcess().Id) continue;
                        IntPtr h = OpenProcess(0x1000, false, p.Id); if (h == IntPtr.Zero) continue;
                        try
                        {
                            var sb = new StringBuilder(1024); int len = sb.Capacity;
                            if (!QueryFullProcessImageName(h, 0, sb, ref len)) continue;
                            var img = Canon(sb.ToString(0, len));
                            if (img.Length > 0 && !Under(img, win) && dirs.Any(d => Under(img, d))) r.Add(Tuple.Create(p.Id, img));
                        }
                        finally { CloseHandle(h); }
                    }
                    catch { }
                }
            return r;
        }

        /// <summary>P2-F: 강제 제거할 수 있는지. 안 되면 이유(사용자에게 보여 줄 문장).</summary>
        internal static string ForceBlock(App a)
        {
            if (a.Protected) return "보호 항목(Windows·공용 구성요소)은 강제 제거하지 않습니다.";
            if (a.Store) return "스토어 앱은 Windows [설정 → 앱]에서 제거하세요.";
            if (a.Hidden) return "다른 프로그램에 딸린 하위 구성요소입니다. 본 프로그램을 제거하세요.";
            if (a.Msi) return "MSI로 설치된 프로그램은 강제 제거하지 않습니다(Windows 설치 관리자 정보가 꼬일 수 있음).\r\n제거가 안 되면 Microsoft의 '프로그램 설치 및 제거 문제 해결사'를 쓰세요.";
            if (!CanRemoveRegistration(a)) return "등록 정보 형식이 달라 강제 제거할 수 없습니다.";
            return null;
        }

        /// <summary>강제 제거 근거가 되는 폴더(등록 위치·아이콘·제거 명령 폴더 중 허용되는 것).</summary>
        internal static List<string> ForceDirs(App a) { return Ctx.Build(a, new List<App>(), new List<string>(), null).Registered; }
    }

    /// <summary>
    /// P2-F 강제 제거 (0.9.0): 제거 프로그램이 없거나 고장 난 프로그램. 제거 프로그램을 실행하지 않고
    /// ① (원하면) 그 폴더에서 실행 중인 프로세스 종료 ② 흔적 검사(등록이 남아 있어도 이 모드에서만 허용) ③ 결과창에서 골라 백업 후 정리 ④ 마지막에 등록 정보 제거.
    /// 보호 항목·스토어 앱·하위 구성요소·MSI·같은 위치를 쓰는 다른 프로그램은 계속 막습니다. 모든 정리는 백업되어 [백업 관리]로 되돌릴 수 있습니다.
    /// </summary>
    partial class MainForm
    {
        async Task ForceSelected()
        {
            List<App> ch; if (!Ready(out ch)) return; var a = ch[0];
            await ForceRemove(a, null);
        }

        internal async Task ForceRemove(App a, string reason)
        {
            var block = Engine.ForceBlock(a);
            if (block != null) { Info(block); return; }
            if (!Ask((reason != null ? reason + "\r\n\r\n" : "") + "[강제 제거] " + a.Name + "\r\n\r\n제거 프로그램을 실행하지 않고 CleanUninstaller가 직접 정리합니다.\r\n1) 그 폴더에서 실행 중인 프로그램이 있으면 종료할지 묻습니다.\r\n2) 남은 파일·폴더·레지스트리·서비스·바로가기를 검사해 보여 줍니다.\r\n3) 고른 것만 백업한 뒤 정리하고, 마지막에 프로그램 목록의 등록 정보를 지웁니다.\r\n\r\n모두 [도구 → 백업 관리]로 되돌릴 수 있습니다. 계속할까요?")) return;
            Engine.Log("강제 제거 시작: " + a.Name);
            var dirs = Engine.ForceDirs(a);
            var procs = await Run("실행 중인 프로그램 확인", false, (t, p) => Engine.ProcessesUnder(dirs));
            if (procs.Count > 0)
            {
                var names = procs.Select(x => Path.GetFileName(x.Item2)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (Ask("이 프로그램 폴더에서 실행 중인 프로그램이 있습니다:\r\n" + string.Join(", ", names.Take(10)) + "\r\n\r\n종료할까요? (저장하지 않은 작업은 사라질 수 있습니다)\r\n[아니요]를 누르면 실행 중인 파일은 정리 대상에서 빠집니다."))
                {
                    int killed = await Run("실행 중인 프로그램 종료", false, (t, p) =>
                    {
                        int n = 0;
                        foreach (var x in procs) try { using (var pr = Process.GetProcessById(x.Item1)) { pr.Kill(); pr.WaitForExit(5000); n++; } } catch { }
                        return n;
                    });
                    Engine.Log("강제 제거: 프로세스 종료 " + killed + "/" + procs.Count + " — " + string.Join(", ", names));
                }
            }
            a.ForceMode = true;
            try { await Inspect(a, true, false); }
            finally { a.ForceMode = false; }
            await Reload();
            ShowDone();
        }
    }
}
