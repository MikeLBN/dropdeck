using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Text; using System.Web.Script.Serialization;
namespace DropDeck {
// Updates come from the public releases without signing in; a GitHub token saved by an older version is deleted, nothing else is.
static class UpdateTests {
  const string Fake = "dpapi:TUFERS1VUC1OT1QtQS1UT0tFTg==";   // made up

  public static void Run(Action<bool, string> check) {
    // ---- a saved token ----
    string old = Config.DefaultJson().Replace("\r\n", "\n");
    old = "{\n  \"mine\": \"kept, \\\"updateToken\\\": \\\"x\\\", too\"," + old.Substring(1);   // hand-edited: a setting DropDeck doesn't know
    Func<string, string> with = v => old.Replace("  \"accent\"", "  \"updateToken\": " + v + ",\n  \"accent\"");
    check(with("\"x\"") != old && Config.WithoutToken(old) == old, "token: settings without one are left alone");
    check(Config.WithoutToken(with("\"" + Fake + "\"")) == old, "token: only its line goes");
    check(Config.WithoutToken(with("\"\"")) == old && Config.WithoutToken(with("null")) == old && Config.WithoutToken(with("\"a\\\"b\\\\\"")) == old, "token: empty, null and escaped values too");
    check(Config.WithoutToken(with("\"" + Fake + "\"").Replace("\n", "\r\n")) == old.Replace("\n", "\r\n"), "token: with Windows line ends");
    check(Config.WithoutToken("{\"a\":1,\"updateToken\":\"x\"}") == "{\"a\":1}" && Config.WithoutToken("{\"updateToken\":\"x\",\"a\":1}") == "{\"a\":1}" && Config.WithoutToken("{\"updateToken\":\"x\"}") == "{}", "token: first, last or alone on one line");

    string d = Path.Combine(Path.GetTempPath(), "ddupdate" + Process.GetCurrentProcess().Id); Directory.CreateDirectory(d);
    try {
      string f = Path.Combine(d, "config.json"), err;
      File.WriteAllText(f, with("\"" + Fake + "\""), new UTF8Encoding(false));
      Config.ForgetToken(f);
      check(File.ReadAllText(f) == old && Directory.GetFiles(d).Length == 1, "token: deleted from the file, no copy left next to it");
      var time = File.GetLastWriteTimeUtc(f); Config.ForgetToken(f);
      check(File.GetLastWriteTimeUtc(f) == time, "token: the file isn't written again without one");
      var c = Config.Load(f, out err); c.Save(f);
      check(err == null && File.ReadAllText(f).IndexOf("updateToken", StringComparison.OrdinalIgnoreCase) < 0, "token: saved settings have no token entry");
      string broken = with("\"" + Fake + "\"") + "}}";
      File.WriteAllText(f, broken); Config.ForgetToken(f);
      check(File.ReadAllText(f) == broken, "token: a settings file that can't be read isn't touched");
      Config.ForgetToken(Path.Combine(d, "none.json"));
      check(!File.Exists(Path.Combine(d, "none.json")), "token: no settings file, nothing happens");
    } finally { Directory.Delete(d, true); }

    // ---- the public releases ----
    var r = Updater.Request("https://api.github.com/x", "a/b");
    check(r.Headers["Authorization"] == null && r.Credentials == null && !r.UseDefaultCredentials, "update: requests aren't signed in");
    var cur = Updater.Current;
    string next = "v" + cur.Major + "." + cur.Minor + "." + (cur.Build + 1), url = "https://github.com/a/b/releases/download/" + next + "/DropDeck.zip";
    Func<string, string> release = tag => new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "tag_name", tag }, { "html_url", "p" }, { "assets", new object[] {
      new Dictionary<string, object> { { "name", "notes.txt" }, { "url", "api" }, { "browser_download_url", "n" } }, new Dictionary<string, object> { { "name", "DropDeck.zip" }, { "url", "api" }, { "browser_download_url", url } } } } });
    var u = Updater.Read(release(next));
    check(u.IsNewer && u.Tag == next && u.AssetUrl == url, "update: the next release is newer, its zip comes from the public download address");
    check(!Updater.Read(release("v" + BuildInfo.Version)).IsNewer && !Updater.Read(release("latest")).IsNewer, "update: this version and an unnumbered release aren't");
    check(Updater.Why(403, true) == Updater.Why(429, false) && Updater.Why(403, true).Contains("limit") && !Updater.Why(403, false).Contains("limit") && Updater.Why(0, false) == "Couldn't reach GitHub.", "update: one line when GitHub's limit is reached or there's no connection");
  }
}}
