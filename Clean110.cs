using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanUninstaller
{
    static partial class Engine
    {
        internal const string OtherVendorReason = "다른 제작사 아래 제품명 키";

        /// <summary>B3: SOFTWARE\(모르는 제작사)\(제품 전체 이름). 제품 이름이 정확히 같고, 설치된 다른 프로그램 이름과 겹치지 않을 때만.</summary>
        internal static Verdict JudgeOtherVendor(Hit h, Ctx c, out string why)
        {
            if (OwnerBlocked(c, out why)) return Verdict.Blocked;
            var parts = h.Path.Split('\\');
            if (h.Kind != "레지스트리" || parts.Length != 3 || !CI.Equals(parts[0], "SOFTWARE") || parts.Skip(1).Any(x => ReservedKeys.Any(r => CI.Equals(r, x)))) return Block(out why, "보호 레지스트리 위치");
            string last = Norm(parts[2]);
            if (last.Length < 6 || !c.Full.Contains(last)) return Block(out why, "제품 전체 이름 불일치");
            using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path))
            {
                if (k == null) return Block(out why, "이미 없음");
                foreach (var o in c.Others)
                {
                    List<string> of, os; ProductKeys(o, out of, out os);
                    if (of.Contains(last) || os.Contains(last) || Norm(o.Name) == last) return Block(out why, "같은 이름의 다른 프로그램 설치됨: " + o.Name);
                }
                var live = Orphans.LivePath(k);
                if (live != null) { why = "확인 필요: 제품 이름 키(제작사 " + parts[1] + ")가 지금 있는 파일·폴더를 가리킴(" + live + ")"; return Verdict.Confirm; }
            }
            why = "안전: 제품 이름 키(제작사 " + parts[1] + ") — 가리키는 파일·폴더가 없음";
            return Verdict.Safe;
        }

        static readonly Regex LicenseName = new Regex(@"licen[cs]e|serial|activation|regkey|productkey|cdkey|registration|unlock", RegexOptions.IgnoreCase);
        static readonly Regex LicenseFile = new Regex(@"\.(lic|license|licence)$|^licen[cs]e.*\.(dat|key|xml)$", RegexOptions.IgnoreCase);

        /// <summary>R7: 지우면 잃는 것. 2 = 되살리기 어려움(게임 저장·직접 만든 파일·라이선스), 1 = 다시 하면 됨(설정·내려받은 데이터·호환성 설정), 0 = 없음.</summary>
        internal static void MarkLoss(Hit h)
        {
            h.Loss = 0; h.LossText = "";
            if (!h.Allowed) return;
            if (h.Reason == UninstallTrace.Reason && h.Verdict == Verdict.Safe) return; // 1.2.3: 제거 프로그램의 임시 폴더에는 잃을 설정이 없음
            try
            {
                if (h.Kind == "폴더" && Directory.Exists(h.Path))
                {
                    bool saves = Orphans.IsSaveFolder(h.Path);
                    if (saves) { h.Loss = 2; h.LossText = "게임 저장(진행 기록)이 사라짐"; return; }
                    int user; var c = Orphans.Contents(h.Path, out user);
                    if (user > 0) { h.Loss = 2; h.LossText = "직접 만든 파일 " + user + "개(문서·사진·영상·압축 등)가 사라짐"; return; }
                    int n = 0; bool lic = false; long bytes = 0;
                    foreach (var f in Directory.EnumerateFiles(h.Path, "*", SearchOption.AllDirectories)) { if (++n > 5000) break; if (LicenseFile.IsMatch(Path.GetFileName(f))) lic = true; try { bytes += new FileInfo(f).Length; } catch { } }
                    if (lic) { h.Loss = 2; h.LossText = "라이선스 파일 — 다시 깔면 재인증이 필요할 수 있음"; return; }
                    if (c == Orphans.Content.Empty || c == Orphans.Content.CacheOnly) return;
                    if (bytes >= 100L * 1024 * 1024) { h.Loss = 1; h.LossText = "내려받은 데이터 " + FolderAnalysis.Size(bytes) + " — 다시 깔면 다시 받아야 함"; return; }
                    h.Loss = 1; h.LossText = "프로그램 설정 — 다시 깔면 설정·로그인을 새로 해야 함";
                }
                else if (h.Kind == "레지스트리")
                {
                    bool lic = false; int n = 0;
                    using (var b = Base(h.Hive, h.View)) using (var k = b.OpenSubKey(h.Path))
                    {
                        Action<RegistryKey, int> walk = null;
                        walk = (key, depth) =>
                        {
                            if (lic || ++n > 300 || key == null) return;
                            if (key.GetValueNames().Any(x => LicenseName.IsMatch(x)) || key.GetSubKeyNames().Any(x => LicenseName.IsMatch(x))) { lic = true; return; }
                            if (depth < 3) foreach (var sn in key.GetSubKeyNames()) using (var sk = key.OpenSubKey(sn)) walk(sk, depth + 1);
                        };
                        walk(k, 0);
                    }
                    if (lic) { h.Loss = 2; h.LossText = "라이선스·등록 정보 — 다시 깔면 재인증이 필요할 수 있음"; return; }
                    h.Loss = 1; h.LossText = "프로그램 설정 — 다시 깔면 새로 설정";
                }
                else if (h.Kind == RecordValue && h.Path.EndsWith("Layers", StringComparison.OrdinalIgnoreCase)) { h.Loss = 1; h.LossText = "호환성 설정 — 다시 깔면 다시 지정해야 함"; }
            }
            catch { }
        }

        /// <summary>정리 직전 확인 창에 붙일 안내: 되살리기 어려운 항목만 모아서.</summary>
        internal static string LossNote(IEnumerable<Hit> chosen)
        {
            var lost = chosen.Where(x => x.Loss == 2).ToList();
            if (lost.Count == 0) return "";
            return "\r\n\r\n⚠ 지우면 잃는 것이 있는 항목 " + lost.Count + "개:\r\n" + string.Join("\r\n", lost.Take(5).Select(x => "• " + x.Path + " — " + x.LossText)) + (lost.Count > 5 ? "\r\n… 외 " + (lost.Count - 5) + "개" : "") +
                "\r\n백업에서 되돌릴 수 있지만, 백업을 비우면 영구히 사라집니다.";
        }
    }

    static partial class Orphans
    {
        internal static bool IsSaveFolder(string dir)
        {
            if (SaveName.IsMatch(Path.GetFileName(dir) ?? "")) return true;
            try { return Directory.EnumerateDirectories(dir).Any(d => SaveName.IsMatch(Path.GetFileName(d))); } catch { return false; }
        }

        /// <summary>
        /// 1.1.0 "기록으로 찾은 지운 프로그램": 폴더는 이미 없는데 Windows 기록·등록이 그 폴더를 가리키는 것.
        /// 기록이 가리키는 경로에서 "없어진 가장 바깥 폴더"(부모는 있음)를 지운 프로그램 폴더로 봅니다(예: C:\Games\Factorio\Bin\x64\factorio.exe → C:\Games\Factorio).
        /// 같은 이름의 프로그램이 설치되어 있거나 같은 이름의 실행 파일이 다른 곳에 살아 있으면(옮긴 경우) 예전 위치 기록만 정리 대상(RecordsOnly).
        /// </summary>
        internal static List<Item> Ghosts(List<App> apps, CancellationToken t)
        {
            var recs = Engine.AllRecords(true); t.ThrowIfCancellationRequested();
            var alive = Engine.LiveNames(recs); t.ThrowIfCancellationRequested();
            var o = Build(apps); t.ThrowIfCancellationRequested();
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), temp = Engine.Canon(Path.GetTempPath()), data = Engine.Canon(Engine.Data);
            var found = new Dictionary<string, Tuple<HashSet<string>, HashSet<string>>>(StringComparer.OrdinalIgnoreCase); // 폴더 → (출처, 실행 파일 이름)
            var state = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> st = p => { string s; if (!state.TryGetValue(p, out s)) state[p] = s = Engine.State(p); return s; };
            foreach (var x in recs)
                foreach (var p in x.Ref.Split('|'))
                {
                    if (p.Length <= 3 || p.StartsWith("name:") || p.StartsWith("prefix:")) continue;
                    if (Engine.Overlap(p, win) || Engine.Under(p, temp) || Engine.Under(p, data) || p.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (st(p) != "없음") continue;
                    string g = p, parent = Path.GetDirectoryName(p);
                    while (parent != null && parent.Length > 3 && st(parent) == "없음") { g = parent; parent = Path.GetDirectoryName(g); }
                    if (parent == null || CI(g, p) && Path.HasExtension(p) || st(parent) != "있음") continue; // 파일만 없어진 경우(예: 다운로드 폴더의 설치 파일)는 프로그램 폴더가 아님
                    var n = Engine.Norm(Path.GetFileName(g));
                    if (n.Length < 4 || IsSystem(n) || Engine.IsGenericName(n) || PlainDir.IsMatch(n)) continue;
                    if (o.Paths.Any(q => Engine.Overlap(q, g))) continue; // 설치된 프로그램 자신의 경로
                    if (!Engine.RegisteredOk(g)) continue; // 흔적 검사 근거로 쓸 수 없는 위치(사용자 폴더 자체 등)
                    Tuple<HashSet<string>, HashSet<string>> v;
                    if (!found.TryGetValue(g, out v)) found[g] = v = Tuple.Create(new HashSet<string>(), new HashSet<string>());
                    v.Item1.Add(x.Label);
                    if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { var e = Engine.Norm(Path.GetFileNameWithoutExtension(p)); if (e.Length >= 4) v.Item2.Add(e); }
                }
            // 안쪽 폴더가 따로 잡히면 바깥 폴더로 합침
            foreach (var g in found.Keys.ToList()) if (found.Keys.Any(h => Engine.Under(g, h))) found.Remove(g);
            var items = new List<Item>();
            foreach (var kv in found)
            {
                t.ThrowIfCancellationRequested();
                string g = kv.Key, name = Path.GetFileName(g), n = Engine.Norm(name);
                bool moved = o.Keys.Any(k => KeyMatch(n, k)) || alive.Contains(n) || (kv.Value.Item2.Count > 0 && kv.Value.Item2.All(alive.Contains)) || o.Portables.Any(p => p.Alive && p.Keys.Contains(n));
                var names = new HashSet<string>(kv.Value.Item2.Where(e => !alive.Contains(e)));
                if (!moved && n.Length >= 6) names.Add(n);
                int count = recs.Count(x => x.Kind.Length > 0 && Engine.RecordMatches(x, new[] { g }, names, alive));
                if (count == 0) continue;
                items.Add(new Item
                {
                    Stat = new FolderStat { Path = g, Root = Path.GetPathRoot(g) },
                    Verdict = Verdict.Confirm, Tier = Tier.Recommend, Alias = name, Ghost = true, RecordsOnly = moved,
                    Why = (moved ? "프로그램은 다른 곳으로 옮겨졌거나 같은 이름으로 다시 설치됨 — 예전 위치(" + g + ")를 가리키는 기록만 정리" : "폴더는 이미 없음 — 지운 프로그램을 가리키는 Windows 기록·등록만 남음") +
                          " · 기록 " + count + "개(" + string.Join("·", kv.Value.Item1.Take(4)) + (kv.Value.Item1.Count > 4 ? " 등" : "") + ") · 지워도 Windows 동작에 영향 없음"
                });
            }
            return items;
        }

        static bool CI(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}
