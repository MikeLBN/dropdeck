using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DropDeck
{
    sealed class UpdateInfo
    {
        public Version Latest;
        public string Tag, PageUrl, AssetUrl;
        public bool IsNewer;
    }

    /// <summary>
    /// Update check and self-update from the public GitHub releases, without signing in.
    /// </summary>
    static class Updater
    {
        public static string RepoUrl { get { return "https://github.com/" + BuildInfo.Repo; } }
        public static string ReleasesUrl { get { return RepoUrl + "/releases"; } }

        public static Version Current
        {
            get { Version v; return Version.TryParse(BuildInfo.Version, out v) ? v : new Version(0, 0, 0); }
        }

        public static string CommitShort { get { return BuildInfo.Commit.Length > 7 ? BuildInfo.Commit.Substring(0, 7) : BuildInfo.Commit; } }

        // ---- check -------------------------------------------------------------------------------

        internal static HttpWebRequest Request(string url, string accept)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "DropDeck/" + BuildInfo.Version;
            r.Accept = accept;
            r.Timeout = 20000;
            return r;
        }

        /// <summary>Latest release. Throws with a readable message on failure.</summary>
        public static UpdateInfo Check()
        {
            try
            {
                using (var resp = Request("https://api.github.com/repos/" + BuildInfo.Repo + "/releases/latest", "application/vnd.github+json").GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return Read(rd.ReadToEnd());
            }
            catch (WebException ex)
            {
                using (var hr = ex.Response as HttpWebResponse)
                    throw new Exception(hr == null ? Why(0, false) : Why((int)hr.StatusCode, hr.Headers["X-RateLimit-Remaining"] == "0" || hr.Headers["Retry-After"] != null));
            }
        }

        /// <summary>One line for a check that failed. GitHub allows 60 requests an hour per network without signing in. status 0: no answer.</summary>
        internal static string Why(int status, bool limited)
        {
            if (status == 429 || (status == 403 && limited)) return "GitHub's hourly limit is reached. Try again later.";
            if (status == 0) return "Couldn't reach GitHub.";
            return "GitHub answered with error " + status + ".";
        }

        /// <summary>GitHub's answer about a release.</summary>
        internal static UpdateInfo Read(string json)
        {
            var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var info = new UpdateInfo { Tag = o["tag_name"] as string, PageUrl = o["html_url"] as string };
            Version v;
            info.Latest = Version.TryParse((info.Tag ?? "").TrimStart('v', 'V'), out v) ? v : new Version(0, 0, 0);
            var assets = o["assets"] as System.Collections.ArrayList;
            if (assets != null)
                foreach (Dictionary<string, object> a in assets)
                    if (((string)a["name"]).EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { info.AssetUrl = a["browser_download_url"] as string; break; }
            info.IsNewer = info.Latest > Current;
            return info;
        }

        // ---- install -----------------------------------------------------------------------------

        /// <summary>
        /// Downloads the release zip, swaps DropDeck.exe (the running exe can be renamed, not overwritten),
        /// closes the running island and starts the new version. progress: 0..1.
        /// </summary>
        public static void Install(UpdateInfo u, Action<string> status)
        {
            if (string.IsNullOrEmpty(u.AssetUrl)) throw new Exception("The release has no zip.");
            string dir = Path.Combine(Path.GetTempPath(), "DropDeck-update-" + u.Tag);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "DropDeck.zip");

            status("Downloading " + u.Tag + "…");
            using (var resp = Request(u.AssetUrl, "application/octet-stream").GetResponse())
            using (var f = File.Create(zip)) resp.GetResponseStream().CopyTo(f);

            status("Installing…");
            string newExe = Path.Combine(dir, "DropDeck.exe");
            if (File.Exists(newExe)) File.Delete(newExe);
            using (var za = ZipFile.OpenRead(zip))
            {
                var e = za.GetEntry("DropDeck.exe");
                if (e == null) throw new Exception("DropDeck.exe isn't in the release zip.");
                e.ExtractToFile(newExe);
            }

            string exe = Assembly.GetEntryAssembly().Location;
            string old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Copy(newExe, exe); }
            catch { File.Move(old, exe); throw; }   // put the old one back

            status("Restarting…");
            RestartIsland(exe);
        }

        /// <summary>Asks the running island to quit (named event), waits for it, starts the exe again.</summary>
        public static void RestartIsland(string exe)
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(ExitEventName)) ev.Set();
            }
            catch { }
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                if (p.Id == me) continue;
                try { if (!p.WaitForExit(6000)) p.Kill(); } catch { }
            }
            Process.Start(exe);
        }

        public const string ExitEventName = @"Local\DropDeck.Exit";

        /// <summary>Removes the previous exe left behind by an update.</summary>
        public static void CleanUp()
        {
            try
            {
                string old = Assembly.GetEntryAssembly().Location + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            catch { }
        }
    }
}
