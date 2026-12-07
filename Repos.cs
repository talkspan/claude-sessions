// Repositories tab: every git repository found under your user folder, when you last
// pulled and pushed each one, and whether the copy online has changes you don't have yet.
// "Check for updates" runs "git fetch", which only downloads what is new: it never changes
// your files. Pull and Push are only run when you press their buttons.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class Repo {
  public string Path, Name, Branch = "", Upstream = "", Url = "", Me = "", Error = "";
  public int Ahead, Behind, Dirty;
  public DateTime? LastPull, LastPush, Checked, RemoteDate;
  public string RemoteAuthor = "", RemoteSubject = "", NewFrom = "";
  public bool Busy, OthersNew;

  public bool HasRemote { get { return Url.Length > 0; } }

  public string Status {
    get {
      if (Error.Length > 0) return Error;
      if (!HasRemote) return "Local only (not connected to a remote)";
      if (Branch.StartsWith("(no commits") && RemoteDate != null) return "Nothing pulled yet: the remote has commits you don't have";
      if (Upstream.Length == 0) return "Branch is not on the remote yet" + (Dirty > 0 ? ", " + Files(Dirty) + " changed" : "");
      string s;
      if (Behind > 0 && Ahead > 0) s = "Diverged: " + Commits(Behind) + " to pull (" + NewFrom + "), " + Commits(Ahead) + " to push";
      else if (Behind > 0) s = "Update available: " + Commits(Behind) + " to pull (" + NewFrom + ")";
      else if (Ahead > 0) s = Commits(Ahead) + " not pushed";
      else s = "Up to date";
      if (Dirty > 0) s += ", " + Files(Dirty) + " changed but not committed";
      return s;
    }
  }
  static string Commits(int n) { return n + (n == 1 ? " commit" : " commits"); }
  static string Files(int n) { return n + (n == 1 ? " file" : " files"); }

  public string WebUrl {
    get {
      string u = Url.Trim();
      Match m = Regex.Match(u, "^git@([^:]+):(.+?)(\\.git)?$");
      if (m.Success) return "https://" + m.Groups[1].Value + "/" + m.Groups[2].Value;
      if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return Regex.Replace(Regex.Replace(u, "\\.git$", ""), "//[^/@]+@", "//");
      return "";
    }
  }
}

static class Git {
  // Runs git in a folder and returns what it printed. Never asks for a password (it fails instead).
  public static string Run(string dir, string args, out int code, int timeoutMs) {
    var p = new Process();
    p.StartInfo = new ProcessStartInfo("git", args);
    p.StartInfo.WorkingDirectory = dir;
    p.StartInfo.UseShellExecute = false; p.StartInfo.CreateNoWindow = true;
    p.StartInfo.RedirectStandardOutput = true; p.StartInfo.RedirectStandardError = true;
    p.StartInfo.StandardOutputEncoding = Encoding.UTF8; p.StartInfo.StandardErrorEncoding = Encoding.UTF8;
    p.StartInfo.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
    p.StartInfo.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
    p.StartInfo.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0";
    var sb = new StringBuilder();
    DataReceivedEventHandler take = delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
    p.OutputDataReceived += take; p.ErrorDataReceived += take;
    try { p.Start(); } catch (Exception e) { code = -1; return "Could not run git: " + e.Message; }
    p.BeginOutputReadLine(); p.BeginErrorReadLine();
    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } code = -2; return "Timed out."; }
    p.WaitForExit();
    code = p.ExitCode;
    lock (sb) return sb.ToString().Trim();
  }
  public static string Out(string dir, string args) { int c; string o = Run(dir, args, out c, 20000); return c == 0 ? o : ""; }

  static readonly Regex LogLine = new Regex("> (\\d+) [+-]\\d{4}\\t(.*)$", RegexOptions.Compiled);
  static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
  public static DateTime FromUnix(long s) { return Epoch.AddSeconds(s).ToLocalTime(); }

  // Newest entry in a git log file whose message matches.
  static DateTime? Newest(string file, Regex what, DateTime? best) {
    try {
      foreach (var line in File.ReadAllLines(file)) {
        Match m = LogLine.Match(line);
        if (!m.Success || !what.IsMatch(m.Groups[2].Value)) continue;
        DateTime t = FromUnix(long.Parse(m.Groups[1].Value));
        if (best == null || t > best.Value) best = t;
      }
    } catch { }
    return best;
  }

  static readonly Regex PullMsg = new Regex("^(pull|clone)\\b", RegexOptions.Compiled);
  static readonly Regex PushMsg = new Regex("^update by push", RegexOptions.Compiled);

  // Everything that can be learnt without going online.
  public static void ReadLocal(Repo r) {
    string git = System.IO.Path.Combine(r.Path, ".git");
    r.Error = "";
    if (!Directory.Exists(git)) { r.Error = "Not a repository any more"; return; }
    r.Branch = Out(r.Path, "rev-parse --abbrev-ref HEAD");
    if (r.Branch.Length == 0) r.Branch = "(no commits yet)";
    r.Url = Out(r.Path, "remote get-url origin");
    if (r.Url.Length == 0) { string first = Out(r.Path, "remote").Split('\n')[0].Trim(); if (first.Length > 0) r.Url = Out(r.Path, "remote get-url " + first); }
    r.Me = Out(r.Path, "config user.name");
    r.Upstream = Out(r.Path, "rev-parse --abbrev-ref --symbolic-full-name @{u}");
    r.Ahead = r.Behind = 0; r.NewFrom = ""; r.OthersNew = false; r.RemoteAuthor = r.RemoteSubject = ""; r.RemoteDate = null;
    if (r.Upstream.Length > 0) {
      string[] lr = Out(r.Path, "rev-list --left-right --count HEAD...@{u}").Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
      if (lr.Length == 2) { int.TryParse(lr[0], out r.Ahead); int.TryParse(lr[1], out r.Behind); }
      string[] last = Out(r.Path, "log -1 --format=%an%x09%ct%x09%s @{u}").Split('\t');
      if (last.Length >= 3) { r.RemoteAuthor = last[0]; long ts; if (long.TryParse(last[1], out ts)) r.RemoteDate = FromUnix(ts); r.RemoteSubject = last[2]; }
      if (r.Behind > 0) {
        var names = new List<string>();
        string myMail = Out(r.Path, "config user.email");
        foreach (var n in Out(r.Path, "log --format=%an%x09%ae HEAD..@{u}").Split('\n')) {
          string[] who = n.Trim().Split('\t');
          if (who[0].Length == 0) continue;
          if (!names.Contains(who[0])) names.Add(who[0]);
          bool mine = string.Equals(who[0], r.Me, StringComparison.OrdinalIgnoreCase) || (who.Length > 1 && myMail.Length > 0 && string.Equals(who[1], myMail, StringComparison.OrdinalIgnoreCase));
          if (!mine) r.OthersNew = true;
        }
        r.NewFrom = "from " + string.Join(", ", names.ToArray());
      }
    }
    string st = Out(r.Path, "status --porcelain");
    r.Dirty = st.Length == 0 ? 0 : st.Split('\n').Length;
    r.LastPull = Newest(System.IO.Path.Combine(git, "logs", "HEAD"), PullMsg, null);
    r.LastPush = null;
    string remotes = System.IO.Path.Combine(git, "logs", "refs", "remotes");
    if (Directory.Exists(remotes))
      foreach (var f in Directory.GetFiles(remotes, "*", SearchOption.AllDirectories)) r.LastPush = Newest(f, PushMsg, r.LastPush);
    string fetchHead = System.IO.Path.Combine(git, "FETCH_HEAD");
    r.Checked = File.Exists(fetchHead) ? (DateTime?)File.GetLastWriteTime(fetchHead) : null;
  }

  // Ask the remote what is new (downloads it, changes no files).
  public static void Fetch(Repo r) {
    if (!r.HasRemote) return;
    int code; string o = Run(r.Path, "fetch --all --prune --quiet", out code, 45000);
    ReadLocal(r);
    if (code != 0) r.Error = "Could not check online: " + FirstLine(o);
  }
  public static string FirstLine(string s) {
    foreach (var l in s.Split('\n')) { string t = l.Trim(); if (t.Length > 0) return t.Length > 110 ? t.Substring(0, 110) + "..." : t; }
    return "unknown error";
  }
}

class RepoPanel : UserControl {
  readonly ListView list = new ListView();
  readonly Button check = new Button(), pull = new Button(), push = new Button(), web = new Button(), term = new Button(), find = new Button();
  readonly Label status = new Label();
  readonly List<Repo> repos = new List<Repo>();
  readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
  bool loaded, scanning;
  int working;

  static readonly string[] Cols = { "Repository", "Branch", "Status", "Last pulled", "Last pushed", "Newest online", "Checked online", "Folder" };
  static readonly int[] Widths = { 190, 120, 380, 120, 120, 300, 110, 220 };

  static string DataDir {
    get { string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeSessions"); Directory.CreateDirectory(d); return d; }
  }
  static string ListFile { get { return Path.Combine(DataDir, "repos.txt"); } }
  static string HiddenFile { get { return Path.Combine(DataDir, "repos-hidden.txt"); } }
  static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

  public RepoPanel() {
    Dock = DockStyle.Fill;
    var top = new Panel(); top.Dock = DockStyle.Top; top.Height = 46; top.Padding = new Padding(10, 9, 10, 8);
    var buttons = new[] { find, term, web, push, pull, check };
    string[] names = { "Find repositories", "Terminal", "Open online", "Push", "Pull", "Check for updates (F5)" };
    for (int i = 0; i < buttons.Length; i++) { buttons[i].Text = names[i]; buttons[i].Dock = DockStyle.Left; buttons[i].Width = i == 5 ? 190 : i == 0 ? 150 : 110; buttons[i].FlatStyle = FlatStyle.System; top.Controls.Add(buttons[i]); }
    check.Click += delegate { CheckAll(); };
    pull.Click += delegate { RunAction("pull --ff-only", "Pulling"); };
    push.Click += delegate { RunAction("push", "Pushing"); };
    web.Click += delegate { var r = Selected(); if (r != null && r.WebUrl.Length > 0) Process.Start(r.WebUrl); };
    term.Click += delegate { OpenTerminal(); };
    find.Click += delegate { Scan(); };

    status.Dock = DockStyle.Bottom; status.Height = 26; status.Padding = new Padding(10, 4, 0, 0); status.ForeColor = SystemColors.GrayText;

    list.Dock = DockStyle.Fill; list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = false;
    list.BorderStyle = BorderStyle.None; list.ShowItemToolTips = true;
    float dpi; using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
    for (int i = 0; i < Cols.Length; i++) list.Columns.Add(Cols[i], (int)(Widths[i] * dpi));
    list.SelectedIndexChanged += delegate { UpdateButtons(); };
    list.ItemActivate += delegate { ShowFolder(); };
    var menu = new ContextMenuStrip();
    menu.Items.Add("Show folder", null, delegate { ShowFolder(); });
    menu.Items.Add("Open terminal here", null, delegate { OpenTerminal(); });
    menu.Items.Add("Open online", null, delegate { var r = Selected(); if (r != null && r.WebUrl.Length > 0) Process.Start(r.WebUrl); });
    menu.Items.Add("Remove from this list", null, delegate { Hide(Selected()); });
    list.ContextMenuStrip = menu;

    Controls.Add(list); Controls.Add(status); Controls.Add(top);
    tick.Interval = 60000; tick.Tick += delegate { Fill(); }; tick.Start();
  }

  // Called the first time the tab is shown, and on F5.
  public void Activate() {
    if (loaded) return;
    loaded = true;
    MainForm.Theme(list);
    if (File.Exists(ListFile)) {
      foreach (var line in File.ReadAllLines(ListFile)) if (line.Trim().Length > 0 && Directory.Exists(line.Trim())) Add(line.Trim());
      Fill(); CheckAll();
    } else Scan();
  }
  public void Refresh5() { if (!loaded) Activate(); else CheckAll(); }

  void Add(string path) {
    foreach (var r in repos) if (string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) return;
    var n = new Repo(); n.Path = path; n.Name = Path.GetFileName(path.TrimEnd('\\')); repos.Add(n);
  }
  void Save() { var l = new List<string>(); foreach (var r in repos) l.Add(r.Path); try { File.WriteAllLines(ListFile, l.ToArray()); } catch { } }
  void Hide(Repo r) {
    if (r == null) return;
    repos.Remove(r); Save();
    try { File.AppendAllText(HiddenFile, r.Path + Environment.NewLine); } catch { }
    Fill();
  }

  Repo Selected() { return list.SelectedItems.Count > 0 ? (Repo)list.SelectedItems[0].Tag : null; }
  void UpdateButtons() {
    var r = Selected();
    pull.Enabled = r != null && !r.Busy && r.Upstream.Length > 0;
    push.Enabled = r != null && !r.Busy && r.HasRemote;
    web.Enabled = r != null && r.WebUrl.Length > 0;
    term.Enabled = r != null;
    check.Enabled = find.Enabled = !scanning;
  }

  void Ui(MethodInvoker a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { } }

  // Look for folders containing .git under the user folder (a few levels deep).
  void Scan() {
    if (scanning) return;
    scanning = true; status.Text = "Looking for repositories in " + Home + " ..."; UpdateButtons();
    ThreadPool.QueueUserWorkItem(delegate {
      var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      try { if (File.Exists(HiddenFile)) foreach (var l in File.ReadAllLines(HiddenFile)) hidden.Add(l.Trim()); } catch { }
      var found = new List<string>();
      Walk(Home, 0, found);
      Ui(delegate {
        foreach (var f in found) if (!hidden.Contains(f)) Add(f);
        repos.RemoveAll(delegate(Repo r) { return !Directory.Exists(Path.Combine(r.Path, ".git")); });
        Save(); scanning = false; Fill(); CheckAll();
      });
    });
  }
  static void Walk(string dir, int depth, List<string> found) {
    try {
      if (Directory.Exists(Path.Combine(dir, ".git")) && depth > 0) found.Add(dir);
      if (depth >= 4) return;
      foreach (var sub in Directory.GetDirectories(dir)) {
        string name = Path.GetFileName(sub);
        if (name.StartsWith(".") || name.StartsWith("$") || name == "node_modules" || name == "AppData" || name == "venv" || name == "__pycache__") continue;
        // links to other folders (such as "My Documents") would list the same repository twice
        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0 && !name.StartsWith("OneDrive")) continue;
        Walk(sub, depth + 1, found);
      }
    } catch { }
  }

  // Read each repository, then ask its remote what is new.
  void CheckAll() {
    if (repos.Count == 0) { Fill(); return; }
    foreach (var r0 in repos) {
      var r = r0;
      if (r.Busy) continue;
      r.Busy = true; working++;
      ThreadPool.QueueUserWorkItem(delegate {
        try { Git.ReadLocal(r); Ui(delegate { Fill(); }); if (r.Error.Length == 0) Git.Fetch(r); }
        catch (Exception e) { r.Error = e.Message; }
        Ui(delegate { r.Busy = false; working--; Fill(); });
      });
    }
    Fill();
  }

  void RunAction(string args, string verb) {
    var r = Selected();
    if (r == null || r.Busy) return;
    r.Busy = true; working++; Fill();
    status.Text = verb + " " + r.Name + " ...";
    ThreadPool.QueueUserWorkItem(delegate {
      int code; string o = Git.Run(r.Path, args, out code, 120000);
      try { Git.ReadLocal(r); } catch { }
      Ui(delegate {
        r.Busy = false; working--; Fill();
        if (code != 0) MessageBox.Show(FindForm(), verb + " " + r.Name + " did not work:\n\n" + o, "Claude Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else status.Text = verb + " " + r.Name + ": done.  " + Git.FirstLine(o.Length > 0 ? o : "Nothing to do.");
      });
    });
  }

  void ShowFolder() { var r = Selected(); if (r != null && Directory.Exists(r.Path)) Process.Start("explorer.exe", "\"" + r.Path + "\""); }
  void OpenTerminal() {
    var r = Selected(); if (r == null) return;
    try { var p = new ProcessStartInfo("wt.exe", "-w new -d \"" + r.Path + "\""); p.UseShellExecute = true; Process.Start(p); }
    catch { try { var p = new ProcessStartInfo("cmd.exe"); p.WorkingDirectory = r.Path; p.UseShellExecute = true; Process.Start(p); } catch { } }
  }

  static string When(DateTime? t) { return t == null ? "never" : Reader.Ago(t.Value); }

  void Fill() {
    Repo keep = Selected();
    // what needs attention first: updates from others, then anything to pull or push, then the rest by name
    repos.Sort(delegate(Repo a, Repo b) { int c = Rank(a).CompareTo(Rank(b)); return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
    list.BeginUpdate();
    list.Items.Clear();
    int updates = 0;
    foreach (var r in repos) {
      if (r.Behind > 0) updates++;
      string newest = r.RemoteDate == null ? "" : Reader.Ago(r.RemoteDate.Value) + " by " + r.RemoteAuthor + ": " + r.RemoteSubject;
      string folder = r.Path.StartsWith(Home, StringComparison.OrdinalIgnoreCase) ? "~" + r.Path.Substring(Home.Length) : r.Path;
      var it = new ListViewItem(new[] { r.Name, r.Branch, r.Busy && r.Branch.Length == 0 ? "Reading..." : r.Status + (r.Busy ? "  (checking...)" : ""),
        r.HasRemote ? When(r.LastPull) : "", r.HasRemote ? When(r.LastPush) : "", newest, r.HasRemote ? When(r.Checked) : "", folder });
      it.Tag = r;
      it.ToolTipText = r.Path + (r.Url.Length > 0 ? "\n" + r.Url : "")
        + (r.LastPull != null ? "\nLast pulled: " + r.LastPull.Value.ToString("ddd d MMM yyyy, HH:mm") : "")
        + (r.LastPush != null ? "\nLast pushed: " + r.LastPush.Value.ToString("ddd d MMM yyyy, HH:mm") : "");
      it.UseItemStyleForSubItems = true;
      if (r.Error.Length > 0 || !r.HasRemote) it.ForeColor = SystemColors.GrayText;
      else if (r.Behind > 0) { it.ForeColor = Color.FromArgb(176, 80, 0); if (r.OthersNew) it.Font = new Font(list.Font, FontStyle.Bold); }
      else if (r.Ahead > 0 || r.Dirty > 0) it.ForeColor = Color.FromArgb(0, 84, 166);
      if (keep != null && r == keep) it.Selected = true;
      list.Items.Add(it);
    }
    list.EndUpdate();
    if (!scanning)
      status.Text = repos.Count == 0 ? "No repositories found. Press \"Find repositories\" to look again."
        : working > 0 ? "Checking " + working + " of " + repos.Count + " repositories online ..."
        : repos.Count + " repositories.  " + (updates == 0 ? "Nothing new to pull." : updates + (updates == 1 ? " has" : " have") + " updates to pull.") + "  Checking only downloads what is new; your files change only when you press Pull.";
    UpdateButtons();
  }
  static int Rank(Repo r) {
    if (r.Behind > 0) return r.OthersNew ? 0 : 1;
    if (r.Ahead > 0) return 2;
    if (r.Dirty > 0 && r.HasRemote) return 3;
    if (r.HasRemote && r.Error.Length == 0) return 4;
    return r.HasRemote ? 5 : 6;
  }
}
