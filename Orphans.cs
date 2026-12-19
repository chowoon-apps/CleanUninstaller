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
            "isolatedstorage","toastnotificationmanagercompat","speech","comgr","whesvc","crossdevice","mygames","savedgames","propagation","appdata","localstate",
            "hyperv","onlineservices","windowsnt","commonfilesx86","dell","hp","lenovo","asus","acer","msi","samsung","lg","dolby","synaptics","elan","waves","conexant","killer","rivet"
        });
        static readonly string[] SystemPrefixes = { "microsoft", "windows", "nvidia", "intel", "amd", "realtek", "regid", "dotnet", "msedge", "edge" };

        /// <summary>Windows·드라이버·공용 구성요소 이름이거나, Common·Backup처럼 어느 프로그램 것인지 알 수 없는 일반 이름인지.</summary>
        internal static bool IsSystem(string name)
        {
            if (name.StartsWith("{") || name.StartsWith(".") || name.StartsWith("$")) return true;
            string n = Engine.Norm(name);
            return n.Length == 0 || SystemNames.Contains(n) || SystemPrefixes.Any(p => n.StartsWith(p)) || Engine.IsGenericName(n);
        }

        static readonly Regex SaveName = new Regex(@"^(saved?|saves|savegames?|savedata|savefiles?|userdata|profiles?)$", RegexOptions.IgnoreCase);

        sealed class Owners
        {
            public List<string> Keys = new List<string>();            // 설치된 프로그램 이름 근거(전체·짧은·버전 뺀 이름)
            public HashSet<string> Vendors = new HashSet<string>();     // 설치된 프로그램의 제작사(법인 표기 뺀 이름)
            public List<string> Paths = new List<string>();            // 설치 위치·등록 실행 파일 폴더
            public List<KeyValuePair<string, string>> Refs = new List<KeyValuePair<string, string>>(); // (참조 값, 출처) 서비스·자동 실행·예약 작업·PATH
        }

        /// <summary>등록 없이 설치된 프로그램도 Windows 서비스·자동 실행·예약 작업·PATH에는 흔적이 있습니다. 이런 참조가 있는 폴더는 사용 중으로 봅니다.</summary>
        static void CollectRefs(Owners o)
        {
            Action<string, string> add = (v, src) => { if (!string.IsNullOrEmpty(v)) o.Refs.Add(new KeyValuePair<string, string>(Environment.ExpandEnvironmentVariables(v), src)); };
            try
            {
                using (var b = Engine.Base(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    if (k != null)
                        foreach (var n in k.GetSubKeyNames())
                            using (var sk = k.OpenSubKey(n))
                                if (sk != null) { add(Convert.ToString(sk.GetValue("ImagePath")), "Windows 서비스 " + n); using (var p = sk.OpenSubKey("Parameters")) if (p != null) add(Convert.ToString(p.GetValue("ServiceDll")), "Windows 서비스 " + n); }
            }
            catch { }
            foreach (var h in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
                foreach (var v in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                    foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce" })
                        try
                        {
                            using (var b = Engine.Base(h, v)) using (var k = b.OpenSubKey(key))
                                if (k != null) foreach (var n in k.GetValueNames()) add(Convert.ToString(k.GetValue(n)), "자동 실행 " + n);
                        }
                        catch { }
            try
            {
                string tasks = Path.Combine(Engine.Sys, "Tasks");
                foreach (var f in Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories))
                    try
                    {
                        if (new FileInfo(f).Length > 1024 * 1024) continue;
                        foreach (Match m in Regex.Matches(File.ReadAllText(f), @"<(Command|WorkingDirectory)>([^<]+)</")) add(m.Groups[2].Value, "예약 작업 " + Path.GetFileName(f));
                    }
                    catch { }
            }
            catch { }
            foreach (var target in new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User })
                try { foreach (var p in (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';')) if (p.Trim().Length > 3) add(p.Trim().TrimEnd('\\') + "\\", "PATH 환경 변수"); }
                catch { }
        }

        static Owners Build(List<App> apps)
        {
            var o = new Owners();
            string win = Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Action<string, int> key = (k, min) => { if (k.Length >= min && !Engine.IsGenericName(k) && !o.Keys.Contains(k)) o.Keys.Add(k); };
            foreach (var a in apps)
            {
                List<string> f, s; Engine.ProductKeys(a, out f, out s);
                foreach (var k in f.Concat(s).Concat(new[] { Engine.Norm(a.Name), Engine.Norm(Engine.BareName(a.Name)) })) key(k, 4);
                string pub = a.Publisher ?? "";
                if (a.Store) { var cn = Regex.Match(pub, @"(?:^|,)\s*(?:O|CN)=""?([^,""]+)"); pub = cn.Success ? cn.Groups[1].Value : ""; foreach (var part in (a.Name ?? "").Split('.')) key(Engine.Norm(part), 5); }
                var v = Engine.Vendor(pub); if (v.Length >= 3) o.Vendors.Add(v);
                foreach (var p in new[] { a.Location, Dir(Engine.Exe(a.Icon)), Dir(Engine.Exe(a.Command)) })
                    if (p.Length > 3 && !Engine.Overlap(p, win))
                    {
                        o.Paths.Add(p);
                        // 설치 폴더 이름(예: DAUM\PotPlayer → potplayer). 한글 이름 프로그램도 영문 폴더와 연결됩니다.
                        var leaf = Engine.Norm(Path.GetFileName(p));
                        if (leaf == "application" || leaf == "bin" || leaf == "app") leaf = Engine.Norm(Path.GetFileName(Path.GetDirectoryName(p) ?? ""));
                        if (!Regex.IsMatch(leaf, @"^(programfiles|programfilesx86|local|roaming|programs)$")) key(leaf, 4);
                    }
                foreach (var e in new[] { Engine.Exe(a.Icon), Engine.Exe(a.Command) })
                {
                    if (e.Length <= 3) continue;
                    var b = Engine.Norm(Path.GetFileNameWithoutExtension(e));
                    if (!Regex.IsMatch(b, @"^(unins.*|uninstall.*|setup.*|install.*|update.*|msiexec|rundll32|helper|launcher)$")) key(b, 5);
                }
            }
            CollectRefs(o);
            return o;
        }

        static string Dir(string f) { try { return f.Length > 3 ? Engine.Canon(Path.GetDirectoryName(f)) : ""; } catch { return ""; } }

        /// <summary>설치된 프로그램과 이름이나 경로로 연결되는지. 한쪽 이름이 다른 쪽을 포함해도 연결로 봅니다(예: Brave-Browser ↔ Brave).</summary>
        static string OwnedBy(string path, string n, Owners o)
        {
            if (o.Paths.Any(p => Engine.Overlap(path, p))) return "설치된 프로그램 위치와 겹침";
            var k = o.Keys.FirstOrDefault(x => x == n || (x.Length >= 4 && n.Contains(x)) || (n.Length >= 4 && x.Contains(n)));
            if (k != null) return "설치된 프로그램 이름과 연결(" + k + ")";
            var v = o.Vendors.FirstOrDefault(x => (x.Length >= 5 && n.Contains(x)) || (x.Length >= 4 && n.StartsWith(x)) || (n.Length >= 5 && x.StartsWith(n)));
            return v != null ? "설치된 프로그램 제작사 이름과 연결(" + v + ")" : null;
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
                if (n.Length < 5 || IsSystem(name)) return; // 시스템·일반 이름(Common, Backup 등)은 후보로 보지 않음
                if (OwnedBy(stat.Path, n, o) != null) return;
                var used = o.Refs.FirstOrDefault(r => Engine.RefersTo(r.Key, stat.Path));
                if (used.Key != null) { result.Add(new Item { Stat = stat, Vendor = vendor, Verdict = Verdict.Blocked, Why = "사용 중: " + used.Value + "이(가) 이 폴더를 가리킴" }); return; }
                var app = new App { Name = name, Publisher = vendor, Location = Engine.Canon(stat.Path), Manual = true };
                var c = Engine.Ctx.Build(app, apps, running, deps); deps = c.Dependents;
                string why; var v = Engine.Judge(new Hit { Kind = "폴더", Path = app.Location, Owner = app }, c, out why);
                if (v != Verdict.Blocked) why = "확인 필요: 지금 설치된 프로그램과 연결되지 않는 폴더(이름 기준 판정)";
                if (v != Verdict.Blocked && vendorInstalled) { v = Verdict.Blocked; why = "같은 제작사(" + vendor + ")의 프로그램이 설치되어 있어 공용 구성요소일 수 있음 — 확실하면 [흔적 검사로 확인]으로 직접 검사"; }
                if (v != Verdict.Blocked && stat.LastChange > DateTime.Now.AddDays(-RecentDays)) { v = Verdict.Blocked; why = "최근 " + RecentDays + "일 안에 안쪽 파일이 바뀜(" + stat.LastChange.ToString("MM-dd") + ") — 사용 중인 프로그램일 수 있음"; }
                // R6 게임 저장 파일 경고
                if (v != Verdict.Blocked)
                {
                    bool saves = SaveName.IsMatch(name) || n.Contains("save");
                    if (!saves) try { saves = Directory.EnumerateDirectories(stat.Path).Any(d => SaveName.IsMatch(Path.GetFileName(d))); } catch { }
                    if (saves) why += " — 주의: 게임 저장 파일(Saved·Saves 등)이 있을 수 있음";
                }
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
