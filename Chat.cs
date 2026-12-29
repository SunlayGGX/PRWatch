// Claude in the PR viewer, on one comment or on some lines of code: a hidden Claude Code the user talks to there. What is said stays in the
// chat; only an answer the user agreed to goes on the site, and PR Watch posts it. Its prompts are in Reviewer (PRWatch.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

// One thing said in a chat.
class Said
{
    public string Who, Text; // Who: me, claude, ask (it needs the user's go to use a tool) or problem
    public string Request, Verdict; // ask: its id for Claude Code, and what became of it (null: it waits)
    public object Input;
}

class Chat
{
    public readonly Draft At; // what it is about: a comment (On; Kind reply), a report or one of its findings (On; Kind finding), or lines
    public readonly string Session = Guid.NewGuid().ToString();
    public string Fork; // the session it goes on from, as a copy of it that knows all it read; null: a new one
    public readonly string Tree; // the folder where Claude may check the branch out to fix it, away from the user's own; null: it only reads
    public string Folder, Former; // the user's clone it runs in, or null; the address that clone still has when the repository moved
    public readonly List<Said> Talk = new List<Said>();
    public bool Working, Gone; // Gone: Claude Code stopped or never started
    public string Doing, Answer; // Answer: what it would post on the comment, as of its last turn
    public event Action Changed;

    readonly Action<Action> post; // runs something on the UI thread, where all of the above lives
    readonly Func<Chat, Action<string>> open; // starts Claude Code, in the background; returns what writes a line to it
    readonly Func<Chat, string, string> first; // its first message, from what the user asked
    readonly object gate = new object();
    Task<Action<string>> input;
    Task last;
    bool ended;
    IntPtr job;
    string error;

    public Chat(Draft at, Action<Action> post, Func<Chat, Action<string>> open, Func<Chat, string, string> first, bool changes = true)
    {
        At = at;
        this.post = post;
        this.open = open;
        this.first = first;
        if (at.On != null && changes) Tree = Path.Combine(Path.GetTempPath(), "prwatch-" + Session.Substring(0, 8));
    }

    public bool Answers { get { return At.Kind == "reply"; } } // what it finds is posted on the comment
    public bool Waits { get { return Talk.Any(s => s.Who == "ask" && s.Verdict == null); } }

    // text: null for a comment's chat, which starts by itself.
    public void Send(string text)
    {
        if (ended || Gone) return;
        if (text != null) Talk.Add(new Said { Who = "me", Text = text });
        Answer = Doing = null;
        Working = true;
        if (last == null)
        {
            last = input = Task.Run(() =>
            {
                Action<string> write = open(this);
                write(Message(first(this, text)));
                return write;
            });
            input.ContinueWith(t => post(() => Stop("Claude could not be started: " + t.Exception.InnerException.Message)), TaskContinuationOptions.OnlyOnFaulted);
        }
        else Write(Message(text));
        Raise();
    }

    // The user's go, or not, for a tool Claude wants to use.
    public void Reply(Said s, bool yes)
    {
        if (s.Verdict != null || ended || Gone) return;
        s.Verdict = yes ? "Allowed" : "Refused";
        object verdict = yes ? J.O("behavior", "allow", "updatedInput", s.Input) : J.O("behavior", "deny", "message", "The user refused.");
        Write(J.Write(J.O("type", "control_response", "response", J.O("subtype", "success", "request_id", s.Request, "response", verdict))));
        Raise();
    }

    static string Message(string text) { return J.Write(J.O("type", "user", "message", J.O("role", "user", "content", text))); }

    void Write(string line) { last = last.ContinueWith(t => input.Result(line)); } // in order, and never on the UI thread: Claude Code may be slow to read

    void Raise() { if (Changed != null) Changed(); }

    // A line Claude Code wrote, from any thread.
    public void Feed(string line) { post(() => Read(line)); }

    public void Read(string line)
    {
        if (ended) return;
        object o;
        try { o = J.Parse(line); }
        catch (Exception) { return; } // a warning of its own
        string type = J.S(o, "type");
        if (type == "system" && J.S(o, "subtype") == "init") Working = true; // a turn of its own: what it left running is done
        else if (type == "assistant" && J.S(o, "parent_tool_use_id") == null)
            foreach (object c in J.L(o, "message.content"))
            {
                Working = true;
                if (J.S(c, "type") == "tool_use") Doing = Act(J.S(c, "name"), J.At(c, "input"));
                string text = J.S(c, "type") == "text" ? J.S(c, "text").Trim() : "";
                if (text.Length == 0) continue;
                Talk.Add(new Said { Who = "claude", Text = text });
                string answer = AnswerIn(text);
                if (Answers && answer != null) Answer = answer;
            }
        else if (type == "control_request" && J.S(o, "request.subtype") == "can_use_tool")
        {
            object input = J.At(o, "request.input");
            // In full: the user must see all of what they allow.
            Talk.Add(new Said { Who = "ask", Request = J.S(o, "request_id"), Input = input,
                Text = (J.S(o, "request.display_name") ?? J.S(o, "request.tool_name")) + "\n" + (J.S(input, "command") ?? J.Write(input)) });
        }
        else if (type == "control_request") Write(J.Write(J.O("type", "control_response", "response", J.O("subtype", "error", "request_id", J.S(o, "request_id"), "error", "not supported"))));
        else if (type == "control_cancel_request")
            foreach (Said s in Talk.Where(s => s.Verdict == null && s.Request != null && s.Request == J.S(o, "request_id"))) s.Verdict = "No longer needed";
        else if (type == "result")
        {
            Working = false;
            Doing = null;
            string problem = J.B(o, "is_error") ? J.S(o, "result") ?? J.S(o, "subtype") : null;
            if (problem != null && !Talk.Any(s => s.Text == problem)) Talk.Add(new Said { Who = "problem", Text = problem });
        }
        else return;
        Raise();
    }

    // The tag starts a line: one named in a sentence is no answer.
    static readonly Regex answers = new Regex("^[ \\t]*<answer>(.*?)</answer>", RegexOptions.Singleline | RegexOptions.Multiline);

    public static string AnswerIn(string text)
    {
        string found = answers.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value.Trim()).LastOrDefault();
        return string.IsNullOrEmpty(found) ? null : found;
    }

    public static string WithoutAnswer(string text) { return answers.Replace(text, "").Trim(); }

    // What a tool is doing, in a few words.
    static string Act(string tool, object input)
    {
        string what = (J.S(input, "description") ?? J.S(input, "file_path") ?? J.S(input, "pattern") ?? J.S(input, "command") ?? "").Split('\n')[0];
        return Regex.Replace(tool ?? "", "^mcp__.*__", "") + (what == "" ? "" : ": " + (what.Length > 80 ? what.Substring(0, 80) + "…" : what));
    }

    void Stop(string why)
    {
        if (ended || Gone) return;
        Gone = true;
        Working = false;
        Talk.Add(new Said { Who = "problem", Text = why });
        Raise();
    }

    // Starts Claude Code hidden. Background thread.
    public Action<string> Run(string exe, string args)
    {
        Process p;
        lock (gate)
        {
            if (ended) throw new InvalidOperationException("the chat was closed");
            p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder ?? App.Home, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            });
            job = CreateJobObject(IntPtr.Zero, null);
            var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)) || !AssignProcessToJobObject(job, p.Handle))
            {
                p.Kill();
                throw new System.ComponentModel.Win32Exception();
            }
        }
        p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) error = e.Data; };
        p.OutputDataReceived += (s, e) => { if (e.Data != null) Feed(e.Data); else post(() => Stop("Claude stopped. " + error)); };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        var input = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        return line => input.Write(line + "\n");
    }

    // Windows ends what is in a job once its handle is closed: Claude Code and all it started go with the chat, also when PR Watch crashes.
    [StructLayout(LayoutKind.Sequential)]
    struct Limits { public long A, B; public uint Flags; public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H; public ulong I, K, L, M, N, O; public UIntPtr P, Q, R, S; } // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int what, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    // The repository Tree is a worktree of, as its .git file says ("gitdir: D:/repo/.git/worktrees/prwatch-1a2b3c4d"); null: it is not one.
    string Owner()
    {
        string file = Tree == null ? null : Path.Combine(Tree, ".git");
        if (file == null || !File.Exists(file)) return null;
        Match m = Regex.Match(File.ReadAllText(file), "^gitdir: (.+)/worktrees/");
        return m.Success ? m.Groups[1].Value : null;
    }

    // Claude changed, or was about to change, the code there.
    public bool HasWork { get { return Owner() != null; } }

    // Ends Claude Code and removes its folder. discard: also when it holds work, which may not be pushed.
    public void End(bool discard)
    {
        lock (gate)
        {
            if (ended) return;
            ended = true;
            if (job != IntPtr.Zero) CloseHandle(job);
        }
        string owner = Owner();
        if (Tree == null || !Directory.Exists(Tree) || (owner != null && !discard)) return;
        // Once what was running there is gone, and on its own: PR Watch may be quitting. rmdir only takes an empty folder.
        string clean = "ping -n 3 127.0.0.1 >nul & " + (owner == null ? "" : "git --git-dir=\"" + owner + "\" worktree remove --force \"" + Tree + "\" & ") + "rmdir \"" + Tree + "\"";
        using (Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + clean + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = App.Home })) { }
    }
}

// A chat as it shows, under its comment or its lines. Its element outlives every redraw, as an Editor's.
class ChatBox
{
    public readonly Chat Chat;
    public readonly TextBox Box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 34, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public readonly Border Element;
    public bool Went; // the user said to go ahead: the answer is posted as soon as it comes
    readonly Markdown markdown;
    readonly StackPanel talk = new StackPanel();
    readonly ScrollViewer scroll;
    readonly TextBlock doing = Ui.T("", 11.5, Ui.Sub);
    readonly Button go = new Button { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), Focusable = false }, send = new Button { Content = "Send", ToolTip = "Enter (Shift+Enter: a new line)", Padding = new Thickness(12, 4, 12, 4), Focusable = false };
    readonly List<string> drawn = new List<string>(); // per thing said: its verdict when it was drawn

    public ChatBox(Chat chat, Markdown markdown, Button close, string hint, Action<ChatBox> ahead)
    {
        Chat = chat;
        this.markdown = markdown;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        Border tag = Ui.Pill("Claude", Ui.Purple, Ui.PillBack);
        tag.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(tag);
        doing.TextTrimming = TextTrimming.CharacterEllipsis;
        doing.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(doing);

        scroll = new ScrollViewer { Content = talk, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroll.PreviewMouseWheel += (s, e) =>
        {
            if (e.Delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight) return;
            e.Handled = true; // at its end, the page goes on
            Element.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        };

        TextBlock empty = Ui.T(hint, 12.5, Ui.Dim);
        empty.Margin = new Thickness(10, 7, 0, 0);
        empty.VerticalAlignment = VerticalAlignment.Top;
        empty.IsHitTestVisible = false;
        send.IsEnabled = false;
        Box.TextChanged += delegate
        {
            empty.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            send.IsEnabled = Box.Text.Trim().Length > 0;
        };
        Action say = () =>
        {
            string text = Box.Text.Trim();
            if (text.Length == 0 || Chat.Gone) return;
            Box.Clear();
            Chat.Send(text);
        };
        Box.PreviewKeyDown += (s, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift) return;
            e.Handled = true;
            say();
        };
        send.Click += delegate { say(); };
        go.Style = (Style)Application.Current.FindResource("Primary");
        go.Click += delegate { ahead(this); };
        var over = new Grid { Margin = new Thickness(0, 8, 0, 6) };
        over.Children.Add(Box);
        over.Children.Add(empty);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(go);
        row.Children.Add(send);
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(scroll);
        stack.Children.Add(over);
        stack.Children.Add(row);
        Element = new Border { Child = stack, BorderBrush = Ui.Hex("#4B3A73"), Background = Ui.Hex("#17142A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 6, 0, 6) };
        Update();
    }

    public void Focus() { Box.Dispatcher.BeginInvoke(new Action(() => Box.Focus()), DispatcherPriority.Input); }

    public void Update()
    {
        bool more = Chat.Talk.Count > drawn.Count;
        for (int i = 0; i < Chat.Talk.Count; i++)
        {
            string verdict = Chat.Talk[i].Verdict;
            if (i < drawn.Count && drawn[i] == verdict) continue;
            if (i < drawn.Count) { talk.Children.RemoveAt(i); drawn.RemoveAt(i); }
            talk.Children.Insert(i, View(Chat.Talk[i]));
            drawn.Insert(i, verdict);
        }
        if (more) scroll.ScrollToEnd();
        if (more && Box.IsKeyboardFocused) Box.Dispatcher.BeginInvoke(new Action(() => Element.BringIntoView()), DispatcherPriority.Background); // it grew: its buttons may be out of sight
        doing.Text = Chat.Gone ? "stopped" : Chat.Waits ? "needs your go" : Chat.Working ? (Chat.Doing ?? "working…") : Chat.Talk.Count == 0 ? "only you see this chat" : "your turn  ·  only you see this chat";
        doing.ToolTip = doing.Text;
        go.Visibility = Chat.Answers && (Chat.Tree != null || Chat.Answer != null) && !Chat.Gone && !Chat.Working && Chat.Talk.Any(s => s.Who == "claude") ? Visibility.Visible : Visibility.Collapsed;
        go.Content = Chat.Answer != null ? "Post the answer" : "Go ahead: fix, push, answer";
        go.ToolTip = Chat.Answer != null ? "Posts it on the comment, as you, and closes this chat"
            : "Claude does what it proposed: it changes the code, commits and pushes to the pull request's branch. Its answer is then posted on the comment, as you, and this chat closes.";
        Box.IsEnabled = !Chat.Gone;
    }

    FrameworkElement View(Said s)
    {
        if (s.Who == "me")
            return new Border { Child = Ui.Para(s.Text), Background = Ui.PillBack, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(60, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Right };
        if (s.Who == "problem")
        {
            TextBlock t = Ui.Para(s.Text, Ui.Yellow);
            t.Margin = new Thickness(0, 6, 0, 6);
            return t;
        }
        var stack = new StackPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 4, 0, 4) };
        if (s.Who == "claude")
        {
            string answer = !Chat.Answers ? null : Chat.AnswerIn(s.Text), rest = answer == null ? s.Text : Chat.WithoutAnswer(s.Text);
            if (rest.Length > 0) stack.Children.Add(markdown.Render(rest));
            if (answer != null) stack.Children.Add(Framed(Ui.Green, "ANSWER FOR THE COMMENT", markdown.Render(answer)));
            Viewer.Copyable(stack, answer ?? s.Text);
            return stack;
        }
        int cut = s.Text.IndexOf('\n');
        TextBlock what = Ui.Para(s.Text.Substring(cut + 1), Ui.Text, 12);
        what.FontFamily = Ui.Mono;
        stack.Children.Add(what);
        if (s.Verdict != null) stack.Children.Add(Ui.T(s.Verdict, 11.5, Ui.Sub));
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (bool each in new[] { true, false })
            {
                bool yes = each;
                Button b = Viewer.Plain(yes ? "Allow" : "Refuse", null, () => Chat.Reply(s, yes));
                b.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(b);
            }
            stack.Children.Add(row);
        }
        return Framed(s.Verdict == null ? Ui.Yellow : Ui.Rule, "CLAUDE WANTS TO USE " + s.Text.Substring(0, cut).ToUpperInvariant(), stack);
    }

    static Border Framed(Brush edge, string name, FrameworkElement content)
    {
        var stack = new StackPanel();
        stack.Children.Add(Ui.Caption(name));
        stack.Children.Add(content);
        return new Border { Child = stack, BorderBrush = edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 8), Margin = new Thickness(0, 6, 0, 6) };
    }
}

static class ChatTest
{
    public static void Run(Action<bool, string> check)
    {
        var sent = new List<string>();
        var chat = new Chat(new Draft { Kind = "reply", On = "c1" }, a => a(), c => sent.Add, (c, text) => "first" + text);
        Func<int, bool> got = n => SpinWait.SpinUntil(() => { lock (sent) return sent.Count == n; }, 5000);
        chat.Send(null);
        check(got(1) && J.S(J.Parse(sent[0]), "message.content") == "first" && chat.Working && chat.Talk.Count == 0, "a chat starts");
        chat.Read("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Only this:\\n<answer> Done. </answer>\"},{\"type\":\"tool_use\",\"name\":\"mcp__git_hub__get\",\"input\":{\"pattern\":\"x\"}}]}}");
        check(chat.Answer == "Done." && Chat.WithoutAnswer(chat.Talk[0].Text) == "Only this:" && chat.Doing == "get: x" && chat.Working, "a chat's answer");
        chat.Read("{\"type\":\"control_request\",\"request_id\":\"r1\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"Bash\",\"input\":{\"command\":\"git push\",\"n\":2}}}");
        check(chat.Waits && chat.Talk[1].Text == "Bash\ngit push", "a chat asks for permission");
        chat.Reply(chat.Talk[1], true);
        check(got(2) && !chat.Waits && sent[1].Contains("\"request_id\":\"r1\"") && sent[1].Contains("\"behavior\":\"allow\",\"updatedInput\":{\"command\":\"git push\",\"n\":2}"), "a chat's permission is given");
        chat.Read("not json");
        chat.Read("{\"type\":\"result\",\"is_error\":true,\"result\":\"Not signed in\"}");
        check(!chat.Working && chat.Talk[2].Who == "problem", "a chat's turn that fails");
        chat.Send("more");
        check(got(3) && chat.Answer == null && chat.Working, "a chat goes on");
        chat.End(true);
        chat.Send("late");
        check(chat.Talk.Count == 4, "a closed chat");
    }
}
