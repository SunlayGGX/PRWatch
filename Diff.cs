// The pull request viewer's logic (its window is in Viewer.cs): what a pull request changes line by line, its discussions, what became
// of the code they are about, what the user wrote and did not push yet, and what Claude reported.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

class DiffLine
{
    public char Kind = ' '; // ' ' unchanged, '+' added, '-' removed
    public int Old, New; // its number on each side; on the side it is missing from, the next line's
    public string Text;
    [ScriptIgnore] public int HotFrom, HotTo; // the part that differs from the line it replaces; 0, 0: none
}

class Hunk
{
    public int Old, New; // as in its @@ line: with no line on a side, the line before it
    public string Title; // what git says it is in (a function), or ""
    public List<DiffLine> Lines = new List<DiffLine>();
    public string Mark; // tells it apart from every other, whatever its line numbers: checked as viewed by it

    public int OldCount { get { return Lines.Count(l => l.Kind != '+'); } }
    public int NewCount { get { return Lines.Count(l => l.Kind != '-'); } }
    public int First { get { return NewCount == 0 ? New + 1 : New; } } // its first line in the new file
    public int OldFirst { get { return OldCount == 0 ? Old + 1 : Old; } }
}

class FileDiff
{
    public string Path, OldPath, Status = "modified"; // added, deleted, renamed or modified
    public string Blob; // identifies its new content, when the site tells
    public bool Binary;
    public bool Missing; // the site did not give its lines (too large): compared here when it is opened
    public List<Hunk> Hunks = new List<Hunk>();
    public string Mark; // for a file without lines to check
    public int Added { get { return Hunks.Sum(h => h.Lines.Count(l => l.Kind == '+')); } }
    public int Removed { get { return Hunks.Sum(h => h.Lines.Count(l => l.Kind == '-')); } }

    // What must be checked for it to be viewed: each of its hunks, or itself.
    public IEnumerable<string> Marks { get { return Missing || Hunks.Count == 0 ? new[] { Mark } : Hunks.Select(h => h.Mark); } }

    // Its checks, once its content is known. head: stands for its content when the site gives no blob.
    public FileDiff Seal(string head)
    {
        Mark = Diff.Hash(Path + "\n" + OldPath + "\n" + Status + "\n" + (Blob ?? head));
        var seen = new Dictionary<string, int>();
        foreach (Hunk h in Hunks)
        {
            string mark = Diff.Hash(Path + "\n" + string.Join("\n", h.Lines.Select(l => l.Kind + l.Text)));
            int n;
            seen.TryGetValue(mark, out n);
            seen[mark] = n + 1;
            h.Mark = Missing ? Mark : n == 0 ? mark : mark + "#" + n; // the same change twice in a file is two checks
        }
        return this;
    }
}

// A place where the text searched for is: in which line, and where in it.
class Hit { public FileDiff File; public DiffLine Line; public int At; }

// Edit: what the site calls it when its text changes, for the user's own; null: someone else's.
class Note { public string Id, Who, Avatar, Text, Edit; public DateTime At; }

// A review thread, or a comment on the whole pull request (Path null).
class Discussion
{
    public string Id, Path, Url;
    public string Label; // "approved", "requested changes": a review's text
    public string Sha; // the commit it was written on (its new side)
    public int Line, Start; // the lines it is about, last and first, in Sha's version; 0: not told
    public int Now; // the last of them in the newest version; 0: the site says it is gone, or does not tell
    public bool Old, Resolved, CanResolve, CanReply; // Old: it is on the old side, about a removed line
    public List<Note> Notes = new List<Note>();
}

// A pull request as the viewer shows it.
class PrDetails
{
    public string Head, Tip, Base, Start; // commits: its last one, its target branch's last one (GitHub: as of its own last push), where the two parted (its diff's old side), GitLab's start_sha
    public string Description, Fork; // Fork: Bitbucket's repository with its commits, when it is another one
    public int Behind = -1;
    public bool Draft;
    public List<FileDiff> Files = new List<FileDiff>();
    public List<Discussion> Discussions = new List<Discussion>();
    public List<CiStep> Steps = new List<CiStep>(); // of its pipeline, on Head
    public string NoSteps, Run; // why they could not be read; GitLab's pipeline, as project/pipelines/id
    public List<KeyValuePair<DateTime, string>> Versions = new List<KeyValuePair<DateTime, string>>(); // its last commits so far, when each was pushed

    // Its last commit at that time, or null when not known.
    public string At(DateTime time)
    {
        return Versions.Where(v => v.Key <= time).OrderByDescending(v => v.Key).Select(v => v.Value).FirstOrDefault();
    }

    // For a site that keeps a comment on the newest version until its line changes (GitLab, Bitbucket). sha and line: where it is now.
    public void Place(Discussion d, string sha, int line, int start, DateTime written)
    {
        if (sha == Head || sha == null)
        {
            d.Now = line;
            d.Sha = At(written) ?? Head;
            if (d.Sha != Head) return; // its line in that version is found by comparing the two
        }
        else d.Sha = sha; // the last version that still had the line
        d.Line = line;
        d.Start = start > 0 ? start : line;
    }
}

// Something done in the viewer, kept on this PC until it is pushed to the site.
class Draft
{
    public string Kind = "comment"; // comment, reply, edit, resolve or reopen; draft or ready: the pull request's own state
    public string On, Note; // the Discussion it is about, and its first note; edit: Note.Edit
    public string Path, OldPath; // null: about the whole pull request
    public DiffLine From, To; // the lines commented; null: the whole file
    public string Sha, Base, Start; // PrDetails.Head, Base and Start when it was written
    public string Text, Error; // Error: why its last push failed
    public bool Unfinished; // being written, or it was when the window closed: not pushed until it is saved
    public bool Sending; // saved before it goes: PR Watch may close before the site answers
    public bool Unsure; // the site may have it already: never pushed again before the user looked
    public bool SetsDraft { get { return Kind == "draft" || Kind == "ready"; } }
    public bool OldSide { get { return To != null && To.Kind == '-'; } }

    // What it does, in a few words. on: the discussion it is about, or null.
    public string Name(Discussion on)
    {
        if (SetsDraft) return Kind == "draft" ? "Mark as draft" : "Mark ready for review";
        int line = To == null ? 0 : OldSide ? To.Old : To.New;
        if (Kind == "comment") return "Comment on " + (Path == null ? "the pull request" : Path + (line > 0 ? ":" + line : ""));
        if (Kind == "edit") return "New text of your comment";
        string whose = on == null ? "a comment" : on.Notes[0].Edit != null ? "your comment" : on.Notes[0].Who + "'s comment";
        return (Kind == "reply" ? "Reply to " : Kind == "resolve" ? "Resolve " : "Reopen ") + whose;
    }

    public void Failed(string why, bool maybeDone)
    {
        Sending = false;
        Error = why;
        Unsure = maybeDone && (Kind == "comment" || Kind == "reply"); // resolving twice does no harm
    }
}

// What the viewer remembers of one pull request.
class Kept
{
    public List<string> Viewed = new List<string>(); // Hunk.Mark and FileDiff.Mark
    public Dictionary<string, string> SeenAt = new Dictionary<string, string>(); // per path checked as viewed: PrDetails.Head then
    public List<Draft> Drafts = new List<Draft>();
    public List<Review> Reports = new List<Review>(); // the Claude sessions started on it, newest first
    public List<string> Dismissed = new List<string>(); // Finding.Mark
    public Dictionary<string, Choice> Choices = new Dictionary<string, Choice>(); // per Finding.Mark
    public DateTime Opened;

    public bool Has(FileDiff f) { return f.Marks.All(Viewed.Contains); }

    // Some of it is viewed, or still to view: a file can be both.
    public bool Part(FileDiff f, bool viewed) { return f.Marks.Any(m => Viewed.Contains(m) == viewed); }

    public void Check(FileDiff f, IEnumerable<string> marks, bool on, string head)
    {
        Viewed.RemoveAll(marks.Contains);
        if (on) Viewed.AddRange(marks.Distinct());
        if (Has(f)) SeenAt[f.Path] = head; else if (!on) SeenAt.Remove(f.Path); // unchecked by the user: not "changed since"
    }

    // Checked once, and changed since.
    public bool Changed(FileDiff f) { return SeenAt.ContainsKey(f.Path) && !Has(f); }

    // A new version: what is no longer in it is not viewed anymore. Returns the files this unchecks.
    public List<FileDiff> Refresh(PrDetails d)
    {
        var marks = new HashSet<string>(d.Files.SelectMany(f => f.Marks));
        Viewed.RemoveAll(m => !marks.Contains(m));
        // Nothing left to resolve or reopen: the thread is gone, or already so on the site.
        Drafts.RemoveAll(x => (x.Kind == "resolve" || x.Kind == "reopen") && !x.Sending && !d.Discussions.Any(t => t.Id == x.On && t.Resolved != (x.Kind == "resolve")));
        Drafts.RemoveAll(x => x.SetsDraft && !x.Sending && d.Draft == (x.Kind == "draft"));
        return d.Files.Where(Changed).ToList();
    }

    public int ToPush { get { return Drafts.Count(d => !d.Unfinished); } }
}

class ViewerState { public Dictionary<string, Kept> Prs = new Dictionary<string, Kept>(); } // per Pr.Key

// What became of the code a discussion is about, since it was written.
class Area
{
    public List<Hunk> Near = new List<Hunk>(); // the changes on its lines or next to them
    public int Others; // changes elsewhere in the file
    public bool Gone; // the file is no longer there
    public int Now; // where to show it in the newest version
    public List<DiffLine> Code = new List<DiffLine>(); // the lines commented, as they were
}

static class Diff
{
    const int Reach = 3; // lines around the commented ones where a change counts as an answer to it

    public static string Hash(string text)
    {
        using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
    }

    public static List<string> Lines(string text)
    {
        List<string> lines = (text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        if (lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1); // what follows the last line's end
        return lines;
    }

    // Whether unchanged lines from..to, on screen somewhere in first..last between two hunks, go with a hunk that is shown: one they
    // touch, else the nearest. above, below: whether these are shown; null: no hunk on that side.
    public static bool Stays(int first, int last, int from, int to, bool? above, bool? below)
    {
        bool up = above != null && from == first, down = below != null && to == last;
        if (up || down) return up && above.Value || down && below.Value;
        if (above == null || below == null) return (above ?? below) == true;
        return from - first <= last - to ? above.Value : below.Value;
    }

    static readonly Regex header = new Regex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@ ?(.*)$");

    // The hunks of one file's patch.
    public static List<Hunk> Hunks(string patch)
    {
        var hunks = new List<Hunk>();
        string[] lines = (patch ?? "").Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            Match m = header.Match(lines[i].TrimEnd('\r'));
            if (m.Success) hunks.Add(ReadHunk(lines, ref i, m)); else i++;
        }
        return hunks;
    }

    // The hunk whose @@ line is lines[i]; i ends after it. Its counts say where it stops: a removed "-- x" line looks like a file header.
    static Hunk ReadHunk(string[] lines, ref int i, Match m)
    {
        Func<int, int> number = g => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 1;
        var h = new Hunk { Old = number(1), New = number(3), Title = m.Groups[5].Value };
        int o = h.Old, n = h.New, oldLeft = number(2), newLeft = number(4);
        for (i++; i < lines.Length && (oldLeft > 0 || newLeft > 0); i++)
        {
            char kind = lines[i].TrimEnd('\r').Length == 0 ? ' ' : lines[i][0];
            if (kind == '\\') continue; // "\ No newline at end of file"
            if (kind != ' ' && kind != '+' && kind != '-') break;
            h.Lines.Add(new DiffLine { Kind = kind, Old = o, New = n, Text = lines[i].Length == 0 ? "" : lines[i].Substring(1).TrimEnd('\r') });
            if (kind != '+') { o++; oldLeft--; }
            if (kind != '-') { n++; newLeft--; }
        }
        Heat(h.Lines);
        return h;
    }

    // The files of a whole "git diff".
    public static List<FileDiff> Files(string text)
    {
        var files = new List<FileDiff>();
        string[] lines = (text ?? "").Split('\n');
        FileDiff f = null;
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i].TrimEnd('\r');
            Match m = header.Match(line);
            if (f != null && m.Success) { f.Hunks.Add(ReadHunk(lines, ref i, m)); continue; }
            i++;
            if (line.StartsWith("diff --git "))
            {
                files.Add(f = new FileDiff());
                // a/path b/path, the same path twice: the lines below only repeat it when the file has changed lines
                string both = line.Substring(11);
                if (both.StartsWith("\"")) f.Path = f.OldPath = PathOf(both.Substring(0, Math.Max(1, both.IndexOf("\" ", StringComparison.Ordinal) + 1)));
                else if (both.Length > 5) f.Path = f.OldPath = both.Substring(2, (both.Length - 1) / 2 - 2);
            }
            if (f == null) continue;
            if (line.StartsWith("new file")) f.Status = "added";
            else if (line.StartsWith("deleted file")) f.Status = "deleted";
            else if (line.StartsWith("rename from ")) { f.Status = "renamed"; f.OldPath = PathOf(line.Substring(12), 0); }
            else if (line.StartsWith("rename to ")) f.Path = PathOf(line.Substring(10), 0);
            else if (line.StartsWith("--- ") && !line.EndsWith("/dev/null")) f.OldPath = PathOf(line.Substring(4));
            else if (line.StartsWith("+++ ") && !line.EndsWith("/dev/null")) f.Path = PathOf(line.Substring(4));
            else if (line.StartsWith("index ")) f.Blob = line.Substring(6).Split(' ')[0].Split('.').Last();
            else if (line.StartsWith("Binary files ") || line.StartsWith("GIT binary patch")) f.Binary = true;
        }
        return files;
    }

    // A path as git writes it: after a/ or b/ (skip characters), quoted with octal bytes when it has more than plain ASCII.
    static string PathOf(string s, int skip = 2)
    {
        s = s.TrimEnd('\t');
        if (s.StartsWith("\"") && s.EndsWith("\"") && s.Length > 1)
        {
            var bytes = new List<byte>();
            for (int i = 1; i < s.Length - 1; i++)
            {
                if (s[i] != '\\') { bytes.AddRange(Encoding.UTF8.GetBytes(s[i].ToString())); continue; }
                char c = s[++i];
                if (c >= '0' && c <= '7' && i + 2 < s.Length) { bytes.Add(Convert.ToByte(s.Substring(i, 3), 8)); i += 2; }
                else bytes.Add((byte)(c == 't' ? '\t' : c == 'n' ? '\n' : c));
            }
            s = Encoding.UTF8.GetString(bytes.ToArray());
        }
        return s.Length > skip ? s.Substring(skip) : s;
    }

    // Marks what differs inside each removed line and the added one that takes its place.
    static void Heat(List<DiffLine> lines)
    {
        for (int i = 0; i < lines.Count;)
        {
            int plus = i;
            while (plus < lines.Count && lines[plus].Kind == '-') plus++;
            int end = plus;
            while (end < lines.Count && lines[end].Kind == '+') end++;
            for (int k = 0; i + k < plus && plus + k < end; k++)
            {
                string a = lines[i + k].Text, b = lines[plus + k].Text;
                int head = 0, tail = 0, most = Math.Min(a.Length, b.Length);
                while (head < most && a[head] == b[head]) head++;
                while (tail < most - head && a[a.Length - 1 - tail] == b[b.Length - 1 - tail]) tail++;
                if ((a.Substring(0, head) + a.Substring(a.Length - tail)).Trim().Length * 3 < Math.Max(a.Trim().Length, b.Trim().Length)) continue; // another line altogether
                lines[i + k].HotFrom = lines[plus + k].HotFrom = head;
                lines[i + k].HotTo = a.Length - tail;
                lines[plus + k].HotTo = b.Length - tail;
            }
            i = Math.Max(end, i + 1);
        }
    }

    // The hunk without the lines that only changed their spaces.
    public static Hunk IgnoreSpace(Hunk h)
    {
        var result = new Hunk { Old = h.Old, New = h.New, Title = h.Title, Mark = h.Mark };
        Func<DiffLine, string> bare = l => Regex.Replace(l.Text, @"\s+", "");
        for (int i = 0; i < h.Lines.Count;)
        {
            if (h.Lines[i].Kind == ' ') { result.Lines.Add(h.Lines[i++]); continue; }
            List<DiffLine> block = h.Lines.Skip(i).TakeWhile(l => l.Kind != ' ').ToList();
            i += block.Count;
            List<DiffLine> gone = block.Where(l => l.Kind == '-').ToList(), come = block.Where(l => l.Kind == '+').ToList();
            int g = 0, c = 0;
            foreach (int[] pair in Common(gone.Select(bare).ToList(), come.Select(bare).ToList()).Concat(new[] { new[] { gone.Count, come.Count } }))
            {
                while (g < pair[0]) result.Lines.Add(gone[g++]);
                while (c < pair[1]) result.Lines.Add(come[c++]);
                if (g < gone.Count && c < come.Count) result.Lines.Add(new DiffLine { Old = gone[g++].Old, New = come[c].New, Text = come[c++].Text });
            }
        }
        return result;
    }

    const int MaxEdits = 2000; // shortcut: files with more changed lines than this show their middle as replaced whole; raise it if that shows

    // The lines a and b share, as (index in a, index in b), in order: the shortest edit script (Myers).
    public static List<int[]> Common(IList<string> a, IList<string> b)
    {
        var pairs = new List<int[]>();
        int start = 0, endA = a.Count, endB = b.Count;
        while (start < endA && start < endB && a[start] == b[start]) { pairs.Add(new[] { start, start }); start++; }
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        if (endA > start && endB > start) pairs.AddRange(Middle(a, b, start, endA - start, endB - start));
        for (int i = 0; endA + i < a.Count; i++) pairs.Add(new[] { endA + i, endB + i });
        return pairs;
    }

    static List<int[]> Middle(IList<string> a, IList<string> b, int start, int n, int m)
    {
        var pairs = new List<int[]>();
        int max = Math.Min(n + m, MaxEdits), zero = max + 1;
        var v = new int[2 * max + 3]; // per diagonal k = x - y: the furthest x reached
        var trace = new List<int[]>(); // v's used part after each number of edits
        for (int d = 0; d <= max; d++)
        {
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[zero + k - 1] < v[zero + k + 1]) ? v[zero + k + 1] : v[zero + k - 1] + 1, y = x - k;
                while (x < n && y < m && a[start + x] == b[start + y]) { x++; y++; }
                v[zero + k] = x;
                if (x < n || y < m) continue;
                for (int e = d; e >= 0; e--) // back to the start
                {
                    int px = 0, py = 0;
                    if (e > 0)
                    {
                        int[] was = trace[e - 1];
                        int q = x - y, at = e - 1;
                        int pk = q == -e || (q != e && was[at + q - 1] < was[at + q + 1]) ? q + 1 : q - 1;
                        px = was[at + pk];
                        py = px - pk;
                    }
                    while (x > px && y > py) { x--; y--; pairs.Add(new[] { start + x, start + y }); }
                    x = px;
                    y = py;
                }
                pairs.Reverse();
                return pairs;
            }
            var used = new int[2 * d + 1];
            Array.Copy(v, zero - d, used, 0, used.Length);
            trace.Add(used);
        }
        return pairs;
    }

    // Two versions of a file as one list of lines, unchanged ones included.
    public static List<DiffLine> All(IList<string> a, IList<string> b, List<int[]> common)
    {
        var all = new List<DiffLine>();
        int i = 0, j = 0;
        foreach (int[] pair in common.Concat(new[] { new[] { a.Count, b.Count } }))
        {
            while (i < pair[0]) all.Add(new DiffLine { Kind = '-', Old = i + 1, New = j + 1, Text = a[i++] });
            while (j < pair[1]) all.Add(new DiffLine { Kind = '+', Old = i + 1, New = j + 1, Text = b[j++] });
            if (i < a.Count && j < b.Count) all.Add(new DiffLine { Old = ++i, New = ++j, Text = b[j - 1] });
        }
        Heat(all);
        return all;
    }

    // The changes in it, each with 3 lines around.
    public static List<Hunk> Cut(List<DiffLine> all)
    {
        var hunks = new List<Hunk>();
        int end = -1; // of the last hunk
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Kind == ' ') continue;
            int from = Math.Max(i - 3, end + 1), to = Math.Min(i + 3, all.Count - 1);
            if (hunks.Count == 0 || from > end + 1) hunks.Add(new Hunk { Title = "" });
            for (int k = from; k <= to; k++) hunks.Last().Lines.Add(all[k]);
            end = to;
        }
        foreach (Hunk h in hunks)
        {
            h.Old = h.Lines[0].Old - (h.OldCount == 0 ? 1 : 0);
            h.New = h.Lines[0].New - (h.NewCount == 0 ? 1 : 0);
        }
        return hunks;
    }

    public static List<Hunk> Between(string old, string now)
    {
        List<string> a = Lines(old), b = Lines(now);
        return Cut(All(a, b, Common(a, b)));
    }

    // Where a line of the first version is in the second, both counted from 1; 0: it is gone.
    public static int Map(List<int[]> common, int line, bool back = false)
    {
        int from = back ? 1 : 0;
        return common.Where(p => p[from] == line - 1).Select(p => p[1 - from] + 1).FirstOrDefault();
    }

    // The same, or where the nearest line after it (else before it) went.
    static int Nearest(List<int[]> common, int line)
    {
        int[] pair = common.FirstOrDefault(p => p[0] >= line - 1) ?? common.LastOrDefault();
        return pair == null ? 1 : pair[1] + 1;
    }

    // The line of a file with that number in its new (or old) version, in a hunk or between two; its text is only known in a hunk.
    public static DiffLine LineAt(FileDiff f, int number, bool old = false)
    {
        int delta = 0; // old number minus new, after the hunks passed so far
        foreach (Hunk h in f.Hunks)
        {
            if (number < (old ? h.OldFirst : h.First)) break;
            DiffLine line = h.Lines.FirstOrDefault(l => old ? l.Kind != '+' && l.Old == number : l.Kind != '-' && l.New == number);
            if (line != null) return line;
            delta = h.OldFirst + h.OldCount - h.First - h.NewCount;
        }
        return new DiffLine { Old = old ? number : number + delta, New = old ? number - delta : number };
    }

    // Every line of a file: its hunks and, between them, its new version. lines: null when that was not read, then only the hunks.
    public static IEnumerable<DiffLine> Every(IEnumerable<Hunk> hunks, List<string> lines)
    {
        int next = 1, shift = 0, count = lines == null ? 0 : lines.Count;
        foreach (Hunk h in hunks)
        {
            for (; next < h.First && next <= count; next++) yield return new DiffLine { Old = next + shift, New = next, Text = lines[next - 1] };
            foreach (DiffLine l in h.Lines) yield return l;
            next = h.First + h.NewCount;
            shift = h.OldFirst + h.OldCount - next;
        }
        for (; next <= count; next++) yield return new DiffLine { Old = next + shift, New = next, Text = lines[next - 1] };
    }

    // From the top of a file to its end, removed lines before what replaces them.
    public static int Compare(DiffLine a, DiffLine b)
    {
        int c = a.New.CompareTo(b.New);
        if (c == 0) c = (a.Kind == '-' ? 0 : 1).CompareTo(b.Kind == '-' ? 0 : 1);
        return c != 0 ? c : a.Old.CompareTo(b.Old);
    }

    // Where what is in a line, in upper or lower case alike.
    public static IEnumerable<int> Places(string text, string what)
    {
        if (string.IsNullOrEmpty(text) || what.Length == 0) yield break;
        for (int at = 0; (at = text.IndexOf(what, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += what.Length) yield return at;
    }

    public static List<Hit> Search(FileDiff f, IEnumerable<DiffLine> lines, string what)
    {
        return lines.SelectMany(l => Places(l.Text, what).Select(at => new Hit { File = f, Line = l, At = at })).ToList();
    }

    // Where the word around a place in a line starts and ends; the same place twice: no word there.
    public static int[] Word(string text, int at)
    {
        Func<int, bool> part = i => i >= 0 && i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');
        int a = at, b = at;
        while (part(a - 1)) a--;
        while (part(b)) b++;
        return new[] { a, b };
    }

    // What became of the code d is about. was: the file in the version d was written on; now: in the newest one (null: gone); before:
    // on the old side, only needed when d is on it.
    public static Area Trace(Discussion d, string was, string now, string before)
    {
        var area = new Area { Now = d.Now, Gone = now == null };
        List<string> a = Lines(was), b = Lines(now);
        List<int[]> common = Common(a, b);
        int line = d.Line, start = d.Start;
        if (d.Old) // a removed line: what matters is the code around the place it was removed from
        {
            line = start = Nearest(Common(Lines(before), a), Math.Max(1, line > 0 ? line : d.Now));
            area.Now = d.Now;
        }
        else if (line == 0) line = Map(common, d.Now, true); // the site only told where it is now
        if (line == 0) return area;
        if (start == 0) start = line;
        if (!d.Old && area.Now == 0) // its line is gone: on the last of those that took its place, else on the one before
        {
            int[] next = common.FirstOrDefault(p => p[0] >= line);
            area.Now = Math.Max(1, next == null ? b.Count : next[1]);
        }
        for (int i = Math.Max(1, Math.Max(start, line - 9)); i <= Math.Min(line, a.Count) && !d.Old; i++) area.Code.Add(new DiffLine { New = i, Text = a[i - 1] });
        foreach (Hunk h in Cut(All(a, b, common)))
        {
            bool near = h.Lines.Any(l => l.Kind != ' ' && l.Old >= start - Reach && l.Old <= line + Reach + (l.Kind == '+' ? 1 : 0));
            if (near) area.Near.Add(h); else area.Others++;
        }
        return area;
    }

    // Moves a comment not pushed yet from the version it was written on to the newest one. False: its code changed, it stays on the old one.
    // was and now: the file in both versions, on the side the comment is on.
    public static bool Move(Draft d, FileDiff f, PrDetails details, string was, string now)
    {
        List<int[]> common = Common(Lines(was), Lines(now));
        Func<DiffLine, DiffLine> moved = l =>
        {
            int to = Map(common, d.OldSide ? l.Old : l.New);
            return to == 0 ? null : LineAt(f, to, d.OldSide);
        };
        DiffLine last = moved(d.To), first = d.From == null ? last : moved(d.From);
        if (last == null || first == null || (last.Kind == '-') != d.OldSide) return false;
        d.To = last;
        d.From = first;
        d.Sha = details.Head;
        d.Base = details.Base;
        d.Start = details.Start;
        return true;
    }
}

// One exchange in a Claude session: what the user typed (null: PR Watch's own first message) and what Claude answered in the end.
class Turn { public string Ask, Answer; public DateTime At; } // At: when it was answered

// Something Claude's review found. Path and Line: where, when it is in the pull request's files.
class Finding
{
    public string Title, Text, Section, Path, Mark; // Title: "" when Claude only gave its place
    public string Number; // in the report; null: none
    public Choice Choice; // what the user answers, for the Claude it is sent to
    public int Line, To;
    public bool Old; // commits came after it: its line may have moved
    public string Weight { get { return Regex.IsMatch(Section + " " + Title, @"(?i)\b(must|block\w*|critical|high|severe)\b") ? "high" : Regex.IsMatch(Section + " " + Title, @"(?i)\b(should|medium|important)\b") ? "medium" : "low"; } }

    // The comment to post for it: the one Claude suggests when it does, else the finding itself.
    public string Comment
    {
        get
        {
            Match m = Regex.Match(Text, @"(?is)\*\*(?:suggested|draft|proposed)\s+comment[^*]*\*\*:?\s*(.+)$");
            if (m.Success) return Regex.Replace(m.Groups[1].Value, @"(?m)^\s*> ?", "").Trim().Trim('"', '“', '”', '«', '»').Trim();
            return Title == "" ? Text : "**" + Title + "**" + (Text.Length > 0 ? "\n\n" + Text : "");
        }
    }
}

// What the user answers to a finding. Do: fix, ignore, explain or investigate, null: unanswered, it is still being thought over. Say: more about it. Sent: the last Do that Claude got.
class Choice
{
    public string Do, Say, Sent;
    public bool Drops { get { return Do == "ignore" && string.IsNullOrWhiteSpace(Say); } } // without a reason: nothing to check
}

class Piece { public Finding Finding; public string Text; } // of a report: a finding, or the text between two

static class Report
{
    static readonly string Projects = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    // The file Claude Code writes a session to, whatever its folder; it stays after the session ends. null: none.
    public static string FileOf(string session)
    {
        Guid id; // it becomes a file name
        if (!Guid.TryParse(session, out id) || !Directory.Exists(Projects)) return null;
        return Directory.GetDirectories(Projects).Select(d => Path.Combine(d, session + ".jsonl")).FirstOrDefault(File.Exists);
    }

    // The folder a session was started in, the only one Claude Code finds it from; null: the session left nothing on this PC.
    public static string FolderOf(string session)
    {
        string file = FileOf(session);
        if (file == null) return null;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8)) return StartedIn(Each(reader));
    }

    public static string StartedIn(IEnumerable<string> lines)
    {
        foreach (string line in lines.Where(l => l.Contains("\"cwd\":")))
        {
            string folder;
            try { folder = J.S(J.Parse(line), "cwd"); }
            catch (Exception) { continue; } // the last line, being written
            if (folder != null) return folder; // else it was in some text
        }
        return null;
    }

    public static List<Turn> Read(string file)
    {
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) // Claude may be writing it
        using (var reader = new StreamReader(stream, Encoding.UTF8)) return Turns(Each(reader));
    }

    static IEnumerable<string> Each(TextReader reader)
    {
        for (string line = reader.ReadLine(); line != null; line = reader.ReadLine()) yield return line;
    }

    public static List<Turn> Turns(IEnumerable<string> lines)
    {
        var turns = new List<Turn>();
        foreach (string line in lines)
        {
            if (!line.Contains("\"type\":\"user\"") && !line.Contains("\"type\":\"text\"")) continue; // most of it is tools' work
            object o;
            try { o = J.Parse(line); }
            catch (Exception) { continue; } // the last line, being written
            string type = J.S(o, "type");
            if ((type != "user" && type != "assistant") || J.B(o, "isSidechain") || J.B(o, "isMeta")) continue;
            object content = J.At(o, "message.content");
            string text = content as string ?? string.Join("\n", J.L(content, null).Where(b => J.S(b, "type") == "text").Select(b => J.S(b, "text")));
            if (text.Trim().Length == 0) continue;
            if (type == "user" && !text.StartsWith("<")) turns.Add(new Turn { Ask = turns.Count == 0 ? null : text }); // <…>: a command or a notice, not typed
            // The last text is the answer, unless it is only a word after the real one.
            if (type == "assistant" && turns.Count > 0 && (turns.Last().Answer == null || text.Length * 3 > turns.Last().Answer.Length)) { turns.Last().Answer = text; turns.Last().At = J.T(o, "timestamp"); }
        }
        return turns.Where(t => t.Answer != null).ToList();
    }

    // Where to look for the findings: a whole report first. It has headings, and answers what PR Watch asked or says it is a review; an answer
    // that only goes over some of its points does not replace it.
    public static IEnumerable<Turn> NewestFirst(IEnumerable<Turn> turns) { return turns.Reverse().OrderByDescending(Whole); }

    static int Whole(Turn t)
    {
        return Regex.Matches(t.Answer, "(?m)^#{1,6} ").Count < 2 ? 0 : t.Ask == null || t.Ask.StartsWith(Reviewer.RedoStart) || Regex.IsMatch(t.Answer, @"(?im)^# .*\breview") ? 2 : 1;
    }

    static readonly Regex bad = new Regex(@"(?i)\bnot (?:yet |quite )?(?:ready|mergeable)|(?<!\bno |\bwithout )\bchanges? (?:(?:is|are) )?(?:needed|requested|required)|\brequest(?:s|ing)? changes|\b(?:do not|don't) merge|\bneeds? (?:some |small )?(?:changes|work|fixes)"
        + @"|\b(?:must|should) (?:change|be (?:fixed|changed))|\b(?:after|once|when|if|as soon as)\b.*(?:fix|chang|address)|\bfix\w*\b.*\b(?:first|before)\b|\bbefore (?:merging|the merge|it (?:is merged|merges)|taking it out)");
    static readonly Regex good = new Regex(@"(?i)\bready (?:to (?:merge|go)|for (?:\w+ ){0,3}review)|\bgood to (?:merge|go)|\bcan (?:be )?merged?\b|\bapproved?\b|\blgtm\b|\bmergeable\b|\bstart your (?:\w+ )?review");

    // What the first sentence that takes a side says: true, ready to merge; false, changes requested; null: none does.
    static bool? Side(string text)
    {
        string said = Regex.Split(text, @"[.!?](?=[\s*]|$)|\r?\n").FirstOrDefault(x => bad.IsMatch(x) || good.IsMatch(x));
        return said == null ? (bool?)null : !bad.IsMatch(said);
    }

    // Claude's last verdict on the pull request, in its report or in what it answered since; from: the answer that gives it.
    public static bool? Verdict(List<Turn> turns, out Turn from)
    {
        foreach (Turn t in Enumerable.Reverse(turns))
        {
            from = t;
            foreach (Match m in Regex.Matches(t.Answer, @"(?i)\bverdict\b").Cast<Match>().Reverse())
            {
                bool? said = Side(t.Answer.Substring(m.Index, Math.Min(400, t.Answer.Length - m.Index)));
                if (said != null) return said;
            }
            bool? lead = Side(t.Answer.Substring(0, Math.Min(300, t.Answer.Length)));
            if (lead != null) return lead;
        }
        from = null;
        return null;
    }

    // A place in the code, as Claude writes it: src/app.cs:12, app.cs:12-15.
    public static readonly Regex Ref = new Regex(@"([\w.@+\-/\\]+\.\w+):~?(\d+)(?:\s?[-–]\s?(\d+))?");
    static readonly Regex starts = new Regex(@"^(?:#{2,6}\s+(?:\*\*)?|\*\*)\d+[.)](?!\d)\s*|^\d+[.)]\s+\*\*(?=.*:~?\d)|^[-*] \*\*(?=`?[\w.@+\-/\\]+\.\w+:~?\d)"), heading = new Regex(@"^#{1,6}\s+(.*)$");
    static readonly Regex lineOnly = new Regex(@"`:(\d+)(?:\s?[-–]\s?(\d+))?`"); // in the file named before
    static readonly Regex placeFirst = new Regex(@"^[\s(—–-]*(?:`?" + Ref + "`?|" + lineOnly + @")\)?[:.,]?[ \t]*(?=\r?\n|$)");
    static readonly Regex notFindings = new Regex(@"(?i)done well|well done|verdict|checked|verified|draft|limit|\babout\b|to post|\bnot (?:check|test|verify|run)|^(?:already )?(?:fixed|done)\b");
    // A section whose plain lists are things to fix too: Claude rarely numbers the small ones.
    static readonly Regex toFix = new Regex(@"(?i)^(?!.*\b(?:review|summary|overview|recap|level|comments?)\b).*\b(?:must|should|could|findings?|issues?|problems?|bugs?|nit(?:s|picks?)?|nice[ -]to|optional|minor|block\w*|critical|major|high|medium|low"
        + @"|improve\w*|suggest\w*|recommend\w*|concerns?|missing|points? left|already there|pre-?existing|small(?:er)? (?:points?|things?|issues?|cleanups?|details?|remarks?|fixes|changes)|to (?:fix|change|confirm|improve|address|consider))\b");
    // A line in bold that only names such a section, with a number or not: **Should fix**, **7. Minor**.
    static readonly Regex group = new Regex(@"(?i)^(?:#{1,6}\s+)?\*\*(?:\d+[.)]\s*)?((?:(?:must|should|could)(?: be)? (?:fix(?:ed)?|change[d]?|do|have)(?: before \w+| first)?|to (?:fix|change|confirm)|nit(?:s|picks?)?|nice[ -]to[ -]haves?|minor|optional|blockers?"
        + @"|(?:small(?:er)?|minor|optional|other) (?:points?|things?|issues?|cleanups?|details?|remarks?|fixes|changes|nits))\s*(?:\([^)*]*\))?)\s*:?\s*\*\*\s*:?\s*$");
    static readonly Regex item = new Regex(@"^(?:([-*+•–—])|\d+[.)])\s+(?:\[[ xX]\]\s+)?(?=\S)"), number = new Regex(@"^\W*(\d+)[.)](?!\d)"), numbered = new Regex(@"^(?:\*\*\d+[.)]\*\*|(\*\*)?\d+[.)](?!\d))\s*");
    static readonly Regex titled = new Regex(@"^\*\*([^*]+?)(?:[:.]\*\*|\*\*(?=\s*(?:$|[:(—–-])))"), nothing = new Regex(@"(?i)^\W*(?:none|n/?a|nothing(?: \w+){0,2})\W*$");

    // A report cut into its findings and the rest. A finding: numbered in bold or as a heading, a bullet that starts with a place in the code, or
    // any item of a list, numbered or not, right under a section of things to fix.
    public static List<Piece> Pieces(string report, List<FileDiff> files)
    {
        var pieces = new List<Piece>();
        string section = "", before = "x";
        bool fence = false, fix = false; // fix: in a section of things to fix, or in one under it
        int depth = 0, inside = 0; // the level of that section; how far the lines of the last item are indented
        char list = ' '; // what the last finding is an item of: - a bullet, 1 a plain numbered list, x none (the lists after it are its own)
        foreach (string line in Regex.Split(report ?? "", "\r?\n"))
        {
            if (line.TrimStart().StartsWith("```")) fence = !fence;
            bool gap = before.Trim().Length == 0;
            before = line;
            Match title = heading.Match(line), start = starts.Match(line), alone = group.Match(line), entry = item.Match(line);
            Piece last = pieces.LastOrDefault();
            bool open = last == null || last.Finding == null;
            char kind = !entry.Success ? 'x' : entry.Groups[1].Success ? '-' : '1';
            bool starting = start.Success && !notFindings.IsMatch(section) && (kind != '-' || open || list == '-'), listed = fix && entry.Success && (open || list == kind) && !nothing.IsMatch(line.Substring(entry.Length));
            if (!fence && !alone.Success && (starting || listed))
            {
                Match no = number.Match(line);
                var f = new Finding { Section = section, Number = no.Success ? no.Groups[1].Value : null };
                string rest = line.Substring(starting ? start.Length : entry.Length);
                if (starting)
                {
                    int close = line.StartsWith("#") ? -1 : rest.IndexOf("**", StringComparison.Ordinal); // what is in bold is its title
                    f.Title = close < 0 ? rest.Replace("**", "") : rest.Substring(0, close);
                    rest = close < 0 ? "" : rest.Substring(close + 2);
                }
                else
                {
                    rest = numbered.Replace(rest, "$1");
                    Match bold = titled.Match(rest);
                    f.Title = bold.Groups[1].Value;
                    rest = rest.Substring(bold.Length);
                }
                f.Title = f.Title.Trim().TrimEnd(':');
                pieces.Add(new Piece { Finding = f, Text = rest.TrimStart(' ', ',', ':', ';').TrimEnd() });
                list = kind;
                inside = entry.Length;
                continue;
            }
            bool head = !fence && (title.Success || alone.Success);
            if (head)
            {
                section = alone.Success ? alone.Groups[1].Value : title.Groups[1].Value;
                int level = title.Success ? line.IndexOf(' ') : 7; // in bold only: under any heading
                bool says = alone.Success || toFix.IsMatch(section), was = fix;
                fix = !notFindings.IsMatch(section) && (says || (fix && depth > 1 && level > depth));
                if (title.Success ? says || !fix : !was) depth = level;
            }
            // After the bullets, a paragraph is no longer about the last one.
            bool after = !open && list == '-' && gap && !fence && line.Length > 0 && !char.IsWhiteSpace(line[0]) && !line.StartsWith(">") && !line.StartsWith("```");
            if (last == null || (!open && (head || after))) pieces.Add(new Piece { Text = line });
            else last.Text += "\n" + (!open && inside > 0 && line.Length > inside && line.Substring(0, inside).Trim().Length == 0 ? line.Substring(inside) : line);
        }
        FileDiff named = null;
        foreach (Piece p in pieces)
        {
            Finding f = p.Finding;
            if (f == null)
            {
                named = Ref.Matches(p.Text).Cast<Match>().Select(m => Find(files, m.Groups[1].Value)).LastOrDefault(x => x != null) ?? named;
                continue;
            }
            f.Text = p.Text.Trim();
            f.Mark = Diff.Hash(f.Title + "\n" + f.Text);
            string said = f.Title + "\n" + f.Text;
            Match at = Ref.Matches(said).Cast<Match>().FirstOrDefault(m => Find(files, m.Groups[1].Value) != null);
            if (at != null) named = Find(files, at.Groups[1].Value);
            else if (named == null || Ref.IsMatch(said) || !(at = lineOnly.Match(said)).Success) continue;
            Group line = at.Groups[at.Groups.Count - 2], to = at.Groups[at.Groups.Count - 1]; // the last two of both patterns
            f.Path = named.Path;
            f.Line = int.Parse(line.Value);
            f.To = to.Success ? Math.Max(f.Line, int.Parse(to.Value)) : f.Line;
            f.Text = placeFirst.Replace(f.Text, "").Trim(); // its place is shown apart
            if (placeFirst.Match(f.Title).Length == f.Title.Length) f.Title = "";
        }
        return pieces;
    }

    // The pull request's file Claude means: it may write its name only.
    public static FileDiff Find(List<FileDiff> files, string path)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        return files.FirstOrDefault(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(f => f.Path.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase));
    }
}

static class DiffTest
{
    public static void Run(Action<bool, string> check)
    {
        Func<IEnumerable<DiffLine>, string> show = lines => string.Join("|", lines.Select(l => l.Kind + (l.Kind == '+' ? "" : l.Old.ToString()) + (l.Kind == '-' ? "" : ":" + l.New) + l.Text));
        List<Hunk> hunks = Diff.Hunks("@@ -1,3 +1,4 @@ class A\n a\n-int x = 1;\n+int x = 2;\n+b\n c\n\\ No newline at end of file\n@@ -10 +11,0 @@\n--- gone\n");
        check(hunks.Count == 2 && show(hunks[0].Lines) == " 1:1a|-2int x = 1;|+:2int x = 2;|+:3b| 3:4c" && hunks[0].Title == "class A", "hunk lines");
        check(show(hunks[1].Lines) == "-10-- gone" && hunks[1].First == 12, "a removed line that looks like a header");
        check(hunks[0].Lines[1].HotFrom == 8 && hunks[0].Lines[2].HotTo == 9 && hunks[0].Lines[3].HotTo == 0, "changed part of a line");

        List<FileDiff> files = Diff.Files("diff --git a/src/a.cs b/src/a.cs\nindex 111..222 100644\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -1 +1 @@\n--- a/x\n+++ b/x\n"
            + "diff --git a/old name.txt b/new name.txt\nsimilarity index 100%\nrename from old name.txt\nrename to new name.txt\n"
            + "diff --git a/i.png b/i.png\nnew file mode 100644\nindex 000..333\nBinary files /dev/null and b/i.png differ\n"
            + "diff --git \"a/\\303\\251.txt\" \"b/\\303\\251.txt\"\ndeleted file mode 100644\nindex 444..000\n--- \"a/\\303\\251.txt\"\n+++ /dev/null\n@@ -1 +0,0 @@\n-x\n");
        check(files.Count == 4 && files[0].Path == "src/a.cs" && files[0].Added == 1 && files[0].Removed == 1 && files[0].Blob == "222", "git diff: a file");
        check(files[1].Status == "renamed" && files[1].OldPath == "old name.txt" && files[1].Path == "new name.txt", "git diff: a rename");
        check(files[2].Binary && files[2].Status == "added" && files[2].Path == "i.png" && files[3].Status == "deleted" && files[3].Path == "é.txt", "git diff: binary, deleted, quoted");

        List<string> newest = "z a|a|int x = 2;|b|c|d|A a".Split('|').ToList();
        List<Hunk> around = Diff.Hunks("@@ -2,3 +2,4 @@\n a\n-int x = 1;\n+int x = 2;\n+b\n c\n");
        check(show(Diff.Every(around, newest)) == " 1:1z a| 2:2a|-3int x = 1;|+:3int x = 2;|+:4b| 4:5c| 5:6d| 6:7A a", "every line of a file");
        Func<string, string> places = what => string.Join(" ", Diff.Search(null, Diff.Every(around, newest), what).Select(h => h.Line.New + (h.Line.Kind == '-' ? "-" : "") + ":" + h.At));
        check(places("a") == "1:2 2:0 7:0 7:2" && places("INT X") == "3-:0 3:0" && places("nope") == "" && places("") == "", "search in a file");
        check(string.Join(" ", Diff.Places("aaaa", "aa")) == "0 2" && Diff.Search(null, Diff.Every(around, null), "z").Count == 0, "search without the whole file");
        List<DiffLine> mixed = Diff.Every(around, newest).Reverse().OrderBy(l => l, Comparer<DiffLine>.Create(Diff.Compare)).ToList();
        check(show(mixed) == show(Diff.Every(around, newest)), "lines in the order of the file");
        check(string.Join(",", Diff.Word("a my_var2.b", 5)) == "2,9" && string.Join(",", Diff.Word("a my_var2.b", 9)) == "2,9" && string.Join(",", Diff.Word("a  b", 2)) == "2,2", "word around a place");

        // Rebuilding both sides from the comparison of random files proves it right, whatever it finds in common.
        var random = new Random(1);
        bool same = true;
        for (int n = 0; n < 300 && same; n++)
        {
            Func<List<string>> file = () => Enumerable.Range(0, random.Next(30)).Select(i => ((char)('a' + random.Next(4))).ToString()).ToList();
            List<string> a = file(), b = file();
            List<DiffLine> all = Diff.All(a, b, Diff.Common(a, b));
            same = all.Where(l => l.Kind != '+').Select(l => l.Text).SequenceEqual(a) && all.Where(l => l.Kind != '-').Select(l => l.Text).SequenceEqual(b)
                && all.Where(l => l.Kind != '+').Select(l => l.Old).SequenceEqual(Enumerable.Range(1, a.Count)) && all.Where(l => l.Kind != '-').Select(l => l.New).SequenceEqual(Enumerable.Range(1, b.Count));
        }
        check(same, "comparison rebuilds both files");
        check(Diff.Common("a b c d".Split(' '), "a x c d".Split(' ')).Count == 3 && Diff.Common("a b c a b b a".Split(' '), "c b a b a c".Split(' ')).Count == 4, "comparison is the shortest");

        string was = string.Join("\n", Enumerable.Range(1, 40).Select(i => "line " + i)) + "\n";
        string now = was.Replace("line 2\n", "line 2\nnew\n").Replace("line 20\n", "line twenty\n");
        List<Hunk> between = Diff.Between(was, now);
        check(between.Count == 2 && between[0].First == 1 && between[1].OldFirst == 17 && between[1].First == 18, "hunks between two versions");
        var file1 = new FileDiff { Path = "f", Hunks = between };
        check(Diff.LineAt(file1, 30).Old == 29 && Diff.LineAt(file1, 29, true).New == 30 && Diff.LineAt(file1, 21).Kind == '+' && Diff.LineAt(file1, 1).Old == 1, "line between hunks");

        Area touched = Diff.Trace(new Discussion { Line = 20, Start = 19 }, was, now, null), away = Diff.Trace(new Discussion { Line = 30, Start = 30 }, was, now, null),
            told = Diff.Trace(new Discussion { Now = 31 }, was, now, null), removed = Diff.Trace(new Discussion { Old = true, Line = 5 }, was, now, "x\n" + was);
        check(touched.Near.Count == 1 && touched.Others == 1 && touched.Now == 21 && touched.Code.Count == 2 && touched.Code[1].Text == "line 20", "commented code changed");
        check(away.Near.Count == 0 && away.Others == 2 && away.Now == 31 && told.Near.Count == 0 && told.Code[0].Text == "line 30", "commented code not changed");
        check(removed.Near.Count == 1 && Diff.Trace(new Discussion { Line = 3 }, was, null, null).Gone, "comment on a removed line, on a file gone");

        Hunk spaces = Diff.IgnoreSpace(Diff.Hunks("@@ -1,2 +1,3 @@\n-a  b\n-c\n+a b\n+d\n+e\n")[0]);
        check(show(spaces.Lines) == " 1:1a b|-2c|+:2d|+:3e", "spaces ignored");

        // Viewed: by hunk, by file, and what a new version does to it.
        Func<string, FileDiff> versioned = text => new FileDiff { Path = "f", Hunks = Diff.Between(was, text) }.Seal("head");
        var kept = new Kept();
        FileDiff one = versioned(now), two = versioned(now.Replace("twenty", "XX"));
        kept.Check(one, new[] { one.Hunks[0].Mark }, true, "h1");
        check(!kept.Has(one) && !kept.Changed(one), "one hunk viewed is not the file");
        check(kept.Part(one, true) && kept.Part(one, false), "a file both viewed and to view");
        check(Diff.Stays(10, 50, 10, 15, false, true) == false && Diff.Stays(10, 50, 45, 50, false, true) && Diff.Stays(10, 50, 10, 50, false, true), "extra lines go with the hunk they touch");
        check(!Diff.Stays(10, 50, 14, 20, false, true) && Diff.Stays(10, 50, 40, 46, false, true) && Diff.Stays(10, 50, 14, 20, null, true) && !Diff.Stays(10, 50, 40, 50, false, null), "extra lines on their own go with the nearest hunk");
        kept.Check(one, new[] { one.Hunks[1].Mark }, true, "h1");
        check(kept.Has(one) && kept.SeenAt["f"] == "h1", "every hunk viewed is the file");
        var next = new PrDetails { Head = "h2" };
        next.Files.Add(two);
        check(kept.Refresh(next).Single() == two && kept.Viewed.Count == 1 && kept.Viewed[0] == two.Hunks[0].Mark, "a new version unviews what changed only");
        kept.Check(two, two.Marks, true, "h2");
        kept.Check(two, two.Marks, false, "h2");
        check(!kept.Changed(two) && kept.Viewed.Count == 0, "unchecked by hand is not changed");
        FileDiff twice = new FileDiff { Path = "f", Hunks = Diff.Hunks("@@ -1 +1 @@\n-a\n+b\n@@ -9 +9 @@\n-a\n+b\n") }.Seal("h");
        check(twice.Hunks[0].Mark != twice.Hunks[1].Mark, "the same change twice");

        var threads = new PrDetails();
        threads.Discussions.Add(new Discussion { Id = "open" });
        threads.Discussions.Add(new Discussion { Id = "done", Resolved = true });
        kept.Drafts.AddRange(new[] { "open", "done", "gone" }.Select(id => new Draft { Kind = "resolve", On = id }).Concat(new[] { new Draft { Kind = "reopen", On = "done" }, new Draft { Kind = "reply", On = "gone" } }));
        kept.Refresh(threads);
        check(string.Join(" ", kept.Drafts.Select(x => x.Kind + x.On)) == "resolveopen reopendone replygone", "a resolution with nothing left to do");
        var state = new Kept { Drafts = new List<Draft> { new Draft { Kind = "draft" }, new Draft { Kind = "ready" } } };
        state.Refresh(new PrDetails { Draft = true });
        check(state.Drafts.Single().Kind == "ready", "a draft change with nothing left to do");
        var sam = new Discussion { Notes = new List<Note> { new Note { Who = "Sam" } } };
        check(new Draft { Path = "a.cs", To = new DiffLine { Kind = '-', Old = 7, New = 9 } }.Name(null) == "Comment on a.cs:7" && new Draft().Name(null) == "Comment on the pull request"
            && new Draft { Kind = "reopen" }.Name(sam) == "Reopen Sam's comment" && new Draft { Kind = "reply" }.Name(null) == "Reply to a comment"
            && new Draft { Kind = "resolve" }.Name(new Discussion { Notes = new List<Note> { new Note { Who = "Me", Edit = "n1" } } }) == "Resolve your comment" && state.Drafts[0].Name(null) == "Mark ready for review", "what waits, by name");
        kept.Drafts[0].Failed("x", true);
        kept.Drafts[2].Failed("x", true);
        check(!kept.Drafts[0].Unsure && kept.Drafts[2].Unsure && ApiException.MaybeDone(new ApiException(0, "timeout")) && ApiException.MaybeDone(new ApiException(502, "x"))
            && !ApiException.MaybeDone(new ApiException(0, "offline", true)) && !ApiException.MaybeDone(new ApiException(422, "x")), "what may have been sent");

        var draft = new Draft { Path = "f", To = new DiffLine { Kind = '+', Old = 30, New = 30, Text = "x" }, Sha = "h1" };
        check(Diff.Move(draft, versioned(now), new PrDetails { Head = "h2" }, was, now) && draft.To.New == 31 && draft.Sha == "h2", "draft follows its line");
        check(!Diff.Move(new Draft { To = new DiffLine { New = 20 } }, versioned(now), next, was, now), "draft whose line changed");
        Draft back = J.Parse<Draft>(J.Write(draft));
        check(back.To.New == 31 && back.To.Kind == ' ' && J.Parse<Draft>(J.Write(new Draft { To = new DiffLine { Kind = '-' } })).OldSide, "draft round trip");

        var placed = new PrDetails { Head = "h2" };
        placed.Versions.Add(new KeyValuePair<DateTime, string>(new DateTime(2026, 1, 1), "h1"));
        placed.Versions.Add(new KeyValuePair<DateTime, string>(new DateTime(2026, 1, 3), "h2"));
        Discussion active = new Discussion(), outdated = new Discussion();
        placed.Place(active, "h2", 7, 0, new DateTime(2026, 1, 2));
        placed.Place(outdated, "h1", 7, 5, new DateTime(2026, 1, 2));
        check(active.Sha == "h1" && active.Now == 7 && active.Line == 0 && outdated.Sha == "h1" && outdated.Now == 0 && outdated.Start == 5, "where a comment is");

        // A report laid out as Claude writes them.
        var changed = new List<FileDiff> { new FileDiff { Path = "src/core/Save.cpp" }, new FileDiff { Path = "src/Load.cs" } };
        List<Piece> pieces = Report.Pieces("# Review\nIntro\n## Must fix\n**1. It can lose the file** (`Save.cpp:12-15`)\n- **Problem:** x\n  1. not a finding\n**2. Nowhere** `Other.cpp:3`\n"
            + "**Suggested comment:**\n> Could we keep it?\n## Nits\n- **`src/Load.cs:7`:** a typo\n### 4. As a heading\n`Load.cs:9`\n## Done well\n**1. Tests** `Load.cs:1`\n", changed);
        List<Finding> found = pieces.Where(p => p.Finding != null).Select(p => p.Finding).ToList();
        check(found.Count == 4 && found[0].Title == "It can lose the file" && found[0].Path == "src/core/Save.cpp" && found[0].Line == 12 && found[0].To == 15 && found[0].Weight == "high"
            && found[0].Text.StartsWith("- **Problem") && found[0].Text.Contains("not a finding"), "a finding and its place");
        check(found[1].Path == null && found[1].Comment == "Could we keep it?" && found[2].Path == "src/Load.cs" && found[2].Line == 7 && found[2].Title == "" && found[2].Comment == "a typo" && found[2].Weight == "low"
            && found[3].Title == "As a heading" && found[3].Line == 9, "other findings");
        // The small ones: rarely numbered, in lists, or together under one number.
        List<Piece> small = Report.Pieces("# Review: 3 things to fix\n## What it does\n- **Goal:** x\n## Must fix\nNone\n- None.\n## Findings\n**1. Big** (`Load.cs:1`)\n- **`Load.cs:2`:** its own list\n**2. Minor**\n- **Two threads** (`Load.cs:3`): both\n  - sub\n- a typo\n\nAll were run.\n"
            + "**Nice to have:**\n- **9.** `Load.cs:4`: a name\n- 3.5 is old\n### In the tests\n1. slow\n2) **Not run.** Why?\n   - twice\n## Done well\n- tests\n", changed);
        List<Finding> smalls = small.Where(p => p.Finding != null).Select(p => p.Finding).ToList();
        check(string.Join("|", smalls.Select(f => f.Number + ";" + f.Title + ";" + f.Text.Replace("\n", "/"))) == "1;Big;- **`Load.cs:2`:** its own list|;Two threads;(`Load.cs:3`): both/- sub|;;a typo|9;;`Load.cs:4`: a name|;;3.5 is old|1;;slow|2;Not run;Why?/- twice", "small findings");
        check(smalls[1].Section == "Minor" && smalls[1].Line == 3 && smalls[3].Line == 4 && small[small.FindIndex(p => p.Finding == smalls[2]) + 1].Text == "All were run.\n**Nice to have:**" && small.Last().Text == "## Done well\n- tests\n", "around small findings");
        List<Finding> plain = Report.Pieces("## About\n1. **Step** `Load.cs:2`\n## Must fix\n1. **Plain list** (`Load.cs:3`)\n   - why\n2. **Same file** (`:8-9`)\n   - why\n3. **No place**\n4. **Elsewhere** (`Gone.cs:4`, `:5`)\n", changed)
            .Where(p => p.Finding != null).Select(p => p.Finding).ToList();
        check(plain.Count == 4 && plain[0].Line == 3 && plain[0].Text == "- why" && plain[1].Path == "src/Load.cs" && plain[1].Line == 8 && plain[1].To == 9 && plain[1].Text.StartsWith("- why") && plain[2].Title == "No place" && plain[3].Path == null && plain[3].Number == "4", "findings of a plain list");
        check(pieces.Last().Text.StartsWith("## Done well") && pieces[0].Text == "# Review\nIntro\n## Must fix", "the rest of a report");
        List<Turn> turns = Report.Turns(new[] { "{\"type\":\"user\",\"message\":{\"content\":\"Review this\"}}",
            "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Reading\"}]}}",
            "{\"type\":\"assistant\",\"isSidechain\":true,\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"a helper's own report\"}]}}",
            "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"content\":\"\\\"type\\\":\\\"text\\\"\"}]}}",
            "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"The report, much longer than that\"}]}}",
            "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Done.\"}]}}",
            "{\"type\":\"user\",\"message\":{\"content\":\"And now?\"}}", "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Now this\"}]}}", "{\"type\":\"user\",\"mess" });
        check(turns.Count == 2 && turns[0].Ask == null && turns[0].Answer.StartsWith("The report") && turns[1].Ask == "And now?" && turns[1].Answer == "Now this", "a session's answers");
        var talk = new List<Turn> { new Turn { Answer = "# a\n## b" }, new Turn { Ask = Reviewer.RedoStart + "x", Answer = "# c\n## d" }, new Turn { Ask = "Fix 1", Answer = "## Fixed\n## e" }, new Turn { Ask = "ok?", Answer = "f" } };
        check(string.Join(" ", Report.NewestFirst(talk).Select(t => t.Answer[t.Answer.Length - 1])) == "d b e f", "the newest whole report first");
        Func<string, string> verdict = text => { Turn of; bool? v = Report.Verdict(new List<Turn> { new Turn { Answer = "Verdict: ready to merge" }, new Turn { Answer = text } }, out of); return (v == null ? "?" : v.Value ? "ready" : "changes") + (of.Answer == text ? "" : " before"); };
        check(new[] { "## Verdict\n**Not ready to merge yet, but close.**", "**Verdict: the fix is right.** I would do 1 before taking it out of draft.", "## Verdict\n**Good to merge after small changes:**", "**my verdict is now: changes requested, for one point**", "# Review of #5: not ready to merge",
            "The verdict: please fix 1 and 2 before merging.", "ready to merge\n\n" + new string('x', 400) + "\nVerdict: changes requested" }.All(x => verdict(x) == "changes"), "verdict: changes requested");
        check(new[] { "## Verdict: ready to merge\nThe points that must be fixed are.", "**All good: !475 is ready for your manual review.**", "Verdict: ready to merge, no changes needed." }.All(x => verdict(x) == "ready") && verdict("The verdict comes after the tests.") == "ready before", "verdict: ready to merge");
        check(Report.FileOf(@"..\x") == null, "session id only");
        check(Report.StartedIn(new[] { "{\"type\":\"custom-title\"}", "{\"message\":{\"content\":\"\\\"cwd\\\": x \\\"cwd\\\":\"}}", "{\"cwd\":\"D:\\\\a b\"}", "{\"cwd\":\"D:\\\\c\"}", "{\"cwd\":" }) == @"D:\a b"
            && Report.StartedIn(new[] { "{}" }) == null, "folder of a session");
    }
}
