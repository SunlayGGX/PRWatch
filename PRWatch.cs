// PR Watch: a tray app that watches the pull requests (merge requests) of GitHub, GitLab and Bitbucket Cloud repositories.
// It sorts the ones you wrote, the ones you review and the ones nobody reviews yet, shows their state, and pops up when one
// needs you. This file holds everything but the windows (Ui.cs). Built by build.ps1 with the C# 5 compiler that ships with
// Windows (.NET Framework 4.x): no string interpolation, no ?. operator.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using Microsoft.Win32;

// csc alone sets no target framework, so .NET would run PR Watch in its 4.0 compatibility mode: Uri turns %2F into "/" (GitLab
// answers 404 for group%2Fproject) and TLS stays old. Declaring 4.8 turns the current behavior on.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

class Ev { public string Who, Name, Kind; public DateTime At; } // Kind: comment, approve or changes (requested)
class Person { public string Who, Name, Avatar, Verdict; } // a reviewer. Verdict: approve, changes (requested), or null

// An unresolved review thread: who opened it, its first comment on one line, shortened (the panel shows 3 lines), a link to it.
class Comment
{
    public string Who, Text, Url;
    public static Comment Of(string who, string text, string url)
    {
        text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        return new Comment { Who = who, Text = text.Length > 400 ? text.Substring(0, 400) : text, Url = url };
    }
}

class Pr
{
    public string Key, Watch, Kind, Repo, Url, Title, Source, Target, Author, AuthorName, Avatar, Me, MergeMethod; // Avatar: the author's picture URL, or null
    public string State = "open", Ci = "none"; // State: open, merged, declined. Ci (latest commit): success, pending, failed, none
    public int Number, Unresolved;
    public int Behind = -1; // commits its target branch has and its own does not; -1: unknown
    public DateTime Created, Updated, ClosedAt;
    public bool Draft, SameRepo = true, IsAuthor, IsReviewer, HasReviewers, Approved, ChangesRequested, MyApproved, MyChanges, Conflicts, Mergeable;
    public List<Ev> Events = new List<Ev>();
    public List<Person> Reviewers = new List<Person>(); // requested, assigned, or who reviewed; the author never
    public List<Comment> Threads = new List<Comment>(); // the unresolved ones Unresolved counts, when the site tells them
    public DateTime NotifiedAt, SeenEventAt, StaleFor, RemindAt; // notification markers, kept across polls and restarts
    public int UnassignedLevel;

    // author, assigned (you review it), unassigned (no reviewer yet), or null: someone else reviews it, not shown
    public string Group() { return IsAuthor ? "author" : IsReviewer ? "assigned" : HasReviewers ? null : "unassigned"; }
    public string Ref() { return (Kind == "gitlab" ? "!" : "#") + Number.ToString(CultureInfo.InvariantCulture); }

    // Someone who reviews it, seen once or more while reading it. verdict: approve, changes, or null to keep what is known.
    public void Saw(string who, string name, string avatar, string verdict = null)
    {
        if (string.IsNullOrEmpty(who)) return;
        Person r = Reviewers.FirstOrDefault(x => x.Who == who);
        if (r == null) Reviewers.Add(r = new Person { Who = who });
        if (r.Name == null && !string.IsNullOrEmpty(name)) r.Name = name;
        if (r.Avatar == null) r.Avatar = avatar;
        if (verdict != null) r.Verdict = verdict;
    }

    // Who is who, once the author, the reviewers (Saw) and the signed-in account are known.
    public void Place(string me)
    {
        Me = me;
        Reviewers.RemoveAll(r => r.Who == Author);
        IsAuthor = me != null && Author == me;
        IsReviewer = me != null && Reviewers.Any(r => r.Who == me);
        HasReviewers = Reviewers.Count > 0;
    }
}

// Mode: api (direct API calls), claude (a hidden Claude Code reads it). Board: the address of the board its tickets move on (Jira,
// Trello...), or null; Claude sessions move them there.
class Watch { public string Url, Mode = "api", Board; }
class HostAuth { public string Token, Email; } // Token is encrypted for this Windows user (DPAPI); Email: Bitbucket API tokens

class Settings
{
    public List<Watch> Watches = new List<Watch>();
    public Dictionary<string, HostAuth> Hosts = new Dictionary<string, HostAuth>();
    public bool Polling = true, Popups = true, NotifyStale = true, NotifyReviews = true, NotifyReplies = true, NotifyUnassigned = true;
    public int ApiMinutes = 15, ClaudeMinutes = 30;
    public bool Placed, Topmost;
    public double Left, Top, Width = 480, Height = 700;
    public List<string> Collapsed = new List<string>();
    public List<string> Hidden = new List<string>(); // Pr.Key of pull requests hidden from their group
    public List<string> Muted = new List<string>(); // Pr.Key of unassigned pull requests whose no-reviewer popups are off
    public string ReviewEffort = "high", ReviewNotes = ""; // "Ask Claude to review": effort of that session only, and what to focus on
    public bool ReviewInLauncher = true; // open it in Claude Launcher's window for the repository's clone, when Claude Launcher runs
    public bool CloseReports; // when a pull request is merged or declined, close its finished report
    // Approve and request changes: "dialog" (one menu item opens a dialog that asks which) or "menu" (a submenu each, with Claude or directly)
    public string ReviewActions = "dialog";
    public string Org; // the organisation shown, or null: all. Only the panel: every one is checked and pops up whichever is shown.
}

// Everything needed to pick up where PR Watch stopped: rewritten after every poll and every minute.
class State
{
    public List<Pr> Open = new List<Pr>(), Closed = new List<Pr>();
    public Dictionary<string, DateTime> LastPoll = new Dictionary<string, DateTime>(); // per watched URL: last attempt
    public Dictionary<string, string> Notes = new Dictionary<string, string>(); // per watched URL: why the last poll failed
    public List<string> NeedAccess = new List<string>(); // watched URLs whose last poll failed for lack of access
    public DateTime LastUpdateCheck;
    public Dictionary<string, Review> Reviews = new Dictionary<string, Review>(); // per Pr.Key: the Claude session reviewing it
    public string LastPr, LastButton; // highlighted: Pr.Key of the last one acted on, and its button used (link, comments or report) or null
}

static class App
{
    public static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PRWatch");
    static readonly string SettingsPath = Path.Combine(Home, "settings.json"), StatePath = Path.Combine(Home, "state.json");
    public static readonly string Exe = Assembly.GetEntryAssembly() == null ? "" : Assembly.GetEntryAssembly().Location;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run"; // also written by Setup.cs
    static Mutex single;

    public static Settings LoadSettings() { return Load<Settings>(SettingsPath); }
    public static State LoadState() { return Load<State>(StatePath); }
    public static void SaveSettings(Settings s) { Write(SettingsPath, J.Write(s)); }
    public static void SaveState(State s) { Write(StatePath, J.Write(s)); }

    static T Load<T>(string path) where T : class, new()
    {
        try { if (File.Exists(path)) return J.Parse<T>(File.ReadAllText(path, Encoding.UTF8)) ?? new T(); }
        catch (Exception)
        {
            try { File.Copy(path, path + ".bad", true); } // unreadable: kept aside for a look, PR Watch starts fresh
            catch (Exception) { }
        }
        return new T();
    }

    // Written aside then swapped in, so a crash mid-write never leaves half a file.
    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Home);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        try
        {
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        catch (IOException) // the file is briefly held by another program (antivirus...)
        {
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }
    }

    public static bool StartWithWindows
    {
        get { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && key.GetValue("PRWatch") != null; }
        set
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                if (value) key.SetValue("PRWatch", "\"" + Exe + "\" /tray");
                else key.DeleteValue("PRWatch", false);
        }
    }

    // One PR Watch per Windows session. A restart after an update waits for the old copy to let go.
    public static bool TakeSingle(bool wait)
    {
        single = new Mutex(false, @"Local\PRWatch");
        try { return single.WaitOne(wait ? 20000 : 0); }
        catch (AbandonedMutexException) { return true; } // the last copy crashed
    }

    public static void ReleaseSingle()
    {
        try { single.ReleaseMutex(); }
        catch (Exception) { }
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

    // Time since the last key press or mouse move.
    public static TimeSpan Idle()
    {
        var info = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }
}

// JSON through the serializer built into .NET Framework: objects come back as dictionaries, arrays as object[].
static class J
{
    static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

    public static object Parse(string json) { return serializer.DeserializeObject(json); }
    public static T Parse<T>(string json) { return serializer.Deserialize<T>(json); }
    public static string Write(object o) { return serializer.Serialize(o); }

    public static object At(object o, string path)
    {
        foreach (string part in path.Split('.'))
        {
            var d = o as IDictionary<string, object>;
            if (d == null || !d.TryGetValue(part, out o)) return null;
        }
        return o;
    }

    public static string S(object o, string path)
    {
        object v = At(o, path);
        return v == null ? null : v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    public static bool B(object o, string path) { return At(o, path) as bool? == true; }

    public static int I(object o, string path)
    {
        object v = At(o, path);
        return v is int ? (int)v : v is long ? (int)(long)v : v is decimal ? (int)(decimal)v : 0;
    }

    public static int Count(object o, string path) { return At(o, path) == null ? -1 : I(o, path); } // -1: not told

    public static IEnumerable<object> L(object o, string path) { return ((path == null ? o : At(o, path)) as object[]) ?? new object[0]; }

    public static DateTime T(object o, string path) { return Time(S(o, path)); }

    public static DateTime Time(string s)
    {
        DateTime t;
        return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)
            ? t : DateTime.MinValue;
    }
}

class ApiException : Exception
{
    public readonly int Status; // 0: no answer (offline...)
    public ApiException(int status, string message) : base(message) { Status = status; }
    // Refused or invisible: a missing, wrong or too weak token. 404 too, since sites answer that for private repositories.
    public bool NeedsAccess { get { return Status == 401 || Status == 403 || Status == 404; } }
}

class Api
{
    readonly string authorization;
    public Api(string authorization) { this.authorization = authorization; }

    public object Get(string url) { string ignored; return Send("GET", url, null, out ignored); }
    public object Send(string method, string url, object body) { string ignored; return Send(method, url, body, out ignored); }

    public object Send(string method, string url, object body, out string location)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; // .NET Framework may default to TLS 1.0
        for (int hop = 0; ; hop++)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.UserAgent = "PRWatch"; // GitHub refuses requests without one
            request.Accept = "application/json";
            request.Timeout = request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false; // followed below: .NET drops the Authorization header on redirects
            if (authorization != null) request.Headers[HttpRequestHeader.Authorization] = authorization;
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(J.Write(body));
                request.ContentType = "application/json";
                using (Stream s = request.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            else if (method != "GET") request.ContentLength = 0;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    location = response.Headers["Location"];
                    if (code >= 300 && code < 400 && location != null && method == "GET" && hop < 5)
                    {
                        url = new Uri(new Uri(url), location).ToString();
                        continue;
                    }
                    string text = Read(response);
                    return text.Trim().Length == 0 ? null : J.Parse(text);
                }
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                if (response == null) throw new ApiException(0, e.Message);
                using (response)
                {
                    int code = (int)response.StatusCode;
                    throw new ApiException(code, Reason(Read(response)) ?? code + " " + response.StatusDescription);
                }
            }
        }
    }

    static string Read(WebResponse response)
    {
        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) return reader.ReadToEnd();
    }

    // The reason a site gives for a refusal: Bitbucket error.message, GitHub and GitLab message (GitLab: sometimes an object).
    static string Reason(string text)
    {
        try
        {
            object o = J.Parse(text);
            object m = J.At(o, "error.message") ?? J.At(o, "message") ?? J.At(o, "error");
            return m == null ? null : m as string ?? J.Write(m);
        }
        catch (Exception) { return null; } // not JSON: an HTML error page
    }
}

// A watched repository and its site's API. Identity strings: GitHub login, GitLab username, Bitbucket account uuid.
abstract class Repo
{
    public string Url, Host, Slug, Kind; // Url: the repository page. Slug: owner/repo (GitLab: group/subgroup/project)
    public Api Api; // set before use, with the account's token

    public string Name { get { return Slug.Substring(Slug.LastIndexOf('/') + 1); } }
    public string Org { get { return Slug.Substring(0, Slug.IndexOf('/')); } } // owner, top group or workspace: the address says it, no setup
    public string Site { get { return Kind == "github" ? "GitHub" : Kind == "gitlab" ? "GitLab" : "Bitbucket"; } }

    public abstract string Me();
    public abstract List<Pr> Open(string me);
    public abstract string StateOf(int number); // open, merged or declined
    // Merges, points PRs based on its branch at its target, deletes its branch. Returns what failed after the merge, or null.
    public abstract string Merge(Pr p, List<Pr> dependents);
    // Adds the signed-in account to the PR's reviewers, keeping the others.
    public abstract void AddReviewer(Pr p);
    // Approves the PR as the signed-in account.
    public abstract void Approve(Pr p);
    // Requests changes on the PR as the signed-in account, with no text of its own. False: the site has no API call for it.
    public virtual bool RequestChanges(Pr p) { return false; } // shortcut: GitLab documents none, Claude does it there
    // Takes the PR out of draft: ready for review. False: the API cannot do it here, Claude does.
    public abstract bool Ready(Pr p);
    // Whether the API can merge a PR's target branch into its own branch. Not GitLab (it only rebases, which rewrites the branch) nor
    // Bitbucket Cloud (its Sync button has no public call): Claude does it there.
    public virtual bool CanSync { get { return false; } }
    // Does it, back once the branch is up to date. False: it already was.
    public virtual bool Sync(Pr p) { throw new NotSupportedException(); }

    public static Repo Parse(string text)
    {
        Uri u;
        if (!Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http"))
            throw new FormatException("Paste the repository's web address, such as https://github.com/owner/repo.");
        string host = u.Host.ToLowerInvariant(), path = Uri.UnescapeDataString(u.AbsolutePath).Trim('/');
        int cut = path.IndexOf("/-/", StringComparison.Ordinal); // a GitLab page inside the project
        if (cut >= 0) path = path.Substring(0, cut);
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path.Substring(0, path.Length - 4);
        if (host.StartsWith("www.")) host = host.Substring(4);
        string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        Repo r;
        if (host == "bitbucket.org") r = new BitbucketRepo();
        else if (host.Contains("github")) r = new GitHubRepo();
        else r = new GitLabRepo(); // gitlab.com or a GitLab of its own; shortcut: Bitbucket Server is not handled, Claude can read it
        if (r.Kind != "gitlab") parts = parts.Take(2).ToArray(); // the rest is a page of the repository
        if (parts.Length < 2) throw new FormatException("This address has no owner/repository part.");
        r.Host = host;
        r.Slug = string.Join("/", parts);
        r.Url = "https://" + host + "/" + r.Slug;
        return r;
    }

    public Pr NewPr(int number)
    {
        return new Pr { Watch = Url, Kind = Kind, Repo = Name, Number = number, Key = Url + "#" + number.ToString(CultureInfo.InvariantCulture) };
    }

    protected static Ev Event(string who, string name, string kind, DateTime at) { return new Ev { Who = who, Name = name ?? who, Kind = kind, At = at }; }

    // Branch in a URL path, its slashes kept.
    protected static string BranchPath(string branch) { return Uri.EscapeDataString(branch).Replace("%2F", "/"); }

    // Runs one after-merge step; its failure is reported, the next steps still run.
    protected static void Step(List<string> problems, string what, Action action, params int[] fine)
    {
        try { action(); }
        catch (ApiException e) { if (!fine.Contains(e.Status)) problems.Add(what + ": " + e.Message); }
    }

    protected static string Problems(List<string> problems) { return problems.Count == 0 ? null : "Merged, but could not " + string.Join("; ", problems); }

    protected static string Ci(bool any, bool failed, bool pending) { return !any ? "none" : failed ? "failed" : pending ? "pending" : "success"; }
}

class GitHubRepo : Repo
{
    public GitHubRepo() { Kind = "github"; }
    string Rest { get { return Host == "github.com" ? "https://api.github.com" : "https://" + Host + "/api/v3"; } }
    string Graph { get { return Host == "github.com" ? "https://api.github.com/graphql" : "https://" + Host + "/api/graphql"; } }

    // Resolved review threads only exist in GraphQL, which also gets everything in one call.
    const string PrQuery = @"query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) {
  viewerDefaultMergeMethod
  pullRequests(states: OPEN, first: 50, orderBy: {field: UPDATED_AT, direction: DESC}) { nodes {
    number title url isDraft createdAt updatedAt headRefName baseRefName isCrossRepository mergeable reviewDecision
    author { login avatarUrl(size: 32) ... on User { name } }
    assignees(first: 10) { nodes { login name avatarUrl(size: 32) } }
    reviewRequests(first: 20) { nodes { requestedReviewer { ... on User { login name avatarUrl(size: 32) } } } }
    latestOpinionatedReviews(first: 20) { nodes { author { login avatarUrl(size: 32) ... on User { name } } state } }
    reviews(last: 30) { nodes { author { login avatarUrl(size: 32) ... on User { name } } state submittedAt } }
    comments(last: 30) { nodes { author { login } createdAt } }
    reviewThreads(first: 50) { nodes { isResolved comments(first: 20) { nodes { author { login } createdAt bodyText url } } } }
    commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }
  } } } }";

    // id: a node id, as $id. GitHub ignores the variables a query does not declare.
    // partial: what could be read is enough.
    object Query(string query, string id = null, bool partial = false)
    {
        string owner = Slug.Split('/')[0];
        object o = Api.Send("POST", Graph, new Dictionary<string, object> {
            { "query", query }, { "variables", new Dictionary<string, object> { { "owner", owner }, { "name", Name }, { "id", id } } } });
        object error = J.L(o, "errors").FirstOrDefault();
        string type = J.S(error, "type"); // FORBIDDEN: the token may not, so Claude can take over
        if (error != null && !partial) throw new ApiException(type == "NOT_FOUND" ? 404 : type == "FORBIDDEN" ? 403 : 400, J.S(error, "message"));
        return J.At(o, "data");
    }

    public override string Me() { return J.S(Query("query { viewer { login } }"), "viewer.login"); }

    public override List<Pr> Open(string me)
    {
        object repo = J.At(Query(PrQuery), "repository");
        string method = J.S(repo, "viewerDefaultMergeMethod");
        List<Pr> open = J.L(repo, "pullRequests.nodes").Select(n => Read(n, me, method)).ToList(); // shortcut: 50 most recently updated only
        ReadBehind(open);
        return open;
    }

    // In a second call for all of them: the first cannot compare with a branch it does not know yet. refs/pull: finds a fork's too.
    void ReadBehind(List<Pr> prs)
    {
        if (prs.Count == 0) return;
        try
        {
            object data = Query("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { " + string.Join(" ", prs.Select(p =>
                string.Format(CultureInfo.InvariantCulture, "p{0}: pullRequest(number: {0}) {{ baseRef {{ compare(headRef: \"refs/pull/{0}/head\") {{ behindBy }} }} }}", p.Number))) + " } }", null, true);
            foreach (Pr p in prs) p.Behind = J.Count(data, "repository.p" + p.Number.ToString(CultureInfo.InvariantCulture) + ".baseRef.compare.behindBy");
        }
        catch (ApiException) { } // unknown: the pull requests still show
    }

    public override bool CanSync { get { return true; } }

    public override bool Sync(Pr p)
    {
        Func<int> behind = () =>
        {
            Pr now = NewPr(p.Number);
            ReadBehind(new List<Pr> { now });
            return now.Behind;
        };
        if (behind() == 0) return false;
        Api.Send("PUT", Rest + "/repos/" + Slug + "/pulls/" + p.Number + "/update-branch", new Dictionary<string, object>());
        for (int i = 0; i < 15; i++) // GitHub does it in the background; a pull request on top of this one needs the result
        {
            Thread.Sleep(2000);
            if (behind() == 0) return true;
        }
        throw new ApiException(0, "GitHub accepted it but was not done after 30 seconds.");
    }

    public Pr Read(object n, string me, string method)
    {
        Pr p = NewPr(J.I(n, "number"));
        p.Title = J.S(n, "title");
        p.Url = J.S(n, "url");
        p.Draft = J.B(n, "isDraft");
        p.Created = J.T(n, "createdAt");
        p.Updated = J.T(n, "updatedAt");
        p.Source = J.S(n, "headRefName");
        p.Target = J.S(n, "baseRefName");
        p.SameRepo = !J.B(n, "isCrossRepository");
        p.Author = J.S(n, "author.login");
        p.AuthorName = string.IsNullOrEmpty(J.S(n, "author.name")) ? p.Author : J.S(n, "author.name");
        p.Avatar = J.S(n, "author.avatarUrl");
        p.MergeMethod = method;
        foreach (object a in J.L(n, "assignees.nodes")) p.Saw(J.S(a, "login"), J.S(a, "name"), J.S(a, "avatarUrl"));
        foreach (object r in J.L(n, "reviewRequests.nodes")) p.Saw(J.S(r, "requestedReviewer.login"), J.S(r, "requestedReviewer.name"), J.S(r, "requestedReviewer.avatarUrl"));
        foreach (object r in J.L(n, "reviews.nodes"))
        {
            string who = J.S(r, "author.login"), state = J.S(r, "state");
            p.Saw(who, J.S(r, "author.name"), J.S(r, "author.avatarUrl"));
            string kind = state == "APPROVED" ? "approve" : state == "CHANGES_REQUESTED" ? "changes" : state == "COMMENTED" ? "comment" : null;
            if (kind != null) p.Events.Add(Event(who, null, kind, J.T(r, "submittedAt")));
        }
        foreach (object c in J.L(n, "comments.nodes")) p.Events.Add(Event(J.S(c, "author.login"), null, "comment", J.T(c, "createdAt")));
        foreach (object t in J.L(n, "reviewThreads.nodes"))
        {
            if (!J.B(t, "isResolved"))
            {
                p.Unresolved++;
                object first = J.L(t, "comments.nodes").FirstOrDefault();
                p.Threads.Add(Comment.Of(J.S(first, "author.login"), J.S(first, "bodyText"), J.S(first, "url") ?? p.Url));
            }
            foreach (object c in J.L(t, "comments.nodes")) p.Events.Add(Event(J.S(c, "author.login"), null, "comment", J.T(c, "createdAt")));
        }
        bool approved = false, changes = false;
        foreach (object r in J.L(n, "latestOpinionatedReviews.nodes"))
        {
            string who = J.S(r, "author.login"), state = J.S(r, "state");
            p.Saw(who, J.S(r, "author.name"), J.S(r, "author.avatarUrl"), state == "APPROVED" ? "approve" : state == "CHANGES_REQUESTED" ? "changes" : null);
            if (state == "APPROVED") { approved = true; p.MyApproved |= who == me; }
            if (state == "CHANGES_REQUESTED") { changes = true; p.MyChanges |= who == me; }
        }
        string decision = J.S(n, "reviewDecision"); // null when the repository requires no review
        p.ChangesRequested = decision == "CHANGES_REQUESTED" || (decision == null && changes);
        p.Approved = decision == "APPROVED" || (decision == null && approved && !changes);
        string rollup = J.S(J.L(n, "commits.nodes").FirstOrDefault(), "commit.statusCheckRollup.state");
        p.Ci = rollup == null ? "none" : rollup == "SUCCESS" ? "success" : rollup == "PENDING" || rollup == "EXPECTED" ? "pending" : "failed";
        string mergeable = J.S(n, "mergeable"); // UNKNOWN while GitHub computes it
        p.Conflicts = mergeable == "CONFLICTING";
        p.Mergeable = mergeable == "MERGEABLE" && (p.Ci == "success" || p.Ci == "none") && !p.Draft;
        p.Place(me);
        return p;
    }

    public override string StateOf(int number)
    {
        string state = J.S(Query("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { pullRequest(number: "
            + number.ToString(CultureInfo.InvariantCulture) + ") { state } } }"), "repository.pullRequest.state");
        return state == "MERGED" ? "merged" : state == "CLOSED" ? "declined" : "open";
    }

    public override string Merge(Pr p, List<Pr> dependents)
    {
        string repo = Rest + "/repos/" + Slug;
        Api.Send("PUT", repo + "/pulls/" + p.Number + "/merge", new Dictionary<string, object> { { "merge_method", (p.MergeMethod ?? "MERGE").ToLowerInvariant() } });
        var problems = new List<string>();
        foreach (Pr d in dependents)
            Step(problems, "retarget " + d.Ref(), () => Api.Send("PATCH", repo + "/pulls/" + d.Number, new Dictionary<string, object> { { "base", p.Target } }));
        if (p.SameRepo) // 422: already deleted (the repository deletes merged branches)
            Step(problems, "delete " + p.Source, () => Api.Send("DELETE", repo + "/git/refs/heads/" + BranchPath(p.Source), null), 404, 422);
        return Problems(problems);
    }

    public override void AddReviewer(Pr p)
    {
        string me = Me(), pr = Rest + "/repos/" + Slug;
        try { Api.Send("POST", pr + "/pulls/" + p.Number + "/requested_reviewers", new Dictionary<string, object> { { "reviewers", new[] { me } } }); }
        catch (ApiException e)
        {
            if (e.Status != 422) throw;
            // GitHub may refuse to request your own review: being assignee also makes you its reviewer here (see Read).
            Api.Send("POST", pr + "/issues/" + p.Number + "/assignees", new Dictionary<string, object> { { "assignees", new[] { me } } });
        }
    }

    public override void Approve(Pr p)
    {
        Api.Send("POST", Rest + "/repos/" + Slug + "/pulls/" + p.Number + "/reviews", new Dictionary<string, object> { { "event", "APPROVE" } });
    }

    public override bool RequestChanges(Pr p)
    {
        Api.Send("POST", Rest + "/repos/" + Slug + "/pulls/" + p.Number + "/reviews", new Dictionary<string, object> {
            { "event", "REQUEST_CHANGES" }, { "body", Claude.ChangesText } }); // GitHub wants a text
        return true;
    }

    public override bool Ready(Pr p) // GraphQL only: REST has no call for it
    {
        string id = J.S(Query("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) { pullRequest(number: "
            + p.Number.ToString(CultureInfo.InvariantCulture) + ") { id } } }"), "repository.pullRequest.id");
        Query("mutation($id: ID!) { markPullRequestReadyForReview(input: { pullRequestId: $id }) { clientMutationId } }", id);
        return true;
    }
}

class GitLabRepo : Repo
{
    public GitLabRepo() { Kind = "gitlab"; }
    string Base { get { return "https://" + Host + "/api/v4/projects/" + Uri.EscapeDataString(Slug); } }

    public override string Me() { return J.S(Api.Get("https://" + Host + "/api/v4/user"), "username"); }

    public override List<Pr> Open(string me)
    {
        return J.L(Api.Get(Base + "/merge_requests?state=opened&per_page=100"), null).Select(m => Read(m, me)).ToList(); // shortcut: first 100 only
    }

    Pr Read(object m, string me)
    {
        Pr p = NewPr(J.I(m, "iid"));
        string mr = Base + "/merge_requests/" + p.Number;
        p.Title = J.S(m, "title");
        p.Url = J.S(m, "web_url");
        p.Draft = J.B(m, "draft");
        p.Created = J.T(m, "created_at");
        p.Updated = J.T(m, "updated_at");
        p.Source = J.S(m, "source_branch");
        p.Target = J.S(m, "target_branch");
        p.SameRepo = J.I(m, "source_project_id") == J.I(m, "target_project_id");
        p.Author = J.S(m, "author.username");
        p.AuthorName = J.S(m, "author.name");
        p.Avatar = J.S(m, "author.avatar_url");
        p.Conflicts = J.B(m, "has_conflicts");
        foreach (object u in J.L(m, "reviewers").Concat(J.L(m, "assignees"))) p.Saw(J.S(u, "username"), J.S(u, "name"), J.S(u, "avatar_url"));

        object approvals = Api.Get(mr + "/approvals"); // "approved" is also true with no approval when none is required
        var approvers = J.L(approvals, "approved_by").Select(a => J.At(a, "user")).ToList();
        p.Approved = approvers.Count > 0 && J.I(approvals, "approvals_left") == 0;
        p.MyApproved = approvers.Any(a => J.S(a, "username") == me);
        // approving reviews it, listed as reviewer or not
        foreach (object a in approvers) p.Saw(J.S(a, "username"), J.S(a, "name"), J.S(a, "avatar_url"), "approve");
        try
        {
            foreach (object r in J.L(Api.Get(mr + "/reviewers"), null))
                if (J.S(r, "state") == "requested_changes")
                {
                    p.Saw(J.S(r, "user.username"), J.S(r, "user.name"), J.S(r, "user.avatar_url"), "changes");
                    p.ChangesRequested = true;
                    p.MyChanges |= J.S(r, "user.username") == me;
                }
        }
        catch (ApiException e) { if (e.Status != 404) throw; } // older GitLab: no review states
        foreach (object d in J.L(Api.Get(mr + "/discussions?per_page=100"), null))
        {
            object[] notes = J.L(d, "notes").ToArray();
            if (notes.Any(n => J.B(n, "resolvable") && !J.B(n, "resolved")))
            {
                p.Unresolved++;
                p.Threads.Add(Comment.Of(J.S(notes[0], "author.name"), J.S(notes[0], "body"), p.Url + "#note_" + J.S(notes[0], "id")));
            }
            foreach (object n in notes)
            {
                string body = J.S(n, "body") ?? "";
                string kind = !J.B(n, "system") ? "comment" : body.StartsWith("approved") ? "approve" : body.StartsWith("requested changes") ? "changes" : null;
                if (kind != null) p.Events.Add(Event(J.S(n, "author.username"), J.S(n, "author.name"), kind, J.T(n, "created_at")));
            }
        }
        p.Place(me);
        if (p.Group() == null) return p; // not shown
        object one = Api.Get(mr + "?include_diverged_commits_count=true");
        p.Behind = J.Count(one, "diverged_commits_count");
        if (p.IsAuthor && p.Approved && !p.ChangesRequested) // CI and mergeability only matter for the author's approved MRs
        {
            string status = J.S(one, "head_pipeline.status");
            p.Ci = Ci(status != null, status == "failed" || status == "canceled", status != "success" && status != "skipped" && status != "manual");
            p.Conflicts = J.B(one, "has_conflicts");
            p.Mergeable = J.S(one, "detailed_merge_status") == "mergeable"; // covers CI, conflicts, threads and draft
        }
        return p;
    }

    public override string StateOf(int number)
    {
        string state = J.S(Api.Get(Base + "/merge_requests/" + number), "state");
        return state == "merged" ? "merged" : state == "closed" ? "declined" : "open";
    }

    public override string Merge(Pr p, List<Pr> dependents)
    {
        // The branch goes last, ourselves: GitLab retargets MRs only when it deletes the branch, and not in every version.
        Api.Send("PUT", Base + "/merge_requests/" + p.Number + "/merge", new Dictionary<string, object> { { "should_remove_source_branch", false } });
        var problems = new List<string>();
        foreach (Pr d in dependents)
            Step(problems, "retarget " + d.Ref(), () => Api.Send("PUT", Base + "/merge_requests/" + d.Number, new Dictionary<string, object> { { "target_branch", p.Target } }));
        if (p.SameRepo) // 404: the project deletes merged branches itself
            Step(problems, "delete " + p.Source, () => Api.Send("DELETE", Base + "/repository/branches/" + Uri.EscapeDataString(p.Source), null), 404);
        return Problems(problems);
    }

    public override void AddReviewer(Pr p)
    {
        int me = J.I(Api.Get("https://" + Host + "/api/v4/user"), "id");
        string mr = Base + "/merge_requests/" + p.Number;
        var ids = J.L(Api.Get(mr), "reviewers").Select(u => J.I(u, "id")).Where(id => id != me).ToList();
        ids.Add(me);
        Api.Send("PUT", mr, new Dictionary<string, object> { { "reviewer_ids", ids } });
    }

    // 401 when GitLab will not let this account approve (already approved, or a password is required): Claude tries, then says why.
    public override void Approve(Pr p) { Api.Send("POST", Base + "/merge_requests/" + p.Number + "/approve", null); }

    // GitLab's draft is its title's prefix. None found (an old WIP: one): Claude does it.
    public override bool Ready(Pr p)
    {
        string mr = Base + "/merge_requests/" + p.Number, title = J.S(Api.Get(mr), "title"), ready = Undraft(title);
        if (ready == title) return false;
        Api.Send("PUT", mr, new Dictionary<string, object> { { "title", ready } });
        return true;
    }

    public static string Undraft(string title) { return Regex.Replace(title ?? "", @"^\s*((\[draft\]|\(draft\)|draft:)\s*)+", "", RegexOptions.IgnoreCase); }
}

class BitbucketRepo : Repo
{
    public const int MaxBehind = 500; // counted 100 per call: this many or more
    public BitbucketRepo() { Kind = "bitbucket"; }
    string Base { get { return "https://api.bitbucket.org/2.0/repositories/" + Slug; } }

    public override string Me() { return J.S(Api.Get("https://api.bitbucket.org/2.0/user"), "uuid"); }

    IEnumerable<object> Pages(string url)
    {
        while (url != null)
        {
            object page = Api.Get(url);
            foreach (object v in J.L(page, "values")) yield return v;
            url = J.S(page, "next");
        }
    }

    public override List<Pr> Open(string me)
    {
        return Pages(Base + "/pullrequests?state=OPEN&pagelen=50&fields=%2Bvalues.participants,%2Bvalues.reviewers").Select(b => Read(b, me)).ToList();
    }

    Pr Read(object b, string me)
    {
        Pr p = NewPr(J.I(b, "id"));
        string pr = Base + "/pullrequests/" + p.Number;
        p.Title = J.S(b, "title");
        p.Url = J.S(b, "links.html.href");
        p.Draft = J.B(b, "draft");
        p.Created = J.T(b, "created_on");
        p.Updated = J.T(b, "updated_on");
        p.Source = J.S(b, "source.branch.name");
        p.Target = J.S(b, "destination.branch.name");
        p.SameRepo = J.S(b, "source.repository.full_name") == J.S(b, "destination.repository.full_name");
        p.Author = J.S(b, "author.uuid");
        p.AuthorName = J.S(b, "author.display_name");
        p.Avatar = J.S(b, "author.links.avatar.href");
        foreach (object r in J.L(b, "reviewers")) p.Saw(J.S(r, "uuid"), J.S(r, "display_name"), J.S(r, "links.avatar.href"));
        foreach (object x in J.L(b, "participants"))
        {
            string who = J.S(x, "user.uuid"), name = J.S(x, "user.display_name"), state = J.S(x, "state");
            // Approving or requesting changes reviews it too: Bitbucket lets anyone do so and lists them as PARTICIPANT only.
            if (J.S(x, "role") == "REVIEWER" || J.B(x, "approved") || state == "changes_requested")
                p.Saw(who, name, J.S(x, "user.links.avatar.href"), J.B(x, "approved") ? "approve" : state == "changes_requested" ? "changes" : null);
            DateTime at = J.T(x, "participated_on");
            if (J.B(x, "approved"))
            {
                p.Approved = true;
                p.MyApproved |= who == me;
                p.Events.Add(Event(who, name, "approve", at));
            }
            if (state == "changes_requested")
            {
                p.ChangesRequested = true;
                p.MyChanges |= who == me;
                p.Events.Add(Event(who, name, "changes", at));
            }
        }
        if (p.ChangesRequested) p.Approved = false;
        foreach (object c in Pages(pr + "/comments?pagelen=100"))
        {
            if (J.B(c, "deleted") || J.B(c, "pending")) continue; // pending: a draft comment not posted yet
            // Each top-level comment opens a thread Bitbucket can resolve, the general ones too, not only those on code.
            if (J.At(c, "parent") == null && J.At(c, "resolution") == null)
            {
                p.Unresolved++;
                p.Threads.Add(Comment.Of(J.S(c, "user.display_name"), J.S(c, "content.raw"), J.S(c, "links.html.href") ?? p.Url + "#comment-" + J.S(c, "id")));
            }
            p.Events.Add(Event(J.S(c, "user.uuid"), J.S(c, "user.display_name"), "comment", J.T(c, "created_on")));
        }
        p.Place(me);
        if (p.Group() != null)
            try
            {
                p.Behind = Pages(Base + "/commits?pagelen=100&fields=values.hash,next&include=" + Uri.EscapeDataString(p.Target ?? "") + "&exclude="
                    + J.S(b, "source.commit.hash")).Take(MaxBehind).Count();
            }
            catch (ApiException) { } // a fork's commit or a deleted branch: unknown
        // Conflicts matter on all the author's PRs (Ask Claude to resolve conflicts), CI only on the approved ones. The PR's conflicts
        // redirect to file-conflicts for its commits: one entry per conflicted file. (Diffstat lost its "merge conflict" status.)
        if (p.IsAuthor)
            try { p.Conflicts = Pages(pr + "/conflicts").Any(); }
            catch (ApiException e) { if (e.Status != 404) throw; } // 404: a commit Bitbucket cannot resolve (a fork's): unknown, none shown
        if (p.IsAuthor && p.Approved)
        {
            var states = Pages(Base + "/commit/" + J.S(b, "source.commit.hash") + "/statuses?pagelen=100").Select(s => J.S(s, "state")).ToList();
            p.Ci = Ci(states.Count > 0, states.Any(s => s == "FAILED" || s == "STOPPED"), states.Any(s => s == "INPROGRESS"));
            p.Mergeable = !p.Conflicts && (p.Ci == "success" || p.Ci == "none") && !p.Draft;
        }
        return p;
    }

    public override string StateOf(int number)
    {
        string state = J.S(Api.Get(Base + "/pullrequests/" + number), "state");
        return state == "MERGED" ? "merged" : state == "DECLINED" || state == "SUPERSEDED" ? "declined" : "open";
    }

    public override string Merge(Pr p, List<Pr> dependents)
    {
        // Bitbucket declines PRs whose target branch is deleted: retarget them before the branch goes.
        string location;
        object result = Api.Send("POST", Base + "/pullrequests/" + p.Number + "/merge",
            new Dictionary<string, object> { { "type", "pullrequest" }, { "close_source_branch", false } }, out location);
        string task = J.S(result, "task_status") == null ? null : location ?? J.S(result, "links.self.href"); // a long merge runs as a task
        for (int i = 0; task != null && i < 60; i++)
        {
            Thread.Sleep(2000);
            object status = Api.Get(task);
            string s = J.S(status, "task_status");
            if (s == "SUCCESS") break;
            if (s != "PENDING") throw new ApiException(409, J.S(status, "merge_result.error.message") ?? "Bitbucket could not merge it (" + s + ").");
        }
        var problems = new List<string>();
        foreach (Pr d in dependents)
            Step(problems, "retarget " + d.Ref(), () => Api.Send("PUT", Base + "/pullrequests/" + d.Number, new Dictionary<string, object> {
                { "title", d.Title }, { "destination", new Dictionary<string, object> { { "branch", new Dictionary<string, object> { { "name", p.Target } } } } } }));
        if (p.SameRepo) Step(problems, "delete " + p.Source, () => Api.Send("DELETE", Base + "/refs/branches/" + BranchPath(p.Source), null), 404);
        return Problems(problems);
    }

    public override void AddReviewer(Pr p)
    {
        string me = Me(), pr = Base + "/pullrequests/" + p.Number;
        object b = Api.Get(pr);
        var reviewers = J.L(b, "reviewers").Select(r => J.S(r, "uuid")).Where(u => u != me).Concat(new[] { me })
            .Select(u => (object)new Dictionary<string, object> { { "uuid", u } }).ToList();
        Api.Send("PUT", pr, new Dictionary<string, object> { { "title", J.S(b, "title") }, { "reviewers", reviewers } }); // Bitbucket wants the title
    }

    public override void Approve(Pr p) { Api.Send("POST", Base + "/pullrequests/" + p.Number + "/approve", null); }

    public override bool RequestChanges(Pr p) { Api.Send("POST", Base + "/pullrequests/" + p.Number + "/request-changes", null); return true; }

    public override bool Ready(Pr p)
    {
        string pr = Base + "/pullrequests/" + p.Number;
        Api.Send("PUT", pr, new Dictionary<string, object> { { "title", J.S(Api.Get(pr), "title") }, { "draft", false } }); // Bitbucket wants the title
        return true;
    }
}

// Logins: a token saved in settings for the host, git's saved login, the sign-in of GitHub CLI (gh) or GitLab CLI (glab).
static class Auth
{
    public static string Protect(string token)
    {
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    static string Unprotect(string token)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(token), null, DataProtectionScope.CurrentUser)); }
        catch (Exception) { return null; } // saved by another Windows user or corrupted
    }

    // Every login PR Watch can use for r, as (where it comes from, Authorization header), in this order: the token saved in
    // Settings, git's saved login (what git push uses: Git Credential Manager or another helper), the gh or glab sign-in.
    // Lazy: git and the CLIs only run when the logins before them were refused.
    public static IEnumerable<KeyValuePair<string, string>> Logins(Dictionary<string, HostAuth> hosts, Repo r)
    {
        HostAuth a;
        string email = null;
        if (hosts.TryGetValue(r.Host, out a))
        {
            email = a.Email;
            string token = a.Token == null ? null : Unprotect(a.Token);
            if (!string.IsNullOrEmpty(token)) // Bitbucket with an email: an Atlassian API token, which goes with the account email
                yield return Login("saved token", r.Kind == "bitbucket" && !string.IsNullOrEmpty(email) ? Basic(email, token) : "Bearer " + token);
        }
        string[] git = GitLogin(r.Host);
        if (git != null)
        {
            yield return Login(GitSource, "Bearer " + git[1]); // GitHub and GitLab tokens, Bitbucket OAuth
            if (r.Kind == "bitbucket") // also username + app password, or email + API token
            {
                if (!string.IsNullOrEmpty(git[0])) yield return Login(GitSource, Basic(git[0], git[1]));
                if (!string.IsNullOrEmpty(email)) yield return Login(GitSource, Basic(email, git[1]));
            }
        }
        string cli = CliName(r), cliToken = cli == null ? null : CliToken(r);
        if (cliToken != null) yield return Login(cli + " sign-in", "Bearer " + cliToken);
    }

    public const string GitSource = "git's saved login";
    static KeyValuePair<string, string> Login(string source, string header) { return new KeyValuePair<string, string>(source, header); }
    static string Basic(string user, string secret) { return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + secret)); }

    // Why a site refused a login, in words.
    public static string Why(ApiException e)
    {
        if (e.Status == 401) return "expired or revoked";
        if (e.Message.Contains("scope")) return "its scopes do not allow reading pull requests";
        return e.Message;
    }

    // Asks git for the username and password it would push to host with, without ever prompting. null: it has none.
    static string[] GitLogin(string host)
    {
        string exe = Cli.Find("git");
        if (exe == null) return null;
        string user = null, password = null;
        foreach (string line in Cli.Run(exe, "credential fill", 20, "protocol=https\nhost=" + host + "\n\n").Split('\n'))
        {
            if (line.StartsWith("username=")) user = line.Substring(9).Trim();
            if (line.StartsWith("password=")) password = line.Substring(9).Trim();
        }
        return string.IsNullOrEmpty(password) ? null : new[] { user, password };
    }

    public static string CliName(Repo r) { return r.Kind == "github" ? "gh" : r.Kind == "gitlab" ? "glab" : null; }

    static string CliToken(Repo r)
    {
        string exe = Cli.Find(CliName(r));
        if (exe == null) return null;
        if (r.Kind == "gitlab") Cli.Run(exe, "api --hostname " + r.Host + " user", 15); // glab renews its 2-hour OAuth token on use
        string token = Cli.Run(exe, (r.Kind == "github" ? "auth token --hostname " : "config get token --host ") + r.Host, 15);
        return token.Length > 0 && !token.Contains(" ") && !token.Contains("\n") ? token : null;
    }

    // Where to make a token for r, and what it needs.
    public static string TokenPage(Repo r)
    {
        if (r.Kind == "github") return "https://" + r.Host + "/settings/tokens/new?scopes=repo&description=PR%20Watch";
        if (r.Kind == "gitlab") return "https://" + r.Host + "/-/user_settings/personal_access_tokens?name=PR%20Watch&scopes=api";
        return "https://id.atlassian.com/manage-profile/security/api-tokens";
    }

    public static string TokenNeeds(Repo r)
    {
        // Personal tokens only: project, group, repository and workspace tokens act as a bot, so "mine" would mean nothing.
        if (r.Kind == "github") return "A personal access token (classic) with the repo scope.";
        if (r.Kind == "gitlab") return "A personal access token (not a project or group token) with the api scope.";
        return "An Atlassian API token (not a repository or workspace token) with five Bitbucket scopes, and the email of your Atlassian account.";
    }

    // How to make that token, step by step; "Open the token page" is the link next to it.
    public static string[] TokenSteps(Repo r)
    {
        if (r.Kind == "github") return new[] {
            "Click Open the token page: GitHub opens New personal access token (classic), with the note PR Watch and the repo scope already filled in.",
            "Expiration: your choice; GitHub emails you before it ends.",
            "Scopes: tick repo only. Its sub-boxes tick with it. Leave every other scope empty: PR Watch needs nothing else.",
            "Click Generate token at the bottom of the page, then copy the token (it starts with ghp_). GitHub shows it only once.",
            "If your organization uses single sign-on (SSO), click Configure SSO next to the token, then Authorize for that organization.",
            "Paste it below and click Save token." };
        if (r.Kind == "gitlab") return new[] {
            "Click Open the token page: GitLab opens Personal access tokens, with the name PR Watch and the api scope already filled in. If no form shows, click Add new token.",
            "Expiration date: up to a year from today (your GitLab may allow less).",
            "Scopes: tick api only. Leave every other scope empty: api covers reading and merging. read_api alone could read but not merge.",
            "Click the Create button at the bottom of the form, then copy the token (it starts with glpat-). GitLab shows it only once.",
            "Paste it below and click Save token." };
        return new[] {
            "Click Open the token page and sign in with the Atlassian account you use on Bitbucket.",
            "Click Create API token with scopes (not the plain Create API token). Name: PR Watch. Expiry: up to a year. Click Next.",
            "App: choose Bitbucket and click Next.",
            "Scopes: tick these five only, then click Next and Create token:\nread:user:bitbucket  (who you are)\nread:repository:bitbucket  (checks, conflicts)\nwrite:repository:bitbucket  (delete the branch after a merge)\nread:pullrequest:bitbucket  (pull requests, comments)\nwrite:pullrequest:bitbucket  (merge, retarget)",
            "Copy the token. Atlassian shows it only once.",
            "Below, enter the email you sign in to Atlassian with, paste the token, and click Save token." };
    }
}

static class Cli
{
    // name.exe on the PATH as the registry has it now, so a tool installed after PR Watch started is found too.
    public static string Find(string name)
    {
        string path = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) + ";"
            + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) + ";" + Environment.GetEnvironmentVariable("PATH");
        foreach (string dir in path.Split(';'))
        {
            if (dir.Trim().Length == 0) continue;
            try
            {
                string file = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"')), name + ".exe");
                if (File.Exists(file)) return file;
            }
            catch (ArgumentException) { } // a malformed PATH entry
        }
        return null;
    }

    // Hidden run that never prompts; its output, or "" when it fails or hangs. input: written to its standard input.
    public static string Run(string exe, string args, int seconds, string input = null)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input != null, StandardOutputEncoding = Encoding.UTF8
        };
        psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
        psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never"; // Git Credential Manager: no sign-in window
        try
        {
            using (Process p = Process.Start(psi))
            {
                Task<string> output = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync();
                if (input != null) using (var w = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false))) w.Write(input);
                if (!p.WaitForExit(seconds * 1000))
                {
                    try { p.Kill(); }
                    catch (Exception) { }
                    return "";
                }
                return p.ExitCode == 0 ? output.Result.Trim() : "";
            }
        }
        catch (Win32Exception) { return ""; }
    }

    // Runs in a console window the user sees and answers; waits for it. The window stays open if the command fails.
    public static void Visible(string exe, string args)
    {
        using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + exe + "\" " + args + " || pause\"") { UseShellExecute = false }))
            p.WaitForExit();
    }

    // Installs the site's CLI with winget if needed, then signs in with it.
    public static void SignIn(Repo r)
    {
        string name = Auth.CliName(r), exe = Find(name);
        if (exe == null)
        {
            Visible("winget", "install --id " + (r.Kind == "github" ? "GitHub.cli" : "GLab.GLab") + " -e --accept-source-agreements --accept-package-agreements");
            exe = Find(name);
            if (exe == null) return;
        }
        Visible(exe, "auth login " + (r.Kind == "github" ? "--web " : "") + "--hostname " + r.Host);
    }
}

// The fallback when the API cannot be used: a hidden Claude Code, through MCP connectors, else gh/glab, else Claude in Chrome.
static class Claude
{
    const string Tools = "mcp__claude_ai_gitlab mcp__claude_ai_GitLab mcp__gitlab mcp__github mcp__claude_ai_GitHub mcp__claude_ai_Atlassian_MCP "
        + "mcp__claude_ai_Atlassian mcp__atlassian mcp__bitbucket mcp__claude-in-chrome \"Bash(gh:*)\" \"Bash(glab:*)\"";
    public const string How = "Get it with, in this order of preference: an MCP tool for this site if one is available (GitLab, GitHub or "
        + "Atlassian/Bitbucket connector); else the gh or glab command line; else Claude in Chrome on the site's web pages.";

    static string Ask(string prompt, int minutes)
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c claude -p --no-session-persistence --model sonnet --chrome --allowedTools " + Tools)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = App.Home,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        Directory.CreateDirectory(App.Home);
        using (Process p = Process.Start(psi))
        {
            Task<string> output = p.StandardOutput.ReadToEndAsync(), errors = p.StandardError.ReadToEndAsync();
            using (var input = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false))) input.Write(prompt);
            if (!p.WaitForExit(minutes * 60 * 1000))
            {
                using (Process kill = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + p.Id) { CreateNoWindow = true, UseShellExecute = false }))
                    kill.WaitForExit(10000);
                throw new TimeoutException("Claude did not answer within " + minutes + " minutes.");
            }
            if (p.ExitCode != 0)
            {
                string error = errors.Result.Trim().Split('\n').Last().Trim();
                throw new InvalidOperationException("claude failed" + (error.Length > 0 ? ": " + error : ". Is Claude Code installed and signed in?"));
            }
            return output.Result;
        }
    }

    // Started from inside a Claude session, PR Watch inherits its private variables, which would change every Claude it starts:
    // dropped at start, so no child process gets them.
    public static void Clean()
    {
        foreach (string name in Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList())
            if (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)
                && Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) == null
                && Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine) == null)
                Environment.SetEnvironmentVariable(name, null);
    }

    static object Json(string reply)
    {
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b < a) throw new InvalidOperationException("Claude did not answer in JSON: " + (reply.Length > 200 ? reply.Substring(0, 200) + "…" : reply));
        return J.Parse(reply.Substring(a, b - a + 1));
    }

    public static List<Pr> Poll(Repo r, List<Pr> before, Dictionary<int, string> closed)
    {
        string prompt = "You are the background reader of PR Watch. Repository: " + r.Url + " (" + r.Site + "). Read only: never comment, approve, "
            + "merge or change anything.\n" + How + "\n\nReport the signed-in account (its login or username) as \"me\", then every OPEN pull/merge "
            + "request with: number, title, url, source and target branch, author (login), createdAt and updatedAt (ISO 8601), draft, reviewers "
            + "(logins of requested reviewers, assignees other than the author, and anyone who reviewed), approved (approved enough to merge), "
            + "changesRequested (a reviewer currently requests changes), myApproved and myChangesRequested (the same, by me), ci (success, "
            + "pending, failed or none, for the latest commit), conflicts, behind (how many commits the target branch has that the source branch does not, -1 if you cannot tell), unresolved (open review threads), threads (for each open review thread: "
            + "who opened it, text (its first comment, at most 300 characters) and url (the link straight to that comment)), and events: every comment, approval "
            + "and change request, with who (login), kind (comment, approve or changes) and at (ISO 8601).\n"
            + (before.Count == 0 ? "" : "These were open last time: " + string.Join(", ", before.Select(p => p.Number)) + ". For each one not open "
            + "anymore, report its state: merged or declined.\n")
            + "\nAnswer with this JSON only, nothing else:\n{\"me\":\"login\",\"prs\":[{\"number\":1,\"title\":\"\",\"url\":\"\",\"source\":\"\",\"target\":\"\","
            + "\"author\":\"\",\"createdAt\":\"\",\"updatedAt\":\"\",\"draft\":false,\"reviewers\":[],\"approved\":false,\"changesRequested\":false,"
            + "\"myApproved\":false,\"myChangesRequested\":false,\"ci\":\"none\",\"conflicts\":false,\"behind\":0,\"unresolved\":0,\"threads\":[{\"who\":\"\",\"text\":\"\",\"url\":\"\"}],\"events\":[{\"who\":\"\",\"kind\":\"comment\","
            + "\"at\":\"\"}]}],\"closed\":[{\"number\":1,\"state\":\"merged\"}]}";
        object o = Json(Ask(prompt, 15));
        string me = J.S(o, "me");
        var list = new List<Pr>();
        foreach (object x in J.L(o, "prs"))
        {
            Pr p = r.NewPr(J.I(x, "number"));
            p.Title = J.S(x, "title");
            p.Url = J.S(x, "url") ?? r.Url;
            p.Source = J.S(x, "source");
            p.Target = J.S(x, "target");
            p.Author = p.AuthorName = J.S(x, "author");
            p.Created = J.T(x, "createdAt");
            p.Updated = J.T(x, "updatedAt");
            p.Draft = J.B(x, "draft");
            p.ChangesRequested = J.B(x, "changesRequested");
            p.Approved = J.B(x, "approved") && !p.ChangesRequested;
            p.MyApproved = J.B(x, "myApproved");
            p.MyChanges = J.B(x, "myChangesRequested");
            p.Ci = J.S(x, "ci") ?? "none";
            p.Conflicts = J.B(x, "conflicts");
            p.Behind = J.Count(x, "behind");
            p.Unresolved = J.I(x, "unresolved");
            foreach (object t in J.L(x, "threads")) p.Threads.Add(Comment.Of(J.S(t, "who"), J.S(t, "text"), J.S(t, "url")));
            p.Mergeable = !p.Conflicts && (p.Ci == "success" || p.Ci == "none") && !p.Draft;
            foreach (object e in J.L(x, "events")) p.Events.Add(new Ev { Who = J.S(e, "who"), Name = J.S(e, "who"), Kind = J.S(e, "kind"), At = J.T(e, "at") });
            foreach (object v in J.L(x, "reviewers")) p.Saw(v as string, null, null);
            p.Place(me);
            list.Add(p);
        }
        foreach (object c in J.L(o, "closed")) closed[J.I(c, "number")] = J.S(c, "state");
        return list;
    }

    public static void Merge(Repo r, Pr p, List<Pr> dependents)
    {
        string prompt = "Merge pull/merge request " + p.Ref() + " of " + r.Url + " (" + r.Site + "): " + p.Url + ", branch " + p.Source + " into "
            + p.Target + ". It is approved and its checks pass.\n" + How + "\nSteps:\n1. Merge it with the repository's default merge method, "
            + "without deleting its branch yet.\n2. "
            + (dependents.Count == 0 ? "Find the open pull requests whose target branch is " + p.Source + " and change their target to " + p.Target
                : "Open pull requests " + string.Join(", ", dependents.Select(d => d.Ref())) + " target " + p.Source + ": change their target to " + p.Target)
            + ", unless the site already did.\n3. " + (p.SameRepo ? "Delete branch " + p.Source + "." : "Keep branch " + p.Source + ": it lives in a fork.")
            + "\nChange nothing else. Answer with this JSON only, nothing else: {\"ok\":true,\"message\":\"what you did, or what failed\"}";
        object o = Json(Ask(prompt, 10));
        if (!J.B(o, "ok")) throw new InvalidOperationException(J.S(o, "message") ?? "Claude could not merge it.");
    }

    public static void Assign(Repo r, Pr p)
    {
        string prompt = "Add the signed-in account as a reviewer of pull/merge request " + p.Ref() + " of " + r.Url + " (" + r.Site + "): " + p.Url
            + ". Keep its other reviewers. If the site does not let you request your own review, assign it to yourself instead.\n" + How
            + "\nChange nothing else. Answer with this JSON only, nothing else: {\"ok\":true,\"message\":\"what you did, or what failed\"}";
        object o = Json(Ask(prompt, 10));
        if (!J.B(o, "ok")) throw new InvalidOperationException(J.S(o, "message") ?? "Claude could not add you as a reviewer.");
    }

    public static void Ready(Repo r, Pr p)
    {
        string prompt = "Mark pull/merge request " + p.Ref() + " of " + r.Url + " (" + r.Site + ") ready for review, so it is no longer a draft: " + p.Url
            + ".\n" + How + "\nChange nothing else. Answer with this JSON only, nothing else: {\"ok\":true,\"message\":\"what you did, or what failed\"}";
        object o = Json(Ask(prompt, 10));
        if (!J.B(o, "ok")) throw new InvalidOperationException(J.S(o, "message") ?? "Claude could not mark it ready for review.");
    }

    public const string ChangesText = "Changes requested: see my review comments.";

    public static void RequestChanges(Repo r, Pr p)
    {
        string prompt = "Request changes on pull/merge request " + p.Ref() + " of " + r.Url + " (" + r.Site + ") as the signed-in account: " + p.Url
            + ", so it shows changes requested. If the site wants a text, use: " + ChangesText + "\n" + How
            + "\nChange nothing else: no other comment, no approval. Answer with this JSON only, nothing else: {\"ok\":true,\"message\":\"what you did, or what failed\"}";
        object o = Json(Ask(prompt, 10));
        if (!J.B(o, "ok")) throw new InvalidOperationException(J.S(o, "message") ?? "Claude could not request changes.");
    }

    public static void Approve(Repo r, Pr p)
    {
        string prompt = "Approve pull/merge request " + p.Ref() + " of " + r.Url + " (" + r.Site + ") as the signed-in account: " + p.Url + ".\n" + How
            + "\nChange nothing else: no comment, no other review. Answer with this JSON only, nothing else: {\"ok\":true,\"message\":\"what you did, or what failed\"}";
        object o = Json(Ask(prompt, 10));
        if (!J.B(o, "ok")) throw new InvalidOperationException(J.S(o, "message") ?? "Claude could not approve it.");
    }
}

class PollResult
{
    public Watch Watch;
    public List<Pr> Open; // null: nothing could be read
    public Dictionary<int, string> Closed = new Dictionary<int, string>(); // PRs open last time and not anymore: merged, declined
    public string Note; // why it failed
    public bool NeedsAccess;
}

static class Poller
{
    // Reads one watched repository. before: its PRs that were shown last time, to learn how the missing ones ended.
    public static PollResult Fetch(Dictionary<string, HostAuth> hosts, Watch w, List<Pr> before)
    {
        var result = new PollResult { Watch = w };
        Repo r = null;
        string source = null;
        try
        {
            r = Repo.Parse(w.Url);
            if (w.Mode == "claude")
            {
                result.Open = Claude.Poll(r, before, result.Closed);
                return result;
            }
            string me = null;
            var refused = new List<string>(); // one reason per source
            foreach (var login in Auth.Logins(hosts, r))
            {
                r.Api = new Api(login.Value);
                try
                {
                    me = r.Me();
                    source = login.Key;
                    break;
                }
                catch (ApiException e)
                {
                    if (!e.NeedsAccess) throw;
                    if (!refused.Any(x => x.StartsWith(login.Key + ":"))) refused.Add(login.Key + ": " + Auth.Why(e));
                }
            }
            if (source == null)
            {
                result.NeedsAccess = true;
                string cli = Auth.CliName(r);
                result.Note = refused.Count > 0 ? r.Site + " refused every login PR Watch found (" + string.Join("; ", refused) + ")"
                    : "no login for " + r.Host + ": none saved in PR Watch, none in git" + (cli == null ? "" : ", none from " + cli);
                return result;
            }
            List<Pr> open = r.Open(me);
            foreach (Pr p in before)
                if (!open.Any(o => o.Number == p.Number))
                    try { result.Closed[p.Number] = r.StateOf(p.Number); }
                    catch (ApiException) { } // asked again next time
            result.Open = open;
        }
        catch (ApiException e)
        {
            result.NeedsAccess = e.NeedsAccess;
            result.Note = e.Status == 404 ? r.Site + " says it does not exist, or the " + source + " cannot see it"
                : e.NeedsAccess ? r.Site + " refused the " + source + ": " + e.Message : e.Message;
        }
        catch (Exception e) { result.Note = e.Message; }
        return result;
    }
}

static class Merger
{
    // Merges through the API; when its token may not, Claude does it. Returns what to tell the user.
    public static string Run(Dictionary<string, HostAuth> hosts, Watch w, Pr p, List<Pr> dependents)
    {
        return Act(hosts, w, p, r => r.Merge(p, dependents) ?? "Merged " + p.Repo + " " + p.Ref() + " into " + p.Target + ".",
            r => { Claude.Merge(r, p, dependents); return "Claude merged " + p.Repo + " " + p.Ref() + " into " + p.Target + "."; });
    }

    public static string Assign(Dictionary<string, HostAuth> hosts, Watch w, Pr p)
    {
        return Act(hosts, w, p, r => { r.AddReviewer(p); return "You now review " + p.Repo + " " + p.Ref() + "."; },
            r => { Claude.Assign(r, p); return "Claude made you a reviewer of " + p.Repo + " " + p.Ref() + "."; });
    }

    public static string Ready(Dictionary<string, HostAuth> hosts, Watch w, Pr p)
    {
        return Act(hosts, w, p, r => r.Ready(p) ? p.Repo + " " + p.Ref() + " is ready for review." : null,
            r => { Claude.Ready(r, p); return "Claude marked " + p.Repo + " " + p.Ref() + " ready for review."; });
    }

    public static string Approve(Dictionary<string, HostAuth> hosts, Watch w, Pr p)
    {
        return Act(hosts, w, p, r => { r.Approve(p); return "You approved " + p.Repo + " " + p.Ref() + "."; },
            r => { Claude.Approve(r, p); return "Claude approved " + p.Repo + " " + p.Ref() + " for you."; });
    }

    public static string RequestChanges(Dictionary<string, HostAuth> hosts, Watch w, Pr p)
    {
        return Act(hosts, w, p, r => r.RequestChanges(p) ? "You requested changes on " + p.Repo + " " + p.Ref() + "." : null,
            r => { Claude.RequestChanges(r, p); return "Claude requested changes on " + p.Repo + " " + p.Ref() + " for you."; });
    }

    // api returns what to tell the user, or null when the site has no API call for it: Claude does it.
    static string Act(Dictionary<string, HostAuth> hosts, Watch w, Pr p, Func<Repo, string> api, Func<Repo, string> claude)
    {
        Repo r = Repo.Parse(p.Watch);
        if (w == null || w.Mode != "claude")
        {
            foreach (var login in Auth.Logins(hosts, r))
            {
                r.Api = new Api(login.Value);
                try
                {
                    string done = api(r);
                    if (done != null) return done;
                    break;
                }
                catch (ApiException e) { if (!e.NeedsAccess) throw; } // refused, nothing changed: next login, then Claude
            }
        }
        return claude(r);
    }
}

class Synced
{
    public List<Pr> Done = new List<Pr>(), UpToDate = new List<Pr>(), Claude = new List<Pr>(); // Claude: left for it, in order
    public List<string> Problems = new List<string>();
}

// Sync to target branch: merges a pull request's target branch into its own.
static class Syncer
{
    // Which of prs to sync, in order: in a waterfall (one targets another's branch) the root first, up to the tip. Not those with
    // conflicts, nor those up to date unless the branch they target is about to change.
    public static List<Pr> Plan(List<Pr> prs)
    {
        var seen = new HashSet<Pr>(); // also ends a loop: two pull requests between the same two branches
        var plan = new List<Pr>();
        Action<Pr> visit = null;
        visit = p =>
        {
            if (!seen.Add(p)) return;
            List<Pr> below = prs.Where(o => Below(o, p)).ToList();
            foreach (Pr o in below) visit(o);
            if (!p.Conflicts && (p.Behind != 0 || below.Any(plan.Contains))) plan.Add(p);
        };
        foreach (Pr p in prs) visit(p);
        return plan;
    }

    // p targets o's branch.
    static bool Below(Pr o, Pr p) { return o != p && o.SameRepo && o.Watch == p.Watch && o.Source == p.Target; }

    // Through the API where it can; the rest is left for Claude, with whatever sits on top of it.
    public static Synced Run(Dictionary<string, HostAuth> hosts, List<Watch> watches, List<Pr> plan)
    {
        var result = new Synced();
        foreach (Pr p in plan)
        {
            Repo r = Repo.Parse(p.Watch);
            bool handled = false;
            if (r.CanSync && !watches.Any(w => w.Url == p.Watch && w.Mode == "claude") && !result.Claude.Any(o => Below(o, p)))
                foreach (var login in Auth.Logins(hosts, r))
                {
                    r.Api = new Api(login.Value);
                    try { (r.Sync(p) ? result.Done : result.UpToDate).Add(p); }
                    catch (ApiException e)
                    {
                        if (e.NeedsAccess) continue; // refused, nothing changed: next login, then Claude
                        result.Problems.Add(p.Repo + " " + p.Ref() + ": " + e.Message);
                    }
                    handled = true;
                    break;
                }
            if (!handled) result.Claude.Add(p);
        }
        return result;
    }
}

// "Ask Claude to review", "to fix the comments", "to resolve conflicts", "to request changes", and the move of a merged pull request's
// ticket: an interactive Claude Code session the user watches. In the
// repository's clone when Claude Launcher has one as a project (opened in that project's Windows Terminal window when Claude Launcher
// runs), else in a console window of its own.
class Review
{
    public string Session, Where; // Session: the Claude Code session id PR Watch gave it
    public DateTime Started;
    public bool Worked; // seen busy: idle after that means its review is done
    public string Job = "review"; // review, fix (the comments), conflicts (resolve them), changes (request them), approve, sync,
        // or approved, requested or merged: done by PR Watch, the session only moves its ticket
    [ScriptIgnore] public int Pid, Misses;
    [ScriptIgnore] public string Status; // busy, waiting or idle, as Claude Code reports it; null when not found
}

static class Reviewer
{
    public static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };
    static readonly string LauncherScripts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeLauncher", "scripts");
    static readonly string Sessions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
    static readonly string[] ReadOnly = { "Bash(git fetch:*)", "Bash(git diff:*)", "Bash(git log:*)", "Bash(git show:*)", "Bash(git merge-base:*)",
        "Bash(git rev-parse:*)", "Bash(gh pr view:*)", "Bash(gh pr diff:*)", "Bash(gh pr checks:*)", "Bash(glab mr view:*)", "Bash(glab mr diff:*)" };

    // job: as Review.Job. board: the repository's board, or null.
    public static Review Start(Pr p, string job, string effort, string notes, bool inLauncher, string board)
    {
        Repo r = Repo.Parse(p.Watch);
        string project, folder = Clone(r, out project);
        return Launch((job == "fix" ? "Fix " : job == "conflicts" ? "Conflicts " : job == "changes" ? "Changes " : job == "approve" ? "Approve " : Moves(job) ? "Ticket "
            : "Review ") + p.Repo + " " + p.Ref(), job, effort, inLauncher, project, folder, new string[0], FirstMessage(r, p, job, notes, folder != null, board));
    }

    // One session that syncs all of prs, in their order, whatever their repositories.
    public static Review StartSync(List<Pr> prs, string effort, bool inLauncher)
    {
        var clones = new Dictionary<string, string>(); // per watched URL
        string project = null, folder = null;
        foreach (string url in prs.Select(p => p.Watch).Distinct())
        {
            string name, clone = Clone(Repo.Parse(url), out name);
            if (clone == null) continue;
            clones[url] = clone;
            if (folder == null) { folder = clone; project = name; }
        }
        return Launch("Sync " + (prs.Count == 1 ? prs[0].Repo + " " + prs[0].Ref() : prs.Count + " pull requests"), "sync", effort, inLauncher, project, folder,
            clones.Values.Where(c => c != folder).Distinct().ToArray(), SyncPrompt(prs, clones));
    }

    // folder: where it starts, a clone (project: its Claude Launcher project), or null. others: more folders it may work in.
    static Review Launch(string title, string job, string effort, bool inLauncher, string project, string folder, string[] others, string message)
    {
        string id = Guid.NewGuid().ToString(), dir = Path.Combine(App.Home, "reviews");
        Directory.CreateDirectory(dir);
        foreach (string old in Directory.GetFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)))
            try { File.Delete(old); }
            catch (IOException) { }
        // --effort and --settings only apply to this session.
        string settings = Path.Combine(dir, id + ".json");
        File.WriteAllText(settings, J.Write(new Dictionary<string, object> { { "permissions", new Dictionary<string, object> { { "allow", ReadOnly } } } }));
        // claude.exe itself: through cmd (npm's claude.cmd) the prompt could not hold line breaks.
        string exe = Cli.Find("claude") ?? Cli.Find(@"node_modules\@anthropic-ai\claude-code\bin\claude");
        if (exe == null) throw new InvalidOperationException("Claude Code is not installed: claude.exe is not on the PATH.");
        string name = Regex.Replace(title, "[^\\w .#!-]", "");
        var args = new List<string>();
        foreach (string other in others) args.AddRange(new[] { "--add-dir", other });
        args.AddRange(new[] { "--effort", Efforts.Contains(effort) ? effort : "high", "--session-id", id, "-n", name, "--settings", settings, message });
        var review = new Review { Session = id, Started = DateTime.UtcNow, Job = job };
        bool launcher = inLauncher && folder != null && Process.GetProcessesByName("ClaudeLauncher").Length > 0;
        if (launcher)
            try
            {
                // As Claude Launcher opens its projects: a tab in the folder's own window, so its Sessions tab lists this one too.
                var wt = new ProcessStartInfo("wt.exe", "-w " + WindowFor(folder) + " new-tab --title \"" + project + "\" -d \""
                    + (folder.EndsWith("\\") ? folder + "." : folder) + "\" " + WtArg(exe) + " " + string.Join(" ", args.Select(WtArg))) { UseShellExecute = false };
                wt.EnvironmentVariables["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1"; // Claude Launcher names its tabs
                using (Process.Start(wt)) { }
                review.Where = "in Claude Launcher's " + project + " window";
                return review;
            }
            catch (Win32Exception) { } // no Windows Terminal: a console window
        // Through the shell: a new console of its own (in the default terminal, Windows Terminal or the classic console window).
        using (Process.Start(new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote))) { UseShellExecute = true, WorkingDirectory = folder ?? App.Home })) { }
        review.Where = folder != null ? "in " + folder : "in a new window";
        return review;
    }

    // The session's first message for job, then what to do with the pull request's ticket when the repository has a board.
    public static string FirstMessage(Repo r, Pr p, string job, string notes, bool clone, string board)
    {
        return (job == "fix" ? FixPrompt(r, p, clone) : job == "conflicts" ? ConflictsPrompt(r, p, clone) : job == "changes" ? ChangesPrompt(r, p)
            : job == "approve" ? ApprovePrompt(r, p) : Moves(job) ? MovedPrompt(r, p, job) : Prompt(r, p, notes, clone)) + Ticket(p, job, board);
    }

    // A job PR Watch did itself, after which the session only moves the ticket.
    public static bool Moves(string job) { return job == "approved" || job == "requested" || job == "merged"; }

    // The session's first message, as the user would type it: the pull request, how to review it, and the focus set in Settings.
    public static string Prompt(Repo r, Pr p, string notes, bool clone)
    {
        string fetch = r.Kind == "github" ? "pull/" + p.Number + "/head" : r.Kind == "gitlab" ? "merge-requests/" + p.Number + "/head" : p.Source;
        return "Review this pull request: " + p.Url + "\n"
            + r.Site + " " + p.Repo + " " + p.Ref() + " \"" + p.Title + "\" by " + (p.AuthorName ?? p.Author) + ", " + p.Source + " into " + p.Target + ".\n\n"
            + "Be thorough in your investigation: read its description, its discussion and its whole diff, and the code around each change, before you judge it.\n"
            + (clone ? "This folder is a clone of the repository. Fetch " + fetch + " from its remote for " + r.Host + "/" + r.Slug + " and read the changes "
                + "against " + p.Target + " with git diff, git log and git show. Do not check out, commit or change anything in this folder.\n"
                + "Read the description and discussion on " + r.Site + ". "
                : "Read it on " + r.Site + ". ") + Claude.How + "\n\n"
            + "Look for bugs and unhandled edge cases, security problems, performance, error handling, missing or weak tests, and unclear code.\n"
            + "Report your findings, the most serious first, each with its file and line, why it matters and a suggested fix. Then say what is done well, "
            + "and give a verdict: ready to merge, or what must change first.\n"
            + "Do not post comments, approve, request changes or push anything unless I ask you to."
            + (string.IsNullOrWhiteSpace(notes) ? "" : "\n\nWhat I want you to focus on:\n" + notes.Trim());
    }

    // The first message of a session that works through the comments on the user's own pull request, in their clone.
    public static string FixPrompt(Repo r, Pr p, bool clone)
    {
        return "Work through the review comments on my pull request: " + p.Url + "\n" + About(r, p)
            + "Read its discussion and every review comment and thread on " + r.Site + ", resolved ones included only to know what was already "
            + "settled. " + Claude.How + "\n" + Checkout(r, p, clone)
            + "\nFor each comment that is still open, investigate before you act: read the code it is about and what calls it, and decide whether "
            + "it is right. Fix what needs fixing, in the style of the code around it, and nothing else. When a comment is wrong, unclear or "
            + "needs a decision from me, do not change the code: tell me why.\n"
            + "Build and run the tests when the project has them.\n"
            + "Then report each comment: what you changed, with file and line, or why you left it.\n"
            + "Do not commit, push, reply to or resolve comments until I ask you to.";
    }

    // The first message of a session that resolves the conflicts between the user's own pull request and its target branch.
    public static string ConflictsPrompt(Repo r, Pr p, bool clone)
    {
        return "Resolve conflicts blocking PR " + p.Url + "\n" + About(r, p) + Checkout(r, p, clone)
            + "\nMerge " + p.Target + " into it; if the repository's history shows its pull requests are rebased instead, ask me which I want "
            + "first. For each conflict, read both sides and the commits that made them (git log on each branch) to understand what each "
            + "change meant, and keep both. Take one side only when the other is obsolete, and tell me so.\n"
            + "Build and run the tests when the project has them.\n"
            + "Then report each conflicted file: how you resolved it and why.\n"
            + "Conclude the merge with a commit, but do not push until I ask you to.";
    }

    // The first message of the one session that syncs prs, already in order. clones: the user's clone per watched URL, when known.
    public static string SyncPrompt(List<Pr> prs, Dictionary<string, string> clones)
    {
        var list = new StringBuilder();
        foreach (var repo in prs.GroupBy(p => p.Watch)) // keeps the order inside each repository
        {
            Repo r = Repo.Parse(repo.Key);
            string clone;
            list.Append("\n" + r.Site + " " + r.Host + "/" + r.Slug + (clones.TryGetValue(repo.Key, out clone) ? ", my clone is " + clone : ", no clone that I know of") + ":\n");
            int n = 0;
            foreach (Pr p in repo) list.Append(++n + ". " + p.Url + " : " + p.Source + (p.SameRepo ? "" : " (in a fork)") + " into " + p.Target + "\n");
        }
        return "Sync my pull requests below with their target branch: merge the target branch into the pull request's branch, and push it. You have my go to "
            + "push these branches.\n" + list
            + "\nKeep this order in each repository. When a pull request targets another one's branch (a waterfall), that one comes first, so changes "
            + "travel from the root up to the tip: fetch again before each pull request, to merge what you just pushed.\n\n"
            + "Do not touch my working folders: in each clone, use a temporary git worktree with a detached HEAD, and remove it at the end. Without a "
            + "clone, make one in a temporary folder. For each pull request, fetch both branches from the repository's remote, check out the remote commit of "
            + "its branch, merge the remote commit of its target, and push the result to its branch. Never rebase or force push.\n"
            + "When a merge has conflicts, abort it, push nothing for that pull request and go on with the next one. Leave one that is already up to date.\n"
            + "Change nothing else: no comment, no approval, no other branch.\n"
            + "At the end, report each pull request: synced, already up to date, or skipped and why. Tell me which of my local branches are now behind.";
    }

    // The first message of a session that requests changes on someone else's pull request, from the user's review comments.
    public static string ChangesPrompt(Repo r, Pr p)
    {
        return "Request changes on this pull request: " + p.Url + "\n" + About(r, p)
            + "Read its discussion and my review comments on " + r.Site + ". " + Claude.How + "\n"
            + "Then submit a review from me that requests changes, so the pull request shows changes requested. Its text sums up what must "
            + "change, from my comments that are still open; if I left none, ask me what to ask for. Show me the text and wait for my go before "
            + "you submit it.\nChange nothing else: no code, no other comment, no approval.";
    }

    // The first message of a session that approves someone else's pull request once the user's comments were addressed.
    public static string ApprovePrompt(Repo r, Pr p)
    {
        return "Approve this pull request: " + p.Url + "\n" + About(r, p)
            + "Read its discussion and my review comments on " + r.Site + ". " + Claude.How + "\n"
            + "First check that each comment I left was addressed, by a change or a reply; tell me which were not and ask me whether to approve "
            + "anyway. Then submit a review from me that approves it, with a short text: what was checked or fixed, in a sentence or two. Show me "
            + "the text and wait for my go before you submit it.\nChange nothing else: no code, no other comment, no request for changes.";
    }

    // After a merge, an approval or a change request PR Watch made, a session that only moves the pull request's ticket (Ticket says how).
    public static string MovedPrompt(Repo r, Pr p, string job)
    {
        return "Move the ticket of pull request " + p.Url + ", " + (job == "requested" ? "changes requested" : job) + " just now.\n" + About(r, p)
            + "Change nothing in the repository or on the pull request. Then tell me which ticket you moved, from which column to which.";
    }

    // What the session does with the pull request's ticket on the repository's board; nothing without a board. Claude moves it, not PR
    // Watch: a board may have no API Claude can reach but the browser, and its workflow its own transitions and rules.
    static string Ticket(Pr p, string job, string board)
    {
        if (string.IsNullOrWhiteSpace(board)) return "";
        string move = job == "review" ? "Leave it where it is while you review. If I then ask you to approve the pull request, move it on to the "
                + "column that follows review (Ready to merge or Testing, for example); if I ask you to request changes, back to the column for work "
                + "in progress."
            : job == "fix" ? "Leave it where it is while you work. When I ask you to push the fixes, move it back to the column for review."
            : job == "conflicts" ? "Resolving conflicts does not change its stage: leave it where it is."
            : job == "changes" || job == "requested" ? "Once the changes are requested, move it back from review to the column for work in progress."
            : job == "approve" || job == "approved" ? "Once it is approved, move it on to the column that follows review (Ready to merge or Testing, for example)."
            : "It was merged: move it on to the column that follows the merge (from review to Testing, for example).";
        return "\n\nThis repository's tickets are on this board: " + board.Trim() + "\nFind this pull request's ticket there: its key is usually in "
            + "the branch name (" + p.Source + "), the title or the description. " + move + "\nBefore you move it, learn how the board works: its "
            + "columns, the transitions its workflow allows from the ticket's status, and its rules (fields to fill, who may move what). Use its MCP "
            + "connector or API if you have one, else the board in Claude in Chrome. Move it through a transition the workflow offers, not by "
            + "editing its status, and leave it if it already is in the right column. If you cannot find the ticket or tell which column is right, "
            + "ask me instead of guessing.";
    }

    // The pull request in one line, for the first message.
    static string About(Repo r, Pr p)
    {
        return r.Site + " " + p.Repo + " " + p.Ref() + " \"" + p.Title + "\", " + p.Source + " into " + p.Target + ".\n\n";
    }

    // Getting the pull request's branch into the user's clone without losing their work, or finding a clone first.
    static string Checkout(Repo r, Pr p, bool clone)
    {
        return clone ? "This folder is my clone of the repository. Run git status first: if it has uncommitted changes, stop and ask me what to "
            + "do with them. Then fetch branches " + p.Source + " and " + p.Target + " from its remote for " + r.Host + "/" + r.Slug + " and check "
            + "out " + p.Source + " (gh pr checkout or glab mr checkout also do it, a fork's branch included).\n"
            : "This folder is not a clone of the repository: ask me where mine is, or whether to clone it, before you change anything.\n";
    }

    // One argument as Windows programs split their command line: backslashes before a quote are doubled.
    public static string Quote(string s)
    {
        var o = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in s)
        {
            if (c == '\\') { slashes++; continue; }
            o.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return o.Append('\\', slashes * 2).Append('"').ToString();
    }

    // For a tab's command line on wt's: wt splits its own, puts back bare quotes around arguments with spaces without escaping
    // anything, and ends a command at ; (\; is a plain one). So each argument is escaped once more.
    public static string WtArg(string s)
    {
        string q = Quote(s);
        return Quote(q.Substring(1, q.Length - 2)).Replace(";", "\\;");
    }

    // A Claude Launcher project (one script per project, its folder in wt's -d "…") whose folder has the repository as a git remote.
    static string Clone(Repo r, out string project)
    {
        project = null;
        string want = (r.Host + "/" + r.Slug).ToLowerInvariant();
        if (!Directory.Exists(LauncherScripts)) return null;
        foreach (string script in Directory.GetFiles(LauncherScripts).OrderBy(f => f))
        {
            if (!new[] { ".cmd", ".bat", ".ps1" }.Contains(Path.GetExtension(script).ToLowerInvariant())) continue;
            Match m = Regex.Match(File.ReadAllText(script), "-d \"([^\"]+)\"");
            if (!m.Success) continue;
            string folder = m.Groups[1].Value.Replace("%%", "%").TrimEnd('.');
            if (!Directory.Exists(folder)) continue;
            if (Cli.Run("git", "-C \"" + folder.TrimEnd('\\') + "\" remote -v", 10).Split('\n').Any(line => Remote(line) == want))
            {
                project = Path.GetFileNameWithoutExtension(script);
                return folder;
            }
        }
        return null;
    }

    // A "git remote -v" line as host/path: "origin  git@gitlab.com:group/project.git (fetch)" is gitlab.com/group/project.
    public static string Remote(string line)
    {
        string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        string u = parts[1].Trim().ToLowerInvariant().TrimEnd('/');
        if (u.EndsWith(".git")) u = u.Substring(0, u.Length - 4);
        u = Regex.Replace(u, "^[a-z+]+://", ""); // https://, ssh://
        u = Regex.Replace(u, "^[^@/]*@", ""); // user@ or user:token@
        u = Regex.Replace(u, "^([^/:]+):(\\d+/)?", "$1/"); // host:path (scp style) or host:port/path
        return u.StartsWith("www.") ? u.Substring(4) : u;
    }

    // Claude Launcher's window name for a folder (its WindowFor): the same name puts the tab in that project's window.
    public static string WindowFor(string folder)
    {
        using (var sha = SHA1.Create())
            return "claude-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(folder.TrimEnd('\\').ToLowerInvariant()))).Replace("-", "").Substring(0, 10);
    }

    // Claude Code lists its running sessions in ~/.claude/sessions/<pid>.json, with their status: busy, waiting or idle.
    public static void Update(Review v)
    {
        v.Pid = 0;
        v.Status = null;
        try
        {
            foreach (string file in Directory.GetFiles(Sessions, "*.json"))
            {
                object o;
                try { o = J.Parse(File.ReadAllText(file)); }
                catch (Exception) { continue; } // being written
                if (J.S(o, "sessionId") != v.Session) continue;
                try { using (Process p = Process.GetProcessById(J.I(o, "pid"))) if (p.HasExited) continue; }
                catch (ArgumentException) { continue; } // ended without removing its file
                v.Pid = J.I(o, "pid");
                v.Status = J.S(o, "status") ?? "busy";
                if (v.Status != "idle") v.Worked = true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        v.Misses = v.Status == null ? v.Misses + 1 : 0;
    }

    // Over: its session was seen and is gone (a few checks in a row, files are rewritten), or never showed up within 3 minutes.
    public static bool Over(Review v) { return v.Status == null && (v.Worked ? v.Misses >= 3 : DateTime.UtcNow - v.Started > TimeSpan.FromMinutes(3)); }

    // The report of a pull request, when closing it takes nothing from others: null if none, not finished once, or a sync's that another
    // open pull request still shows.
    public static Review Closable(State s, string key)
    {
        Review v;
        if (!s.Reviews.TryGetValue(key, out v) || !v.Worked) return null;
        return s.Reviews.Any(e => e.Key != key && e.Value.Session == v.Session && s.Open.Any(p => p.Key == e.Key)) ? null : v;
    }

    // Ends a session that is done, which closes its tab or window. False when it is not idle (it may have been given more work) or
    // cannot be reached.
    public static bool Close(Review v)
    {
        Update(v);
        if (v.Status != "idle") return false;
        try
        {
            using (Process p = Process.GetProcessById(v.Pid))
                return p.ProcessName.ToLowerInvariant() == "claude" // a file left by a crash may name a process id reused since
                    && TerminateProcess(p.Handle, 0); // not Kill: Windows Terminal keeps the tab open unless the exit code is 0
        }
        catch (ArgumentException) { return false; } // ended meanwhile
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception) { return false; } // runs as administrator
    }

    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetConsoleTitle(StringBuilder title, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetConsoleTitle(string title);
    [DllImport("user32.dll")] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    delegate bool WindowProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc proc, IntPtr data);
    static readonly object attach = new object(); // a process has one console at a time

    // Brings the session's window forward: its console window, or its Windows Terminal tab, found as Claude Launcher does it (by
    // giving the console a marker title for a moment). False when it cannot be reached.
    public static bool Show(Review v)
    {
        if (v.Pid == 0) return false;
        string marker = "pr-watch-" + v.Pid, title;
        IntPtr console;
        lock (attach)
        {
            FreeConsole();
            if (!AttachConsole(v.Pid)) return false;
            try
            {
                SetConsoleCtrlHandler(IntPtr.Zero, true); // a Ctrl+C typed there while attached must not end PR Watch
                console = GetConsoleWindow();
                var name = new StringBuilder(64);
                GetClassName(console, name, name.Capacity);
                if (name.ToString() == "ConsoleWindowClass") return Front(console); // conhost: the window itself
                var old = new StringBuilder(1024);
                GetConsoleTitle(old, old.Capacity);
                title = old.ToString();
                SetConsoleTitle(marker);
            }
            finally { FreeConsole(); }
        }
        try
        {
            var isTab = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
            for (int i = 0; i < 20; i++) // the title reaches the tab asynchronously
            {
                Thread.Sleep(50);
                var terminals = new List<IntPtr>();
                EnumWindows((h, d) =>
                {
                    var name = new StringBuilder(64);
                    GetClassName(h, name, name.Capacity);
                    if (name.ToString() == "CASCADIA_HOSTING_WINDOW_CLASS") terminals.Add(h);
                    return true;
                }, IntPtr.Zero);
                foreach (IntPtr h in terminals)
                    try
                    {
                        foreach (AutomationElement tab in AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants, isTab))
                            if (tab.Current.Name.Contains(marker))
                            {
                                Front(h);
                                ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                                return true;
                            }
                    }
                    catch (ElementNotAvailableException) { } // closed meanwhile
            }
            return false;
        }
        finally
        {
            lock (attach)
            {
                FreeConsole();
                if (AttachConsole(v.Pid))
                {
                    SetConsoleTitle(title);
                    FreeConsole();
                }
            }
        }
    }

    static bool Front(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 9); // SW_RESTORE
        return SetForegroundWindow(window);
    }
}

// When to pop up. Each PR is told about once per thing, and at most once per 30 minutes; what comes meanwhile waits.
static class Notify
{
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(30), Stale = TimeSpan.FromMinutes(30);
    static readonly TimeSpan[] Unassigned = { TimeSpan.FromHours(1), TimeSpan.FromHours(4), TimeSpan.FromDays(1) };
    static readonly string[] UnassignedText = { null, "no reviewer for over 1 hour", "no reviewer for over 4 hours", "no reviewer for over a day" };

    public static DateTime Newest(IEnumerable<Ev> events) { return events.Select(e => e.At).DefaultIfEmpty(DateTime.MinValue).Max(); }
    public static DateTime Activity(Pr p) { return new[] { p.Created, p.Updated, Newest(p.Events) }.Max(); }

    // A PR seen for the first time: what happened before PR Watch saw it raises nothing.
    public static void Seed(Pr p, DateTime now)
    {
        p.SeenEventAt = Newest(p.Events);
        if (now - Activity(p) >= Stale) p.StaleFor = Activity(p);
    }

    public static void Carry(Pr from, Pr to)
    {
        to.NotifiedAt = from.NotifiedAt;
        to.SeenEventAt = from.SeenEventAt;
        to.StaleFor = from.StaleFor;
        to.UnassignedLevel = from.UnassignedLevel;
        to.RemindAt = from.RemindAt;
    }

    // What to tell the user about p now, or null. Marks what it tells, and what a switched-off setting skips. Drafts and hidden
    // ones are never told, muted by design; marked all the same, so showing one again does not bring back what was due meanwhile.
    public static string Check(Pr p, Settings s, DateTime now)
    {
        string message = Due(p, s, now);
        return p.Draft || s.Hidden.Contains(p.Key) ? null : message;
    }

    static string Due(Pr p, Settings s, DateTime now)
    {
        if (p.State != "open") return null;
        string group = p.Group();
        if (group == "unassigned")
        {
            // Muted ones are marked but never told, as when the setting is off: unmuting does not bring back what was due meanwhile.
            bool quiet = !s.NotifyUnassigned || s.Muted.Contains(p.Key);
            int level = Unassigned.Count(t => now - p.Created >= t);
            string say = null;
            if (level > p.UnassignedLevel) say = UnassignedText[level];
            else if (level == Unassigned.Length && p.RemindAt != DateTime.MinValue && now >= p.RemindAt)
                say = "no reviewer for " + (int)(now - p.Created).TotalDays + " days";
            p.UnassignedLevel = level;
            // After a day, once a day: no RemindAt yet (state from an older version) schedules the next one without telling.
            if (level == Unassigned.Length && (say != null || p.RemindAt == DateTime.MinValue)) p.RemindAt = NextWorkday(now, p.RemindAt);
            return quiet ? null : say;
        }
        if (group == null || now - p.NotifiedAt < Gap) return null;
        string message = null;
        var news = p.Events.Where(e => e.At > p.SeenEventAt).ToList();
        if (news.Count > 0)
        {
            p.SeenEventAt = Newest(news);
            if (group == "author" && s.NotifyReviews) message = Summary(news.Where(e => e.Who != p.Me));
            if (group == "assigned" && s.NotifyReplies)
            {
                DateTime mine = Newest(p.Events.Where(e => e.Who == p.Me));
                if (mine > DateTime.MinValue && news.Any(e => e.Who == p.Author && e.Kind == "comment" && e.At > mine))
                    message = (p.AuthorName ?? p.Author) + " replied to your review";
            }
        }
        // Stale: only to whoever must act, the author when it is their turn, a reviewer while their review is awaited.
        if (message == null && s.NotifyStale && (group == "author" ? Look.AuthorTurn(p) : !Look.Reviewed(p)))
        {
            DateTime last = Activity(p);
            if (now - last >= Stale && p.StaleFor < last)
            {
                p.StaleFor = last;
                message = "no activity for 30 minutes";
            }
        }
        if (message != null) p.NotifiedAt = now;
        return message;
    }

    // The next weekday at a random time in working hours, never in the same hour as the previous one: a reminder due at the
    // same hour every day would always land when the user is away.
    // shortcut: working hours fixed at 9:00-17:00 local, Monday to Friday; make them a setting if someone works other hours.
    static readonly Random random = new Random();
    public static DateTime NextWorkday(DateTime now, DateTime previous)
    {
        DateTime day = now.ToLocalTime().Date.AddDays(1);
        while (day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(1);
        int lastHour = previous == DateTime.MinValue ? -1 : previous.ToLocalTime().Hour;
        DateTime at;
        do at = day.AddMinutes(9 * 60 + random.Next(8 * 60)); while (at.Hour == lastHour);
        return at.ToUniversalTime();
    }

    static string Summary(IEnumerable<Ev> events)
    {
        string text = string.Join("; ", events.GroupBy(e => e.Kind).OrderBy(g => g.Key == "changes" ? 0 : g.Key == "approve" ? 1 : 2).Select(g =>
            string.Join(", ", g.Select(e => e.Name ?? e.Who).Distinct()) + (g.Key == "changes" ? " requested changes" : g.Key == "approve" ? " approved" : " commented")));
        return text.Length == 0 ? null : text;
    }
}

// The state icon of a PR, and why.
static class Look
{
    // author: ready (approved, checks passed, no conflict: blinks), approved (but not ready), waiting (no review yet), changes.
    // assigned: pending (your review), reviewed. Others: null.
    public static string Icon(Pr p)
    {
        if (p.State != "open") return null;
        string group = p.Group();
        if (group == "author") return p.ChangesRequested ? "changes" : p.Approved ? (p.Mergeable ? "ready" : "approved") : "waiting";
        if (group == "assigned") return Reviewed(p) ? "reviewed" : "pending";
        return null;
    }

    // Search, case ignored: a space means OR, a comma AND, which binds first (a,b c: a and b, or c; spaces around a comma do not count).
    // "a phrase" or 'a phrase' is one term, spaces and commas included. An unclosed quote runs to the end: a phrase being typed filters.
    public static bool Matches(Pr p, string query)
    {
        var any = new List<List<string>>(); // OR of ANDs
        bool join = false;
        foreach (Match m in Regex.Matches(query ?? "", "\"([^\"]*)\"?|'([^']*)'?|(,)|([^\\s,]+)"))
        {
            if (m.Groups[3].Success) { join = true; continue; }
            string term = m.Groups[1].Value + m.Groups[2].Value + m.Groups[4].Value;
            if (term.Length == 0) continue;
            if (join && any.Count > 0) any[any.Count - 1].Add(term);
            else any.Add(new List<string> { term });
            join = false;
        }
        if (any.Count == 0) return true;
        // One field per line: a phrase never spans two fields.
        string text = string.Join("\n", new[] { p.Title, p.Source, p.Target, p.Repo, p.Ref(), p.Author, p.AuthorName }
            .Concat(p.Reviewers.SelectMany(r => new[] { r.Who, r.Name })).Where(x => x != null));
        return any.Any(all => all.All(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
    }

    // Approved; or commented or requested changes, and the author has not answered since.
    public static bool Reviewed(Pr p)
    {
        if (p.MyApproved) return true;
        DateTime mine = Notify.Newest(p.Events.Where(e => e.Who == p.Me)), author = Notify.Newest(p.Events.Where(e => e.Who == p.Author));
        return (p.MyChanges || mine > DateTime.MinValue) && author <= mine;
    }

    // Waits for you, as the stale popup sees it: yours when it is your turn, one you review while your review is awaited. Drafts never.
    public static bool NeedsYou(Pr p)
    {
        string group = p.Group();
        return p.State == "open" && !p.Draft && (group == "author" ? AuthorTurn(p) : group == "assigned" && !Reviewed(p));
    }

    // The author has something to do: changes requested, approved (merge it), or someone spoke after the author's last word.
    public static bool AuthorTurn(Pr p)
    {
        return p.ChangesRequested || p.Approved
            || Notify.Newest(p.Events.Where(e => e.Who != p.Author)) > Notify.Newest(p.Events.Where(e => e.Who == p.Author));
    }

    public static string Explain(string icon, Pr p)
    {
        switch (icon)
        {
            case "ready": return "Approved, checks passed, no conflict: ready to merge. Right-click to merge it.";
            case "approved":
                return "Approved, but " + (p.Conflicts ? "it has conflicts" : p.Ci == "pending" ? "checks are still running" : p.Ci == "failed" ? "checks failed"
                    : p.Draft ? "it is a draft" : "it cannot be merged yet") + ".";
            case "waiting": return p.Draft ? "Draft, not reviewed yet." : "Not reviewed yet.";
            case "changes": return "Changes requested.";
            case "pending": return "Waiting for your review.";
            case "reviewed": return "You reviewed it.";
        }
        return null;
    }

    public static string Behind(Pr p) { return p.Behind + (p.Kind == "bitbucket" && p.Behind >= BitbucketRepo.MaxBehind ? "+" : ""); }

    public static string Age(TimeSpan t)
    {
        if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h";
        if (t.TotalHours >= 1) return (int)t.TotalHours + "h " + t.Minutes + "m";
        return Math.Max(0, (int)t.TotalMinutes) + "m";
    }

    // A branch name in at most n characters. The folders before its last / give way first, keeping their start ("featur…/PLAT-12-fix");
    // then the end of its last part, whose start (often a ticket code) stays.
    public static string Shorten(string name, int n)
    {
        if (name.Length <= n) return name;
        n = Math.Max(n, 1);
        int slash = name.LastIndexOf('/'), keep = n - 2 - (name.Length - slash - 1); // characters of the folders that fit before "…/"
        if (slash > 0 && keep >= 0) return name.Substring(0, keep) + "…/" + name.Substring(slash + 1);
        string last = name.Substring(slash + 1);
        return last.Length <= n ? last : last.Substring(0, n - 1) + "…";
    }
}

// Opening a PR brings forward a browser tab already showing it (found with UI Automation), or opens a new one.
static class Browser
{
    delegate bool WindowProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    static readonly string[] Browsers = { "chrome", "msedge", "brave", "vivaldi", "opera", "firefox", "chromium", "arc" };

    public static void Open(Pr p)
    {
        try { if (Focus(p)) return; }
        catch (Exception) { } // UI Automation can fail on a busy browser: a new tab then
        Process.Start(new ProcessStartInfo(p.Url) { UseShellExecute = true });
    }

    static bool Focus(Pr p)
    {
        var windows = new List<IntPtr>();
        var isBrowser = new Dictionary<uint, bool>();
        EnumWindows((h, data) =>
        {
            if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            bool yes;
            if (!isBrowser.TryGetValue(pid, out yes))
            {
                try { using (Process proc = Process.GetProcessById((int)pid)) yes = Browsers.Contains(proc.ProcessName.ToLowerInvariant()); }
                catch (ArgumentException) { yes = false; } // gone
                isBrowser[pid] = yes;
            }
            if (yes) windows.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (IntPtr h in windows)
        {
            AutomationElement tab = FindTab(AutomationElement.FromHandle(h), p, 0);
            if (tab == null) continue;
            object pattern;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern)) ((SelectionItemPattern)pattern).Select();
            else if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) ((InvokePattern)pattern).Invoke();
            else continue;
            if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
            SetForegroundWindow(h);
            return true;
        }
        return false;
    }

    // Tabs sit in the browser's own bars: page content (documents) is large and never holds them, so it is skipped.
    static AutomationElement FindTab(AutomationElement e, Pr p, int depth)
    {
        if (depth > 14) return null;
        TreeWalker walker = TreeWalker.ControlViewWalker;
        for (AutomationElement c = walker.GetFirstChild(e); c != null; c = walker.GetNextSibling(c))
        {
            ControlType type = c.Current.ControlType;
            if (type == ControlType.Document) continue;
            if (type == ControlType.TabItem)
            {
                if (Matches(c.Current.Name, p)) return c;
                continue;
            }
            AutomationElement found = FindTab(c, p, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    // Tab titles: GitHub "Title by x · Pull Request #12 · ...", GitLab "Title (!12) · ...", Bitbucket "... #12: Title ...".
    public static bool Matches(string tab, Pr p)
    {
        if (string.IsNullOrEmpty(tab) || string.IsNullOrEmpty(p.Title)) return false;
        string title = p.Title.Length > 50 ? p.Title.Substring(0, 50) : p.Title;
        return tab.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0 && Regex.IsMatch(tab, "[#!]" + p.Number + @"(?!\d)");
    }
}

// The latest GitHub release and, for a dev build (the repo it was built from is on this PC), that repo's newest build.
// The newest one that beats the running copy takes its place: a running exe can be renamed, not overwritten.
static class Updater
{
    const string Repo = "SunlayGGX/PRWatch"; // releases are tagged v<version> and carry PRWatch.exe
    public static readonly string Current = BuildInfo.Version + "+" + BuildInfo.Built;
    public static bool IsDev { get { return Directory.Exists(BuildInfo.Source); } }

    public class Found { public string Stamp, From, Url, File; } // Url: download it; File: copy it

    // Newest update, or null. note says what could not be checked.
    public static Found Check(out string note)
    {
        note = null;
        var all = new List<Found>();
        try { all.Add(Latest()); }
        catch (Exception e) { note = "GitHub could not be checked: " + e.Message; } // offline, rate limited...
        string build = Path.Combine(BuildInfo.Source, "build", "PRWatch.exe");
        if (IsDev && File.Exists(build) && !string.Equals(Path.GetFullPath(build), App.Exe, StringComparison.OrdinalIgnoreCase))
            all.Add(new Found { Stamp = FileVersionInfo.GetVersionInfo(build).ProductVersion, From = "the dev build in " + Path.GetDirectoryName(build), File = build });
        Found best = null;
        foreach (Found f in all)
            if (f != null && Newer(f.Stamp, best == null ? Current : best.Stamp)) best = f;
        return best;
    }

    static WebClient Client()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var web = new WebClient();
        web.Headers[HttpRequestHeader.UserAgent] = "PRWatch";
        return web;
    }

    static Found Latest()
    {
        string json;
        using (WebClient web = Client())
            try { json = web.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest"); }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null; // no release yet
                throw;
            }
        object release = J.Parse(json);
        object asset = J.L(release, "assets").FirstOrDefault(a => J.S(a, "name") == "PRWatch.exe");
        string tag = J.S(release, "tag_name");
        return asset == null ? null : new Found { Stamp = tag.TrimStart('v'), From = "GitHub (" + tag + ")", Url = J.S(asset, "browser_download_url") };
    }

    // Stamps are "<version>+<UTC build time>": by version, then build time. A release tag has no build time, so it loses a tie.
    public static bool Newer(string stamp, string than)
    {
        string[] a = (stamp ?? "").Split('+'), b = than.Split('+');
        Version va, vb;
        if (!Version.TryParse(a[0], out va) || !Version.TryParse(b[0], out vb)) return false;
        if (va != vb) return va > vb;
        return string.CompareOrdinal(a.Length > 1 ? a[1] : "", b.Length > 1 ? b[1] : "") > 0;
    }

    // Puts the update in place of the running exe; the caller restarts. Main deletes the old copy on a later start.
    public static void Install(Found f)
    {
        string exe = App.Exe, fresh = exe + ".new", old = exe + ".old";
        if (f.Url != null) using (WebClient web = Client()) web.DownloadFile(f.Url, fresh);
        else File.Copy(f.File, fresh, true);
        if (!Newer(FileVersionInfo.GetVersionInfo(fresh).ProductVersion, Current)) // a broken download or mislabeled release
        {
            File.Delete(fresh);
            throw new InvalidOperationException("the downloaded file is not a newer PR Watch");
        }
        File.Delete(old);
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch (Exception) { File.Move(old, exe); throw; }
    }
}

static class SelfTest
{
    // build.ps1 runs "PRWatch.exe /selftest" and fails the build on a non-zero exit code; failures are printed.
    public static int Run()
    {
        var fails = new List<string>();
        Action<bool, string> check = (ok, what) => { if (!ok) fails.Add(what); };
        try { Ui.Resources(); }
        catch (Exception e) { fails.Add("styles: " + e.Message); }

        Repo a = Repo.Parse("https://github.com/owner/repo/pulls?q=1"), b = Repo.Parse("https://gitlab.com/group/sub/project/-/merge_requests/3"),
            c = Repo.Parse("https://bitbucket.org/ws/repo/pull-requests/");
        check(a.Kind == "github" && a.Slug == "owner/repo" && a.Url == "https://github.com/owner/repo", "github url");
        // GitLab project paths travel as group%2Fproject: the legacy .NET 4.0 Uri would turn them back into slashes (404)
        check(WebRequest.Create("https://gitlab.com/api/v4/projects/group%2Fproject").RequestUri.AbsoluteUri.EndsWith("group%2Fproject"), "uri keeps %2F");
        check(b.Kind == "gitlab" && b.Slug == "group/sub/project" && b.Org == "group", "gitlab url");
        check(c.Kind == "bitbucket" && c.Slug == "ws/repo", "bitbucket url");
        check(GitLabRepo.Undraft("Draft: [draft] Fix it") == "Fix it" && GitLabRepo.Undraft("(DRAFT)Fix draft: it") == "Fix draft: it"
            && GitLabRepo.Undraft("Fix it") == "Fix it", "gitlab undraft");
        try { Repo.Parse("git@github.com:o/r.git"); fails.Add("ssh address accepted"); }
        catch (FormatException) { }

        // alice wrote it; bob commented, alice answered; carol approved; one thread open; checks green.
        string node = "{\"number\":7,\"title\":\"Fix it\",\"url\":\"u\",\"isDraft\":false,\"createdAt\":\"2026-01-01T10:00:00Z\",\"updatedAt\":\"2026-01-01T12:00:00Z\","
            + "\"headRefName\":\"fix\",\"baseRefName\":\"main\",\"isCrossRepository\":false,\"mergeable\":\"MERGEABLE\",\"reviewDecision\":null,"
            + "\"author\":{\"login\":\"alice\",\"name\":\"Alice A\",\"avatarUrl\":\"https://x/a\"},\"assignees\":{\"nodes\":[]},\"reviewRequests\":{\"nodes\":[{\"requestedReviewer\":{\"login\":\"bob\"}}]},"
            + "\"latestOpinionatedReviews\":{\"nodes\":[{\"author\":{\"login\":\"carol\"},\"state\":\"APPROVED\"}]},"
            + "\"reviews\":{\"nodes\":[{\"author\":{\"login\":\"bob\"},\"state\":\"COMMENTED\",\"submittedAt\":\"2026-01-01T11:00:00Z\"}]},"
            + "\"comments\":{\"nodes\":[{\"author\":{\"login\":\"alice\"},\"createdAt\":\"2026-01-01T11:30:00Z\"}]},"
            + "\"reviewThreads\":{\"nodes\":[{\"isResolved\":false,\"comments\":{\"nodes\":[{\"author\":{\"login\":\"bob\"},\"createdAt\":\"2026-01-01T11:10:00Z\","
            + "\"bodyText\":\"Typo\\n  here\",\"url\":\"u#r1\"}]}},{\"isResolved\":true,\"comments\":{\"nodes\":[]}}]},"
            + "\"commits\":{\"nodes\":[{\"commit\":{\"statusCheckRollup\":{\"state\":\"SUCCESS\"}}}]}}";
        var gh = (GitHubRepo)a;
        Pr asBob = gh.Read(J.Parse(node), "bob", "SQUASH"), asAlice = gh.Read(J.Parse(node), "alice", "SQUASH");
        check(asBob.Group() == "assigned" && asBob.Unresolved == 1 && asBob.Approved && asBob.Ci == "success" && Look.Icon(asBob) == "pending", "github reviewer view");
        check(asAlice.Group() == "author" && Look.Icon(asAlice) == "ready" && asAlice.Ref() == "#7", "github author view");
        check(asAlice.AuthorName == "Alice A" && asAlice.Avatar == "https://x/a", "github author name and avatar");
        check(asBob.Threads.Count == 1 && asBob.Threads[0].Who == "bob" && asBob.Threads[0].Text == "Typo here" && asBob.Threads[0].Url == "u#r1", "github open threads");
        check(string.Join(",", asAlice.Reviewers.Select(v => v.Who + ":" + v.Verdict)) == "bob:,carol:approve", "github reviewers and their verdicts");

        var s = new Settings();
        DateTime t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var n = new Pr { Number = 1, Author = "me", Me = "me", IsAuthor = true, Created = t0, Updated = t0 };
        Notify.Seed(n, t0);
        check(Notify.Check(n, s, t0) == null, "quiet at first sight");
        n.Events.Add(new Ev { Who = "rev", Name = "Rev", Kind = "approve", At = t0.AddMinutes(1) });
        check(Notify.Check(n, s, t0.AddMinutes(2)) == "Rev approved", "approval told");
        n.Events.Add(new Ev { Who = "rev", Name = "Rev", Kind = "comment", At = t0.AddMinutes(3) });
        check(Notify.Check(n, s, t0.AddMinutes(4)) == null, "30 minute gap");
        check(Notify.Check(n, s, t0.AddMinutes(33)) == "Rev commented", "told after the gap");
        check(Notify.Check(n, s, t0.AddMinutes(64)) == "no activity for 30 minutes", "stale told");
        check(Notify.Check(n, s, t0.AddMinutes(200)) == null, "stale told once");

        var r2 = new Pr { Author = "au", AuthorName = "Au", Me = "me", IsReviewer = true, HasReviewers = true, Created = t0, Updated = t0 };
        r2.Events.Add(new Ev { Who = "me", Kind = "comment", At = t0.AddMinutes(1) });
        check(Look.Icon(r2) == "reviewed", "commented is reviewed");
        Notify.Seed(r2, t0.AddMinutes(2));
        r2.Events.Add(new Ev { Who = "au", Kind = "comment", At = t0.AddMinutes(5) });
        check(Notify.Check(r2, s, t0.AddMinutes(6)) == "Au replied to your review", "reply told");
        check(Look.Icon(r2) == "pending", "a reply asks for review again");

        // Stale goes to whoever must act: not the reviewer who answered, not the author waiting for a first review.
        var r3 = new Pr { Author = "au", AuthorName = "Au", Me = "me", IsReviewer = true, HasReviewers = true, Created = t0, Updated = t0 };
        r3.Events.Add(new Ev { Who = "me", Kind = "comment", At = t0.AddMinutes(1) });
        Notify.Seed(r3, t0.AddMinutes(2));
        check(Notify.Check(r3, s, t0.AddMinutes(40)) == null, "reviewer not told while the author's turn");
        r3.Events.Add(new Ev { Who = "au", Kind = "comment", At = t0.AddMinutes(50) });
        check(Notify.Check(r3, s, t0.AddMinutes(51)) == "Au replied to your review" && Notify.Check(r3, s, t0.AddMinutes(90)) == "no activity for 30 minutes",
            "reviewer told stale once it is their turn");
        var waiting = new Pr { Author = "me", Me = "me", IsAuthor = true, HasReviewers = true, Created = t0, Updated = t0 };
        Notify.Seed(waiting, t0);
        check(Notify.Check(waiting, s, t0.AddMinutes(40)) == null, "author not told while waiting for review");
        waiting.ChangesRequested = true;
        check(Notify.Check(waiting, s, t0.AddMinutes(41)) == "no activity for 30 minutes", "author told stale on their turn");

        var u = new Pr { Author = "x", Me = "me", Created = t0 };
        check(Notify.Check(u, s, t0.AddMinutes(59)) == null && Notify.Check(u, s, t0.AddMinutes(61)) == "no reviewer for over 1 hour"
            && Notify.Check(u, s, t0.AddHours(2)) == null && Notify.Check(u, s, t0.AddHours(5)) == "no reviewer for over 4 hours"
            && Notify.Check(u, s, t0.AddDays(2)) == "no reviewer for over a day", "unassigned steps");
        DateTime next = u.RemindAt.ToLocalTime();
        check(next.Hour >= 9 && next.Hour < 17 && next.DayOfWeek != DayOfWeek.Saturday && next.DayOfWeek != DayOfWeek.Sunday
            && next.Date > t0.AddDays(2).ToLocalTime().Date && Notify.Check(u, s, u.RemindAt.AddMinutes(-1)) == null
            && (Notify.Check(u, s, u.RemindAt) ?? "").StartsWith("no reviewer for ") && u.RemindAt.ToLocalTime().Hour != next.Hour
            && u.RemindAt.ToLocalTime().Date > next.Date, "daily reminder, working hours, another hour");
        var hiding = new Settings();
        hiding.Hidden.Add("k");
        var hid = new Pr { Key = "k", Author = "x", Me = "me", Created = t0 };
        Func<bool, Pr> draft = on => new Pr { Author = "x", Me = "me", Created = t0, Draft = on };
        check(Notify.Check(hid, hiding, t0.AddHours(2)) == null && hid.UnassignedLevel == 1 && Notify.Check(draft(true), s, t0.AddHours(2)) == null
            && Notify.Check(draft(false), s, t0.AddHours(2)) == "no reviewer for over 1 hour", "hidden ones and drafts not told");
        var myDraft = new Pr { Author = "me", Me = "me", IsAuthor = true, Draft = true, Created = t0, Updated = t0 };
        Notify.Seed(myDraft, t0);
        myDraft.Events.Add(new Ev { Who = "rev", Name = "Rev", Kind = "approve", At = t0.AddMinutes(1) });
        check(Notify.Check(myDraft, s, t0.AddMinutes(2)) == null, "own draft not told either");
        var muting = new Settings();
        muting.Muted.Add("m");
        var muted = new Pr { Key = "m", Author = "x", Me = "me", Created = t0 };
        check(Notify.Check(muted, muting, t0.AddHours(2)) == null && Notify.Check(muted, s, t0.AddHours(3)) == null
            && Notify.Check(muted, s, t0.AddHours(5)) == "no reviewer for over 4 hours", "muted: marked, not told; unmuted: told again");
        var mine = new Pr { Author = "me", Me = "me", IsAuthor = true, Created = t0, Updated = t0 };
        check(!(Notify.Check(mine, s, t0.AddDays(2)) ?? "").StartsWith("no reviewer"), "own PR is never unassigned");

        var icon = new Pr { Author = "me", Me = "me", IsAuthor = true, Approved = true, Ci = "pending" };
        check(Look.Icon(icon) == "approved", "approved, checks running");
        icon.Mergeable = true;
        check(Look.Icon(icon) == "ready", "ready");
        icon.ChangesRequested = true;
        check(Look.Icon(icon) == "changes", "changes win");
        check(Look.Age(TimeSpan.FromMinutes(5)) == "5m" && Look.Age(TimeSpan.FromMinutes(130)) == "2h 10m" && Look.Age(TimeSpan.FromHours(50)) == "2d 2h", "ages");
        var sought = new Pr { Kind = "github", Number = 42, Title = "Fix the login page", Source = "feature/PLAT-9-login", Target = "main", Repo = "web", Author = "alice" };
        sought.Saw("bob", "Bob Builder", null);
        check(Look.Matches(sought, " ") && Look.Matches(sought, "nothing LOGIN") && Look.Matches(sought, "plat-9") && Look.Matches(sought, "builder")
            && Look.Matches(sought, "#42") && Look.Matches(sought, "\"the login\"") && Look.Matches(sought, "zzz 'fix the'") && Look.Matches(sought, "\"fix the lo")
            && Look.Matches(sought, "it's alice") && !Look.Matches(sought, "\"login fix\"") && !Look.Matches(sought, "'the  login'")
            && !Look.Matches(sought, "\"main web\"") && !Look.Matches(sought, "zzz"), "search");
        check(Look.Matches(sought, "fix,login") && Look.Matches(sought, "fix , bob") && !Look.Matches(sought, "fix, zzz") && Look.Matches(sought, "zzz,fix login")
            && !Look.Matches(sought, "zzz,fix sam") && !Look.Matches(sought, "\"fix,login\"") && Look.Matches(sought, ",login,"), "search and");
        check(Browser.Matches("Fix it by alice · Pull Request #7 · owner/repo", asAlice) && !Browser.Matches("Fix it · Pull Request #70", asAlice), "tab match");
        check(new[] { "origin\tgit@gitlab.com:Group/Sub/Project.git (fetch)", "o https://user:tok@gitlab.com/group/sub/project (push)",
            "o ssh://git@gitlab.com:2222/group/sub/project.git (fetch)", "o https://www.gitlab.com/group/sub/project/ (fetch)" }
            .All(l => Reviewer.Remote(l) == "gitlab.com/group/sub/project") && Reviewer.Remote("origin") == null, "git remote match");
        check(Reviewer.WindowFor(@"D:\Work\Repo\") == "claude-CFE7E0931E", "Claude Launcher window name");
        const string branch = "feature/team/PLAT-1234-fix-the-thing";
        check(Look.Shorten(branch, 99) == branch && Look.Shorten(branch, 31) == "featur…/PLAT-1234-fix-the-thing" && Look.Shorten(branch, 25) == "…/PLAT-1234-fix-the-thing"
            && Look.Shorten(branch, 23) == "PLAT-1234-fix-the-thing" && Look.Shorten(branch, 12) == "PLAT-1234-f…" && Look.Shorten("PLAT-1234-fix", 6) == "PLAT-…"
            && Look.Shorten(branch, 0) == "…", "branch shortening");
        check(Reviewer.Quote("a b") == "\"a b\"" && Reviewer.Quote(@"x""y") == @"""x\""y""" && Reviewer.Quote(@"C:\d\") == @"""C:\d\\"""
            && Reviewer.Quote(@"a\""b") == @"""a\\\""b""" && Reviewer.WtArg(@"say ""hi""; ok") == @"""say \\\""hi\\\""\; ok""", "command line quoting");
        string prompt = Reviewer.Prompt(Repo.Parse("https://github.com/acme/web"), new Pr { Kind = "github", Repo = "web", Number = 7,
            Url = "https://github.com/acme/web/pull/7", Title = "T", Author = "a", Source = "s", Target = "main" }, " Focus on X \n", true);
        check(prompt.StartsWith("Review this pull request: https://github.com/acme/web/pull/7\n") && prompt.Contains("Fetch pull/7/head")
            && prompt.EndsWith("focus on:\nFocus on X"), "review prompt");
        var mineToFix = new Pr { Kind = "github", Repo = "web", Number = 7, Url = "https://github.com/acme/web/pull/7", Title = "T", Source = "fix/x", Target = "main" };
        string fixPrompt = Reviewer.FixPrompt(Repo.Parse("https://github.com/acme/web"), mineToFix, true);
        check(fixPrompt.StartsWith("Work through the review comments on my pull request: https://github.com/acme/web/pull/7\n")
            && fixPrompt.Contains("fetch branches fix/x and main from its remote for github.com/acme/web") && fixPrompt.Contains("git status")
            && !Reviewer.FixPrompt(Repo.Parse("https://github.com/acme/web"), new Pr { Kind = "github" }, false).Contains("git status"), "fix prompt");
        string conflictsPrompt = Reviewer.ConflictsPrompt(Repo.Parse("https://github.com/acme/web"), mineToFix, true);
        check(conflictsPrompt.StartsWith("Resolve conflicts blocking PR https://github.com/acme/web/pull/7\n") && conflictsPrompt.Contains("git status")
            && conflictsPrompt.Contains("Merge main into it"), "conflicts prompt");
        var web = Repo.Parse("https://github.com/acme/web");
        const string board = "https://acme.atlassian.net/jira/software/projects/WEB/boards/1";
        string changesPrompt = Reviewer.FirstMessage(web, mineToFix, "changes", "", true, board);
        check(changesPrompt.StartsWith("Request changes on this pull request: https://github.com/acme/web/pull/7\n")
            && changesPrompt.Contains("on this board: " + board + "\n") && changesPrompt.Contains("branch name (fix/x)")
            && changesPrompt.Contains("back from review"), "changes prompt, with a board");
        check(Reviewer.FirstMessage(web, mineToFix, "conflicts", "", true, null) == conflictsPrompt
            && !Reviewer.FirstMessage(web, mineToFix, "changes", "", true, " ").Contains("board"), "no board, no ticket");
        check(Reviewer.FirstMessage(web, mineToFix, "merged", "", false, "https://trello.com/b/x").Contains("follows the merge")
            && Reviewer.FirstMessage(web, mineToFix, "review", "", true, board).Contains("approve the pull request, move it on")
            && Reviewer.FirstMessage(web, mineToFix, "approved", "", false, board).StartsWith("Move the ticket of pull request https://github.com/acme/web/pull/7, approved just now.")
            && Reviewer.FirstMessage(web, mineToFix, "approved", "", false, board).Contains("follows review")
            && Reviewer.FirstMessage(web, mineToFix, "requested", "", false, board).StartsWith("Move the ticket of pull request https://github.com/acme/web/pull/7, changes requested just now.")
            && Reviewer.FirstMessage(web, mineToFix, "requested", "", false, board).Contains("back from review"), "ticket moves by job");
        string approvePrompt = Reviewer.FirstMessage(web, mineToFix, "approve", "", true, board);
        check(approvePrompt.StartsWith("Approve this pull request: https://github.com/acme/web/pull/7\n") && approvePrompt.Contains("wait for my go")
            && approvePrompt.Contains("follows review") && !Reviewer.FirstMessage(web, mineToFix, "approve", "", true, null).Contains("board"), "approve prompt");

        check(Updater.Newer("1.2.0", "1.1.9+20261202T000000Z") && Updater.Newer("1.1.0+20261203T000000Z", "1.1.0+20261202T000000Z")
            && !Updater.Newer("1.1.0", "1.1.0+20261202T000000Z") && !Updater.Newer(null, "1.0.0"), "update order");

        // A waterfall listed tip first, another repository with the same branch names, a conflict in the middle of a second waterfall.
        Func<int, string, string, int, Pr> wf = (number, source, target, behind) => new Pr { Kind = "gitlab", Watch = "https://gitlab.com/g/p", Repo = "p", Number = number,
            Url = "https://gitlab.com/g/p/-/merge_requests/" + number, Source = source, Target = target, Behind = behind };
        Pr tip = wf(3, "c", "b", 0), mid = wf(2, "b", "a", 0), root = wf(1, "a", "main", 4), fresh = wf(4, "d", "main", 0), clash = wf(5, "e", "main", 2), onClash = wf(6, "f", "e", 0),
            unknown = wf(7, "g", "main", -1), other = new Pr { Kind = "bitbucket", Watch = "https://bitbucket.org/w/q", Repo = "q", Number = 8, Url = "https://bitbucket.org/w/q/pull-requests/8", Source = "x", Target = "a", Behind = 0 };
        clash.Conflicts = true;
        Func<Pr[], string> planned = prs => string.Join(",", Syncer.Plan(prs.ToList()).Select(x => x.Number));
        check(planned(new[] { tip, mid, fresh, clash, onClash, root, unknown, other }) == "1,2,3,7", "sync order, root first");
        check(planned(new[] { tip }) == "" && planned(new[] { clash }) == "" && planned(new[] { wf(1, "a", "b", 1), wf(2, "b", "a", 1) }) == "2,1", "sync of one, of a conflict, of a loop");
        other.Behind = 1;
        string syncPrompt = Reviewer.SyncPrompt(Syncer.Plan(new List<Pr> { tip, other, mid, root }), new Dictionary<string, string> { { root.Watch, @"D:\p" } });
        check(syncPrompt.Contains("GitLab gitlab.com/g/p, my clone is D:\\p:\n1. " + root.Url + " : a into main\n2. " + mid.Url + " : b into a\n3. " + tip.Url + " : c into b\n")
            && syncPrompt.Contains("Bitbucket bitbucket.org/w/q, no clone that I know of:\n1. " + other.Url + " : x into a\n"), "sync prompt, one list for all");
        Synced left = Syncer.Run(new Dictionary<string, HostAuth>(), new List<Watch>(), new List<Pr> { root, mid, other });
        check(left.Claude.Count == 3 && left.Done.Count == 0 && left.Problems.Count == 0, "gitlab and bitbucket syncs go to Claude");
        check(J.Count(J.Parse("{\"a\":0}"), "a") == 0 && J.Count(J.Parse("{}"), "a") == -1 && J.Parse<Pr>("{}").Behind == -1, "unknown is not 0 behind");

        var st = new State();
        st.Open.Add(n);
        st.LastPoll["x"] = t0;
        State back = J.Parse<State>(J.Write(st));
        check(back.Open[0].Events.Count == 2 && back.Open[0].SeenEventAt == n.SeenEventAt && back.LastPoll["x"] == t0, "state round trip");

        // Two reports: one of a single pull request, one of a sync of two.
        var reports = new State();
        foreach (string key in new[] { "a", "b", "c" }) reports.Open.Add(new Pr { Key = key });
        reports.Reviews["a"] = new Review { Session = "1", Worked = true };
        reports.Reviews["b"] = reports.Reviews["c"] = new Review { Session = "2", Worked = true };
        check(Reviewer.Closable(reports, "a") != null && Reviewer.Closable(reports, "x") == null && Reviewer.Closable(reports, "b") == null, "closable reports");
        reports.Open.RemoveAll(x => x.Key == "c");
        reports.Reviews["a"].Worked = false;
        check(Reviewer.Closable(reports, "b") != null && Reviewer.Closable(reports, "a") == null, "closable once finished and not shared");

        foreach (string f in fails) Console.WriteLine("FAIL " + f);
        Console.WriteLine(fails.Count == 0 ? "self-test passed" : fails.Count + " failed");
        return fails.Count == 0 ? 0 : 1;
    }
}
