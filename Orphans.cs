using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanUninstaller
{
    /// <summary>
    /// N7 주인 없는 흔적: 폴더 분석 결과의 최상위·2단계 폴더 가운데 지금 설치된 어떤 프로그램과도 연결되지 않는 폴더를 찾습니다.
    /// 이름만이 근거라서 "안전"은 없고, 모든 후보는 기존 판정 엔진(수동 흔적 검사와 같은 규칙)을 거쳐 "확인 필요" 또는 "정리 불가"가 됩니다.
    /// 이 목록에서 바로 지우지 않고, [흔적 검사로 확인]을 거쳐야 정리됩니다.
    /// </summary>
    static class Orphans
    {
        public sealed class Item { public FolderStat Stat; public string Vendor = ""; public Verdict Verdict; public string Why; }

        public const int RecentDays = 7;

        // Windows·드라이버·공용 구성요소 이름(정규화). 이 이름이나 접두어로 시작하는 폴더는 후보로 보지 않습니다.
        static readonly HashSet<string> SystemNames = new HashSet<string>(new[] {
            "packages","temp","tmp","d3dscache","connecteddevicesplatform","crashdumps","comms","placeholdertilelogofolder","publishers",
            "virtualstore","peerdistrepub","packagecache","packagemanagement","uninstallinformation","commonfiles","internetexplorer",
            "referenceassemblies","msbuild","modifiablewindowsapps","usoshared","usoprivate","ssh","softwaredistribution","cleanuninstaller",
            "applicationdata","desktop","documents","startmenu","templates","favorites","history","cookies","programs","history","identities",
            "windowsapps","dotnet","iconcache","fontcache","assembly","installer","winsxs","system32","servicing","wer","diagnostics","oem",
            "dell","hp","lenovo","asus","acer","msi","samsung","lg","dolby","synaptics","elan","waves","conexant","killer","rivet"
        });
        static readonly string[] SystemPrefixes = { "microsoft", "windows", "nvidia", "intel", "amd", "realtek", "regid", "dotnet", "msedge", "edge" };

        static bool IsSystem(string name)
        {
            if (name.StartsWith("{") || name.StartsWith(".") || name.StartsWith("$")) return true;
            string n = Engine.Norm(name);
            return n.Length == 0 || SystemNames.Contains(n) || SystemPrefixes.Any(p => n.StartsWith(p));
        }

        sealed class Owners
        {
            public List<string> Keys = new List<string>();            // 설치된 프로그램 이름 근거(전체·짧은·버전 뺀 이름)
            public HashSet<string> Vendors = new HashSet<string>();     // 설치된 프로그램의 제작사(법인 표기 뺀 이름)
            public List<string> Paths = new List<string>();            // 설치 위치·등록 실행 파일 폴더
        }

        static Owners Build(List<App> apps)
        {
            var o = new Owners();
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var a in apps)
            {
                List<string> f, s; Engine.ProductKeys(a, out f, out s);
                foreach (var k in f.Concat(s).Concat(new[] { Engine.Norm(a.Name), Engine.Norm(Engine.BareName(a.Name)) }))
                    if (k.Length >= 4 && !o.Keys.Contains(k)) o.Keys.Add(k);
                var v = Engine.Vendor(a.Publisher); if (v.Length >= 3) o.Vendors.Add(v);
                foreach (var p in new[] { a.Location, Dir(Engine.Exe(a.Icon)), Dir(Engine.Exe(a.Command)) })
                    if (p.Length > 3 && !Engine.Overlap(p, win)) o.Paths.Add(p);
            }
            return o;
        }

        static string Dir(string f) { try { return f.Length > 3 ? Engine.Canon(Path.GetDirectoryName(f)) : ""; } catch { return ""; } }

        /// <summary>설치된 프로그램과 이름이나 경로로 연결되는지. 한쪽 이름이 다른 쪽을 포함해도 연결로 봅니다(예: Brave-Browser ↔ Brave).</summary>
        static string OwnedBy(string path, string n, Owners o)
        {
            if (o.Paths.Any(p => Engine.Overlap(path, p))) return "설치된 프로그램 위치와 겹침";
            var k = o.Keys.FirstOrDefault(x => x == n || (x.Length >= 4 && n.Contains(x)) || (n.Length >= 4 && x.Contains(n)));
            return k != null ? "설치된 프로그램 이름과 연결(" + k + ")" : null;
        }

        public static List<Item> Find(FolderReport rep, List<App> apps, CancellationToken t)
        {
            var result = new List<Item>();
            if (rep == null) return result;
            var o = Build(apps);
            var running = Engine.RunningImages();
            HashSet<string> deps = null;
            Action<FolderStat, string, bool> consider = (stat, vendor, vendorInstalled) =>
            {
                t.ThrowIfCancellationRequested();
                if (stat.IsFile || stat.Skipped) return;
                string name = Path.GetFileName(stat.Path), n = Engine.Norm(name);
                if (n.Length < 5 || IsSystem(name)) return;
                if (OwnedBy(stat.Path, n, o) != null) return;
                var app = new App { Name = name, Publisher = vendor, Location = Engine.Canon(stat.Path), Manual = true };
                var c = Engine.Ctx.Build(app, apps, running, deps); deps = c.Dependents;
                string why; var v = Engine.Judge(new Hit { Kind = "폴더", Path = app.Location, Owner = app }, c, out why);
                if (v != Verdict.Blocked && vendorInstalled) { v = Verdict.Blocked; why = "같은 제작사(" + vendor + ")의 프로그램이 설치되어 있어 공용 구성요소일 수 있음 — 확실하면 [흔적 검사로 확인]으로 직접 검사"; }
                if (v != Verdict.Blocked && stat.Modified > DateTime.Now.AddDays(-RecentDays)) { v = Verdict.Blocked; why = "최근 " + RecentDays + "일 안에 바뀜 — 사용 중인 포터블 프로그램일 수 있음"; }
                result.Add(new Item { Stat = stat, Vendor = vendor, Verdict = v, Why = why });
            };
            foreach (var root in rep.Roots.Where(r => !r.Unavailable))
                foreach (var top in root.Items)
                {
                    if (top.IsFile || top.Skipped) continue;
                    string name = Path.GetFileName(top.Path), n = Engine.Norm(name);
                    if (IsSystem(name)) continue;
                    bool vendorInstalled = o.Vendors.Contains(n);
                    if (vendorInstalled || Engine.IsGenericName(n))
                    {
                        // 제작사·묶음 폴더(예: Google, Programs): 그 안의 2단계 폴더를 하나씩 봅니다.
                        foreach (var sub in top.Subs) consider(sub, name, vendorInstalled);
                    }
                    else consider(top, "", false);
                }
            return result.OrderBy(x => x.Verdict).ThenByDescending(x => x.Stat.Bytes).ToList();
        }
    }
}
