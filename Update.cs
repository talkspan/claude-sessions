// Self-update: on start, asks GitHub for the newest release of this app. If it is newer than
// this copy, downloads its ClaudeSessions.exe, swaps it in place of this one (this copy is
// kept as ClaudeSessions.exe.old until the next start) and offers to restart.
// Any problem (offline, no release, folder not writable) is ignored: the app just carries on.
// The version below is what gets compared; release.cmd publishes it as tag "v<version>".
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.1.1")]

static class Updater {
  const string Latest = "https://api.github.com/repos/talkspan/claude-sessions/releases/latest";
  const string Downloads = "https://github.com/talkspan/claude-sessions/releases/download/";

  public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

  static byte[] Get(string url) {
    var q = (HttpWebRequest)WebRequest.Create(url);
    q.UserAgent = "ClaudeSessions"; q.Accept = "*/*"; q.Timeout = 20000; q.ReadWriteTimeout = 60000;
    using (var r = q.GetResponse())
    using (var s = r.GetResponseStream())
    using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
  }

  public static void Check(Form owner) {
    string exe = Application.ExecutablePath;
    try { File.Delete(exe + ".old"); } catch { }
    ThreadPool.QueueUserWorkItem(delegate {
      try {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2, which GitHub requires
        string json = Encoding.UTF8.GetString(Get(Latest));
        Match tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9.]+)\"");
        Match url = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+/ClaudeSessions\\.exe)\"");
        Version newest;
        if (!tag.Success || !url.Success || !Version.TryParse(tag.Groups[1].Value, out newest) || newest <= Current) return;
        if (!url.Groups[1].Value.StartsWith(Downloads, StringComparison.Ordinal)) return;
        byte[] data = Get(url.Groups[1].Value);
        if (data.Length < 1024 || data[0] != 'M' || data[1] != 'Z') return;   // not a program
        File.WriteAllBytes(exe + ".new", data);
        File.Delete(exe + ".old");
        File.Move(exe, exe + ".old");   // a running program can be renamed, but not overwritten
        try { File.Move(exe + ".new", exe); } catch { File.Move(exe + ".old", exe); throw; }
        owner.BeginInvoke((MethodInvoker)delegate {
          if (MessageBox.Show(owner, "Claude Sessions was updated to version " + tag.Groups[1].Value + ".\n\nRestart it now to use the new version?",
              "Claude Sessions", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
          Process.Start(exe);
          Application.Exit();
        });
      } catch { }
    });
  }
}
