using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CleanUninstaller
{
    /// <summary>
    /// R5 (1.2.0) 무인 제거: 제거 프로그램의 종류를 알아내 그 프로그램이 원래 지원하는 "조용한" 옵션으로 실행합니다.
    /// 화면의 버튼을 대신 누르지 않으므로 제거하는 동안에도 PC를 쓸 수 있습니다. 종류를 모르면 null → 지금처럼 창을 띄웁니다.
    /// </summary>
    static class Silent
    {
        /// <summary>창 없이 제거하는 명령. kind: MSI·등록된 조용한 명령·Inno Setup·NSIS. 모르면 null.</summary>
        internal static string Command(App a, out string kind)
        {
            kind = "";
            if (a.Protected || a.Steam.Length > 0) return null;
            if (a.Store) { kind = "스토어 앱"; return ""; }
            if (a.Msi) { kind = "MSI"; return "/qn"; }
            if (a.Quiet.Length > 0 && Usable(a.Quiet)) { kind = "등록된 조용한 명령"; return a.Quiet; }
            string exe = Engine.Exe(a.Command); if (exe.Length == 0 || !File.Exists(exe)) return null;
            kind = KindOf(exe, a.Key);
            if (kind == "Inno Setup") return Append(a.Command, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART");
            if (kind == "NSIS") return Append(a.Command, "/S");
            kind = ""; return null;
        }

        /// <summary>제거 실행 파일로 종류 판별. Inno: unins000.exe + 같은 이름의 .dat. NSIS: 실행 파일 안의 표시.</summary>
        internal static string KindOf(string exe, string key)
        {
            var name = Path.GetFileName(exe);
            if (Regex.IsMatch(name, @"^unins\d{3}\.exe$", RegexOptions.IgnoreCase) && (File.Exists(Path.ChangeExtension(exe, ".dat")) || (key ?? "").EndsWith("_is1", StringComparison.OrdinalIgnoreCase))) return "Inno Setup";
            return HasNsisMark(exe) ? "NSIS" : "";
        }

        internal static bool HasNsisMark(string exe)
        {
            try
            {
                using (var f = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buf = new byte[(int)Math.Min(f.Length, 3 * 1024 * 1024)]; int n = 0, r; while (n < buf.Length && (r = f.Read(buf, n, buf.Length - n)) > 0) n += r;
                    var s = Encoding.GetEncoding(28591).GetString(buf, 0, n);
                    return s.IndexOf("NullsoftInst", StringComparison.Ordinal) >= 0 || s.IndexOf("Nullsoft.NSIS.exehead", StringComparison.Ordinal) >= 0;
                }
            }
            catch { return false; }
        }

        static bool Usable(string cmd) { var e = Engine.Exe(cmd); return e.Length > 0 && File.Exists(e) && !e.EndsWith("\\msiexec.exe", StringComparison.OrdinalIgnoreCase); }

        /// <summary>이미 있는 옵션은 다시 붙이지 않습니다. 따옴표 없는 경로도 그대로(실행할 때 .exe까지로 나눔).</summary>
        internal static string Append(string cmd, string args)
        {
            var have = new HashSet<string>(Regex.Split(cmd.Trim(), @"\s+").Where(x => x.StartsWith("/")), StringComparer.OrdinalIgnoreCase);
            var add = args.Split(' ').Where(x => !have.Contains(x)).ToArray();
            return add.Length == 0 ? cmd.Trim() : cmd.Trim() + " " + string.Join(" ", add);
        }
    }
}
