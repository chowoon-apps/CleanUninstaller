using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class Engine
    {
        // ── I12: 임시 폴더가 다른 드라이브(램디스크 등)일 때 ──
        /// <summary>시험용: 이동 가능 여부를 바꿔 볼 때만 씀(평소 null).</summary>
        internal static Func<string, bool> MovableTest;

        /// <summary>제거 중 생긴 임시 항목인데 그 드라이브에 보관할 수 없어(램디스크·이동식) 백업 없이 지우는 경우.</summary>
        internal static bool NoBackupTrace(Hit h) { return h.Reason == UninstallTrace.Reason && !Movable(h.Path); }

        /// <summary>정리 확인 창에 덧붙일 문장(백업 없이 지우는 항목이 있을 때).</summary>
        internal static string NoBackupNote(IEnumerable<Hit> chosen)
        {
            int n = chosen.Count(NoBackupTrace);
            return n == 0 ? "" : "\r\n\r\n주의: 제거 프로그램이 임시 폴더에 남긴 복사본 " + n + "개는 그 드라이브(램디스크 등)에 백업할 수 없어 백업 없이 삭제합니다(다시 쓸 일이 없는 파일).";
        }

        // ── I9: 재부팅 권장 ──
        internal static readonly List<string> RebootReasons = new List<string>();
        internal static bool ExplorerRestart;

        internal static void NeedReboot(string reason) { lock (RebootReasons) if (!RebootReasons.Contains(reason)) RebootReasons.Add(reason); Log("재부팅 권장: " + reason); }
        internal static void NeedExplorer(string reason) { ExplorerRestart = true; NeedReboot(reason); }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        /// <summary>이번 Windows가 켜진 시각(분 단위로 반올림 — 같은 부팅인지 비교용).</summary>
        internal static DateTime BootTime() { var t = DateTime.Now.AddMilliseconds(-(double)GetTickCount64()); return new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0); }

        static string RebootFile { get { return Path.Combine(Data, "reboot-pending.txt"); } }

        /// <summary>[나중에]를 누르면 이유를 저장 — 다시 켜도 같은 부팅이면 상태 줄에 계속 보임.</summary>
        internal static void SaveReboot(IEnumerable<string> reasons, DateTime boot)
        {
            try { Directory.CreateDirectory(Data); File.WriteAllLines(RebootFile, new[] { "boot=" + boot.ToString("yyyy-MM-dd HH:mm") }.Concat(reasons)); } catch { }
        }

        /// <summary>저장된 재부팅 대기 이유. 그 사이 재부팅했으면(부팅 시각이 다르면) 지우고 빈 목록.</summary>
        internal static List<string> LoadReboot(DateTime boot)
        {
            try
            {
                if (!File.Exists(RebootFile)) return new List<string>();
                var lines = File.ReadAllLines(RebootFile);
                DateTime saved;
                if (lines.Length > 0 && lines[0].StartsWith("boot=") && DateTime.TryParse(lines[0].Substring(5), out saved) && Math.Abs((saved - boot).TotalMinutes) <= 2)
                    return lines.Skip(1).Where(x => x.Length > 0).ToList();
                File.Delete(RebootFile);
            }
            catch { }
            return new List<string>();
        }

        internal static void ClearReboot() { try { File.Delete(RebootFile); } catch { } }
    }

    static partial class Orphans
    {
        // ── I10: 레지스트리 흔적에도 "오래되고 쓰이지 않는 것은 정리 추천" ──
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegQueryInfoKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle h, IntPtr cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys, IntPtr maxSub, IntPtr maxCls, IntPtr values, IntPtr maxName, IntPtr maxData, IntPtr sec, out long lastWrite);

        /// <summary>키(하위 키 포함)의 마지막 변경 시각. 못 읽으면 DateTime.MaxValue.</summary>
        internal static DateTime KeyChanged(RegistryKey k)
        {
            DateTime newest = DateTime.MinValue; int n = 0;
            Action<RegistryKey, int> walk = null;
            walk = (key, depth) =>
            {
                if (++n > 300) return;
                long ft; if (RegQueryInfoKey(key.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out ft) == 0) { var t = DateTime.FromFileTime(ft); if (t > newest) newest = t; } else newest = DateTime.MaxValue;
                if (depth >= 4 || newest == DateTime.MaxValue) return;
                foreach (var sn in key.GetSubKeyNames()) using (var sk = key.OpenSubKey(sn)) if (sk != null) walk(sk, depth + 1);
            };
            try { walk(k, 0); } catch { return DateTime.MaxValue; }
            return newest == DateTime.MinValue ? DateTime.MaxValue : newest;
        }

        static readonly Regex PathLike = new Regex(@"^""?([A-Za-z]:\\[^""*?<>|]+)", RegexOptions.Compiled);

        /// <summary>키 안의 값 중 지금 있는 파일·폴더(Windows 폴더 밖)를 가리키는 것. 없으면 null.</summary>
        internal static string LivePath(RegistryKey k)
        {
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); int n = 0; string found = null;
            Action<RegistryKey, int> walk = null;
            walk = (key, depth) =>
            {
                if (found != null || ++n > 300) return;
                foreach (var vn in key.GetValueNames())
                {
                    var v = key.GetValue(vn) as string; if (string.IsNullOrEmpty(v)) continue;
                    var m = PathLike.Match(Environment.ExpandEnvironmentVariables(v.Trim())); if (!m.Success) continue;
                    var raw = m.Groups[1].Value.Trim(); var exe = Regex.Match(raw, @"^.+?\.(exe|dll|ini|cfg|dat|json|xml)\b", RegexOptions.IgnoreCase); if (exe.Success) raw = exe.Value;
                    var p = Engine.Canon(raw.TrimEnd('\\', ' '));
                    if (p.Length > 3 && !Engine.Under(p, win) && p.Count(c => c == '\\') >= 2 && (File.Exists(p) || Directory.Exists(p))) { found = p; return; }
                }
                if (depth >= 4) return;
                foreach (var sn in key.GetSubKeyNames()) using (var sk = key.OpenSubKey(sn)) if (sk != null) walk(sk, depth + 1);
            };
            try { walk(k, 0); } catch { }
            return found;
        }

        /// <summary>레지스트리 흔적이 오래되었고(90일+) 지금 있는 파일·폴더를 가리키지 않으면 true. note: 결과창 설명.</summary>
        internal static bool RegStale(Hit h, DateTime now, out string note)
        {
            note = "";
            try
            {
                using (var b = Engine.Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path))
                {
                    if (k == null) return false;
                    var changed = KeyChanged(k);
                    if (changed == DateTime.MaxValue) return false;
                    var live = LivePath(k);
                    if (live != null) { note = "지금 있는 파일·폴더를 가리킴(" + live + ") — 다른 프로그램·게임이 쓸 수 있음"; return false; }
                    // 1.1.0: 프로그램 폴더가 이미 없으면(제거됨) 날짜와 관계없이 정리 추천
                    var loc = h.Owner == null ? "" : h.Owner.Location ?? "";
                    if (loc.Length > 3 && Engine.State(loc) == "없음") { note = "프로그램 폴더(" + loc + ")가 없어졌고, 지금 있는 파일·폴더도 가리키지 않음"; return true; }
                    if (changed > now.AddDays(-UnusedDays)) { note = "최근 " + UnusedDays + "일 안에 바뀐 키 — 직접 판단"; return false; }
                    note = UnusedDays + "일 넘게 바뀌지 않고, 가리키는 파일·폴더도 없음 — 지운 프로그램의 남은 설정";
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>I10: 확인 필요 레지스트리를 정리 추천으로 올릴지. 같은 주인의 폴더가 직접 판단·유지 권장이면 올리지 않음.</summary>
        internal static void RaiseRegistry(Dictionary<Hit, Tier> map, IEnumerable<Hit> hits, DateTime now)
        {
            var list = hits.ToList();
            foreach (var h in list.Where(x => x.Allowed && x.Kind == "레지스트리" && x.Verdict == Verdict.Confirm && map.ContainsKey(x) && map[x] == Tier.Judge))
            {
                bool folderHeld = list.Any(f => f.Owner == h.Owner && f.Kind == "폴더" && f.Allowed && map.ContainsKey(f) && (map[f] == Tier.Judge || map[f] == Tier.Keep));
                string note;
                if (!folderHeld && RegStale(h, now, out note)) { map[h] = Tier.Recommend; if (!h.Why.Contains(note)) h.Why += " · " + note; }
            }
        }
    }
}
