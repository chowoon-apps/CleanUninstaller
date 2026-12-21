using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class Engine
    {
        public const string AutorunReason = "끊어진 자동 실행";
        public const string BrokenReason = "끊어진 연결";
        internal static readonly string[] RunKeys = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run" };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool MoveFileEx(string from, string to, int flags);

        /// <summary>다른 프로그램이 열어 둔(공유 안 함) 파일인지.</summary>
        internal static bool InUse(string p) { try { using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None)) return false; } catch (IOException) { return true; } catch { return false; } }

        const string SessionManager = @"SYSTEM\CurrentControlSet\Control\Session Manager";

        /// <summary>P2-B: 재부팅 이동 예약 목록에서 이 파일의 예약을 뺍니다.</summary>
        internal static bool CancelPending(string src)
        {
            using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(SessionManager, true))
            {
                var list = k == null ? null : k.GetValue("PendingFileRenameOperations") as string[];
                if (list == null) return false;
                var keep = new List<string>(); bool removed = false;
                for (int i = 0; i < list.Length; i++)
                    if (!removed && PendingIs(list[i], src) && i + 1 < list.Length) { removed = true; i++; } else keep.Add(list[i]);
                if (!removed) return false;
                if (keep.Count == 0) k.DeleteValue("PendingFileRenameOperations", false); else k.SetValue("PendingFileRenameOperations", keep.ToArray(), RegistryValueKind.MultiString);
                return true;
            }
        }

        /// <summary>예약 목록 한 줄이 이 파일인지. 새 Windows는 앞에 "*1"(플래그), 덮어쓰기 대상은 "!"를 붙입니다(0.8.0 시험 서버에서 확인).</summary>
        static bool PendingIs(string entry, string src)
        {
            var e = Regex.Replace(entry ?? "", @"^\*\d+", "").TrimStart('!');
            return CI.Equals(e, @"\??\" + src);
        }

        /// <summary>재부팅 이동 예약이 지금 등록되어 있는지(시험·표시용).</summary>
        internal static bool IsPending(string src)
        {
            using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(SessionManager))
            {
                var list = k == null ? null : k.GetValue("PendingFileRenameOperations") as string[];
                return list != null && list.Any(x => PendingIs(x, src));
            }
        }

        internal static List<string> PendingList()
        {
            using (var b = Base(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(SessionManager))
                return ((k == null ? null : k.GetValue("PendingFileRenameOperations") as string[]) ?? new string[0]).ToList();
        }

        /// <summary>재부팅이 지나 예약 이동이 끝난 항목을 "moved"로 바꿉니다. 바뀌면 true.</summary>
        internal static bool ResolvePending(string dir, List<Backup> entries)
        {
            bool changed = false;
            foreach (var e in entries.Where(x => x.State == "reboot-pending"))
                try { if (!File.Exists(e.Path) && File.Exists(StoredAt(e, dir))) { e.State = "moved"; changed = true; } } catch { }
            if (changed) try { Manifest(dir, entries); Log("재부팅 이동 예약 완료 확인: " + dir); } catch { }
            return changed;
        }

        /// <summary>등록 값 안의 파일 경로(따옴표·인수·",번호" 처리, exe·dll·ocx·cpl·com·bat·cmd). 없으면 빈 문자열.</summary>
        internal static string RefPath(string v)
        {
            v = Environment.ExpandEnvironmentVariables((v ?? "").Trim());
            var m = Regex.Match(v, "^\"([^\"]+)\"");
            if (!m.Success) m = Regex.Match(v, @"^([A-Za-z]:\\.+?\.(exe|dll|ocx|cpl|com|bat|cmd))(?=\s|,|$)", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            var p = Canon(m.Groups[1].Value);
            return Regex.IsMatch(p, @"\.(exe|dll|ocx|cpl|com|bat|cmd)$", RegexOptions.IgnoreCase) ? p : "";
        }

        static bool InWindows(string p) { return Under(p, Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows))); }

        static readonly Regex BrokenShape = new Regex(@"^SOFTWARE\\Classes\\(CLSID\\\{[0-9A-F\-]{36}\}|\*\\shell\\[^\\]+|Directory\\shell\\[^\\]+|Directory\\Background\\shell\\[^\\]+|Folder\\shell\\[^\\]+|Drive\\shell\\[^\\]+|AllFilesystemObjects\\shell\\[^\\]+|DesktopBackground\\shell\\[^\\]+|[A-Za-z0-9_][^\\{}]*)$", RegexOptions.IgnoreCase);
        static readonly HashSet<string> ClassesReserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CLSID", "AppID", "Interface", "TypeLib", "Installer", "WOW6432Node", "Directory", "Folder", "*", "Drive", "AllFilesystemObjects", "DesktopBackground", "Unknown", "exefile", "dllfile", "lnkfile", "batfile", "cmdfile", "comfile", "Applications", "SystemFileAssociations", "Local Settings", "MIME", "Component Categories", "PackagedCom", "Extensions" };

        /// <summary>정리할 수 있는 연결 등록 경로 모양인지(CLSID 하나, 오른쪽 클릭 메뉴 하나, 파일 형식(ProgID) 하나).</summary>
        internal static bool BrokenKeyShape(string path)
        {
            if (!BrokenShape.IsMatch(path ?? "")) return false;
            var last = path.Split('\\');
            return last.Length != 3 || !ClassesReserved.Contains(last[2]);
        }

        /// <summary>연결 등록 하나가 가리키는 파일들(실행 명령·COM 서버만, 아이콘은 제외).</summary>
        internal static List<string> KeyRefs(RegistryHive hive, RegistryView view, string path)
        {
            var refs = new List<string>();
            using (var b = Base(hive, view)) using (var k = b.OpenSubKey(path))
            {
                if (k == null) return refs;
                foreach (var sub in new[] { "InprocServer32", "LocalServer32", "command", @"shell\open\command" })
                    using (var sk = k.OpenSubKey(sub)) if (sk != null) { var p = RefPath(S(sk, "")); if (p.Length > 0) refs.Add(p); }
            }
            return refs;
        }

        /// <summary>
        /// N2·N2b: 지운 프로그램 폴더(dirs)를 가리키는데 그 파일이 없는 자동 실행 값·연결 등록. 근거: 가리키는 파일 경로가 dirs 안 + 파일 없음 + Windows 폴더 아님.
        /// 레지스트리 클리너처럼 추측으로 찾지 않습니다.
        /// </summary>
        internal static List<Hit> BrokenRefs(List<string> dirs, Func<bool> limit)
        {
            var r = new List<Hit>();
            if (dirs == null || dirs.Count == 0) return r;
            Func<string, bool> broken = p => p.Length > 0 && dirs.Any(d => Under(p, d)) && !File.Exists(p) && !InWindows(p);
            foreach (var hv in new[] { Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64), Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32), Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64) })
            {
                foreach (var rk in RunKeys)
                    try
                    {
                        using (var b = Base(hv.Item1, hv.Item2)) using (var k = b.OpenSubKey(rk))
                            if (k != null) foreach (var n in k.GetValueNames()) if (n.Length > 0 && broken(RefPath(S(k, n)))) r.Add(new Hit { Kind = "자동 실행 값", Path = rk, Target = n, Reason = AutorunReason, Hive = hv.Item1, View = hv.Item2 });
                    }
                    catch { }
                foreach (var area in new[] { @"CLSID", @"*\shell", @"Directory\shell", @"Directory\Background\shell", @"Folder\shell", @"Drive\shell", @"AllFilesystemObjects\shell", @"DesktopBackground\shell", "" }) // 1.1.0 B3: Folder\shell 등(예: "Everything 검색...")
                {
                    if (hv.Item2 == RegistryView.Registry32 && area != "CLSID") continue; // 32비트 보기에서 따로 있는 것은 CLSID뿐(나머지는 같은 키라 중복)
                    if (limit()) return r;
                    string root = @"SOFTWARE\Classes" + (area.Length > 0 ? "\\" + area : "");
                    try
                    {
                        using (var b = Base(hv.Item1, hv.Item2)) using (var k = b.OpenSubKey(root))
                        {
                            if (k == null) continue;
                            foreach (var n in k.GetSubKeyNames())
                            {
                                if (limit()) return r;
                                if (area.Length == 0 && (n.StartsWith(".") || n.StartsWith("{") || ClassesReserved.Contains(n))) continue;
                                string path = root + "\\" + n;
                                if (!BrokenKeyShape(path)) continue;
                                var refs = KeyRefs(hv.Item1, hv.Item2, path);
                                if (refs.Count > 0 && refs.All(broken)) r.Add(new Hit { Kind = "연결 등록", Path = path, Target = refs[0], Reason = BrokenReason, Hive = hv.Item1, View = hv.Item2 });
                            }
                        }
                    }
                    catch { }
                }
            }
            return r;
        }

        /// <summary>N2 판정(검사 때·정리 직전): 자동 실행이 가리키는 파일이 없을 때만.</summary>
        internal static Verdict JudgeAutorun(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (h.Kind == "자동 실행 값")
            {
                if (!RunKeys.Any(x => CI.Equals(x, h.Path)) || (h.Hive != RegistryHive.LocalMachine && h.Hive != RegistryHive.CurrentUser)) return Block(out why, "자동 실행 위치가 아님");
                string v;
                using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path)) v = k == null ? null : k.GetValue(h.Target) as string;
                if (v == null) return Block(out why, "이미 없음");
                var p = RefPath(v);
                if (p.Length == 0) return Block(out why, "가리키는 파일을 알 수 없음");
                if (InWindows(p)) return Block(out why, "Windows 폴더의 파일");
                if (File.Exists(p)) return Block(out why, "파일이 있음 — 끊어진 항목 아님");
                if (c.Registered.Count > 0 && !c.Registered.Any(d => Under(p, d))) return Block(out why, "이 프로그램 폴더가 아님");
                why = "안전: 자동 실행이 가리키는 파일이 없음(" + p + ")"; return Verdict.Safe;
            }
            if (h.Kind == "바로가기")
            {
                var lnk = Canon(h.Path);
                var dirs = new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup }.Select(x => Canon(Environment.GetFolderPath(x))).ToList();
                if (!File.Exists(lnk) || !dirs.Any(d => CI.Equals(Canon(Path.GetDirectoryName(lnk)), d))) return Block(out why, "시작프로그램 폴더의 바로가기가 아님");
                if (!NoLink(lnk) || !Movable(lnk)) return Block(out why, "연결 경로");
                var t = LinkTarget(lnk);
                if (t.Length == 0) return Block(out why, "대상을 읽을 수 없음");
                if (InWindows(t)) return Block(out why, "Windows 폴더의 파일");
                if (File.Exists(t) || Directory.Exists(t)) return Block(out why, "대상이 있음 — 끊어진 항목 아님");
                why = "안전: 시작프로그램 바로가기의 대상이 없음(" + t + ")"; return Verdict.Safe;
            }
            return Block(out why, "종류 오류");
        }

        /// <summary>N2b 판정: 연결 등록이 가리키는 파일이 모두 없고(지운 프로그램 폴더), Windows 파일이 아닐 때만.</summary>
        internal static Verdict JudgeBroken(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            if (h.Kind != "연결 등록" || !BrokenKeyShape(h.Path) || (h.Hive != RegistryHive.LocalMachine && h.Hive != RegistryHive.CurrentUser)) return Block(out why, "연결 등록 경로가 아님");
            var refs = KeyRefs(h.Hive, h.View, h.Path);
            if (refs.Count == 0) return Block(out why, "가리키는 파일을 알 수 없음");
            if (refs.Any(InWindows)) return Block(out why, "Windows 폴더의 파일");
            if (refs.Any(File.Exists)) return Block(out why, "파일이 있음 — 끊어진 항목 아님");
            if (c.Registered.Count > 0 && !refs.All(p => c.Registered.Any(d => Under(p, d)))) return Block(out why, "이 프로그램 폴더가 아님");
            why = "안전: 연결 등록(" + (h.Path.IndexOf("CLSID", StringComparison.OrdinalIgnoreCase) >= 0 ? "COM" : h.Path.IndexOf("shell", StringComparison.OrdinalIgnoreCase) >= 0 ? "오른쪽 클릭 메뉴" : "파일 형식") + ")이 가리키는 파일이 없음(" + refs[0] + ")";
            return Verdict.Safe;
        }
    }

    /// <summary>시작 프로그램 한 줄.</summary>
    sealed class StartupItem
    {
        public string Name, Command = "", Where, Target = ""; // Where: 보이는 위치
        public RegistryHive Hive; public RegistryView View; public string Key = ""; // 레지스트리 항목
        public string Lnk = "";   // 시작프로그램 폴더 바로가기
        public string Approved = ""; // StartupApproved 키 경로
        public bool Enabled = true, Missing, Admin;
    }

    /// <summary>
    /// C3 시작 프로그램 관리 (0.8.0): Windows 작업 관리자 [시작 앱]과 같은 방식으로 끄기·켜기(Explorer\StartupApproved 값만 바꿈, 항목은 지우지 않음).
    /// 실행 파일이 없는 항목은 "끊어짐"으로 표시하고, 백업 후 정리할 수 있게 합니다(N2).
    /// </summary>
    static class Startup
    {
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        internal static List<StartupItem> List()
        {
            var r = new List<StartupItem>();
            foreach (var src in new[] { Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64, "Run", "현재 사용자"), Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64, "Run", "모든 사용자"), Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", "모든 사용자(32비트)") })
                try
                {
                    using (var b = Engine.Base(src.Item1, src.Item2)) using (var k = b.OpenSubKey(Engine.RunKeys[0]))
                        if (k != null)
                            foreach (var n in k.GetValueNames().Where(x => x.Length > 0))
                            {
                                var cmd = Engine.S(k, n); var t = Engine.RefPath(cmd);
                                r.Add(new StartupItem { Name = n, Command = cmd, Target = t, Where = src.Item4 + " 레지스트리", Hive = src.Item1, View = src.Item2, Key = Engine.RunKeys[0], Approved = Approved + src.Item3, Missing = t.Length > 0 && !File.Exists(t), Admin = src.Item1 == RegistryHive.LocalMachine });
                            }
                }
                catch { }
            foreach (var f in new[] { Tuple.Create(Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, "현재 사용자"), Tuple.Create(Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, "모든 사용자") })
                try
                {
                    var dir = Environment.GetFolderPath(f.Item1);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.GetFiles(dir).Where(x => !Path.GetFileName(x).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                    {
                        string t = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Engine.LinkTarget(file) : file;
                        r.Add(new StartupItem { Name = Path.GetFileName(file), Command = t, Target = t, Where = f.Item3 + " 시작프로그램 폴더", Hive = f.Item2, View = RegistryView.Registry64, Lnk = file, Approved = Approved + "StartupFolder", Missing = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && t.Length > 0 && !File.Exists(t) && !Directory.Exists(t), Admin = f.Item2 == RegistryHive.LocalMachine });
                    }
                }
                catch { }
            foreach (var i in r) i.Enabled = ReadEnabled(i);
            return r;
        }

        /// <summary>StartupApproved 값의 첫 바이트가 짝수(02·06 등)면 켜짐, 홀수(03)면 꺼짐. 값이 없으면 켜짐.</summary>
        internal static bool ReadEnabled(StartupItem i)
        {
            try
            {
                using (var b = Engine.Base(i.Hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(i.Approved))
                {
                    var v = k == null ? null : k.GetValue(i.Name) as byte[];
                    return v == null || v.Length == 0 || (v[0] & 1) == 0;
                }
            }
            catch { return true; }
        }

        /// <summary>끄기·켜기. 작업 관리자와 같은 12바이트 값(첫 바이트 02=켜짐/03=꺼짐, 뒤 8바이트=끈 시각).</summary>
        internal static void SetEnabled(StartupItem i, bool on)
        {
            var v = new byte[12]; v[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()).CopyTo(v, 4);
            using (var b = Engine.Base(i.Hive, RegistryView.Registry64)) using (var k = b.CreateSubKey(i.Approved)) k.SetValue(i.Name, v, RegistryValueKind.Binary);
            i.Enabled = on;
            Engine.Log("시작 프로그램 " + (on ? "켜기" : "끄기") + ": " + i.Name + " (" + i.Where + ")");
        }

        /// <summary>끊어진 항목을 흔적 정리(백업·복원 가능)로 넘길 때 쓰는 후보.</summary>
        internal static Hit ToHit(StartupItem i, App owner)
        {
            if (i.Lnk.Length > 0) return new Hit { Kind = "바로가기", Path = Engine.Canon(i.Lnk), Reason = Engine.AutorunReason, Owner = owner, Hive = i.Hive, View = RegistryView.Registry64, Target = i.Target };
            return new Hit { Kind = "자동 실행 값", Path = i.Key, Target = i.Name, Reason = Engine.AutorunReason, Owner = owner, Hive = i.Hive, View = i.View };
        }
    }
}
