using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DropDeck
{
    sealed class UpdateInfo
    {
        public Version Latest;
        public string Tag, PageUrl, AssetUrl;
        public string Token;   // what the release was found with: a token, or "" for the public way
        public bool IsNewer;
    }

    /// <summary>
    /// Update check and self-update from GitHub releases. A public repository needs no token. A token saved from when
    /// the repository was private (DPAPI-encrypted for the current Windows user) is tried first, then no token.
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

        // ---- token (DPAPI, current user) ------------------------------------------------------

        public static string Protect(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            var b = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(b);
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            try
            {
                if (!stored.StartsWith("dpapi:")) return stored;
                var b = ProtectedData.Unprotect(Convert.FromBase64String(stored.Substring(6)), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(b);
            }
            catch { return ""; }
        }

        // ---- check -------------------------------------------------------------------------------

        static HttpWebRequest Request(string url, string token, string accept)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "DropDeck/" + BuildInfo.Version;
            r.Accept = accept;
            r.Timeout = 20000;
            if (!string.IsNullOrEmpty(token)) r.Headers["Authorization"] = "Bearer " + token;
            return r;
        }

        /// <summary>Latest release. Throws with a readable message on failure.</summary>
        public static UpdateInfo Check(string token)
        {
            token = token ?? "";
            string json;
            try
            {
                using (var resp = (HttpWebResponse)Request("https://api.github.com/repos/" + BuildInfo.Repo + "/releases/latest", token, "application/vnd.github+json").GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    json = rd.ReadToEnd();
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                bool refused = hr != null && (hr.StatusCode == HttpStatusCode.Unauthorized || hr.StatusCode == HttpStatusCode.NotFound || hr.StatusCode == HttpStatusCode.Forbidden);
                if (refused && token.Length > 0) return Check("");   // an expired token must not stop a public check
                if (refused && hr.StatusCode == HttpStatusCode.Forbidden) throw new Exception("GitHub is limiting requests from this network. Try again in an hour.");
                if (refused) throw new Exception("GitHub shows no releases for " + BuildInfo.Repo + " (" + (int)hr.StatusCode + ").");
                throw new Exception("Couldn't reach GitHub: " + ex.Message);
            }
            var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var info = new UpdateInfo { Tag = o["tag_name"] as string, PageUrl = o["html_url"] as string, Token = token };
            Version v;
            info.Latest = Version.TryParse((info.Tag ?? "").TrimStart('v', 'V'), out v) ? v : new Version(0, 0, 0);
            var assets = o["assets"] as System.Collections.ArrayList;
            if (assets != null)
                foreach (Dictionary<string, object> a in assets)
                    if (((string)a["name"]).EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { info.AssetUrl = a["url"] as string; break; }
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
            // GitHub answers with a redirect to storage that must NOT get the token, so follow it by hand
            var r = Request(u.AssetUrl, u.Token, "application/octet-stream");
            r.AllowAutoRedirect = false;
            string location = null;
            using (var resp = (HttpWebResponse)r.GetResponse())
            {
                if ((int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400) location = resp.Headers["Location"];
                else using (var f = File.Create(zip)) resp.GetResponseStream().CopyTo(f);
            }
            if (location != null)
            {
                var r2 = Request(location, null, "application/octet-stream");
                using (var resp = r2.GetResponse())
                using (var f = File.Create(zip)) resp.GetResponseStream().CopyTo(f);
            }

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
