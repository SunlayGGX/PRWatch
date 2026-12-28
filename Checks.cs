using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

// One step of a pull request's pipeline: a job, a check, or what a CI elsewhere said of its last commit.
class CiStep
{
    public string Id, Group, Name, State, Url, Note; // Id: what its site gives its log for; null: it ran elsewhere, at Url. Group: its stage or workflow
        // State: success, failed, warning (failed, but allowed to), running, waiting or skipped. Note: what its CI says of it
    public int Seconds = -1;
    public string File, NoLog; // for Claude: its log, saved there, or why it could not be read

    public string Key { get { return Id ?? Url + "\n" + Name; } }
    public string Full { get { return (Group == null || Group == Name ? "" : Group + " > ") + Name; } }
    public bool Ran { get { return State != "waiting" && State != "skipped"; } }

    public static int Took(object seconds) { return seconds == null ? -1 : (int)Convert.ToDouble(seconds, CultureInfo.InvariantCulture); }

    public static string Time(int s) { return s < 60 ? s + " s" : s < 3600 ? s / 60 + " min " + s % 60 + " s" : s / 3600 + " h " + s / 60 % 60 + " min"; }

    // failed, pending, success or none, as Pr.Ci.
    public static string Sum(List<CiStep> all)
    {
        return all.Count == 0 ? "none" : all.Any(s => s.State == "failed") ? "failed" : all.Any(s => s.State == "running" || s.State == "waiting") ? "pending" : "success";
    }

    // "Build - Unit tests" under "Build", when both are there: how a Jenkins names the stages it reports to a site.
    public static List<CiStep> Nest(List<CiStep> all)
    {
        var names = all.Select(s => s.Name).Distinct().ToList();
        foreach (CiStep s in all.Where(s => s.Group == null))
        {
            string above = names.FirstOrDefault(n => s.Name.StartsWith(n + " - ", StringComparison.Ordinal));
            if (above == null && !names.Any(n => n.StartsWith(s.Name + " - ", StringComparison.Ordinal))) continue;
            s.Group = above ?? s.Name;
            if (above != null) s.Name = s.Name.Substring(above.Length + 3);
        }
        return all;
    }
}

// A server's certificate that Windows does not trust, for the user to look at.
class UntrustedException : ApiException
{
    public readonly string Host, Print, About;

    public UntrustedException(string host, X509Certificate2 c) : base(0, "this PC does not trust the certificate of " + host + ".", true)
    {
        Host = host;
        Print = PrintOf(c);
        About = "For: " + c.Subject + "\nFrom: " + c.Issuer + "\nValid until: " + c.NotAfter.ToString("d", CultureInfo.CurrentCulture) + "\nSHA-256: " + Print;
    }

    public static string PrintOf(X509Certificate c) { using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(c.GetRawCertData())).Replace("-", ""); }
}

// The builds of a Jenkins, which a pull request's site only has links to.
static class Jenkins
{
    // The page of the build a link leads to; null: not a Jenkins'.
    public static string Build(string url)
    {
        Match m = Regex.Match(url ?? "", @"^https?://[^/?#]+(?:/[^/?#]+)*?(?:/job/[^/?#]+)+/\d+(?=/|$)");
        return m.Success ? m.Value : null;
    }

    // The log of the whole build. No login is sent: the link comes from the pull request. trusted: Settings.Certificates.
    public static string Log(CiStep s, Dictionary<string, string> trusted)
    {
        string build = Build(s.Url), text;
        if (build == null) throw new ApiException(0, "it ran where PR Watch cannot read it.");
        try { text = new Api(null) { Trusted = trusted }.Text(build + "/consoleText"); }
        catch (ApiException e)
        {
            if (!e.NeedsAccess) throw;
            throw new ApiException(0, "its Jenkins only shows it to who is signed in (" + e.Status + ")."); // no login of the site would help
        }
        if (Regex.IsMatch(text, @"\A\s*<(!doctype )?html", RegexOptions.IgnoreCase)) throw new ApiException(0, "its Jenkins only shows it to who is signed in.");
        return text;
    }
}

static class StepLog
{
    static readonly Regex Codes = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\n]*\x07", RegexOptions.Compiled), // colors
        Clock = new Regex(@"^\uFEFF?\d{4}-\d\d-\d\dT[\d:.]+Z (?:\d\d[OE][+ ]?)?", RegexOptions.Compiled), // before each line on GitHub and GitLab
        Fold = new Regex(@"section_(?:start|end):\d+:[^\r\n]*\r", RegexOptions.Compiled), // GitLab's
        Fine = new Regex(@"\b(?:0|no) (?:errors?|failures?|failed|exceptions?)\b(?:\(s\))?|\b(?:errors?|failures?|failed)\s*[:=]\s*0\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        Wrong = new Regex(@"\b(?:errors?|fatal|failed|failures?|panic|assertion)\b|\w*exception\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // The lines of a log, for a person to read.
    public static List<string> Lines(string text)
    {
        return Fold.Replace(Codes.Replace(text, ""), "").Replace("\r\n", "\n").TrimEnd().Split('\n').Select(l =>
        {
            l = l.TrimEnd('\r');
            return Clock.Replace(l.Substring(l.LastIndexOf('\r') + 1), ""); // a progress bar: how it ended
        }).ToList();
    }

    // The lines that tell of an error, the first of each run of them. The last is most often the runner's ("Job failed: exit code 1"): what
    // failed is just above it, in words that may not say so.
    public static List<int> Errors(List<string> lines)
    {
        var found = new List<int>();
        bool before = false;
        for (int i = 0; i < lines.Count; i++)
        {
            bool wrong = Wrong.IsMatch(lines[i]) && Wrong.IsMatch(Fine.Replace(lines[i], ""));
            if (wrong && !before) found.Add(i);
            before = wrong;
        }
        return found;
    }

    // One stage of a Jenkins pipeline's log, when it is there and tells what went wrong; else all of it.
    public static List<string> Stage(List<string> lines, string name)
    {
        int from = lines.FindIndex(l => l.EndsWith("[Pipeline] { (" + name + ")", StringComparison.Ordinal)), depth = 1, to = from + 1;
        if (from < 0) return lines;
        for (; to < lines.Count && depth > 0; to++)
            depth += lines[to].EndsWith("[Pipeline] stage", StringComparison.Ordinal) ? 1 : lines[to].EndsWith("[Pipeline] // stage", StringComparison.Ordinal) ? -1 : 0;
        List<string> part = lines.GetRange(from, to - from);
        return Errors(part).Count > 0 ? part : lines;
    }

    public static List<string> Of(CiStep s, string text)
    {
        List<string> lines = Lines(text);
        return s.Id == null ? Stage(lines, s.Name) : lines;
    }

    // Where Claude reads it. Those of a week ago go.
    public static string Save(List<string> lines)
    {
        string folder = Path.Combine(Path.GetTempPath(), "prwatch-logs"), file = Path.Combine(folder, Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.GetFiles(folder, "*.log").Where(f => DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(7)))
            try { System.IO.File.Delete(old); }
            catch (IOException) { } // still read
        System.IO.File.WriteAllLines(file, lines);
        return file;
    }
}

// What a step wrote, under its name in the viewer: its end, at its last error.
class LogBox
{
    const int Most = 3000;
    public readonly Border Element = new Border { Background = Ui.Hex("#0D1117"), BorderBrush = Ui.Rule, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 12) };
    readonly TextBox box = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = Ui.Mono, FontSize = 12, MaxHeight = 420, Padding = new Thickness(8), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, IsInactiveSelectionHighlightEnabled = true, SelectionBrush = Ui.Red };
    readonly TextBlock where = Ui.T("", 12, Ui.Sub);
    List<string> lines;
    List<int> errors;
    int first, at;

    public LogBox() { Message("Reading its log…"); }

    public void Message(string text, params Button[] buttons)
    {
        var body = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        body.Children.Add(Ui.Para(text, Ui.Sub, 12.5));
        var row = new WrapPanel();
        foreach (Button b in buttons) { b.Margin = new Thickness(0, 6, 8, 2); row.Children.Add(b); }
        body.Children.Add(row);
        Element.Child = body;
    }

    public void Show(List<string> all, bool whole = false)
    {
        if (all.All(string.IsNullOrWhiteSpace)) { Message("It wrote nothing."); return; }
        lines = all;
        first = whole ? 0 : Math.Max(0, all.Count - Most);
        errors = StepLog.Errors(all).Where(i => i >= first).ToList();
        at = errors.Count - 1;
        box.Text = string.Join("\n", all.Skip(first));
        var head = new DockPanel { Margin = new Thickness(10, 5, 10, 0), LastChildFill = false };
        Action<Button, Dock> put = (b, side) => { b.Padding = new Thickness(8, 2, 8, 3); b.FontSize = 12; b.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(b, side); head.Children.Add(b); };
        if (errors.Count > 1)
        {
            put(Viewer.Plain("↑", "The error before", () => Go(-1)), Dock.Left);
            put(Viewer.Plain("↓", "The next error", () => Go(1)), Dock.Left);
        }
        put(Viewer.Plain("Copy", "Copies what shows here", () => { try { Clipboard.SetText(box.Text); } catch (System.Runtime.InteropServices.ExternalException) { } }), Dock.Right); // held by another program: again
        if (first > 0) put(Viewer.Plain("Whole log", "All " + all.Count.ToString("N0", CultureInfo.CurrentCulture) + " lines: it may take a moment", () => Show(all, true)), Dock.Right);
        Ui.Detach(where);
        where.Margin = new Thickness(4, 0, 0, 0);
        head.Children.Add(where);
        var body = new StackPanel();
        body.Children.Add(head);
        Ui.Detach(box);
        body.Children.Add(box);
        Element.Child = body;
        Go(0);
    }

    void Go(int by)
    {
        if (errors.Count > 0) at = (at + by + errors.Count) % errors.Count;
        where.Text = (errors.Count == 0 ? "No line says what went wrong" : errors.Count == 1 ? "1 error" : "Error " + (at + 1) + " of " + errors.Count)
            + "  ·  " + (first > 0 ? "last " + Most.ToString("N0", CultureInfo.CurrentCulture) + " of " : "") + lines.Count.ToString("N0", CultureInfo.CurrentCulture) + " lines";
        box.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => // once it has its size
        {
            Element.BringIntoView();
            if (errors.Count == 0) { box.ScrollToEnd(); return; }
            int line = errors[at], start = lines.Skip(first).Take(line - first).Sum(l => l.Length + 1);
            if (!(Keyboard.FocusedElement is TextBox)) box.Focus(); // the selection only shows once it had it; never away from where the user writes
            box.Select(start, lines[line].Length);
            box.ScrollToLine(line - first);
            box.UpdateLayout();
            Rect r = box.GetRectFromCharacterIndex(start);
            if (!r.IsEmpty) box.ScrollToVerticalOffset(box.VerticalOffset + r.Top - box.ViewportHeight * 0.75); // what led to it is above
            box.ScrollToHorizontalOffset(0);
        }));
    }
}

static class ChecksTest
{
    public static void Run(Action<bool, string> check)
    {
        Func<CiStep, string> show = s => s.Id + "|" + s.Group + "|" + s.Name + "|" + s.State + "|" + s.Note + "|" + s.Seconds;
        check(show(GitHubRepo.ReadStep(J.Parse("{\"__typename\":\"CheckRun\",\"databaseId\":52241893979,\"name\":\"test\",\"status\":\"COMPLETED\",\"conclusion\":\"TIMED_OUT\",\"startedAt\":\"2026-01-02T03:04:05Z\",\"completedAt\":\"2026-01-02T03:05:10Z\","
            + "\"checkSuite\":{\"app\":{\"slug\":\"github-actions\"},\"workflowRun\":{\"workflow\":{\"name\":\"CI\"}}}}"))) == "52241893979|CI|test|failed|timed out|65"
            && show(GitHubRepo.ReadStep(J.Parse("{\"__typename\":\"CheckRun\",\"databaseId\":5,\"name\":\"scan\",\"status\":\"QUEUED\",\"checkSuite\":{\"app\":{\"slug\":\"sonar\"}}}"))) == "||scan|waiting||-1"
            && show(GitHubRepo.ReadStep(J.Parse("{\"__typename\":\"StatusContext\",\"context\":\"ci/x\",\"state\":\"ERROR\",\"description\":\"broke\"}"))) == "||ci/x|failed|broke|-1", "github steps");
        check(show(GitLabRepo.ReadStep(J.Parse("{\"id\":19365767037,\"name\":\"unit\",\"stage\":\"tests\",\"status\":\"failed\",\"allow_failure\":true,\"failure_reason\":\"script_failure\",\"duration\":55.45}"), "7", null)) == "7/jobs/19365767037|tests|unit|warning|script failure|55"
            && show(GitLabRepo.ReadStep(J.Parse("{\"id\":3,\"name\":\"a\",\"stage\":\"b\",\"status\":\"manual\"}"), "7", "sub")) == "7/jobs/3|sub > b|a|skipped|manual|-1", "gitlab steps");
        var nested = CiStep.Nest(new List<CiStep> { new CiStep { Name = "app/full" }, new CiStep { Name = "app/full - Unit tests" }, new CiStep { Name = "lint" } });
        check(string.Join(",", nested.Select(s => s.Group + ":" + s.Name)) == "app/full:app/full,app/full:Unit tests,:lint", "steps under their build");
        check(CiStep.Sum(new List<CiStep>()) == "none" && CiStep.Sum(new List<CiStep> { new CiStep { State = "warning" }, new CiStep { State = "skipped" } }) == "success"
            && CiStep.Sum(new List<CiStep> { new CiStep { State = "running" }, new CiStep { State = "failed" } }) == "failed", "sum of the steps");
        check(Jenkins.Build("https://ci.acme.local/job/web/job/full/job/feature%252Fa-2/11/") == "https://ci.acme.local/job/web/job/full/job/feature%252Fa-2/11"
            && Jenkins.Build("https://acme.org/jenkins/job/web/job/2/11/display/redirect") == "https://acme.org/jenkins/job/web/job/2/11"
            && Jenkins.Build("https://bitbucket.org/acme/web/addon/pipelines/home#!/results/135") == null && Jenkins.Build("file://pc/job/a/1/") == null && Jenkins.Build(null) == null, "jenkins builds");
        List<string> read = StepLog.Lines("section_start:1560896352:build\r\x1B[0K\x1B[32;1mBuilding\x1B[0m\r\n2026-01-02T03:04:05.1234567Z  10%\r 100%\nsection_end:1560896353:build\r\x1B[0Kdone\n\n");
        check(string.Join("|", read) == "Building| 100%|done", "log lines");
        check(string.Join(",", StepLog.Errors(new List<string> { "0 errors", "a.cs(1,2): error CS1002", "  Failed: 1", "ok", "Failures: 1, Errors: 0", "System.IO.IOException: gone", "", "ERROR: Job failed: exit code 1", "##[error]Process completed with exit code 1." })) == "1,4,7", "errors of a log");
        var jenkins = new List<string> { "[Pipeline] stage", "[Pipeline] { (Build)", "error a", "[Pipeline] // stage", "[Pipeline] stage", "[Pipeline] { (Tests)", "[Pipeline] stage", "[Pipeline] { (Inner)", "[Pipeline] // stage", "error b", "[Pipeline] }", "[Pipeline] // stage", "error c" };
        check(string.Join("|", StepLog.Stage(jenkins, "Tests").Skip(1)) == "[Pipeline] stage|[Pipeline] { (Inner)|[Pipeline] // stage|error b|[Pipeline] }|[Pipeline] // stage"
            && StepLog.Stage(jenkins, "Inner") == jenkins && StepLog.Stage(jenkins, "Other") == jenkins, "stage of a jenkins log");
    }
}
