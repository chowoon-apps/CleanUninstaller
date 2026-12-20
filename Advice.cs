using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CleanUninstaller
{
    enum AdviceLevel { Remove, IfUnused, Keep, Never, Unknown }

    /// <summary>U5 [삭제해도 될까?] 판단 결과 한 장.</summary>
    sealed class Advice
    {
        public App A; public AdviceLevel Level; public string Headline = "";
        public List<string> Reasons = new List<string>();
        public List<KeyValuePair<string, string>> Facts = new List<KeyValuePair<string, string>>();
        public string Effect = ""; public string SignFile = "";

        public static string LevelText(AdviceLevel l)
        {
            switch (l)
            {
                case AdviceLevel.Remove: return "지워도 됨";
                case AdviceLevel.IfUnused: return "안 쓰면 지워도 됨";
                case AdviceLevel.Keep: return "그대로 두기 권장";
                case AdviceLevel.Never: return "지우면 안 됨";
                default: return "판단 근거 부족";
            }
        }

        public static Color LevelColor(AdviceLevel l)
        {
            switch (l)
            {
                case AdviceLevel.Remove: return Color.FromArgb(46, 160, 67);
                case AdviceLevel.IfUnused: return Color.FromArgb(46, 120, 200);
                case AdviceLevel.Keep: return Color.FromArgb(214, 158, 0);
                case AdviceLevel.Never: return Color.FromArgb(207, 34, 46);
                default: return Color.Gray;
            }
        }
    }

    /// <summary>
    /// U5 (0.6.2): 프로그램 하나를 지워도 되는지 이 PC에서 읽은 사실만으로 판단합니다. 인터넷·AI를 쓰지 않습니다.
    /// 결론 4단계(지워도 됨 / 안 쓰면 지워도 됨 / 그대로 두기 권장 / 지우면 안 됨) + 근거 부족.
    /// 시스템·공용 구성요소는 내장 설명표(바뀌지 않는 사실만)로 설명합니다.
    /// </summary>
    static class Advisor
    {
        internal sealed class Known
        {
            public Regex Name; public AdviceLevel Level; public string What, Effect; public Regex Vendor; public string VendorText;
            public Known(string re, AdviceLevel l, string what, string effect, string vendor = null, string vendorText = null)
            {
                Name = new Regex(re, RegexOptions.IgnoreCase); Level = l; What = what; Effect = effect;
                // 보통의 게시자: 지정하지 않으면 설명이 Microsoft·Windows로 시작하는 항목은 Microsoft
                if (vendor == null && (what.StartsWith("Microsoft") || what.StartsWith("Windows"))) { vendor = "Microsoft"; vendorText = "Microsoft"; }
                if (vendor != null) { Vendor = new Regex(vendor, RegexOptions.IgnoreCase); VendorText = vendorText ?? vendor; }
            }
        }

        /// <summary>내장 설명표: 누구나 확인할 수 있는, 시간이 지나도 바뀌지 않는 설명만 적습니다.</summary>
        internal static readonly List<Known> Table = new List<Known>
        {
            new Known(@"Visual C\+\+ .*Redistributable|Visual C\+\+ .*Runtime", AdviceLevel.Keep, "Microsoft Visual C++ 재배포 패키지 — 여러 프로그램·게임이 함께 쓰는 실행 부품입니다. 같은 이름이 여러 개 있는 것은 연도·32비트/64비트가 달라서이며 정상입니다.", "이 부품을 쓰는 프로그램·게임이 실행되지 않거나 \"DLL이 없음\" 오류가 날 수 있음"),
            new Known(@"\.NET (Desktop |ASP\.NET Core |Windows Desktop )?Runtime|Microsoft \.NET|\.NET Framework|Windows Desktop Runtime|ASP\.NET Core", AdviceLevel.Keep, "Microsoft .NET 실행 환경 — .NET으로 만든 프로그램이 실행될 때 필요합니다. 버전마다 따로 설치되며, 어떤 프로그램이 어느 버전을 쓰는지는 밖에서 알기 어렵습니다.", "이 버전의 .NET이 필요한 프로그램이 실행되지 않고 설치 안내 창이 뜰 수 있음"),
            new Known(@"WebView2", AdviceLevel.Keep, "Microsoft Edge WebView2 런타임 — Windows와 여러 앱이 화면(웹 화면)을 그릴 때 씁니다.", "이것을 쓰는 앱 화면이 비거나 열리지 않을 수 있음, 다시 설치될 수 있음"),
            new Known(@"DirectX", AdviceLevel.Keep, "Microsoft DirectX 구성요소 — 게임 그래픽·소리에 쓰는 공용 부품입니다.", "오래된 게임이 실행되지 않을 수 있음"),
            new Known(@"XNA Framework", AdviceLevel.Keep, "Microsoft XNA Framework 재배포 패키지 — XNA로 만든 게임(주로 2010년대 인디 게임)이 실행될 때 필요합니다. 용량이 작습니다.", "XNA로 만든 게임이 실행되지 않을 수 있음"),
            new Known(@"^Microsoft GameInput", AdviceLevel.Keep, "Microsoft GameInput — 게임패드·키보드 같은 입력 장치를 게임이 읽을 때 쓰는 Windows 구성요소입니다.", "일부 게임에서 입력 장치가 인식되지 않을 수 있음"),
            new Known(@"Application Compatibility|Compatibility Fix", AdviceLevel.Keep, "Windows 호환성 구성요소 — 오래된 프로그램·게임·드라이버가 최신 Windows에서 제대로 돌도록 맞추는 Microsoft 구성요소입니다.", "호환성 설정이 빠져 일부 프로그램이 멈추거나 오류가 날 수 있음, Windows 업데이트로 다시 설치될 수 있음"),
            new Known(@"Update Health Tools|Windows PC Health Check", AdviceLevel.Keep, "Windows 업데이트 관련 Microsoft 도구입니다.", "Windows 업데이트 확인 기능 일부가 동작하지 않을 수 있음, 다시 설치될 수 있음"),
            new Known(@"Windows (Software Development Kit|SDK)|Windows Driver Kit", AdviceLevel.Keep, "Windows 개발 도구(SDK) — 프로그램을 만들 때 쓰는 개발용 구성요소입니다.", "개발 도구(Visual Studio 등)로 빌드가 안 될 수 있음"),
            new Known(@"^(?!.*(Booster|Easy|Updater|Genius|Talent|Doctor|Fix|Checker|Cleaner)).*(Chipset|\bDrivers?\b|드라이버)", AdviceLevel.Never, "장치 드라이버 — 하드웨어(칩셋·그래픽·소리·네트워크 등)를 Windows가 쓰게 해 줍니다.", "해당 장치가 동작하지 않거나 성능이 떨어질 수 있음"),
            new Known(@"^Python Launcher", AdviceLevel.Keep, "Python 실행 도우미(py 명령) — 설치된 Python 버전을 골라 실행해 줍니다.", "py 명령과 .py 파일 더블 클릭 실행이 안 될 수 있음", "Python Software Foundation", "Python Software Foundation"),
            new Known(@"Vulkan Run ?Time|OpenAL|PhysX", AdviceLevel.Keep, "게임용 공용 구성요소(그래픽·소리·물리 처리)입니다.", "이 구성요소를 쓰는 게임이 실행되지 않을 수 있음"),
            new Known(@"^Java( \d+)?( Update \d+)?( \(64-bit\))?$|Java\(TM\)|Java SE Runtime", AdviceLevel.IfUnused, "Java 실행 환경 — Java로 만든 프로그램(일부 게임 서버·도구)을 실행할 때 필요합니다.", "Java 프로그램을 쓰지 않으면 영향 없음, 필요하면 다시 설치", "Oracle|Sun Microsystems", "Oracle"),
        };

        internal static Known Lookup(string name) { return Table.FirstOrDefault(k => k.Name.IsMatch(name ?? "")); }

        // ── 디지털 서명(파일 안 서명만 확인, 인터넷으로 폐기 여부를 묻지 않음) ──
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, IntPtr data);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfo_ { public uint cbStruct; public IntPtr path; public IntPtr hFile; public IntPtr known; }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData { public uint cbStruct; public IntPtr policy, sip; public uint ui, revoke, union; public IntPtr file; public uint state; public IntPtr hState, url; public uint prov, ctx; public IntPtr settings; }

        /// <summary>서명 상태: "유효", "없음", "유효하지 않음(코드)". signer: 서명한 회사 이름(있으면).</summary>
        internal static string Signature(string file, out string signer)
        {
            signer = "";
            try { var cert = X509Certificate.CreateFromSignedFile(file); var m = Regex.Match(cert.Subject, @"CN=(""[^""]+""|[^,]+)"); signer = m.Success ? m.Groups[1].Value.Trim('"') : cert.Subject; } catch { }
            IntPtr pPath = Marshal.StringToHGlobalUni(file), pFile = IntPtr.Zero, pData = IntPtr.Zero;
            try
            {
                var fi = new FileInfo_ { cbStruct = (uint)Marshal.SizeOf(typeof(FileInfo_)), path = pPath };
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo_))); Marshal.StructureToPtr(fi, pFile, false);
                var td = new TrustData { cbStruct = (uint)Marshal.SizeOf(typeof(TrustData)), ui = 2, revoke = 0, union = 1, file = pFile, state = 1, prov = 0x10 | 0x1000 };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustData))); Marshal.StructureToPtr(td, pData, false);
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                int r = WinVerifyTrust(IntPtr.Zero, ref action, pData);
                var closed = (TrustData)Marshal.PtrToStructure(pData, typeof(TrustData)); closed.state = 2; Marshal.StructureToPtr(closed, pData, false);
                WinVerifyTrust(IntPtr.Zero, ref action, pData);
                if (r == 0) return "유효";
                if ((uint)r == 0x800B0100) return "없음";
                return "유효하지 않음(0x" + ((uint)r).ToString("X8") + ")";
            }
            catch (Exception e) { return "확인 못 함(" + e.Message + ")"; }
            finally { Marshal.FreeHGlobal(pPath); if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile); if (pData != IntPtr.Zero) Marshal.FreeHGlobal(pData); }
        }

        /// <summary>서명을 확인할 대표 파일: 아이콘 파일(exe) → 설치 폴더 대표 실행 파일 → 제거 프로그램(Windows 폴더 제외).</summary>
        internal static string SignTarget(App a)
        {
            string p; int i;
            if (AppIcons.ParseSpec(a.Icon, out p, out i) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p) && !IsWindows(p)) return p;
            var main = AppIcons.MainExe(a); if (main.Length > 0) return main;
            var cmd = Engine.Exe(a.Command); if (cmd.Length > 0 && File.Exists(cmd) && !IsWindows(cmd)) return cmd;
            return MsiPackage(a);
        }

        /// <summary>U5b: MSI 프로그램이 Windows에 보관한 설치 파일(C:\Windows\Installer\*.msi). 없으면 빈 문자열.</summary>
        internal static string MsiPackage(App a)
        {
            string id = a.Key.Length > 0 ? a.Key.Substring(a.Key.LastIndexOf('\\') + 1) : "";
            string packed = AppIcons.PackedGuid(id); if (packed.Length == 0) return "";
            try
            {
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var ud = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData"))
                    if (ud != null)
                        foreach (var sid in ud.GetSubKeyNames())
                            using (var k = ud.OpenSubKey(sid + @"\Products\" + packed + @"\InstallProperties"))
                            {
                                if (k == null) continue;
                                var p = Engine.Canon(Environment.ExpandEnvironmentVariables(Engine.S(k, "LocalPackage")));
                                if (p.Length > 0 && File.Exists(p) && p.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return p;
                            }
            }
            catch { }
            return "";
        }

        static bool IsWindows(string p) { return Engine.Under(p, Engine.Canon(Environment.GetFolderPath(Environment.SpecialFolder.Windows))); }

        /// <summary>이 프로그램 설치 폴더 안을 가리키는 서비스 이름(읽기 전용).</summary>
        internal static List<string> Services(App a)
        {
            var r = new List<string>();
            if (a.Location.Length <= 3) return r;
            try
            {
                using (var b = Engine.Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    if (k != null)
                        foreach (var n in k.GetSubKeyNames())
                            using (var sk = k.OpenSubKey(n))
                                if (sk != null && Engine.RefersTo(Engine.S(sk, "ImagePath"), a.Location)) r.Add(n);
            }
            catch { }
            return r;
        }

        /// <summary>판단 카드 만들기(바깥 스레드에서). now는 시험용.</summary>
        internal static Advice Make(App a, List<App> apps, DateTime now, List<string> running = null, string signStatus = null, string signer = null, List<string> services = null)
        {
            var d = new Advice { A = a };
            var known = Lookup(a.Name);
            string sign = signStatus, who = signer ?? "";
            if (sign == null)
            {
                d.SignFile = a.Store ? "" : SignTarget(a);
                sign = d.SignFile.Length > 0 ? Signature(d.SignFile, out who) : "확인할 실행 파일 없음";
            }
            running = running ?? Engine.RunningImages();
            services = services ?? Services(a);
            var runHere = a.Location.Length > 3 ? running.Where(x => Engine.Under(x, a.Location)).Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();
            int days = a.LastRun == DateTime.MinValue ? -1 : (int)(now - a.LastRun).TotalDays;

            // 확인한 근거(이 PC에서 읽은 값만)
            Action<string, string> fact = (k, v) => d.Facts.Add(new KeyValuePair<string, string>(k, string.IsNullOrEmpty(v) ? "(없음)" : v));
            fact("게시자", a.Publisher);
            fact("버전", a.Version);
            string date = a.Date; if (Regex.IsMatch(date ?? "", @"^\d{8}$")) date = date.Substring(0, 4) + "-" + date.Substring(4, 2) + "-" + date.Substring(6, 2);
            fact("설치 날짜", date);
            fact("마지막 실행", days < 0 ? "기록 없음" : LastRun.Text(a.LastRun) + " (" + (days == 0 ? "오늘" : days + "일 전") + ", " + a.LastRunSource + ")");
            fact("디지털 서명", sign + (who.Length > 0 ? " — " + who : "") + (d.SignFile.Length > 0 ? " (" + (d.SignFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? "보관된 설치 파일 " : "") + Path.GetFileName(d.SignFile) + ")" : ""));
            fact("분류", a.Category + (a.Msi ? " · MSI 설치" : "") + (a.Store ? " · 스토어 앱" : ""));
            fact("설치 위치", a.Location.Length > 0 ? a.Location + " (" + Engine.State(a.Location) + ")" : "");
            if (runHere.Count > 0) fact("지금 실행 중", string.Join(", ", runHere.Take(5)));
            if (services.Count > 0) fact("서비스", string.Join(", ", services.Take(5)) + " — 제거 시 함께 정리 대상");

            bool signedOk = sign == "유효";
            if (known != null)
            {
                d.Level = known.Level; d.Headline = known.What; d.Effect = known.Effect;
                if (known.Level == AdviceLevel.Keep) d.Reasons.Add("공용 구성요소라 다른 프로그램이 쓰고 있는지 밖에서 정확히 알 수 없음 — 지울 이익(용량)보다 위험이 큼");
                if (known.Name.ToString().StartsWith("^Python") && !apps.Any(x => Regex.IsMatch(x.Name, @"^Python \d"))) { d.Level = AdviceLevel.IfUnused; d.Reasons.Add("이 PC에 Python 본체가 보이지 않음 — Python을 쓰지 않으면 지워도 됨"); d.Effect = "Python을 쓰지 않으면 영향 없음"; }
                // U5b: 이름만 맞고 게시자가 없거나 다르면, 이름만으로 판단했다는 것을 밝힘(흉내 낸 이름일 가능성)
                if (a.Publisher.Length == 0)
                {
                    d.Headline = "이름으로 보면: " + d.Headline;
                    d.Reasons.Add("주의: 게시자 정보가 없어 이름만으로 판단함 — 진짜 구성요소인지 확인 못 함([인터넷 검색]·[AI에게 물어볼 질문 복사]로 확인 권장)");
                }
                else if (known.Vendor != null && !known.Vendor.IsMatch(a.Publisher))
                    d.Reasons.Add("주의: 이름은 " + known.VendorText + " 구성요소인데 게시자가 " + known.VendorText + "가 아님(" + a.Publisher + ") — 인터넷 검색으로 확인 권장");
            }
            else if (a.Protected) { d.Level = AdviceLevel.Never; d.Headline = "Windows·공용 구성요소로 보호된 항목입니다."; d.Effect = "Windows나 다른 프로그램이 동작하지 않을 수 있음"; d.Reasons.Add("CleanUninstaller는 보호 항목을 제거하지 않습니다(Windows 설정의 앱 목록에서도 신중히)."); }
            else if (a.Orphan) { d.Level = AdviceLevel.Remove; d.Headline = "프로그램 파일이 이미 없고 목록에만 남아 있습니다."; d.Effect = "실제 파일이 없어 영향 없음"; d.Reasons.Add("설치 위치·아이콘·제거 프로그램 파일이 모두 없음 → [목록에서만 제거] 또는 [강제 제거]로 남은 흔적을 정리할 수 있음"); }
            else if (a.Hidden) { d.Level = AdviceLevel.Keep; d.Headline = "다른 프로그램에 딸린 하위 구성요소입니다."; d.Effect = "본 프로그램이 제대로 동작하지 않을 수 있음"; d.Reasons.Add("본 프로그램을 지울 때 함께 지우는 것이 안전합니다."); }
            else if (a.Publisher.Length == 0 && a.Location.Length == 0 && d.SignFile.Length == 0 && days < 0 && !a.Store)
            { d.Level = AdviceLevel.Unknown; d.Headline = "무엇인지 알 수 있는 정보(게시자·설치 위치·실행 파일·실행 기록)가 없습니다."; d.Effect = "무엇인지 확인하기 전에는 지우지 않는 것이 안전"; d.Reasons.Add("[인터넷 검색]이나 [AI에게 물어볼 질문 복사]로 먼저 확인하세요."); }
            else
            {
                d.Level = AdviceLevel.IfUnused; d.Headline = "일반 프로그램입니다. 쓰지 않으면 지워도 됩니다.";
                d.Effect = "다시 필요하면 새로 설치하면 됨. 설정·저장 파일은 정밀 제거 결과창에서 남길지 고를 수 있음";
                if (days >= 180) d.Reasons.Add("마지막 실행이 " + days + "일 전 — 오래 쓰지 않은 프로그램");
                else if (days >= 0 && days <= 30) d.Reasons.Add("최근 " + (days == 0 ? "오늘" : days + "일 전") + " 실행함 — 계속 쓰는 프로그램이면 유지");
                else if (days < 0) d.Reasons.Add("실행 기록이 없음 — 바로가기 없이 실행했거나 기록이 지워졌을 수 있음(쓰지 않았다는 뜻은 아님)");
                if (Regex.IsMatch(a.Location, @"\\steamapps\\common\\", RegexOptions.IgnoreCase)) d.Reasons.Add("Steam 게임 — Steam 라이브러리에서 제거하는 것이 정상 방법(클라우드 저장은 유지)");
            }
            if (runHere.Count > 0) d.Reasons.Add("지금 실행 중 — 지우려면 먼저 종료");
            if (!signedOk && sign == "없음" && !a.Store && known == null && d.Level != AdviceLevel.Never) d.Reasons.Add("실행 파일에 디지털 서명이 없음 — 개인 개발·무료 프로그램에 흔하지만, 출처를 모르면 인터넷 검색 권장");
            if (sign.StartsWith("유효하지 않음")) d.Reasons.Add("주의: 디지털 서명이 유효하지 않음 — 파일이 바뀌었거나 인증서 문제, 출처 확인 권장");
            if (signedOk && who.Length > 0 && a.Publisher.Length > 0 && !SameCompany(who, a.Publisher)) d.Reasons.Add("참고: 서명한 회사(" + who + ")와 게시자 이름이 다름 — 배포 회사가 다른 경우가 흔함");
            if (d.Reasons.Count == 0 && signedOk) d.Reasons.Add("실행 파일 서명이 유효함" + (who.Length > 0 ? "(" + who + ")" : ""));
            return d;
        }

        internal static bool SameCompany(string a, string b)
        {
            Func<string, string> core = s => Engine.Norm(Regex.Replace(s, @"(?i)\b(inc|llc|ltd|co|corp|corporation|company|gmbh|limited|s\.?a|pte)\b\.?", ""));
            string x = core(a), y = core(b);
            return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x) || x.Substring(0, Math.Min(5, x.Length)) == y.Substring(0, Math.Min(5, y.Length)));
        }

        /// <summary>AI(Gemini·ChatGPT 등)에 붙여 넣을 질문. 사용자 폴더 경로는 %USERPROFILE%로 바꿔 이름이 드러나지 않게 합니다.</summary>
        internal static string Prompt(Advice d)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Func<string, string> hide = s => string.IsNullOrEmpty(home) || home.Length < 4 ? s : Regex.Replace(s ?? "", Regex.Escape(home), "%USERPROFILE%", RegexOptions.IgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine("Windows PC에 설치된 아래 프로그램을 삭제해도 되는지 간결하게 판단해 줘.");
            sb.AppendLine("형식: ① 결론 한 줄(지워도 됨 / 안 쓰면 지워도 됨 / 그대로 두기 권장 / 지우면 안 됨) ② 이유 2~3줄 ③ 지우면 생길 수 있는 일 한 줄 ④ 내 PC에서 확인할 것이 있으면 1~2개.");
            sb.AppendLine("확인되지 않은 내용(날짜·버전·사건 등)은 추측이라고 표시해 줘.");
            sb.AppendLine();
            sb.AppendLine("이름: " + d.A.Name);
            foreach (var f in d.Facts) sb.AppendLine(f.Key + ": " + hide(f.Value));
            sb.AppendLine("CleanUninstaller 판단(참고): " + Advice.LevelText(d.Level) + " — " + d.Headline);
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>U5 판단 카드 창: 결론 한 줄 + 이유 + 확인한 근거 + 지우면 생길 일 + 버튼 4개.</summary>
    class AdviceForm : Form
    {
        public AdviceForm(Advice d, bool dark)
        {
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Text = "삭제해도 될까? — " + d.A.Name; Size = new Size(640, 470); MinimumSize = new Size(480, 360); StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9);
            // 위: 색 동그라미 + 결론 한 줄 / 그 아래: 설명과 이유(줄바꿈, 길면 스크롤) / 가운데: 확인한 근거 목록
            var top = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 4, 12, 0) };
            var dot = new Label { Text = "●", ForeColor = Advice.LevelColor(d.Level), Font = new Font("Segoe UI", 16, FontStyle.Bold), Dock = DockStyle.Left, Width = 34, TextAlign = ContentAlignment.MiddleCenter };
            var level = new Label { Text = "결론: " + Advice.LevelText(d.Level), Font = new Font("Segoe UI", 13, FontStyle.Bold), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            top.Controls.Add(level); top.Controls.Add(dot);
            var text = new TextBox { Dock = DockStyle.Top, Height = 92, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, TabStop = false, BackColor = SystemColors.Control,
                Text = d.Headline + (d.Reasons.Count > 0 ? "\r\n" + string.Join("\r\n", d.Reasons.Select(r => "• " + r)) : "") };
            var textPad = new Panel { Dock = DockStyle.Top, Height = 96, Padding = new Padding(14, 2, 12, 2) };
            text.Dock = DockStyle.Fill; textPad.Controls.Add(text);

            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true };
            list.Columns.Add("확인한 것", 110); list.Columns.Add("내용", 490);
            foreach (var f in d.Facts) list.Items.Add(new ListViewItem(new[] { f.Key, f.Value }) { ToolTipText = f.Value });

            var effect = new Label { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(12, 6, 12, 0), Text = "지우면: " + d.Effect, AutoEllipsis = true };
            var copied = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Color.SeaGreen, Padding = new Padding(12, 2, 12, 0), AutoEllipsis = true };
            var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var close = new Button { Text = "닫기", Width = 80, DialogResult = DialogResult.Cancel };
            var remove = new Button { Text = "정밀 제거", Width = 100, DialogResult = DialogResult.Yes, Enabled = !d.A.Protected && !d.A.Hidden };
            var ai = new Button { Text = "AI에게 물어볼 질문 복사", Width = 170 };
            var web = new Button { Text = "인터넷 검색", Width = 100 };
            ai.Click += (s, e) => { try { Clipboard.SetText(Advisor.Prompt(d)); copied.Text = "복사했습니다 — Gemini·ChatGPT에 붙여 넣으세요"; } catch (Exception ex) { copied.Text = "복사 실패: " + ex.Message; } };
            web.Click += (s, e) => { try { Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(d.A.Name + " 삭제해도 되나")); } catch { } };
            panel.Controls.AddRange(new Control[] { close, remove, ai, web });
            var tips = new ToolTip();
            tips.SetToolTip(ai, "이름·게시자·버전·서명 등 확인한 사실을 넣은 질문을 클립보드에 복사합니다. 사용자 폴더 이름은 %USERPROFILE%로 바꿔 넣습니다.");
            tips.SetToolTip(remove, d.A.Protected || d.A.Hidden ? "보호 항목·하위 구성요소는 여기서 제거하지 않습니다" : "정밀 제거: 제거 프로그램 실행 → 남은 흔적 검사 → 골라서 백업 후 정리");
            Controls.Add(list); Controls.Add(textPad); Controls.Add(top); Controls.Add(effect); Controls.Add(copied); Controls.Add(panel);
            CancelButton = close; AcceptButton = close;
            if (dark) { BackColor = Color.FromArgb(35, 35, 35); ForeColor = Color.Gainsboro; text.BackColor = BackColor; text.ForeColor = ForeColor; list.BackColor = Color.FromArgb(30, 30, 30); list.ForeColor = Color.Gainsboro; }
            Ui.Fit(this, true);
        }
    }
}
