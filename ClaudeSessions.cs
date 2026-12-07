// Claude Sessions: lists every saved Claude Code conversation on this PC and reopens the
// one you pick, with its history, in a new terminal.
// Conversations are read from %USERPROFILE%\.claude\projects (one .jsonl file each).
// Build: build.cmd (uses the C# compiler that ships with Windows; C# 5 only).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

class Session {
  public string Id, Title, LastPrompt, Folder, FolderShown, From, FilePath;
  public DateTime LastOpened, Started;
  public long Size;
  public int Prompts;
  public bool FolderExists;
}

static class Reader {
  static readonly Regex AiTitle = new Regex("\"aiTitle\":\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
  static readonly Regex CustomTitle = new Regex("\"customTitle\":\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
  static readonly Regex LastPrompt = new Regex("\"lastPrompt\":\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
  static readonly Regex Cwd = new Regex("\"cwd\":\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
  static readonly Regex Stamp = new Regex("\"timestamp\":\"(\\d{4}-[^\"]+)\"", RegexOptions.Compiled);

  // A JSON string value (without its quotes) as plain text.
  static string Unescape(string s) {
    if (s.IndexOf('\\') < 0) return s;
    var b = new StringBuilder(s.Length);
    for (int i = 0; i < s.Length; i++) {
      char c = s[i];
      if (c != '\\' || i + 1 >= s.Length) { b.Append(c); continue; }
      char n = s[++i];
      if (n == 'n' || n == 'r' || n == 't') b.Append(' ');
      else if (n == 'u' && i + 4 < s.Length) {
        int code;
        if (int.TryParse(s.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code)) { b.Append((char)code); i += 4; }
      } else b.Append(n);
    }
    return b.ToString();
  }

  public static string ProjectsDir {
    get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"); }
  }

  public static List<Session> ReadAll() {
    var list = new List<Session>();
    if (!Directory.Exists(ProjectsDir)) return list;
    foreach (var dir in Directory.GetDirectories(ProjectsDir))
      foreach (var file in Directory.GetFiles(dir, "*.jsonl")) {
        try { list.Add(Read(file)); } catch { }
      }
    list.Sort(delegate(Session a, Session b) { return b.LastOpened.CompareTo(a.LastOpened); });
    return list;
  }

  static Session Read(string file) {
    string title = "", custom = "", last = "", cwd = "", first = "";
    int prompts = 0; bool desktop = false;
    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
    using (var r = new StreamReader(fs, Encoding.UTF8)) {
      string line;
      while ((line = r.ReadLine()) != null) {
        Match m;
        if (line.StartsWith("{\"type\":\"ai-title\"", StringComparison.Ordinal)) { m = AiTitle.Match(line); if (m.Success) title = m.Groups[1].Value; continue; }
        if (line.StartsWith("{\"type\":\"custom-title\"", StringComparison.Ordinal)) { m = CustomTitle.Match(line); if (m.Success) custom = m.Groups[1].Value; continue; }
        if (line.StartsWith("{\"type\":\"last-prompt\"", StringComparison.Ordinal)) { prompts++; m = LastPrompt.Match(line); if (m.Success) last = m.Groups[1].Value; continue; }
        if (cwd.Length == 0 && line.Contains("\"cwd\":\"")) { m = Cwd.Match(line); if (m.Success) cwd = m.Groups[1].Value; }
        if (first.Length == 0) { m = Stamp.Match(line); if (m.Success) first = m.Groups[1].Value; }
        if (!desktop && line.Contains("\"entrypoint\":\"claude-desktop\"")) desktop = true;
      }
    }
    var info = new FileInfo(file);
    var s = new Session();
    s.Id = Path.GetFileNameWithoutExtension(file);
    s.FilePath = file;
    s.LastPrompt = Regex.Replace(Unescape(last), "\\s+", " ").Trim();
    s.Title = custom.Length > 0 ? Unescape(custom) : title.Length > 0 ? Unescape(title) : s.LastPrompt.Length > 0 ? s.LastPrompt : "(untitled)";
    s.Folder = Unescape(cwd);
    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    s.FolderShown = s.Folder.IndexOf("\\scratch-workspaces\\", StringComparison.OrdinalIgnoreCase) >= 0 ? "(no folder)"
      : s.Folder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + s.Folder.Substring(home.Length) : s.Folder;
    s.FolderExists = s.Folder.Length > 0 && Directory.Exists(s.Folder);
    s.LastOpened = info.LastWriteTime;
    DateTime st;
    s.Started = DateTime.TryParse(first, null, System.Globalization.DateTimeStyles.RoundtripKind, out st) ? st.ToLocalTime() : info.CreationTime;
    s.Size = info.Length;
    s.Prompts = prompts;
    s.From = desktop ? "Desktop app" : "Terminal";
    return s;
  }

  public static string Ago(DateTime t) {
    TimeSpan d = DateTime.Now - t;
    if (d.TotalMinutes < 1) return "just now";
    if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
    if (d.TotalHours < 24) return (int)d.TotalHours + " h ago";
    if (d.TotalDays < 2) return "yesterday";
    if (d.TotalDays < 60) return (int)d.TotalDays + " days ago";
    return (int)(d.TotalDays / 30) + " months ago";
  }
}

class MainForm : Form {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
  [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);

  readonly TextBox search = new TextBox();
  readonly ListView list = new ListView();
  readonly Button open = new Button(), folder = new Button(), refresh = new Button(), del = new Button();
  readonly Label status = new Label();
  readonly Timer tick = new Timer();
  List<Session> all = new List<Session>();
  int sortCol = 0; bool sortDesc = true;
  readonly TabControl tabs = new TabControl();
  readonly RepoPanel repoPanel = new RepoPanel();
  public static void Theme(ListView l) { SetWindowTheme(l.Handle, "Explorer", null); }

  static readonly string[] Cols = { "Last opened", "How long ago", "Conversation", "Last thing you asked", "Folder", "Started", "Asks", "Size", "From" };
  static readonly int[] Widths = { 165, 100, 240, 300, 130, 165, 55, 80, 100 };

  public MainForm() {
    Text = "Claude Sessions";   // conversations + repositories
    Font = new Font("Segoe UI", 9.5f);
    AutoScaleMode = AutoScaleMode.Dpi;
    ClientSize = new Size(1380, 640);
    MinimumSize = new Size(700, 320);
    StartPosition = FormStartPosition.CenterScreen;
    KeyPreview = true;
    try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

    var top = new Panel(); top.Dock = DockStyle.Top; top.Height = 46; top.Padding = new Padding(10, 9, 10, 8);
    search.Dock = DockStyle.Fill;
    search.TextChanged += delegate { Fill(); };
    foreach (var b in new[] { refresh, del, folder, open }) { b.Dock = DockStyle.Right; b.Width = 130; b.FlatStyle = FlatStyle.System; }
    del.Text = "Delete"; del.Click += delegate { DeleteSelected(); };
    open.Text = "Reopen"; folder.Text = "Show folder"; refresh.Text = "Refresh (F5)";
    open.Click += delegate { Reopen(); };
    folder.Click += delegate { ShowFolder(); };
    refresh.Click += delegate { LoadAll(); };
    var gap = new Panel(); gap.Dock = DockStyle.Right; gap.Width = 10;
    top.Controls.Add(search); top.Controls.Add(gap); top.Controls.Add(refresh); top.Controls.Add(del); top.Controls.Add(folder); top.Controls.Add(open);

    status.Dock = DockStyle.Bottom; status.Height = 26; status.Padding = new Padding(10, 4, 0, 0); status.ForeColor = SystemColors.GrayText;

    list.Dock = DockStyle.Fill; list.View = View.Details; list.FullRowSelect = true; list.HideSelection = false; list.MultiSelect = true;   // several can be deleted at once
    list.BorderStyle = BorderStyle.None; list.ShowItemToolTips = true;
    float dpi; using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
    for (int i = 0; i < Cols.Length; i++) list.Columns.Add(Cols[i], (int)(Widths[i] * dpi), i == 6 || i == 7 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
    list.ColumnClick += delegate(object s, ColumnClickEventArgs e) { if (sortCol == e.Column) sortDesc = !sortDesc; else { sortCol = e.Column; sortDesc = e.Column == 0 || e.Column == 1 || e.Column == 5 || e.Column == 6 || e.Column == 7; } Fill(); };
    list.ItemActivate += delegate { Reopen(); };
    // the "last thing you asked" column takes whatever width is left
    list.Resize += delegate {
      int used = 0; for (int i = 0; i < list.Columns.Count; i++) if (i != 3) used += list.Columns[i].Width;
      list.Columns[3].Width = Math.Max((int)(160 * dpi), list.ClientSize.Width - used - 4);
    };
    list.SelectedIndexChanged += delegate { UpdateButtons(); };

    var menu = new ContextMenuStrip();
    menu.Items.Add("Reopen", null, delegate { Reopen(); });
    menu.Items.Add("Show folder", null, delegate { ShowFolder(); });
    menu.Items.Add("Copy conversation id", null, delegate { var s = Selected(); if (s != null) Clipboard.SetText(s.Id); });
    menu.Items.Add(new ToolStripSeparator());
    menu.Items.Add("Delete...", null, delegate { DeleteSelected(); });
    list.ContextMenuStrip = menu;

    var convPage = new TabPage("Conversations"); convPage.UseVisualStyleBackColor = true;
    convPage.Controls.Add(list); convPage.Controls.Add(status); convPage.Controls.Add(top);
    var repoPage = new TabPage("Repositories"); repoPage.UseVisualStyleBackColor = true;
    repoPage.Controls.Add(repoPanel);
    tabs.Dock = DockStyle.Fill; tabs.Padding = new Point(14, 5);
    tabs.TabPages.Add(convPage); tabs.TabPages.Add(repoPage);
    tabs.SelectedIndexChanged += delegate { if (tabs.SelectedIndex == 1) repoPanel.Activate(); };
    Controls.Add(tabs);

    KeyDown += delegate(object s, KeyEventArgs e) {
      if (tabs.SelectedIndex == 1) { if (e.KeyCode == Keys.F5) { repoPanel.Refresh5(); e.Handled = true; } else if (e.KeyCode == Keys.Escape) Close(); return; }
      if (e.KeyCode == Keys.F5) { LoadAll(); e.Handled = true; }
      else if (e.KeyCode == Keys.Delete && list.Focused && Selected() != null) { DeleteSelected(); e.Handled = true; }
      else if (e.KeyCode == Keys.Escape) { if (search.Text.Length > 0) search.Text = ""; else Close(); e.Handled = true; }
      else if (e.KeyCode == Keys.Enter && Selected() != null) { Reopen(); e.Handled = e.SuppressKeyPress = true; }
      else if ((e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) && search.Focused && list.Items.Count > 0) {
        list.Focus(); if (list.SelectedItems.Count == 0) list.Items[0].Selected = true; e.Handled = true;
      }
      else if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.Handled = true; }
    };
    Shown += delegate {
      SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search conversations, folders or what you asked...");
      SetWindowTheme(list.Handle, "Explorer", null);
      Updater.Check(this);   // in the background, so start it before the slow part
      LoadAll(); search.Focus();
      if (Array.IndexOf(Environment.GetCommandLineArgs(), "--repos") >= 0) tabs.SelectedIndex = 1;   // open on the Repositories tab
    };
    tick.Interval = 60000; tick.Tick += delegate { Fill(); }; tick.Start();   // keep "how long ago" current
  }

  Session Selected() { return list.SelectedItems.Count > 0 ? (Session)list.SelectedItems[0].Tag : null; }

  void UpdateButtons() { var s = Selected(); del.Enabled = s != null; open.Enabled = s != null; folder.Enabled = s != null && s.FolderExists; }

  void LoadAll() {
    Cursor = Cursors.WaitCursor;
    try { all = Reader.ReadAll(); } finally { Cursor = Cursors.Default; }
    Fill();
  }

  static IComparable Key(Session s, int col) {
    switch (col) {
      case 0: case 1: return s.LastOpened;
      case 2: return s.Title.ToLowerInvariant();
      case 3: return s.LastPrompt.ToLowerInvariant();
      case 4: return s.FolderShown.ToLowerInvariant();
      case 5: return s.Started;
      case 6: return s.Prompts;
      case 7: return s.Size;
      default: return s.From;
    }
  }

  void Fill() {
    Session keep = Selected();
    string[] words = search.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
    var shown = new List<Session>();
    foreach (var s in all) {
      string hay = (s.Title + " " + s.LastPrompt + " " + s.Folder + " " + s.From + " " + s.Id).ToLowerInvariant();
      bool ok = true;
      foreach (var w in words) if (hay.IndexOf(w, StringComparison.Ordinal) < 0) { ok = false; break; }
      if (ok) shown.Add(s);
    }
    shown.Sort(delegate(Session a, Session b) { int c = Key(a, sortCol).CompareTo(Key(b, sortCol)); return sortDesc ? -c : c; });
    list.BeginUpdate();
    list.Items.Clear();
    foreach (var s in shown) {
      var it = new ListViewItem(new[] {
        s.LastOpened.ToString("ddd d MMM yyyy, HH:mm"), Reader.Ago(s.LastOpened), s.Title, s.LastPrompt, s.FolderShown,
        s.Started.ToString("ddd d MMM yyyy, HH:mm"), s.Prompts.ToString(), (s.Size / 1048576.0).ToString("0.0") + " MB", s.From });
      it.Tag = s;
      it.ToolTipText = s.Title + "\n" + (s.Folder.Length > 0 ? s.Folder : "(folder unknown)") + (s.FolderExists ? "" : "\nThis folder no longer exists.");
      if (!s.FolderExists) it.ForeColor = SystemColors.GrayText;
      if (keep != null && s.Id == keep.Id) it.Selected = true;
      list.Items.Add(it);
    }
    list.EndUpdate();
    for (int i = 0; i < list.Columns.Count; i++) list.Columns[i].Text = Cols[i] + (i == sortCol ? (sortDesc ? "  ▾" : "  ▴") : "");
    status.Text = shown.Count == all.Count ? all.Count + " conversations.  Double-click or press Enter to reopen one in a new terminal."
      : shown.Count + " of " + all.Count + " conversations match.";
    UpdateButtons();
  }

  // Deleting moves the conversation's file (and the folder of attachments beside it) to the
  // Recycle Bin, so it can be restored from there.
  void DeleteSelected() {
    var picked = new List<Session>();
    foreach (ListViewItem it in list.SelectedItems) picked.Add((Session)it.Tag);
    if (picked.Count == 0) return;
    string what = picked.Count == 1 ? "\"" + picked[0].Title + "\"" : picked.Count + " conversations";
    string warn = "";
    foreach (var s in picked) if ((DateTime.Now - File.GetLastWriteTime(s.FilePath)).TotalMinutes < 3) warn = "\n\nOne of these was used in the last few minutes and may still be open in a terminal. Close it first, or it will be saved again.";
    if (MessageBox.Show(this, "Delete " + what + "?\n\nIt goes to the Recycle Bin, so you can restore it from there." + warn, "Claude Sessions",
        MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
    int failed = 0;
    foreach (var s in picked) {
      try {
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(s.FilePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        string extra = Path.Combine(Path.GetDirectoryName(s.FilePath), s.Id);
        if (Directory.Exists(extra)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(extra, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
      } catch { failed++; }
    }
    LoadAll();
    if (failed > 0) MessageBox.Show(this, failed + " could not be deleted (the file may be in use).", "Claude Sessions", MessageBoxButtons.OK, MessageBoxIcon.Information);
  }

  void ShowFolder() {
    var s = Selected();
    if (s != null && s.FolderExists) Process.Start("explorer.exe", "\"" + s.Folder + "\"");
  }

  static string FindOnPath(string exe) {
    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
      try { string p = Path.Combine(dir.Trim(), exe); if (File.Exists(p)) return p; } catch { }
    }
    return null;
  }

  // Claude finds a conversation by the folder it was started in, so reopen it from there.
  void Reopen() {
    var s = Selected();
    if (s == null) return;
    if (!s.FolderExists) {
      MessageBox.Show(this, "The folder this conversation was started in no longer exists:\n\n" + s.Folder +
        "\n\nClaude can only reopen a conversation from its original folder.", "Claude Sessions", MessageBoxButtons.OK, MessageBoxIcon.Information);
      return;
    }
    string claude = FindOnPath("claude.exe") ?? FindOnPath("claude.cmd") ?? "claude";
    string title = Regex.Replace(s.Title, "[\";]", "");
    if (title.Length > 40) title = title.Substring(0, 40);
    string run = "cmd /k \"\"" + claude + "\" --resume " + s.Id + "\"";
    try {
      var p = new ProcessStartInfo("wt.exe", "-w new -d \"" + s.Folder + "\" --title \"" + title + "\" " + run);
      p.UseShellExecute = true;
      Process.Start(p);
    } catch {
      try {
        var p = new ProcessStartInfo("cmd.exe", "/k \"\"" + claude + "\" --resume " + s.Id + "\"");
        p.WorkingDirectory = s.Folder; p.UseShellExecute = true;
        Process.Start(p);
      } catch (Exception e) {
        MessageBox.Show(this, "Could not open a terminal:\n\n" + e.Message, "Claude Sessions", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
    }
  }
}

static class Program {
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [STAThread]
  static void Main(string[] args) {
    if (args.Length > 0 && args[0] == "--list") {       // for checking without the window
      foreach (var s in Reader.ReadAll())
        Console.WriteLine(s.LastOpened.ToString("yyyy-MM-dd HH:mm") + " | " + Reader.Ago(s.LastOpened) + " | " + s.Title + " | " + s.FolderShown + " | " + s.Prompts + " | " + s.From + " | " + s.FolderExists);
      return;
    }
    SetProcessDPIAware();
    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);
    Application.Run(new MainForm());
  }
}
