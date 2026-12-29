// PR Watch's installer and uninstaller, per user (no admin rights unless the folder needs them). It is part of PRWatch.exe, and copies it:
// PRWatchSetup.exe is that same file, whose name asks for the installer. No program is embedded in another, as up to 0.7.0.
// It shows a standard wizard: install folder, desktop shortcut, start at sign-in, optional GitHub/GitLab CLIs.
// "PRWatch.exe /uninstall" removes PR Watch. "/quiet" takes the defaults (on an upgrade, the choices
// made last time) and asks nothing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

static class Setup
{
    public const string Title = "PR Watch Setup";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PRWatch";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"; // "start at sign-in", also set by the app's settings
    public static readonly string DefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PR Watch");
    static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PR Watch.lnk");
    static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PR Watch.lnk");
    static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PRWatch");

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    // exe: its path, as downloaded: a browser may have made it "PRWatchSetup (1).exe".
    public static bool Asked(string exe, string[] args)
    {
        return args.Contains("/uninstall") || Path.GetFileName(exe).StartsWith("PRWatchSetup", StringComparison.OrdinalIgnoreCase);
    }

    public static int Run(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool quiet = args.Contains("/quiet");
        try
        {
            if (args.Contains("/uninstall")) Uninstall(quiet);
            else if (quiet) Install(InstalledDir() ?? DefaultDir, WantsDesktop(), WantsStartup(), null);
            else Application.Run(new Wizard());
            return 0;
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // Where an installed version lives, if any.
    public static string InstalledDir()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            return key == null ? null : key.GetValue("InstallLocation") as string;
    }

    // On an upgrade, the choices made last time (or since, in PR Watch's settings); else yes.
    public static bool WantsDesktop() { return InstalledDir() == null || File.Exists(DesktopLink); }
    public static bool WantsStartup()
    {
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
            return InstalledDir() == null || (run != null && run.GetValue("PRWatch") != null);
    }

    // name.exe on the PATH as the registry has it now.
    public static bool HasTool(string name)
    {
        string path = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) + ";"
            + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) + ";" + Environment.GetEnvironmentVariable("PATH");
        foreach (string dir in path.Split(';'))
            try { if (dir.Trim().Length > 0 && File.Exists(Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"')), name + ".exe"))) return true; }
            catch (ArgumentException) { } // a malformed PATH entry
        return false;
    }

    // progress: what happens now, called from the installing thread. Returns the installed exe.
    public static string Install(string dir, bool desktop, bool startup, Action<string> progress)
    {
        Action<string> say = s => { if (progress != null) progress(s); };
        say("Closing PR Watch…");
        StopApp();
        say("Copying files…");
        try { Directory.CreateDirectory(dir); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows does not let you write to " + dir + ". Pick a folder in your user profile, or run Setup as administrator."); }
        string exe = Path.Combine(dir, "PRWatch.exe");
        try
        {
            File.WriteAllBytes(exe, File.ReadAllBytes(Application.ExecutablePath)); // its content only: Windows' "downloaded" mark is for the file the user ran
            File.Delete(Path.Combine(dir, "Uninstall.exe")); // up to 0.7.0
        }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Windows does not let you write to " + dir + ". Pick a folder in your user profile, or run Setup as administrator."); }
        string old = InstalledDir(); // a previous version elsewhere: its files go, the folder too if nothing else is in it
        if (old != null && !string.Equals(Path.GetFullPath(old).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            foreach (string f in new[] { "PRWatch.exe", "PRWatch.exe.old", "Uninstall.exe", "" })
                try { if (f.Length == 0) Directory.Delete(old); else File.Delete(Path.Combine(old, f)); }
                catch (Exception) { }

        say("Creating shortcuts…");
        Shortcut(StartMenuLink, exe, dir);
        if (desktop) Shortcut(DesktopLink, exe, dir);
        else File.Delete(DesktopLink);
        using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            if (startup) run.SetValue("PRWatch", "\"" + exe + "\" /tray");
            else run.DeleteValue("PRWatch", false);
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "PR Watch");
            key.SetValue("DisplayVersion", BuildInfo.Version);
            key.SetValue("Publisher", "SunlayGGX");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("InstallLocation", dir);
            key.SetValue("URLInfoAbout", "https://sunlayggx.github.io/PRWatch/");
            key.SetValue("UninstallString", "\"" + exe + "\" /uninstall");
            key.SetValue("QuietUninstallString", "\"" + exe + "\" /uninstall /quiet");
            key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        return exe;
    }

    static void Shortcut(string path, string target, string dir)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.WorkingDirectory = dir;
        link.Description = "Watches your pull requests";
        link.Save();
    }

    // Installs a winget package; its exit code (0: done). Windows may ask for permission.
    public static int Winget(string id)
    {
        try
        {
            using (Process p = Process.Start(new ProcessStartInfo("winget", "install --id " + id + " -e --silent --accept-source-agreements --accept-package-agreements")
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return -1; } // no winget
    }

    static void Uninstall(bool quiet)
    {
        string dir = InstalledDir(); // not where this one runs: it may be a copy elsewhere
        if (dir == null) throw new InvalidOperationException("PR Watch is not installed.");
        if (!quiet && MessageBox.Show("Remove PR Watch from your computer?", Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        StopApp();
        File.Delete(StartMenuLink);
        File.Delete(DesktopLink);
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (run != null) run.DeleteValue("PRWatch", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        if (!quiet && Directory.Exists(Data) && MessageBox.Show("Also delete your PR Watch settings, tokens and state?\n\n" + Data, Title,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            try { Directory.Delete(Data, true); }
            catch (Exception) { }
        if (!quiet) MessageBox.Show("PR Watch was removed.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        // It runs from the install folder: a detached cmd deletes our files after we exit, and the folder if then empty.
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + Path.Combine(dir, "PRWatch.exe") + "\" \""
            + Path.Combine(dir, "PRWatch.exe.old") + "\" \"" + Path.Combine(dir, "Uninstall.exe") + "\" & rd \"" + dir + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }); // not in the folder it removes
    }

    static void StopApp()
    {
        int session = Process.GetCurrentProcess().SessionId, self = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcessesByName("PRWatch"))
            using (p)
            {
                if (p.SessionId != session || p.Id == self) continue; // another signed-in user's copy, or this uninstaller
                try { p.Kill(); p.WaitForExit(5000); }
                catch (InvalidOperationException) { } // already exited
                catch (System.ComponentModel.Win32Exception) { }
            }
    }
}

// The classic setup wizard: Welcome, Install Location, Options, Installing, Finish.
class Wizard : Form
{
    readonly List<Panel> pages = new List<Panel>();
    readonly Panel header, body;
    readonly Label headTitle, headText, status;
    readonly Button back, next, cancel;
    readonly TextBox folder;
    readonly CheckBox desktop, startup, gh, glab, launch;
    readonly Label finishText;
    int page;
    string installed;

    public Wizard()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Setup.Title;
        Font = new Font("Segoe UI", 9F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(600, 420);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Bitmap logo = Icon.ExtractAssociatedIcon(Application.ExecutablePath).ToBitmap();

        var bar = new Panel { Dock = DockStyle.Bottom, Height = 52 };
        bar.Controls.Add(new Label { BorderStyle = BorderStyle.Fixed3D, Height = 2, Dock = DockStyle.Top });
        back = new Button { Text = "< Back", Size = new Size(84, 27), Location = new Point(318, 14) };
        next = new Button { Text = "Next >", Size = new Size(84, 27), Location = new Point(404, 14) };
        cancel = new Button { Text = "Cancel", Size = new Size(84, 27), Location = new Point(500, 14) };
        bar.Controls.AddRange(new Control[] { back, next, cancel });
        AcceptButton = next;

        header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White };
        headTitle = new Label { Location = new Point(18, 12), AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        headText = new Label { Location = new Point(30, 34), AutoSize = true };
        var headIcon = new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(44, 44), Location = new Point(540, 10) };
        header.Controls.AddRange(new Control[] { headTitle, headText, headIcon, new Label { BorderStyle = BorderStyle.Fixed3D, Height = 2, Dock = DockStyle.Bottom } });

        body = new Panel { Dock = DockStyle.Fill };
        Controls.Add(body);
        Controls.Add(header);
        Controls.Add(bar);

        // 0 Welcome
        Panel welcome = Banner(logo, "Welcome to the PR Watch " + BuildInfo.Version + " Setup",
            "PR Watch sits in the notification area and watches the pull requests (merge requests) of your GitHub, GitLab and Bitbucket "
            + "repositories: the ones you wrote, the ones you review, and the ones nobody reviews yet. It pops up when one needs you, "
            + "and merges approved ones in one click.\r\n\r\nIt is installed for you only: no administrator rights needed.\r\n\r\nClick Next to continue.");

        // 1 Install location
        var location = Page();
        location.Controls.Add(Note("Setup will install PR Watch in the following folder. To install in a different folder, click Browse and select another folder. Click Next to continue.", 24, 18, 540, 40));
        var group = new GroupBox { Text = "Destination Folder", Location = new Point(24, 78), Size = new Size(550, 64) };
        folder = new TextBox { Location = new Point(14, 26), Size = new Size(420, 23), Text = Setup.InstalledDir() ?? Setup.DefaultDir };
        var browse = new Button { Text = "Browse...", Location = new Point(444, 24), Size = new Size(92, 27) };
        browse.Click += delegate
        {
            using (var pick = new FolderBrowserDialog { Description = "Select the folder to install PR Watch in:", SelectedPath = folder.Text })
                if (pick.ShowDialog(this) == DialogResult.OK) folder.Text = pick.SelectedPath.EndsWith("PR Watch") ? pick.SelectedPath : Path.Combine(pick.SelectedPath, "PR Watch");
        };
        group.Controls.AddRange(new Control[] { folder, browse });
        location.Controls.Add(group);
        location.Controls.Add(Note("Space required: 1 MB", 24, 160, 300, 20));

        // 2 Options
        var options = Page();
        desktop = new CheckBox { Text = "Create a desktop shortcut", Checked = Setup.WantsDesktop(), Location = new Point(24, 18), AutoSize = true };
        startup = new CheckBox { Text = "Start PR Watch when I sign in to Windows", Checked = Setup.WantsStartup(), Location = new Point(24, 44), AutoSize = true };
        var tools = new GroupBox { Text = "Command-line tools (optional)", Location = new Point(24, 82), Size = new Size(550, 128) };
        gh = Tool("gh", "GitHub CLI (gh): PR Watch uses your GitHub sign-in, no token to paste", 26);
        glab = Tool("glab", "GitLab CLI (glab): PR Watch uses your GitLab sign-in, no token to paste", 52);
        tools.Controls.AddRange(new Control[] { gh, glab, Note("Installed with winget; Windows may ask for permission. You sign in from PR Watch's settings. Bitbucket has no CLI: it takes an API token.", 16, 80, 520, 40) });
        options.Controls.AddRange(new Control[] { desktop, startup, tools });

        // 3 Installing
        var installing = Page();
        status = Note("", 24, 24, 540, 20);
        installing.Controls.Add(status);
        installing.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(24, 50), Size = new Size(550, 20) });

        // 4 Finish
        Panel finish = Banner(logo, "Completing the PR Watch Setup", "");
        finishText = (Label)finish.Controls[0].Controls[1];
        launch = new CheckBox { Text = "Run PR Watch", Checked = true, AutoSize = true, Location = new Point(24, 250), BackColor = Color.White };
        finish.Controls[0].Controls.Add(launch);

        pages.AddRange(new[] { welcome, location, options, installing, finish });
        foreach (Panel p in pages) body.Controls.Add(p);
        back.Click += delegate { GoTo(page - 1); };
        next.Click += delegate { Next(); };
        cancel.Click += delegate { Close(); };
        ResumeLayout(false);
        GoTo(0);
    }

    static Label Note(string text, int x, int y, int width, int height)
    {
        return new Label { Text = text, Location = new Point(x, y), Size = new Size(width, height) };
    }

    Panel Page() { return new Panel { Dock = DockStyle.Fill, Visible = false }; }

    // Welcome and Finish: a dark banner with the logo on the left, white text on the right.
    Panel Banner(Bitmap logo, string title, string text)
    {
        var p = Page();
        var right = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        right.Controls.Add(new Label { Text = title, Font = new Font("Segoe UI", 13F, FontStyle.Bold), Location = new Point(20, 20), Size = new Size(400, 54) });
        right.Controls.Add(Note(text, 22, 84, 400, 200));
        var left = new Panel { Dock = DockStyle.Left, Width = 164, BackColor = Color.FromArgb(13, 17, 23) };
        left.Controls.Add(new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(96, 96), Location = new Point(34, 40) });
        left.Controls.Add(new Label { Text = "PR Watch", ForeColor = Color.FromArgb(230, 237, 243), Font = new Font("Segoe UI Semibold", 12F), AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Location = new Point(0, 146), Size = new Size(164, 28) });
        p.Controls.Add(right);
        p.Controls.Add(left);
        return p;
    }

    CheckBox Tool(string name, string text, int y)
    {
        bool has = Setup.HasTool(name);
        return new CheckBox { Text = text + (has ? " (already installed)" : ""), Checked = false, Enabled = !has, Location = new Point(16, y), AutoSize = true };
    }

    void GoTo(int n)
    {
        page = n;
        for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == n;
        bool banner = n == 0 || n == 4;
        header.Visible = !banner;
        headTitle.Text = n == 1 ? "Choose Install Location" : n == 2 ? "Choose Options" : "Installing";
        headText.Text = n == 1 ? "Choose the folder in which to install PR Watch." : n == 2 ? "Choose how PR Watch starts, and the tools it can use."
            : "Please wait while PR Watch is being installed.";
        back.Visible = n > 0 && n < 3;
        next.Text = n == 2 ? "Install" : n == 4 ? "Finish" : "Next >";
        next.Enabled = n != 3;
        cancel.Enabled = n < 3;
    }

    async void Next()
    {
        if (page == 1)
        {
            string dir = folder.Text.Trim();
            if (dir.Length == 0 || !Path.IsPathRooted(dir) || dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                MessageBox.Show(this, "Enter a full folder path, such as " + Setup.DefaultDir + ".", Setup.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        if (page == 4)
        {
            if (launch.Checked && installed != null) Process.Start(installed);
            Close();
            return;
        }
        if (page != 2) { GoTo(page + 1); return; }

        GoTo(3);
        string target = folder.Text.Trim();
        bool wantDesktop = desktop.Checked, wantStartup = startup.Checked, wantGh = gh.Checked, wantGlab = glab.Checked;
        var notes = new List<string>();
        Action<string> say = s => BeginInvoke(new Action(() => status.Text = s));
        try
        {
            installed = await Task.Run(() =>
            {
                string exe = Setup.Install(target, wantDesktop, wantStartup, say);
                if (wantGh) { say("Installing GitHub CLI…"); int code = Setup.Winget("GitHub.cli"); if (code != 0) notes.Add("GitHub CLI was not installed (winget exit code " + code + ")."); }
                if (wantGlab) { say("Installing GitLab CLI…"); int code = Setup.Winget("GLab.GLab"); if (code != 0) notes.Add("GitLab CLI was not installed (winget exit code " + code + ")."); }
                return exe;
            });
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, Setup.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            GoTo(1);
            return;
        }
        finishText.Text = "PR Watch has been installed on your computer. It lives in the notification area (tray): add your repositories from its "
            + "settings.\r\n\r\n" + (notes.Count > 0 ? string.Join("\r\n", notes) + " PR Watch can install it later from a repository's Access settings.\r\n\r\n" : "")
            + "Click Finish to close Setup.";
        GoTo(4);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (page < 3 && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this, "Are you sure you want to quit PR Watch Setup?", Setup.Title,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
        if (page == 3) e.Cancel = true; // installing
        base.OnFormClosing(e);
    }
}
