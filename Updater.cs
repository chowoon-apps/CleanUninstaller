using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CleanUninstaller
{
    /// <summary>프로그램 버전과 실행 파일 위치. 포터블 프로그램이므로 지금 실행 중인 EXE 자리가 곧 설치 위치입니다.</summary>
    static class AppInfo
    {
        public const string Version = "0.7.0";
        public const string Name = "CleanUninstaller";
        public static string Title { get { return Name + " " + Version; } }
        public static string Exe { get { return Path.GetFullPath(Application.ExecutablePath); } }
        public static string Dir { get { return Path.GetDirectoryName(Exe); } }

        /// <summary>단일 실행용 이름. 버전이 바뀌어도 같아야 서로 다른 버전이 동시에 실행되지 않습니다.</summary>
        public const string MutexName = @"Local\CleanUninstaller.Main";
        /// <summary>0.2.0이 쓰던 이름. 0.2.0이 실행 중인지 확인하는 데만 씁니다.</summary>
        public const string OldMutexName = @"Local\CleanUninstaller.Managed.020";
    }

    /// <summary>GitHub 릴리스 한 건의 업데이트 정보.</summary>
    sealed class UpdateInfo
    {
        public Version Version;
        public string Tag, Notes, Url, Sha256, PageUrl;
        public long Size;
    }

    /// <summary>
    /// 공용 업데이트 모듈(ZipEasy 0.4.1에서 가져와 포터블·관리자 권한 프로그램에 맞게 고침).
    /// - 사용자가 [업데이트 확인]을 누를 때만 GitHub 공개 API로 최신 정식 릴리스를 확인합니다(자동 확인·상주 없음, 보내는 정보 없음).
    /// - 다운로드 주소는 chowoon-apps/CleanUninstaller 릴리스로만 허용합니다(관리자 권한으로 실행되는 프로그램이기 때문).
    /// - 받은 파일은 크기와 SHA256이 릴리스 정보와 같아야 하며, 프로그램 이름과 버전도 확인합니다.
    /// - 실행 중인 EXE를 .old로 바꾸고 새 EXE를 같은 자리에 놓은 뒤 새 버전을 실행합니다.
    ///   새 버전이 30초 안에 "정상 시작" 신호를 보내지 않고 종료되면 이전 버전으로 되돌립니다.
    /// </summary>
    static class Updater
    {
        public const string Owner = "chowoon-apps", Repo = "CleanUninstaller", Asset = "CleanUninstaller.exe";
        public const string PageUrl = "https://github.com/" + Owner + "/" + Repo + "/releases";
        internal static string ApiBase = "https://api.github.com"; // 시험용으로만 바꿈
        internal static bool StrictUrl = true;                     // 시험용으로만 끔

        public static Version Current { get { return new Version(AppInfo.Version); } }
        public static string ExePath { get { return AppInfo.Exe; } }
        public static string OldPath { get { return ExePath + ".old"; } }
        public static string DownloadPath { get { return ExePath + ".download"; } }

        static string ReadyEventName(int oldPid) { return @"Local\CleanUninstaller.UpdateReady." + oldPid; }

        static HttpWebRequest Request(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "CleanUninstaller-Updater/" + AppInfo.Version;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;
            return req;
        }

        /// <summary>최신 정식 릴리스를 조회합니다. 릴리스가 하나도 없으면 null.</summary>
        public static UpdateInfo CheckLatest()
        {
            var req = Request(ApiBase + "/repos/" + Owner + "/" + Repo + "/releases/latest");
            req.Accept = "application/vnd.github+json";
            string json;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    json = r.ReadToEnd();
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return null;
                if (resp != null && (int)resp.StatusCode == 403)
                    throw new IOException("GitHub 조회 횟수 제한에 걸렸습니다. 1시간쯤 뒤에 다시 시도하세요.");
                throw new IOException("업데이트 서버에 연결하지 못했습니다. 인터넷 연결을 확인하세요.\r\n" + ex.Message);
            }
            return Parse(json);
        }

        internal static UpdateInfo Parse(string json)
        {
            var d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (d == null) throw new InvalidDataException("업데이트 정보를 읽을 수 없습니다.");
            string tag = d.ContainsKey("tag_name") ? d["tag_name"] as string : null;
            Version v;
            if (tag == null || !System.Version.TryParse(tag.TrimStart('v', 'V'), out v))
                throw new InvalidDataException("업데이트 버전 형식이 올바르지 않습니다: " + tag);
            var info = new UpdateInfo
            {
                Version = Normalize(v),
                Tag = tag,
                Notes = d.ContainsKey("body") ? d["body"] as string ?? "" : "",
                PageUrl = d.ContainsKey("html_url") ? d["html_url"] as string : null
            };
            var assets = d.ContainsKey("assets") ? d["assets"] as IEnumerable : null;
            if (assets != null)
            {
                foreach (var o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null || !a.ContainsKey("name") || !string.Equals(a["name"] as string, Asset, StringComparison.OrdinalIgnoreCase)) continue;
                    info.Url = a.ContainsKey("browser_download_url") ? a["browser_download_url"] as string : null;
                    info.Size = a.ContainsKey("size") ? Convert.ToInt64(a["size"]) : 0;
                    var digest = a.ContainsKey("digest") ? a["digest"] as string : null;
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7);
                }
            }
            // 릴리스 설명의 "SHA256: ..." 줄도 확인합니다. 두 값이 모두 있으면 서로 같아야 합니다.
            var m = Regex.Match(info.Notes, @"SHA256\s*[:=]\s*([0-9a-fA-F]{64})");
            if (m.Success)
            {
                if (info.Sha256 != null && !string.Equals(info.Sha256, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("릴리스의 SHA256 값이 서로 다릅니다. 업데이트를 중단합니다.");
                info.Sha256 = m.Groups[1].Value;
            }
            if (info.Url == null) throw new InvalidDataException("릴리스에 " + Asset + " 파일이 없습니다.");
            if (StrictUrl && !info.Url.StartsWith("https://github.com/" + Owner + "/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("허용되지 않은 다운로드 주소입니다. 업데이트를 중단합니다.\r\n" + info.Url);
            if (info.Sha256 == null) throw new InvalidDataException("릴리스에 검증용 SHA256 값이 없어 업데이트하지 않습니다.");
            if (info.Size <= 0) throw new InvalidDataException("릴리스 파일 크기 정보가 없어 업데이트하지 않습니다.");
            return info;
        }

        static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        public static bool IsNewer(UpdateInfo info)
        {
            return info != null && info.Version > Normalize(Current);
        }

        /// <summary>새 EXE를 받아 크기·SHA256·프로그램 이름·버전을 검사합니다. 실패하면 받은 파일을 지웁니다.</summary>
        public static void Download(UpdateInfo info, string target, Action<int> progress, CancellationToken cancel)
        {
            try
            {
                if (File.Exists(target)) File.Delete(target);
                var req = Request(info.Url);
                using (cancel.Register(() => { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                using (var sha = SHA256.Create())
                {
                    long total = info.Size, done = 0;
                    var buffer = new byte[81920];
                    int read, last = -1;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        done += read;
                        if (done > total || done > 100L * 1024 * 1024) throw new InvalidDataException("받은 파일 크기가 릴리스 정보와 다릅니다.");
                        if (progress != null)
                        {
                            int p = (int)Math.Min(100, done * 100 / total);
                            if (p != last) { last = p; progress(p); }
                        }
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    string hash = BitConverter.ToString(sha.Hash).Replace("-", "");
                    if (done != total) throw new InvalidDataException("받은 파일 크기가 릴리스 정보와 다릅니다.");
                    if (!string.Equals(hash, info.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("받은 파일의 SHA256이 릴리스 정보와 다릅니다. 업데이트를 중단합니다.");
                }
                CheckAssembly(target, info.Version, info.Tag);
            }
            catch (WebException) when (cancel.IsCancellationRequested)
            {
                TryDelete(target);
                throw new OperationCanceledException();
            }
            catch
            {
                TryDelete(target);
                throw;
            }
        }

        internal static void CheckAssembly(string file, Version expected, string tag)
        {
            AssemblyName name;
            try { name = AssemblyName.GetAssemblyName(file); }
            catch { throw new InvalidDataException("받은 파일이 올바른 프로그램이 아닙니다."); }
            if (name.Name != AppInfo.Name) throw new InvalidDataException("받은 파일이 CleanUninstaller 프로그램이 아닙니다.");
            if (Normalize(name.Version) != expected) throw new InvalidDataException("받은 프로그램의 버전(" + name.Version + ")이 릴리스(" + tag + ")와 다릅니다.");
        }

        /// <summary>
        /// 실행 중인 EXE를 .old로 바꾸고 받은 EXE로 교체한 뒤 새 버전을 실행합니다.
        /// 새 버전이 정상 시작 신호를 보내면 반환(호출한 쪽은 종료). 실패하면 이전 상태로 되돌리고 예외.
        /// 호출 전에 단일 실행 잠금을 풀어 두어야 새 버전이 시작할 수 있습니다.
        /// </summary>
        public static void ApplyAndLaunch(string downloaded, string extraArgs = "")
        {
            string exe = ExePath, old = OldPath;
            int pid = Process.GetCurrentProcess().Id;
            if (File.Exists(old)) File.Delete(old); // 이전 업데이트의 찌꺼기
            File.Move(exe, old);                      // 실행 중인 EXE도 이름 바꾸기는 가능
            try { File.Move(downloaded, exe); }
            catch { File.Move(old, exe); throw; }

            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName(pid)))
            {
                Process p;
                try
                {
                    // 관리자 권한으로 실행 중인 프로그램이 직접 실행하므로 새 버전도 같은 권한으로 시작됩니다(UAC 창 다시 안 뜸).
                    p = Process.Start(new ProcessStartInfo(exe, ("--updated " + pid + " " + extraArgs).Trim()) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
                }
                catch (Exception ex)
                {
                    Rollback(exe, old);
                    throw new IOException("새 버전을 실행하지 못해 이전 버전으로 되돌렸습니다: " + ex.Message);
                }
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed.TotalSeconds < 30)
                {
                    if (ready.WaitOne(250)) return;
                    if (p.HasExited)
                    {
                        Rollback(exe, old);
                        throw new IOException("새 버전이 시작 중 종료되어 이전 버전으로 되돌렸습니다. (종료 코드 " + p.ExitCode + ")");
                    }
                }
                // 30초 동안 신호도 종료도 없으면 느리게 시작하는 중으로 보고 넘깁니다(.old는 새 버전이 정리).
            }
        }

        static void Rollback(string exe, string old)
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(exe)) File.Delete(exe);
                    File.Move(old, exe);
                    return;
                }
                catch { Thread.Sleep(250); }
            }
        }

        /// <summary>새 버전 쪽: 메인 창이 뜬 뒤 이전 프로세스에 정상 시작을 알립니다.</summary>
        public static void SignalReady(int oldPid)
        {
            try
            {
                EventWaitHandle h;
                if (EventWaitHandle.TryOpenExisting(ReadyEventName(oldPid), out h)) using (h) h.Set();
            }
            catch { }
        }

        /// <summary>새 버전 쪽: 이전 프로세스 종료를 기다린 뒤 .old 파일을 지웁니다.</summary>
        public static void FinishAfterUpdate(int oldPid)
        {
            try { Process.GetProcessById(oldPid).WaitForExit(20000); } catch { }
            for (int i = 0; i < 20 && File.Exists(OldPath); i++)
            {
                try { File.Delete(OldPath); } catch { Thread.Sleep(500); }
            }
            Engine.Log("업데이트 완료: " + AppInfo.Version);
        }

        /// <summary>남아 있는 업데이트 임시 파일 정리(실행할 때마다 조용히 시도).</summary>
        public static void CleanupLeftovers()
        {
            TryDelete(OldPath);
            TryDelete(DownloadPath);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// 0.2.0(Go 런처 + 첫 실행 컴파일 방식)이 실행 폴더에 만든 파일을 찾습니다.
    /// 이름만 보고 지우지 않고, 0.2.0이 만든 파일이 맞는지 내용으로 확인합니다. 설정·로그·백업(%LOCALAPPDATA%)은 대상이 아닙니다.
    /// </summary>
    static class Leftovers020
    {
        public static List<string> Find(string dir)
        {
            var found = new List<string>();
            bool verified = false;
            try
            {
                string app = Path.Combine(dir, "CleanUninstaller.App.exe");
                if (File.Exists(app))
                {
                    try
                    {
                        if (AssemblyName.GetAssemblyName(app).Name == "CleanUninstaller.App") { found.Add(app); verified = true; }
                    }
                    catch { }
                }
                string mark = Path.Combine(dir, ".build-v2.txt");
                if (File.Exists(mark) && new FileInfo(mark).Length < 1024 &&
                    Regex.IsMatch(File.ReadAllText(mark).Trim(), @"^[0-9a-f]{64}\n[0-9a-f]{64}$"))
                { found.Add(mark); verified = true; }
                string log = Path.Combine(dir, "build.log");
                if (verified && File.Exists(log) && new FileInfo(log).Length < 1024 * 1024) found.Add(log);
                if (verified)
                    foreach (var d in Directory.GetDirectories(dir, ".cu-build-*"))
                        if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) found.Add(d);
            }
            catch { }
            return found;
        }

        /// <summary>지운 개수를 돌려줍니다. 0.2.0 프로그램이 실행 중이라 잠긴 파일은 건너뜁니다.</summary>
        public static int Delete(List<string> items)
        {
            int n = 0;
            foreach (var p in items)
            {
                try
                {
                    if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p);
                    n++;
                    Engine.Log("0.2.0 실행 파일 정리: " + p);
                }
                catch (Exception e) { Engine.Log("0.2.0 실행 파일 정리 실패: " + p + " " + e.Message); }
            }
            return n;
        }
    }
}
