using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    /// <summary>R6 (1.2.0) Steam 게임: 라이브러리(appmanifest_*.acf)를 읽어 목록에 넣고, Steam의 정상 제거(steam://uninstall)를 쓴 뒤 남은 폴더를 검사합니다.</summary>
    static class Steam
    {
        internal const string Reason = "Steam 게임 흔적";
        internal sealed class Game { public string Id, Name, Dir, Library; public long Size; public DateTime Updated; }

        /// <summary>시험용: Steam 폴더를 대신 씀(평소 null).</summary>
        internal static string Override;
        internal static string Root()
        {
            if (Override != null) return Override;
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) { var p = k == null ? "" : Engine.Canon(Engine.S(k, "SteamPath").Replace('/', '\\')); if (p.Length > 0 && Directory.Exists(p)) return p; } } catch { }
            try { using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry32)) using (var k = b.OpenSubKey(@"SOFTWARE\Valve\Steam")) { var p = k == null ? "" : Engine.Canon(Engine.S(k, "InstallPath")); if (p.Length > 0 && Directory.Exists(p)) return p; } } catch { }
            return "";
        }

        static string Val(string text, string key) { var m = Regex.Match(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"") : ""; }

        internal static List<string> Libraries()
        {
            var root = Root(); var list = new List<string>(); if (root.Length == 0) return list; list.Add(root);
            foreach (var f in new[] { @"steamapps\libraryfolders.vdf", @"config\libraryfolders.vdf" })
                try { var p = Path.Combine(root, f); if (File.Exists(p)) foreach (Match m in Regex.Matches(File.ReadAllText(p), "\"(?:path|\\d+)\"\\s+\"([A-Za-z]:(?:[^\"\\\\]|\\\\.)*)\"")) { var d = Engine.Canon(m.Groups[1].Value.Replace("\\\\", "\\")); if (d.Length > 2 && !list.Contains(d, StringComparer.OrdinalIgnoreCase)) list.Add(d); } } catch { }
            return list;
        }

        internal static Game Parse(string text, string library)
        {
            var g = new Game { Id = Val(text, "appid"), Name = Val(text, "name"), Library = library }; var d = Val(text, "installdir");
            if (!Regex.IsMatch(g.Id, @"^\d{1,10}$") || g.Name.Length == 0 || d.Length == 0 || d.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || d == "." || d == "..") return null;
            g.Dir = Path.Combine(library, @"steamapps\common", d); long.TryParse(Val(text, "SizeOnDisk"), out g.Size);
            long t; if (long.TryParse(Val(text, "LastUpdated"), out t) && t > 0) g.Updated = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime();
            return g;
        }

        internal static List<Game> Games()
        {
            var r = new List<Game>();
            foreach (var lib in Libraries())
                try { var d = Path.Combine(lib, "steamapps"); if (Directory.Exists(d)) foreach (var f in Directory.EnumerateFiles(d, "appmanifest_*.acf")) try { var g = Parse(File.ReadAllText(f), lib); if (g != null && !r.Any(x => x.Id == g.Id)) r.Add(g); } catch { } } catch { }
            return r;
        }

        internal static bool Installed(string id) { return Libraries().Any(l => File.Exists(Path.Combine(l, "steamapps", "appmanifest_" + id + ".acf"))); }

        static bool Common(Game g) { return g.Id == "228980" || Regex.IsMatch(g.Name, @"^(Steamworks Common Redistributables|Proton\b.*|Steam Linux Runtime.*|SteamVR)$", RegexOptions.IgnoreCase); }

        /// <summary>프로그램 목록에 Steam 정보를 더합니다. 이미 등록된 게임("Steam App 123")은 번호만, 등록 없는 게임은 새 줄로.</summary>
        internal static void AddTo(List<App> list)
        {
            try
            {
                foreach (var a in list) { var m = Regex.Match(a.Key, @"\\Steam App (\d+)$", RegexOptions.IgnoreCase); if (m.Success) a.Steam = m.Groups[1].Value; }
                var have = new HashSet<string>(list.Where(a => a.Steam.Length > 0).Select(a => a.Steam));
                foreach (var g in Games())
                    if (have.Add(g.Id))
                        list.Add(new App { Name = g.Name, Publisher = "", Location = Engine.Canon(g.Dir), Size = g.Size / 1024, Date = g.Updated > DateTime.MinValue ? g.Updated.ToString("yyyyMMdd") : "", Steam = g.Id, Protected = Common(g), Category = Common(g) ? "시스템/공용" : "Steam 게임", Command = "steam://uninstall/" + g.Id });
            }
            catch (Exception e) { Engine.Log("Steam 라이브러리: " + e.Message); }
        }

        /// <summary>Steam에 제거를 요청하고(Steam이 확인 창을 띄움) 게임이 목록에서 사라질 때까지 최대 10분 기다립니다. 0 = 제거됨, 1602 = 취소·시간 초과.</summary>
        internal static int Remove(App a, CancellationToken t)
        {
            var exe = Path.Combine(Root(), "steam.exe"); if (Root().Length == 0 || !File.Exists(exe)) throw new Exception("Steam을 찾을 수 없습니다. Steam을 실행한 뒤 다시 하세요.");
            if (!Regex.IsMatch(a.Steam, @"^\d+$")) throw new Exception("Steam 게임 번호 오류");
            Engine.Log("Steam 제거 요청: " + a.Name + " (" + a.Steam + ")");
            Process.Start(new ProcessStartInfo(exe, "steam://uninstall/" + a.Steam) { UseShellExecute = false }).Dispose();
            var w = Stopwatch.StartNew();
            while (w.Elapsed.TotalMinutes < 10) { if (!Installed(a.Steam)) { Thread.Sleep(1500); return 0; } if (t.WaitHandle.WaitOne(500)) return 1602; }
            return 1602;
        }

        /// <summary>제거한 게임이 라이브러리에 남긴 폴더.</summary>
        internal static List<Hit> Hits(App a)
        {
            var r = new List<Hit>(); if (a.Steam.Length == 0 || Installed(a.Steam)) return r;
            var dirs = new List<string>(); var libs = Libraries();
            if (a.Location.Length > 0 && libs.Any(l => string.Equals(Path.GetDirectoryName(a.Location), Path.Combine(l, @"steamapps\common"), StringComparison.OrdinalIgnoreCase))) dirs.Add(a.Location);
            foreach (var l in libs) foreach (var s in new[] { "shadercache", @"workshop\content", "downloading", "temp" }) dirs.Add(Path.Combine(l, "steamapps", s, a.Steam));
            try { var ud = Path.Combine(Root(), "userdata"); if (Directory.Exists(ud)) foreach (var u in Directory.EnumerateDirectories(ud)) dirs.Add(Path.Combine(u, a.Steam)); } catch { }
            foreach (var d in dirs.Where(Directory.Exists)) r.Add(new Hit { Kind = "폴더", Path = Engine.Canon(d), Reason = Reason, Owner = a, Hive = a.Hive, View = a.View });
            return r;
        }

        internal static Verdict Judge(Hit h, Engine.Ctx c, out string why)
        {
            var a = c.A; why = null;
            if (a.Steam.Length == 0 || Installed(a.Steam)) { why = "Steam에 아직 설치되어 있음"; return Verdict.Blocked; }
            if (c.Present) { why = "설치 등록이 아직 남아 있음"; return Verdict.Blocked; }
            var p = Engine.Canon(h.Path); string kind = null;
            if (!Directory.Exists(p)) { why = "이미 없음"; return Verdict.Blocked; }
            if (!Engine.NoLink(p) || !Engine.Movable(p)) { why = "연결 경로이거나 옮길 수 없는 드라이브"; return Verdict.Blocked; }
            foreach (var l in Libraries())
            {
                string sa = Path.Combine(l, "steamapps");
                if (string.Equals(Path.GetDirectoryName(p), Path.Combine(sa, "common"), StringComparison.OrdinalIgnoreCase) && string.Equals(p, a.Location, StringComparison.OrdinalIgnoreCase)) kind = "게임 폴더에 남은 파일";
                foreach (var s in new[] { "shadercache", @"workshop\content", "downloading", "temp" }) if (string.Equals(p, Path.Combine(sa, s, a.Steam), StringComparison.OrdinalIgnoreCase)) kind = s == "shadercache" ? "셰이더 캐시" : s.StartsWith("workshop") ? "창작마당 콘텐츠" : "내려받던 파일";
            }
            var ud = Path.Combine(Root(), "userdata"); if (Engine.Under(p, ud) && Path.GetFileName(p) == a.Steam && string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(p)), ud, StringComparison.OrdinalIgnoreCase)) kind = "이 PC의 게임 설정·저장(클라우드 저장 게임은 다시 깔면 돌아옴)";
            if (kind == null) { why = "Steam 라이브러리 위치가 아님"; return Verdict.Blocked; }
            if (Games().Any(g => Engine.Overlap(Engine.Canon(g.Dir), p))) { why = "다른 Steam 게임이 같은 폴더를 사용"; return Verdict.Blocked; }
            var run = c.RunningUnder(p, false); if (run != null) { why = "실행 중인 프로세스: " + Path.GetFileName(run); return Verdict.Blocked; }
            why = "안전: Steam에서 제거된 게임 — " + kind; return Verdict.Safe;
        }
    }
}
