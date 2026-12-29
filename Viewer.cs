// The pull request viewer: one window per pull request, with its files, their changes, its discussions and Claude's report. What the user
// does there stays on this PC (Kept) until it is pushed. The logic is in Diff.cs, the site calls in PRWatch.cs.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

// One row of a long list. Lines of code are A (its old side when Split) and B (the new one); anything else is what Make builds.
class Row
{
    public Func<FrameworkElement> Make;
    public DiffLine A, B;
    public bool Split;
    public int Index;
    public int Hit = -1; // in the list of what a search found: which one
    public string Path, Id; // Path: of the file, for its colors. Id: what the row is, to scroll to it

    public DiffLine On(bool old) { return !Split ? A : old ? A : B; }
}

// Builds a row's content when it scrolls into view, and lets it go when it leaves.
class RowHost : Decorator
{
    public RowHost()
    {
        DataContextChanged += delegate
        {
            var row = DataContext as Row;
            Child = null;
            if (row == null) return;
            FrameworkElement e = row.Make();
            Ui.Detach(e); // a comment being written is one element, shown again wherever its row goes
            Child = e;
        };
    }
}

// A line of code: numbers, sign, text in colors. viewer: null for an extract, where nothing can be commented.
class CodeLine : FrameworkElement
{
    const double Number = 44, Sign = 20;
    static readonly Typeface face = new Typeface(Ui.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Brush added = Ui.Hex("#262EA043"), removed = Ui.Hex("#1FF85149"), addedHot = Ui.Hex("#662EA043"), removedHot = Ui.Hex("#66F85149"), none = Ui.Hex("#0AFFFFFF"),
        chosen = Ui.Hex("#40D97757"), marked = Ui.Hex("#80D97757"), found = Ui.Hex("#59E3B341"), current = Ui.Hex("#B3E3702E"), gutter = Ui.Hex("#6E7681"), plus = Ui.Hex("#1F6FEB");
    readonly Row row;
    readonly Viewer viewer;
    FormattedText left, right;
    double laid = -1;
    bool over, overOld;

    public CodeLine(Row row, Viewer viewer)
    {
        this.row = row;
        this.viewer = viewer;
        SnapsToDevicePixels = true;
        if (viewer == null) return;
        Loaded += delegate { viewer.Chosen += InvalidateVisual; InvalidateVisual(); }; // drawn before it could hear of a change
        Unloaded += delegate { viewer.Chosen -= InvalidateVisual; };
    }

    double TextAt { get { return row.Split ? Number + Sign : 2 * Number + Sign; } }

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 900 : available.Width;
        if (width != laid)
        {
            laid = width;
            double room = Math.Max(40, (row.Split ? width / 2 : width) - TextAt - 6);
            left = row.A == null ? null : Lay(row.A, room);
            right = !row.Split || row.B == null ? null : Lay(row.B, room);
        }
        return new Size(width, Math.Ceiling(Math.Max(left == null ? 0 : left.Height, right == null ? 0 : right.Height)) + 3);
    }

    FormattedText Lay(DiffLine line, double room)
    {
        string text = Shown(line.Text ?? "");
        var f = new FormattedText(text.Length == 0 ? " " : text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 12.5, Ui.Text, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = room };
        Syntax.Paint(f, text, row.Path);
        return f;
    }

    // Tabs as 4 spaces; a line of thousands of characters (generated code) is cut.
    static string Shown(string text) { return (text.Length > 2000 ? text.Substring(0, 2000) + "…" : text).Replace("\t", "    "); }

    // The place in the text of a line, on that side, that is the closest to a point of this element.
    int PlaceAt(Point p, bool old)
    {
        string text = row.On(old).Text ?? "";
        FormattedText f = row.Split && !old ? right : left;
        p.Offset(-(row.Split && !old ? ActualWidth / 2 : 0) - TextAt, -1);
        int low = 0, high = f.Text.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            Rect r = Rect.Empty;
            for (int i = middle; i >= 0 && r.IsEmpty; i--) // a space at the end of a wrapped line has no place of its own
            {
                Geometry g = f.BuildHighlightGeometry(new Point(), i, 1);
                if (g != null) r = g.Bounds;
            }
            if (!r.IsEmpty && (p.Y >= r.Bottom || p.Y >= r.Top && p.X > r.X + r.Width / 2)) low = middle + 1; else high = middle;
        }
        int at = 0;
        for (int wide = 0; at < text.Length && wide < low; at++) wide += text[at] == '\t' ? 4 : 1;
        return at;
    }

    // Colors a part of a line, from and to being places in its text.
    static void Over(DrawingContext dc, Brush brush, DiffLine line, FormattedText text, double x, int from, int to)
    {
        from = Shown(line.Text.Substring(0, from)).Length;
        to = Math.Min(Shown(line.Text.Substring(0, to)).Length, text.Text.Length);
        Geometry g = to > from ? text.BuildHighlightGeometry(new Point(x, 1), from, to - from) : null;
        if (g != null) dc.DrawGeometry(brush, null, g);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole row takes the mouse
        if (row.Split)
        {
            Side(dc, row.A, left, 0, w / 2, h, true);
            Side(dc, row.B, right, w / 2, w / 2, h, false);
            dc.DrawRectangle(Ui.Rule, null, new Rect(Math.Floor(w / 2), 0, 1, h));
        }
        else Side(dc, row.A, left, 0, w, h, false);
        int a, b;
        if (viewer != null && viewer.IsChosen(row) && !viewer.Marks(row, out a, out b)) dc.DrawRectangle(chosen, null, row.Split ? new Rect(viewer.ChosenOld ? 0 : w / 2, 0, w / 2, h) : new Rect(0, 0, w, h));
        if (!over || row.On(overOld) == null) return;
        double x = PlusAt(overOld);
        dc.DrawRoundedRectangle(plus, null, new Rect(x, 1, 17, 16), 4, 4);
        dc.DrawRectangle(Ui.White, null, new Rect(x + 4, 8, 9, 2));
        dc.DrawRectangle(Ui.White, null, new Rect(x + 7.5, 4.5, 2, 9));
    }

    double PlusAt(bool old) { return (row.Split && !old ? ActualWidth / 2 : 0) + TextAt - Sign; }

    void Side(DrawingContext dc, DiffLine line, FormattedText text, double x, double w, double h, bool old)
    {
        if (line == null) { dc.DrawRectangle(none, null, new Rect(x, 0, w, h)); return; }
        Brush back = line.Kind == '+' ? added : line.Kind == '-' ? removed : null;
        if (back != null) dc.DrawRectangle(back, null, new Rect(x, 0, w, h));
        if (back != null) dc.DrawRectangle(back, null, new Rect(x, 0, row.Split ? Number : 2 * Number, h)); // the numbers a little stronger
        if (row.Split) No(dc, old ? line.Old : line.New, x);
        else
        {
            if (line.Kind != '+') No(dc, line.Old, x);
            if (line.Kind != '-') No(dc, line.New, x + Number);
        }
        if (line.Kind != ' ') dc.DrawText(Small(line.Kind == '+' ? "+" : "−", 12.5, line.Kind == '+' ? Ui.Green : Ui.Red), new Point(x + TextAt - Sign + 6, 1));
        if (line.HotTo > line.HotFrom) Over(dc, line.Kind == '+' ? addedHot : removedHot, line, text, x + TextAt, line.HotFrom, line.HotTo);
        if (viewer != null)
        {
            int a, b;
            if (viewer.ChosenOld == old && viewer.Marks(row, out a, out b)) Over(dc, marked, line, text, x + TextAt, a, b);
            foreach (int at in Diff.Places(line.Text, viewer.Sought)) Over(dc, viewer.IsAt(line, at) ? current : found, line, text, x + TextAt, at, at + viewer.Sought.Length);
        }
        dc.DrawText(text, new Point(x + TextAt, 1));
    }

    void No(DrawingContext dc, int number, double x)
    {
        if (number == 0) return;
        FormattedText t = Small(number.ToString(CultureInfo.InvariantCulture), 11, gutter);
        dc.DrawText(t, new Point(x + Number - 8 - t.Width, 2));
    }

    FormattedText Small(string text, double size, Brush color) { return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip); }

    bool OldAt(MouseEventArgs e) { return row.Split && e.GetPosition(this).X < ActualWidth / 2; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (viewer == null) return;
        bool old = OldAt(e);
        double x = e.GetPosition(this).X - PlusAt(old);
        if (e.LeftButton == MouseButtonState.Pressed && viewer.Marking(row)) viewer.MarkTo(PlaceAt(e.GetPosition(this), viewer.ChosenOld));
        Cursor = row.On(old) == null || x < 0 ? null : x > Sign ? Cursors.IBeam : viewer.CanComment ? Cursors.Hand : null;
        if (!viewer.CanComment || over && old == overOld) return;
        over = true;
        overOld = old;
        InvalidateVisual();
    }

    protected override void OnMouseEnter(MouseEventArgs e) { if (viewer != null && e.LeftButton == MouseButtonState.Pressed) viewer.ChooseTo(row); }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        over = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (viewer == null) return;
        bool old = OldAt(e);
        double x = e.GetPosition(this).X - PlusAt(old);
        if (viewer.CanComment && row.On(old) != null && x >= 0 && x <= Sign) viewer.CommentOn(row, old);
        else
        {
            int at = row.On(old) == null ? 0 : PlaceAt(e.GetPosition(this), old);
            viewer.Choose(row, old, (Keyboard.Modifiers & ModifierKeys.Shift) != 0, at);
            if (e.ClickCount == 2 && row.On(old) != null) viewer.MarkWord(Diff.Word(row.On(old).Text ?? "", at));
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        bool old = OldAt(e);
        if (viewer == null || row.On(old) == null) return;
        ContextMenu menu = viewer.LineMenu(row, old, PlaceAt(e.GetPosition(this), old));
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }
}

// Colors for code, line by line. shortcut: no state between lines, so the inside of a long comment or string shows as code; use a real
// highlighter (a dependency) if that bothers.
static class Syntax
{
    static readonly Brush comment = Ui.Hex("#8B949E"), text = Ui.Hex("#A5D6FF"), number = Ui.Hex("#79C0FF"), word = Ui.Hex("#FF7B72"), call = Ui.Hex("#D2A8FF");
    const string Words = "abstract|and|as|async|auto|await|base|bool|break|case|catch|char|class|const|constexpr|continue|def|default|delegate|delete|do|double|elif|else|elseif|end|enum|"
        + "event|except|explicit|export|extends|extern|false|False|final|finally|float|fn|for|foreach|from|func|function|get|goto|if|implements|import|in|inline|int|interface|internal|is|"
        + "lambda|let|local|lock|long|namespace|new|nil|noexcept|None|not|null|nullptr|object|operator|or|out|override|package|params|pass|private|protected|public|raise|readonly|ref|"
        + "return|sealed|self|set|short|signed|sizeof|static|static_cast|string|struct|super|switch|template|then|this|throw|true|True|try|typedef|typename|typeof|uint|union|unsigned|"
        + "using|var|virtual|void|volatile|when|where|while|with|yield";
    static readonly Dictionary<string, Regex> rules = new Dictionary<string, Regex>();

    static Regex Rule(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant(), kind = Path.GetExtension(name);
        if (new[] { ".md", ".txt", ".log", ".csv", "" }.Contains(kind) && name != "dockerfile" && name != "makefile" && name != "jenkinsfile") return null;
        string start = new[] { ".py", ".sh", ".ps1", ".psm1", ".rb", ".yml", ".yaml", ".toml", ".cmake", ".mk", ".r", ".pl", ".conf", ".cfg", ".properties", "" }.Contains(kind) && name != "jenkinsfile" ? "#.*$"
            : new[] { ".lua", ".sql", ".hs" }.Contains(kind) ? "--.*$" : new[] { ".xml", ".html", ".xaml", ".svg", ".csproj", ".vcxproj", ".props", ".targets" }.Contains(kind) ? "<!--.*?(?:-->|$)"
            : @"//.*$|/\*.*?(?:\*/|$)|^\s*\*(?:[\s/].*)?$";
        Regex rule;
        if (!rules.TryGetValue(start, out rule))
            rules[start] = rule = new Regex("(?<c>" + start + ")|(?<s>\"(?:\\\\.|[^\"\\\\])*\"?|'(?:\\\\.|[^'\\\\])*'?|`[^`]*`?)|(?<n>\\b\\d[\\w.]*\\b)|(?<k>\\b(?:" + Words + ")\\b)|(?<f>\\b[A-Za-z_]\\w*(?=\\())", RegexOptions.Compiled);
        return rule;
    }

    public static void Paint(FormattedText into, string line, string path)
    {
        Regex rule = path == null ? null : Rule(path);
        if (rule == null) return;
        foreach (Match m in rule.Matches(line))
            into.SetForegroundBrush(m.Groups["c"].Success ? comment : m.Groups["s"].Success ? text : m.Groups["n"].Success ? number : m.Groups["k"].Success ? word : call, m.Index, m.Length);
    }
}

// Markdown, as people and Claude write it in comments, descriptions and reports: headings, lists, tables, quotes, code, links.
class Markdown
{
    readonly Func<string, Action> place; // what a place in the code (src/app.cs:12) opens, or null when it is not in the pull request
    readonly Action<string> open; // opens a web link

    public Markdown(Func<string, Action> place, Action<string> open) { this.place = place; this.open = open; }

    static readonly Regex tags = new Regex(@"</?(?:details|summary|p|sub|sup|b|i|em|strong|img|a|div|span|h[1-6]|ul|ol|li|kbd|picture|source)(?:\s[^>]*)?/?>", RegexOptions.IgnoreCase),
        item = new Regex(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$"), heading = new Regex(@"^\s{0,3}(#{1,6})\s+(.*?)\s*#*$"), rule = new Regex(@"^\s*([-*_])(\s*\1){2,}\s*$"), cells = new Regex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$");
    static readonly Regex inline = new Regex(@"(?<tick>`+)(?<code>.+?)\k<tick>(?!`)|\*\*(?<bold>.+?)\*\*|(?<!\w)__(?<bold>.+?)__(?!\w)|~~(?<gone>.+?)~~|(?<![\w*])\*(?!\s)(?<slant>[^*\n]+?)\*(?![\w*])"
        + @"|(?<!\w)_(?!\s)(?<slant>[^_\n]+?)_(?!\w)|!?\[(?<name>[^\]]*)\]\((?<url>[^)\s]+)[^)]*\)|(?<link>https?://[^\s<>)\]]+)|(?<ref>" + Report.Ref + ")", RegexOptions.Compiled);

    public StackPanel Render(string text, double size = 13)
    {
        var panel = new StackPanel();
        text = Regex.Replace(text ?? "", "<!--.*?-->", "", RegexOptions.Singleline).Replace("\r\n", "\n");
        string[] lines = Regex.Replace(text, @"<br\s*/?>", "\n").Split('\n');
        var paragraph = new List<string>();
        Action flush = () =>
        {
            if (paragraph.Count > 0) panel.Children.Add(Text(paragraph, size, (paragraph[0].Length - paragraph[0].TrimStart().Length) * 5));
            paragraph.Clear();
        };
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string bare = line.TrimStart();
            if (bare.StartsWith("```") || bare.StartsWith("~~~"))
            {
                flush();
                var code = new List<string>();
                string fence = bare.Substring(0, 3), kind = bare.TrimStart('`', '~').Trim();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(fence); i++) code.Add(lines[i]);
                panel.Children.Add(Block(code, kind, size));
                continue;
            }
            line = tags.Replace(line, "");
            Match m;
            if (line.Trim().Length == 0) flush();
            else if ((m = heading.Match(line)).Success)
            {
                flush();
                TextBlock head = Text(new List<string> { m.Groups[2].Value }, size + Math.Max(0, 5 - m.Groups[1].Length * 1.5), 0);
                head.FontWeight = FontWeights.SemiBold;
                head.Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 10, 0, 6);
                panel.Children.Add(head);
            }
            else if (rule.IsMatch(line))
            {
                flush();
                panel.Children.Add(new Border { Height = 1, Background = Ui.Edge, Margin = new Thickness(0, 6, 0, 10) });
            }
            else if (line.Contains("|") && i + 1 < lines.Length && lines[i + 1].Contains("|") && cells.IsMatch(lines[i + 1]))
            {
                flush();
                var rows = new List<string> { line };
                for (i += 2; i < lines.Length && lines[i].Contains("|"); i++) rows.Add(lines[i]);
                i--;
                panel.Children.Add(Table(rows, size));
            }
            else if (bare.StartsWith(">"))
            {
                flush();
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith(">"); i++) quote.Add(Regex.Replace(lines[i], @"^\s*> ?", ""));
                i--;
                StackPanel inner = Render(string.Join("\n", quote), size);
                panel.Children.Add(new Border { BorderBrush = Ui.Edge, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0), Margin = new Thickness(0, 0, 0, 8), Opacity = 0.85, Child = inner });
            }
            else if ((m = item.Match(line)).Success)
            {
                flush();
                string mark = m.Groups[2].Value, rest = m.Groups[3].Value;
                if (rest.StartsWith("[ ] ") || rest.StartsWith("[x] ") || rest.StartsWith("[X] ")) { mark = rest[1] == ' ' ? "☐" : "☑"; rest = rest.Substring(4); }
                var row = new DockPanel { Margin = new Thickness(4 + m.Groups[1].Value.Replace("\t", "    ").Length * 7, 0, 0, 0) };
                TextBlock bullet = Ui.T(mark.Length == 1 && "-*+".Contains(mark) ? "•" : mark, size, Ui.Sub);
                bullet.Margin = new Thickness(0, 0, 8, 4);
                bullet.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(bullet);
                TextBlock body = Text(new List<string> { rest }, size, 0);
                body.Margin = new Thickness(0, 0, 0, 4);
                row.Children.Add(body);
                panel.Children.Add(row);
            }
            else paragraph.Add(line);
        }
        flush();
        return panel;
    }

    TextBlock Text(List<string> lines, double size, double indent)
    {
        TextBlock t = Ui.Para("", null, size);
        t.Margin = new Thickness(indent, 0, 0, 8);
        t.LineHeight = size * 1.5;
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0) t.Inlines.Add(new LineBreak());
            Inlines(t.Inlines, lines[i].Trim());
        }
        return t;
    }

    void Inlines(InlineCollection to, string text)
    {
        int at = 0;
        foreach (Match m in inline.Matches(text))
        {
            if (m.Index > at) to.Add(new Run(text.Substring(at, m.Index - at)));
            at = m.Index + m.Length;
            if (m.Groups["code"].Success || m.Groups["ref"].Success)
            {
                string code = m.Groups["code"].Success ? m.Groups["code"].Value.Trim() : m.Value;
                var run = new Run(code);
                if (m.Groups["code"].Success) { run.FontFamily = Ui.Mono; run.Background = Ui.Hex("#2D333B"); }
                Action go = place(code);
                to.Add(go == null ? (Inline)run : To(run, go));
            }
            else if (m.Groups["bold"].Success) { var b = new Bold(); Inlines(b.Inlines, m.Groups["bold"].Value); to.Add(b); }
            else if (m.Groups["slant"].Success) { var s = new Italic(); Inlines(s.Inlines, m.Groups["slant"].Value); to.Add(s); }
            else if (m.Groups["gone"].Success) to.Add(new Run(m.Groups["gone"].Value) { TextDecorations = TextDecorations.Strikethrough });
            else
            {
                string url = m.Groups["url"].Success ? m.Groups["url"].Value : m.Value;
                string name = m.Groups["url"].Success ? (m.Value[0] == '!' ? "🖼 " : "") + (m.Groups["name"].Value.Length > 0 ? m.Groups["name"].Value : url) : url;
                Hyperlink link = To(new Run(name), () => open(url));
                link.ToolTip = url;
                to.Add(link);
            }
        }
        if (at < text.Length) to.Add(new Run(text.Substring(at)));
    }

    static Hyperlink To(Inline text, Action go)
    {
        var link = new Hyperlink(text) { Foreground = Ui.Blue, TextDecorations = null, Cursor = Cursors.Hand };
        link.Click += delegate { go(); };
        return link;
    }

    static Border Block(List<string> code, string kind, double size)
    {
        bool suggestion = kind.StartsWith("suggestion");
        var t = new TextBlock { Text = string.Join("\n", code).Replace("\t", "    "), FontFamily = Ui.Mono, FontSize = size - 0.5, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel();
        if (suggestion) { TextBlock label = Ui.T("Suggested change", 11, Ui.Green, true); label.Margin = new Thickness(0, 0, 0, 4); body.Children.Add(label); }
        body.Children.Add(t);
        return new Border { Background = Ui.Hex(suggestion ? "#12261E" : "#0D1117"), BorderBrush = Ui.Rule, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 0, 0, 8), Child = body };
    }

    UIElement Table(List<string> rows, double size)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] parts = Regex.Split(Regex.Replace(rows[r].Trim(), @"^\||(?<!\\)\|$", ""), @"(?<!\\)\|");
            for (int c = 0; c < parts.Length; c++)
            {
                if (c >= grid.ColumnDefinitions.Count) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                TextBlock t = Text(new List<string> { parts[c].Replace("\\|", "|") }, size - 0.5, 0);
                t.Margin = new Thickness(0);
                t.MaxWidth = 420;
                if (r == 0) t.FontWeight = FontWeights.SemiBold;
                var cell = new Border { BorderBrush = Ui.Rule, BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1), Padding = new Thickness(8, 4, 8, 4), Child = t, Background = r == 0 ? Ui.Card : Brushes.Transparent };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }
}

// A comment being written. Its element outlives every redraw: a refresh never loses what is typed.
class Editor
{
    public readonly Draft Draft;
    public readonly bool Fresh; // a new one, not in Kept.Drafts yet
    public bool Was; // Draft.Unfinished before it was opened again
    public readonly TextBox Box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 74, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
    public readonly Border Element;
    readonly Button save = new Button { Padding = new Thickness(12, 4, 12, 4) };

    public void SetAuto(bool push)
    {
        save.Content = push && Draft.Kind != "edit" ? "Comment" : "Save";
        save.ToolTip = push ? "Sends it to the site now (Ctrl+Enter)" : "Keeps it here until you push (Ctrl+Enter)";
    }

    public Editor(Viewer viewer, Draft draft, bool fresh, string hint, Func<string> suggest)
    {
        Draft = draft;
        Fresh = fresh;
        Box.Text = draft.Text ?? "";
        Box.CaretIndex = Box.Text.Length;
        TextBlock empty = Ui.T(hint, 12.5, Ui.Dim);
        empty.Margin = new Thickness(10, 7, 0, 0);
        empty.VerticalAlignment = VerticalAlignment.Top;
        empty.IsHitTestVisible = false;
        save.Style = (Style)Application.Current.FindResource("Primary");
        SetAuto(viewer.AutoPush);
        Action typed = () => { empty.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; save.IsEnabled = Box.Text.Trim().Length > 0; };
        typed();
        Box.TextChanged += delegate { typed(); };
        save.Click += delegate { viewer.Finish(this, true); };
        Box.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; if (save.IsEnabled) viewer.Finish(this, true); }
            if (e.Key == Key.Escape && (Box.Text.Trim().Length == 0 || Box.Text == draft.Text)) { e.Handled = true; viewer.Finish(this, false); } // Esc never throws text away
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(save);
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0) };
        cancel.Click += delegate { viewer.Finish(this, false); };
        buttons.Children.Add(cancel);
        if (suggest != null)
        {
            var change = new Button { Content = "Suggest a change", ToolTip = "Puts the commented lines in a suggestion block: edit them there, the author applies it in one click on the site", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0) };
            change.Click += delegate
            {
                string block = suggest();
                if (block == null) return;
                Box.Text = (Box.Text.Trim().Length > 0 ? Box.Text.TrimEnd() + "\n\n" : "") + block + "\n";
                Box.Focus();
                Box.CaretIndex = Box.Text.LastIndexOf("\n```", StringComparison.Ordinal); // at the end of the code, to edit it
            };
            buttons.Children.Add(change);
        }
        var over = new Grid();
        over.Children.Add(Box);
        over.Children.Add(empty);
        var stack = new StackPanel();
        stack.Children.Add(over);
        stack.Children.Add(buttons);
        Element = new Border { Child = stack, Padding = new Thickness(0, 4, 0, 6) };
    }

    public void Focus() { Box.Dispatcher.BeginInvoke(new Action(() => Box.Focus()), DispatcherPriority.Input); }
}

// A Claude session on this pull request, as read from its transcript.
class SeenReport
{
    public Review Review;
    public string File;
    public long Length = -1;
    public List<Turn> Turns = new List<Turn>();
    public List<Piece> Pieces; // of the last answer with findings
    public Turn Source; // that answer
    public bool? Verdict; // Report.Verdict
    public Turn Judged; // the answer that gives it
    public string Status; // as Review.Status, when it is not the session on the panel
}

class Viewer : Window
{
    const double Wide = 880; // a text is hard to read on longer lines

    readonly MainWindow main;
    readonly Settings settings;
    readonly Kept kept;
    volatile Link link;
    readonly Markdown markdown;
    Pr pr; // as last polled
    PrDetails details; // null until the first read
    string was, told; // the discussions, and the rest, as last drawn: nothing is redrawn for nothing

    string page = "talk"; // talk (the conversation), claude, or null: a file
    FileDiff file;
    List<FileDiff> order = new List<FileDiff>(); // as in the tree
    string tab; // which part of the changes the tree and the file show: all, open (not viewed) or viewed
    string since, sinceWhat; // the file's changes since this commit instead of the pull request's, and what that commit is
    List<Hunk> sinceHunks;
    bool whole; // the whole file, not only around its changes
    readonly List<int[]> shown = new List<int[]>(); // unchanged lines of the file asked for, from and to
    readonly HashSet<string> open = new HashSet<string>(), folded = new HashSet<string>(); // unfolded cards, hunks and extracts; folded folders of the tree
    readonly Dictionary<string, Area> areas = new Dictionary<string, Area>(); // per Discussion.Id, for details.Head
    readonly Dictionary<string, string> texts = new Dictionary<string, string>(); // files read, per commit and path
    readonly HashSet<string> asked = new HashSet<string>(); // files being read
    readonly List<Editor> editors = new List<Editor>();
    readonly List<ChatBox> chats = new List<ChatBox>(); // with Claude, on a comment or on lines
    readonly List<SeenReport> reports = new List<SeenReport>();
    List<Finding> findings = new List<Finding>(); // of the newest report that has some, without the dismissed ones
    List<Row> rows = new List<Row>();
    int from = -1, to = -1; // chosen lines, indexes in rows
    bool choosing;
    int markA, markB; // in the one line chosen, where its highlight started and where it is now
    string going; // the discussion last gone to with N and P
    bool finding, findAll; // the search bar is there; it searches every file, else the one on screen
    List<Hit> hits = new List<Hit>();
    ILookup<FileDiff, int> hitsOf; // in which files, as places in hits
    int hit = -1; // the one gone to
    public bool ChosenOld;
    public event Action Chosen;

    bool reading, again, readingReports;
    DateTime checkedAt;
    string problem, said;
    DateTime saidAt;
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };

    readonly TextBlock title = Ui.T("", 17, Ui.Text, true), status = Ui.T("", 11.5, Ui.Sub), spinner = Ui.Glyph("\uE72C", 13, Ui.Sub);
    readonly Border draftMark = new Border { VerticalAlignment = VerticalAlignment.Center }; // before the title
    readonly WrapPanel meta = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
    readonly StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top }, nav = new StackPanel { Margin = new Thickness(8, 10, 8, 0) };
    readonly ListBox tree, code;
    readonly DockPanel fileView = new DockPanel();
    readonly Border fileHead = new Border { BorderBrush = Ui.Rule, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 8, 14, 8) };
    readonly StackPanel pageBody = new StackPanel { Margin = new Thickness(24, 18, 24, 30), MaxWidth = Wide };
    readonly ScrollViewer pageView;
    readonly CheckBox auto, everywhere;
    readonly Border choiceBar; // shown once a finding has an answer to send
    readonly TextBlock choiceCount = Ui.T("", 13, Ui.Text, true);
    readonly Dictionary<string, FrameworkElement> choiceRows = new Dictionary<string, FrameworkElement>(); // per Finding.Mark: they outlive every redraw, like an Editor
    readonly TextBox findBox = new TextBox { FontSize = 12.5, Width = 260, Padding = new Thickness(8, 4, 8, 4) };
    readonly TextBlock findCount = Ui.T("", 12, Ui.Sub);
    readonly Border findBar;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

    public Viewer(MainWindow main, Pr pr)
    {
        this.main = main;
        this.pr = pr;
        link = main.LinkOf(pr);
        settings = main.Settings;
        tab = settings.ViewerFiles == "viewed" ? "all" : settings.ViewerFiles; // it opens on something to view
        kept = main.KeptOf(pr);
        kept.Opened = DateTime.UtcNow;
        markdown = new Markdown(PlaceOf, url => main.OpenLink(url, this.pr));
        Background = Ui.Hex("#0D1117");
        Foreground = Ui.Text;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = Ui.Image("icon32.png");
        MinWidth = 820;
        MinHeight = 480;
        Width = Math.Max(MinWidth, Math.Min(settings.ViewerWidth, SystemParameters.WorkArea.Width));
        Height = Math.Max(MinHeight, Math.Min(settings.ViewerHeight, SystemParameters.WorkArea.Height));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (settings.ViewerMaximized) WindowState = WindowState.Maximized;
        SourceInitialized += delegate
        {
            int on = 1;
            DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 20, ref on, 4); // a dark title bar, on Windows that has it
        };

        var dock = new DockPanel();
        var header = new Grid { Margin = new Thickness(18, 12, 14, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var names = new StackPanel();
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var top = new DockPanel();
        Dock_(top, draftMark, Dock.Left);
        top.Children.Add(title);
        names.Children.Add(top);
        names.Children.Add(meta);
        header.Children.Add(names);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        spinner.RenderTransformOrigin = new Point(0.5, 0.5);
        spinner.RenderTransform = new RotateTransform();
        Dock_(dock, new Border { Child = header, Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(0, 0, 0, 1) }, Dock.Top);

        var bottom = new Grid { Margin = new Thickness(16, 0, 14, 0), Height = 30 };
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        bottom.Children.Add(status);
        TextBlock keys = Ui.T("V viewed, next  ·  J K files  ·  N P comments  ·  C comment  ·  Ctrl+F find  ·  F5 refresh", 11, Ui.Dim);
        keys.Margin = new Thickness(16, 0, 20, 0);
        Grid.SetColumn(keys, 1);
        bottom.Children.Add(keys);
        auto = new CheckBox { Style = (Style)FindResource("Toggle"), IsChecked = settings.AutoPush, VerticalAlignment = VerticalAlignment.Center, Content = Ui.T("Push automatically", 11.5, Ui.Sub),
            ToolTip = Ui.Tip("On: each comment, reply, resolution and draft change goes to the site as you make it. Off: they stay on this PC, marked \"Not pushed\", until you click Push; several new comments then go as one review where the site can (GitHub).") };
        auto.Click += delegate { main.SetAutoPush(auto.IsChecked == true); if (settings.AutoPush && kept.ToPush > 0) Push(false); };
        Grid.SetColumn(auto, 2);
        bottom.Children.Add(auto);
        Dock_(dock, new Border { Child = bottom, Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(0, 1, 0, 0) }, Dock.Bottom);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320), MinWidth = 200 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 400 });
        var side = new DockPanel { Background = Ui.Hex("#10151C") };
        Dock_(side, nav, Dock.Top);
        tree = List();
        tree.Margin = new Thickness(4, 0, 2, 6);
        side.Children.Add(tree);
        body.Children.Add(side);
        var splitter = new GridSplitter { Width = 4, Background = Ui.Rule, ResizeBehavior = GridResizeBehavior.PreviousAndNext, HorizontalAlignment = HorizontalAlignment.Center, Focusable = false };
        Grid.SetColumn(splitter, 1);
        body.Children.Add(splitter);
        code = List();
        Dock_(fileView, fileHead, Dock.Top);
        fileView.Children.Add(code);
        pageView = new ScrollViewer { Content = pageBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var find = new DockPanel();
        Action<FrameworkElement, Dock, double> put = (e, side_, left) => { e.Margin = new Thickness(left, 0, 0, 0); e.Focusable = e == findBox; e.VerticalAlignment = VerticalAlignment.Center; Dock_(find, e, side_); };
        put(findBox, Dock.Left, 0);
        put(main.IconButton("\uE70E", "Previous (Shift+Enter, Shift+F3)", () => Step(-1)), Dock.Left, 6);
        put(main.IconButton("\uE70D", "Next (Enter, F3)", () => Step(1)), Dock.Left, 0);
        put(main.IconButton("\uE711", "Close (Esc)", CloseSearch), Dock.Right, 8);
        everywhere = Tick("Whole pull request", "On: in the changes of every file, listed on the left (Ctrl+Shift+F). Off: in the file on screen, its unchanged lines too (Ctrl+F).", false, v => Search(v, null));
        put(everywhere, Dock.Right, 14);
        put(findCount, Dock.Left, 10);
        findBar = new Border { Child = find, Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 6, 14, 6), Visibility = Visibility.Collapsed };
        findBox.TextChanged += delegate { if (findBox.IsKeyboardFocused) Typed(); };
        var views = new Grid();
        views.Children.Add(fileView);
        views.Children.Add(pageView);
        var shownThere = new DockPanel();
        Dock_(shownThere, findBar, Dock.Top);
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        choiceCount.VerticalAlignment = VerticalAlignment.Center;
        choices.Children.Add(choiceCount);
        Button ask = Plain("Ask Claude", "Sends Claude your answers to its findings: the one that wrote the report goes on with them, in its window, closed and opened again for it. A new one when it is no longer there. "
            + "It answers point by point; what it fixes, it commits and pushes only once you say so.", () => SendChoices(false));
        ask.Style = (Style)FindResource("Primary");
        ask.Margin = new Thickness(16, 0, 14, 0);
        choices.Children.Add(ask);
        Button redo = Redo();
        redo.Margin = new Thickness(-6, 0, 14, 0);
        choices.Children.Add(redo);
        choices.Children.Add(LinkButton("Clear", "Takes back the choices you have not sent; what you wrote shows again when you choose", () => { foreach (Choice c in kept.Choices.Values) c.Do = null; choiceRows.Clear(); main.SaveKept(); Draw(); }));
        choiceBar = new Border { Child = choices, Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 8, 14, 8), Visibility = Visibility.Collapsed };
        Dock_(shownThere, choiceBar, Dock.Bottom);
        shownThere.Children.Add(views);
        Grid.SetColumn(shownThere, 2);
        body.Children.Add(shownThere);
        dock.Children.Add(body);
        Content = dock;

        PreviewKeyDown += OnKey;
        PreviewMouseLeftButtonUp += delegate { choosing = false; };
        timer.Tick += delegate { Tick(); };
        SyncReports();
        Draw();
    }

    static void Dock_(DockPanel panel, UIElement child, Dock where)
    {
        DockPanel.SetDock(child, where);
        panel.Children.Add(child);
    }

    // A list that only builds the rows on screen.
    ListBox List()
    {
        var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Focusable = false, ItemContainerStyle = (Style)FindResource("Bare"),
            ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(RowHost)) } };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        return list;
    }

    public void Start()
    {
        timer.Start();
        Refresh();
    }

    public bool AutoPush { get { return settings.AutoPush; } }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!main.Quitting && !chats.All(MayClose)) { e.Cancel = true; return; }
        foreach (ChatBox c in chats) c.Chat.End(!main.Quitting); // quitting asks nothing, so it keeps what Claude did not push
        chats.Clear();
        KeepTyped();
        settings.ViewerMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { settings.ViewerWidth = ActualWidth; settings.ViewerHeight = ActualHeight; }
        App.SaveSettings(settings);
        timer.Stop();
        base.OnClosing(e);
    }

    // What is being written is kept, unfinished, when the window closes or PR Watch quits.
    public void KeepTyped()
    {
        foreach (Editor e in editors)
        {
            if (e.Box.Text.Trim().Length == 0 || e.Box.Text == e.Draft.Text) { e.Draft.Unfinished = e.Was; continue; }
            e.Draft.Text = e.Box.Text;
            e.Draft.Unfinished = true;
            if (!kept.Drafts.Contains(e.Draft)) kept.Drafts.Add(e.Draft);
        }
        editors.Clear();
        main.SaveKept();
    }

    // ---- What the site says ----

    void Tick()
    {
        if (!reading && pr.State == "open" && WindowState != WindowState.Minimized && DateTime.UtcNow - checkedAt > TimeSpan.FromMinutes(settings.ViewerMinutes)) Refresh();
        ReadReports();
        Status();
    }

    // The refresh button and F5: the pull request's state on the panel too (approvals, checks), not only its changes and comments.
    void RefreshAll()
    {
        Refresh();
        main.PollFor(pr);
    }

    public async void Refresh()
    {
        if (reading) { again = true; return; } // what is being read may be older than what was just pushed
        reading = true;
        Spin(true);
        Status();
        Pr of = pr;
        PrDetails before = details, now = null;
        try
        {
            now = await Task.Run(() => link.Do(r => r.Everything(of, before)));
            if (before == null || before.Head != now.Head) await Task.Run(() => MoveDrafts(now)); // opened again: commits may have come in between
            problem = null;
        }
        catch (Exception e)
        {
            problem = e.Message;
            link = main.LinkOf(pr); // the user may have given it a login since
        }
        reading = false;
        checkedAt = DateTime.UtcNow;
        Spin(false);
        if (now != null) Take(now);
        else if (details == null) Draw();
        Status();
        if (!again) return;
        again = false;
        Refresh();
    }

    // Shows what was read. Nothing is redrawn when nothing changed.
    public void Take(PrDetails now)
    {
        bool first = details == null, moved = !first && (details.Head != now.Head || details.Base != now.Base);
        string talk = J.Write(now.Discussions) + now.Description + now.Behind + now.Draft + J.Write(now.Steps) + now.NoSteps;
        foreach (string gone in logs.Keys.Where(k => !now.Steps.Any(s => s.Key == k)).ToList()) logs.Remove(gone);
        foreach (CiStep s in now.Steps.Where(s => logs.ContainsKey(s.Key) && !details.Steps.Any(o => o.Key == s.Key && o.State == s.State))) ReadLog(s, logs[s.Key]);
        if (!first && !moved && talk == was) { details = now; return; }
        was = talk;
        if (moved)
        {
            areas.Clear();
            lock (texts) texts.Clear();
            asked.Clear();
            shown.Clear();
        }
        details = now;
        List<FileDiff> changed = kept.Refresh(now);
        main.SaveKept();
        order = Walk(TreeOf(now.Files)).ToList();
        file = file == null ? null : now.Files.FirstOrDefault(f => f.Path == file.Path);
        if (moved) Say("New commits" + (changed.Count == 0 ? "." : ": " + changed.Count + " file" + (changed.Count == 1 ? "" : "s") + " you had viewed changed, no longer viewed."));
        if (first && !pr.IsAuthor) { file = order.FirstOrDefault(f => !kept.Has(f)); page = file == null ? "talk" : null; } // a reviewer starts with the code, its author with what was said
        if (file == null && page == null) page = "talk";
        if (moved && since != null) ShowSince(since, sinceWhat);
        Digest();
        Draw();
        TraceOpen();
    }

    // Background: comments not pushed yet follow their lines to the new version; one whose line changed stays on the version it was written on.
    void MoveDrafts(PrDetails now)
    {
        List<Draft> all = null;
        Dispatcher.Invoke(new Action(() => all = kept.Drafts.Concat(editors.Select(e => e.Draft)).Concat(chats.Select(c => c.Chat.At)).Distinct().Where(d => d.To != null && d.Sha != now.Head).ToList()));
        foreach (Draft d in all)
        {
            FileDiff f = now.Files.FirstOrDefault(x => x.Path == d.Path);
            if (f == null || (f.Missing && f.Hunks.Count == 0)) continue; // its changes are not known yet
            string path = d.OldSide ? d.OldPath : d.Path, a = Text(now, path, d.OldSide ? d.Base : d.Sha), b = Text(now, d.OldSide ? f.OldPath : f.Path, d.OldSide ? now.Base : now.Head);
            if (a != null && b != null) Dispatcher.Invoke(new Action(() => Diff.Move(d, f, now, a, b)));
        }
    }

    // A file at a commit, read once. Background threads only.
    string Text(PrDetails d, string path, string commit)
    {
        string id = commit + "\n" + path, text;
        lock (texts) if (texts.TryGetValue(id, out text)) return text;
        text = commit == null ? null : link.Do(r => r.File(d, path, commit));
        lock (texts) texts[id] = text;
        return text;
    }

    // The same when it was read already.
    bool Known(string path, string commit, out string text) { lock (texts) return texts.TryGetValue(commit + "\n" + path, out text); }

    // Reads what the file on screen needs, then draws it again. what: said when it fails; each is tried once per version.
    async void Load(string what, Action<PrDetails> read)
    {
        if (!asked.Add(what)) return;
        PrDetails d = details;
        string error = null;
        try { await Task.Run(() => read(d)); }
        catch (Exception e) { error = e.Message; }
        if (details != d && details.Head != d.Head) return;
        if (error != null) { asked.Remove(what); whole = false; shown.Clear(); Say("Could not read " + what + ": " + error); }
        Draw();
    }

    // Finds what became of the code under each open comment.
    async void TraceOpen()
    {
        PrDetails d = details;
        List<Discussion> todo = d.Discussions.Where(x => !x.Resolved && Traceable(x) && !areas.ContainsKey(x.Id)).ToList();
        if (todo.Count == 0) return;
        foreach (Discussion x in todo)
        {
            Area area;
            try { area = await Task.Run(() => Trace(d, x)); }
            catch (Exception) { continue; } // its card offers to try again
            if (details.Head != d.Head) return;
            areas[x.Id] = area;
        }
        Draw();
    }

    bool Traceable(Discussion d) { return d.Path != null && d.Sha != null && d.Sha != details.Head && (d.Line > 0 || d.Now > 0); }

    public Area Trace(PrDetails d, Discussion x)
    {
        FileDiff f = d.Files.FirstOrDefault(y => y.Path == x.Path) ?? d.Files.FirstOrDefault(y => y.OldPath == x.Path);
        string old = f == null ? x.Path : f.OldPath;
        string then = Text(d, x.Path, x.Sha) ?? Text(d, old, x.Sha); // renamed since
        return Diff.Trace(x, then, Text(d, f == null ? x.Path : f.Path, d.Head), x.Old ? Text(d, old, d.Base) : null);
    }

    public void SetArea(Discussion d, Area area) { areas[d.Id] = area; }

    // ---- What the user does ----

    // Something was written, resolved or thrown away: kept, pushed when that is automatic, shown.
    void Changed()
    {
        main.SaveKept();
        if (settings.AutoPush && kept.ToPush > 0) Push(true);
        Draw();
    }

    async void Push(bool automatic) { await main.Push(pr, automatic); }

    // Gives up what waits for a push: all of it, or what stays ticked.
    void Discard()
    {
        List<Draft> all = kept.Drafts.Where(d => !d.Unfinished).ToList();
        var gone = new HashSet<Draft>(all);
        Dialog ask = null;
        Action count = () => { ask.Buttons[0].Content = "Discard " + gone.Count; ask.Buttons[0].IsEnabled = gone.Count > 0; };
        var list = new StackPanel();
        foreach (Draft one in all)
        {
            Draft d = one;
            Discussion on = details.Discussions.FirstOrDefault(x => x.Id == d.On);
            string said = Regex.Replace(d.Text ?? (on == null ? "" : on.Notes[0].Text) ?? "", @"\s+", " ").Trim();
            TextBlock name = Ui.Para(d.Name(on), null, 12.5);
            if (d.Unsure) name.Inlines.Add(new System.Windows.Documents.Run("  may be on the site already: it stays there") { Foreground = Ui.Yellow });
            if (said.Length > 0)
            {
                name.Inlines.Add(new System.Windows.Documents.LineBreak());
                name.Inlines.Add(new System.Windows.Documents.Run(said.Length > 140 ? said.Substring(0, 140) + "…" : said) { Foreground = Ui.Sub });
            }
            CheckBox tick = Tick(null, null, true, yes => { if (yes) gone.Add(d); else gone.Remove(d); count(); });
            name.MaxWidth = 385; // else it does not wrap in a tick box
            tick.Content = name;
            tick.Focusable = true;
            tick.Margin = new Thickness(0, 3, 0, 3);
            list.Children.Add(tick);
        }
        var content = new StackPanel();
        content.Children.Add(Ui.Para("Only on this PC so far. What stays ticked is deleted for good; nothing changes on the site."));
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0) });
        ask = new Dialog(this, "Discard what is not pushed?", content, "Discard", "Cancel");
        count();
        ask.ShowDialog();
        if (ask.Choice != 0) return;
        if (main.Pushing(pr)) { Say("Too late: your changes are being pushed."); return; }
        kept.Drafts.RemoveAll(gone.Contains);
        Changed();
    }

    public void Finish(Editor e, bool save)
    {
        editors.Remove(e);
        if (save)
        {
            e.Draft.Text = e.Box.Text.Trim();
            e.Draft.Unfinished = false;
            if (!e.Draft.Unsure) e.Draft.Error = null;
            if (!kept.Drafts.Contains(e.Draft)) kept.Drafts.Add(e.Draft);
            if (e.Draft.Kind == "edit") kept.Drafts.RemoveAll(d => d == e.Draft && details.Discussions.Any(t => t.Id == d.On && t.Notes.Any(n => n.Edit == d.Note && n.Text == d.Text))); // as it was
            Changed();
        }
        else { e.Draft.Unfinished = e.Was; Draw(); }
        Focus();
    }

    Editor Write(Draft d, bool fresh, string hint)
    {
        Editor e = editors.FirstOrDefault(x => x.Draft == d);
        if (e == null)
        {
            editors.Add(e = new Editor(this, d, fresh, hint, d.To == null || d.OldSide ? (Func<string>)null : () => Suggestion(d)) { Was = d.Unfinished });
            d.Unfinished = true; // a push leaves it alone meanwhile
        }
        Draw();
        e.Focus();
        return e;
    }

    // The commented lines as a block the author can apply on the site. GitLab wants how many lines above it replaces.
    string Suggestion(Draft d)
    {
        int first = d.From == null || d.From.Kind == '-' ? d.To.New : d.From.New;
        string text;
        Known(d.Path, d.Sha, out text);
        List<string> all = text == null ? null : Diff.Lines(text);
        var lines = new List<string>();
        for (int n = first; n <= d.To.New; n++) lines.Add(all != null && n <= all.Count ? all[n - 1] : Diff.LineAt(file, n).Text);
        if (lines.Contains(null)) { Say("Show the lines in between first: a suggestion replaces them all."); return null; }
        return "```suggestion" + (pr.Kind == "gitlab" ? ":-" + (d.To.New - first) + "+0" : "") + "\n" + string.Join("\n", lines) + "\n```";
    }

    Draft NewDraft(string path) { return new Draft { Path = path, Sha = details.Head, Base = details.Base, Start = details.Start }; }

    public bool CanComment { get { return since == null && details != null; } }

    // The chosen lines when row is one of them, else that line, as what a comment or a chat is about. Null: nothing on that side.
    Draft About(Row row, bool old, out List<DiffLine> lines)
    {
        lines = (IsChosen(row) && ChosenOld == old ? rows.GetRange(from, to - from + 1) : new List<Row> { row }).Select(r => r.On(old)).Where(l => l != null).ToList();
        if (lines.Count == 0) return null;
        // Asked again from the file: with spaces ignored, a changed line shows as unchanged.
        Func<DiffLine, DiffLine> real = l => l.Kind != ' ' ? l : row.Split && old ? Diff.LineAt(file, l.Old, true) : Diff.LineAt(file, l.New);
        Draft d = NewDraft(file.Path);
        d.OldPath = file.OldPath;
        d.From = real(lines.First());
        d.To = real(lines.Last());
        return d;
    }

    // The + of a line.
    public void CommentOn(Row row, bool old)
    {
        List<DiffLine> lines;
        Draft d = About(row, old, out lines);
        if (d != null) Write(d, true, "Comment on " + (lines.Count == 1 ? "this line" : "these " + lines.Count + " lines"));
    }

    // The right-click menu of a line, or of the chosen ones when it is one of them.
    // place: where in the line, for the word to search for when nothing is highlighted.
    public ContextMenu LineMenu(Row row, bool old, int place)
    {
        if (!IsChosen(row) || ChosenOld != old) { Choose(row, old, false); choosing = false; }
        var menu = new ContextMenu();
        Action<object, Action> item = (name, act) =>
        {
            var i = new MenuItem { Header = name };
            i.Click += delegate { act(); };
            menu.Items.Add(i);
        };
        List<DiffLine> lines = null;
        Draft at = CanComment ? About(row, old, out lines) : null;
        if (at != null)
        {
            if (lines.Any(l => l.Kind != ' ')) item("Ask Claude to explain this change", () => AskClaude(at, lines, "Explain this change: what it does, and why."));
            item("Ask Claude to explain this code", () => AskClaude(at, lines, "Explain this code."));
            item("Ask Claude where it is used", () => AskClaude(at, lines, "Where is it used, and what depends on it?"));
            item("Ask Claude what it could break", () => AskClaude(at, lines, "What could this break?"));
            item("Ask Claude something else…", () => AskClaude(at, lines, null));
            item("Comment", () => CommentOn(row, old));
        }
        DiffLine line = row.On(old);
        int a, b;
        if (!Marks(row, out a, out b)) { int[] word = Diff.Word(line.Text ?? "", place); a = word[0]; b = word[1]; }
        string what = (line.Text ?? "").Substring(a, b - a);
        foreach (bool all in new[] { false, true })
        {
            bool every = all;
            var name = new DockPanel();
            TextBlock keys = Ui.T(all ? "Ctrl+Shift+F" : "Ctrl+F", 11.5, Ui.Dim);
            keys.Margin = new Thickness(24, 0, 0, 0);
            Dock_(name, keys, Dock.Right);
            name.Children.Add(Ui.T("Find " + (what.Length == 0 ? "" : "\"" + (what.Length > 30 ? what.Substring(0, 30) + "…" : what) + "\" ") + (all ? "in the whole pull request" : "in this file") + (what.Length == 0 ? "…" : ""), 13, Ui.Text));
            item(name, () => Search(every, what, line, a));
        }
        item("Copy", CopyLines);
        return menu;
    }

    void CopyLines()
    {
        string part = Highlighted;
        try { Clipboard.SetText(part.Length > 0 ? part : string.Join("\r\n", rows.GetRange(from, to - from + 1).Select(r => r.On(ChosenOld)).Where(l => l != null).Select(l => l.Text))); Say("Copied."); }
        catch (System.Runtime.InteropServices.ExternalException) { } // another app holds the clipboard
    }

    // ---- Chats with Claude ----

    ChatBox OpenChat(Draft at, string hint, Func<Chat, string, string> first)
    {
        Pr of = pr;
        string effort = settings.ReviewEffort;
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        var chat = new Chat(at, a => Dispatcher.BeginInvoke(a), c => App.Demo ? new DemoClaude(c).Take : Reviewer.Open(c, of, effort, hosts), (c, text) => first(c, text) + Reviewer.Moved(c.Former), pr.CanChange);
        ChatBox box = null;
        Button close = main.IconButton("\uE711", "Close the chat: this Claude ends with it", () => { if (MayClose(box)) { EndChat(box, true); Draw(); } });
        close.Width = close.Height = 22;
        close.Focusable = false;
        box = new ChatBox(chat, markdown, close, hint, GoAhead);
        chat.Changed += delegate
        {
            box.Update();
            if (chat.Working || !box.Went) return;
            box.Went = false; // it has a question, or could not
            if (chat.Answer != null) PostAnswer(box);
        };
        chats.Add(box);
        return box;
    }

    // One comment: Claude looks into it at once.
    void AskClaude(Discussion d)
    {
        Repo r = Repo.Parse(pr.Watch);
        Pr of = pr;
        PrDetails now = details;
        List<Pr> others = main.Others(pr);
        ChatBox box = OpenChat(new Draft { Kind = "reply", On = d.Id }, "Talk with Claude about this comment", (c, text) => Reviewer.CommentPrompt(r, of, now, d, others, c.Tree, c.Folder != null));
        box.Chat.Send(null);
        Draw();
        box.Focus();
    }

    // A report or one of its findings (f): a copy of the session that wrote it knows all it read. on: Finding.Mark, or ReportId.
    void AnswerReport(string on, Finding f, string session)
    {
        Pr of = pr;
        ChatBox box = OpenChat(new Draft { Kind = "finding", On = on }, f == null ? "Answer Claude about this report" : "Answer Claude about this finding",
            (c, text) => Reviewer.FindingPrompt(of, f, text, c.Tree, c.Folder != null && !string.Equals(c.Folder.TrimEnd('\\'), App.Home, StringComparison.OrdinalIgnoreCase)));
        box.Chat.Fork = session;
        Draw();
        box.Focus();
    }

    static string ReportId(SeenReport r) { return "report:" + r.Review.Session; }

    // The chat there, or null and the button that opens it, when the session is still on this PC.
    void PutAnswer(Panel body, Panel foot, string on, Finding f, SeenReport r)
    {
        ChatBox chat = chats.FirstOrDefault(c => c.Chat.At.On == on);
        if (chat != null) { Ui.Detach(chat.Element); body.Children.Add(chat.Element); return; }
        if (r == null || (r.File == null && !App.Demo)) return;
        foot.Children.Add(Plain("Answer Claude…", "Opens a private chat here with a copy of the Claude that wrote this report: tell it where it is wrong, or ask for more. Nothing of it goes on the site.", () => AnswerReport(on, f, r.Review.Session)));
    }

    // Lines. question: null when the user has yet to write it.
    void AskClaude(Draft at, List<DiffLine> lines, string question)
    {
        Repo r = Repo.Parse(pr.Watch);
        Pr of = pr;
        ChatBox box = OpenChat(at, "Ask Claude about " + (lines.Count == 1 ? "this line" : "these " + lines.Count + " lines"), (c, text) => Reviewer.LinesPrompt(r, of, at, lines, text, c.Folder != null));
        if (question != null) box.Chat.Send(question);
        Draw();
        box.Focus();
    }

    void GoAhead(ChatBox box)
    {
        if (box.Chat.Answer != null) { PostAnswer(box); return; }
        if (!pr.CanChange) { Say("This pull request is locked again: changing its code is up to its author."); return; }
        box.Went = true;
        box.Chat.Send("Go ahead: change the code as you propose, commit, push, then give the answer to post.");
    }

    // On the comment, or as a new one that quotes it where the site has no replies. Nothing else that waits is pushed with it.
    async void PostAnswer(ChatBox box)
    {
        Discussion d = details.Discussions.First(x => x.Id == box.Chat.At.On); // Take closes the chat of one that is gone
        Draft answer = d.CanReply ? new Draft { Kind = "reply", On = d.Id, Note = d.Notes[0].Id } : NewDraft(null);
        answer.Text = (d.CanReply ? "" : "> " + (d.Notes[0].Text ?? "").Trim().Replace("\r\n", "\n").Replace("\n", "\n> ") + "\n\n") + box.Chat.Answer;
        kept.Drafts.Add(answer);
        main.SaveKept();
        EndChat(box, true);
        Draw();
        await main.Push(pr, false, answer);
    }

    // Asks first when that loses work.
    bool MayClose(ChatBox box)
    {
        return !box.Chat.HasWork || Dialog.Ask(this, "Close the chat with Claude?", "Claude checked the branch out in a temporary folder to change the code. What it did not push yet is deleted with the chat.",
            "Keep chatting", "Close and delete") == 1;
    }

    void EndChat(ChatBox box, bool discard)
    {
        chats.Remove(box);
        Ui.Detach(box.Element);
        box.Chat.End(discard);
    }

    // at: where in the line, for a highlight that starts there.
    public void Choose(Row row, bool old, bool more, int at = 0)
    {
        markA = markB = at;
        if (more && from >= 0 && old == ChosenOld) { from = Math.Min(from, row.Index); to = Math.Max(to, row.Index); }
        else { from = to = row.Index; ChosenOld = old; }
        choosing = true;
        anchor = from;
        Focus();
        if (Chosen != null) Chosen();
    }
    int anchor;

    public void ChooseTo(Row row)
    {
        if (!choosing) return;
        from = Math.Min(anchor, row.Index);
        to = Math.Max(anchor, row.Index);
        if (Chosen != null) Chosen();
        if (to > from) Say((to - from + 1) + " lines chosen: right-click to ask Claude about them, C to comment, Ctrl+C to copy.");
    }

    // A drag that stays in one line highlights a part of it.
    public bool Marking(Row row) { return choosing && from == to && IsChosen(row) && row.On(ChosenOld) != null; }

    public void MarkTo(int at)
    {
        if (at == markB) return;
        markB = at;
        if (Chosen != null) Chosen();
        Say("Ctrl+F finds it in the file, Ctrl+Shift+F in the whole pull request, Ctrl+C copies it.");
    }

    public void MarkWord(int[] word)
    {
        markA = word[0];
        choosing = false;
        MarkTo(word[1]);
        if (Chosen != null) Chosen();
    }

    // The highlighted part of the one line chosen, from a to b.
    public bool Marks(Row row, out int a, out int b)
    {
        a = Math.Min(markA, markB);
        b = Math.Max(markA, markB);
        DiffLine line = from == to && IsChosen(row) ? row.On(ChosenOld) : null;
        return line != null && a < b && b <= (line.Text ?? "").Length;
    }

    string Highlighted
    {
        get
        {
            int a, b;
            return from >= 0 && from < rows.Count && Marks(rows[from], out a, out b) ? rows[from].On(ChosenOld).Text.Substring(a, b - a) : "";
        }
    }

    // ---- Search ----

    public string Sought { get { return finding ? findBox.Text : ""; } }

    public bool IsAt(DiffLine line, int at) { return hit >= 0 && hits[hit].File == file && hits[hit].At == at && Alike(hits[hit].Line, line); }

    // In the file on screen, or in every file, on the tab with all of them. what: empty keeps what was searched for before. line, at: where
    // it was highlighted, to start from there.
    void Search(bool all, string what, DiffLine line = null, int at = 0)
    {
        findAll = all || page != null; // a page has no file to search
        if (findAll) tab = "all";
        finding = true;
        bool go = !findAll || !string.IsNullOrEmpty(what) || hit >= 0;
        if (!string.IsNullOrEmpty(what)) findBox.Text = what; else if (hit >= 0) { line = hits[hit].Line; at = hits[hit].At; }
        hit = -1;
        double y;
        if (line == null && page == null) line = OnTop(out y);
        from = to = -1; // what was highlighted is a place found now
        Draw();
        findBox.Focus();
        findBox.SelectAll();
        if (go) GoHit(After(line, at));
    }

    void CloseSearch()
    {
        finding = false;
        Draw();
        Focus();
    }

    // Each letter goes on from the place found so far. In the whole pull request only the list follows, not the file on screen.
    void Typed()
    {
        double y;
        DiffLine line = hit >= 0 ? hits[hit].Line : page == null ? OnTop(out y) : null;
        int at = hit >= 0 ? hits[hit].At : 0;
        Find();
        DrawFind();
        if (!findAll && hit < 0) GoHit(After(line, at));
    }

    void Step(int by)
    {
        double y;
        GoHit(hit >= 0 ? hit + by : After(page == null ? OnTop(out y) : null, 0));
    }

    // The first one from a place in the file on screen on; after the last, the first of all.
    int After(DiffLine line, int at)
    {
        int here = order.IndexOf(file);
        return line == null ? 0 : Math.Max(0, hits.FindIndex(h =>
        {
            int c = h.File == file ? Diff.Compare(h.Line, line) : order.IndexOf(h.File).CompareTo(here);
            return c > 0 || c == 0 && h.At >= at;
        }));
    }

    // Everywhere the text searched for is, again after each change of what is shown; the one gone to stays.
    void Find()
    {
        Hit was = hit >= 0 ? hits[hit] : null;
        string what = Sought, text;
        Func<Hunk, Hunk> look = h => settings.ViewerIgnoreSpace ? Diff.IgnoreSpace(h) : h;
        hit = -1;
        if (what.Length == 0 || details == null || !findAll && page != null) hits = new List<Hit>();
        else if (findAll) hits = order.SelectMany(f => Diff.Search(f, f.Hunks.Where(Listed).SelectMany(h => look(h).Lines), what)).ToList();
        else if (tab == "all" || whole || since != null)
            hits = Diff.Search(file, Diff.Every((since != null ? sinceHunks ?? new List<Hunk>() : file.Hunks).Select(look), Known(file.Path, details.Head, out text) && text != null ? Diff.Lines(text) : null), what);
        else hits = Diff.Search(file, rows.SelectMany(r => new[] { r.A, r.B }).Where(l => l != null).Distinct().OrderBy(l => l, Comparer<DiffLine>.Create(Diff.Compare)), what); // only what this tab shows
        hitsOf = Enumerable.Range(0, hits.Count).ToLookup(i => hits[i].File);
        if (was != null) hit = hits.FindIndex(h => h.File.Path == was.File.Path && h.At == was.At && Alike(h.Line, was.Line));
    }

    void GoHit(int to_)
    {
        if (hits.Count == 0) return;
        hit = (to_ + hits.Count) % hits.Count;
        Hit h = hits[hit];
        if (page != null || h.File != file || findAll && since != null) Show(h.File);
        Predicate<Row> here = r => Alike(r.On(false), h.Line) || Alike(r.On(true), h.Line);
        bool old = h.Line.Kind == '-';
        if (!rows.Exists(here)) { Reveal(file, old, old ? h.Line.Old : h.Line.New); Draw(); }
        if (!rows.Exists(here)) { shown.Add(new[] { Math.Max(1, h.Line.New - 8), h.Line.New + 8 }); Draw(); }
        ScrollTo(rows.Find(here));
        DrawFind();
    }

    // What of the search is on screen: the bar, the places in the code, and the list on the left when it is in every file.
    void DrawFind()
    {
        findBar.Visibility = finding && details != null && (findAll || page == null) ? Visibility.Visible : Visibility.Collapsed;
        everywhere.IsChecked = findAll;
        if (Chosen != null) Chosen();
        if (!finding || details == null) return;
        int files = hitsOf.Count, unread = findAll ? details.Files.Count(f => f.Missing && f.Hunks.Count == 0 && !f.Binary) : 0;
        findCount.Text = Sought.Length == 0 ? "" : (hits.Count == 0 ? "Not found" : (hit < 0 ? "" : hit + 1 + " of ") + hits.Count + (hit < 0 ? " found" : "") + (findAll ? " in " + files + (files == 1 ? " file" : " files") : ""))
            + (unread == 0 || Sought.Length == 0 ? "" : "  ·  " + (unread == 1 ? "1 file" : unread + " files") + " too large, not searched: open " + (unread == 1 ? "it" : "them") + " first");
        if (!findAll) return;
        tree.ItemsSource = TreeRows();
        Row at = hit < 0 ? null : tree.Items.Cast<Row>().LastOrDefault(r => r.Hit >= 0 && r.Hit <= hit);
        if (at != null) tree.ScrollIntoView(at);
    }

    public bool IsChosen(Row row) { return from >= 0 && row.Index >= from && row.Index <= to && rows.Count > row.Index && rows[row.Index] == row; }

    void Resolve(Discussion d, bool on)
    {
        int undone = kept.Drafts.RemoveAll(x => x.On == d.Id && (x.Kind == "resolve" || x.Kind == "reopen"));
        if (undone == 0 || d.Resolved != on) kept.Drafts.Add(new Draft { Kind = on ? "resolve" : "reopen", On = d.Id, Note = d.Notes[0].Id });
        if (d.Resolved == on) kept.Drafts.RemoveAll(x => x.On == d.Id && (x.Kind == "resolve" || x.Kind == "reopen")); // back as it is on the site
        Changed();
    }

    Draft DraftChange { get { return kept.Drafts.LastOrDefault(d => d.SetsDraft); } }

    // As the user wants it: what was read on the site, or their change not pushed yet.
    public bool IsDraft { get { Draft change = DraftChange; return change != null ? change.Kind == "draft" : details != null ? details.Draft : pr.Draft; } }

    public void SetDraft(bool on)
    {
        if (DraftChange != null && main.Pushing(pr)) return; // on its way
        kept.Drafts.RemoveAll(d => d.SetsDraft);
        if (on != (details != null ? details.Draft : pr.Draft)) kept.Drafts.Add(new Draft { Kind = on ? "draft" : "ready" }); // else back as it is on the site
        Changed();
    }

    void Check(FileDiff f, IEnumerable<string> marks, bool on)
    {
        List<string> these = marks.ToList();
        foreach (string mark in these) open.Remove("hunk:" + mark);
        kept.Check(f, these, on, details.Head);
        main.SaveKept();
        if (f == file && page == null && (tab == "all" ? on && kept.Has(f) : !Listed(f))) NextFile(); else Draw();
    }

    bool Listed(FileDiff f) { return tab == "all" || kept.Part(f, tab == "viewed"); }
    bool Listed(Hunk h) { return tab == "all" || kept.Viewed.Contains(h.Mark) == (tab == "viewed"); }

    // To the next file with something to view, or something viewed on that tab.
    void NextFile()
    {
        int at = order.IndexOf(file);
        FileDiff next = order.Skip(at + 1).Concat(order.Take(Math.Max(0, at))).FirstOrDefault(f => kept.Part(f, tab == "viewed"));
        if (next != null) { Show(next); return; }
        Say(tab == "viewed" ? "Nothing viewed anymore." : "Every file is viewed.");
        Draw();
    }

    void Tab(string which)
    {
        tab = settings.ViewerFiles = which;
        App.SaveSettings(settings);
        FileDiff first = page == null && since == null && !Listed(file) ? order.FirstOrDefault(Listed) : null;
        if (first != null) Show(first); else Draw();
    }

    // Before going to a line: unfolds the hunk it is in, and leaves a tab that does not show it.
    void Reveal(FileDiff f, bool old, int line)
    {
        Hunk at = f.Hunks.FirstOrDefault(h => old ? line >= h.OldFirst && line < h.OldFirst + h.OldCount : line >= h.First && line < h.First + h.NewCount);
        if (at != null) open.Add("hunk:" + at.Mark);
        if (at == null || !Listed(at)) tab = "all";
    }

    public void Show(FileDiff f, string scrollTo = null)
    {
        if (f != file || since != null) { shown.Clear(); whole = false; from = to = -1; }
        since = null;
        page = null;
        file = f;
        if (!Listed(f)) tab = "all"; // come from a link
        Draw(true);
        if (scrollTo != null) ScrollTo(scrollTo);
        int at = order.IndexOf(f);
        var row = tree.Items.Cast<Row>().FirstOrDefault(r => r.Id == f.Path);
        if (row != null) tree.ScrollIntoView(row);
    }

    public void ShowPage(string name)
    {
        page = name;
        Draw(true);
        Review now = main.ReviewOf(pr.Key);
        followed = -1;
        if (name == "claude" && now != null && now.Status == "busy") Follow();
    }

    void ScrollTo(string id) { ScrollTo(rows.FirstOrDefault(r => r.Id == id)); }

    void ScrollTo(Row row)
    {
        if (row == null) return;
        code.UpdateLayout();
        code.ScrollIntoView(rows[Math.Min(rows.Count - 1, row.Index + 6)]); // some code under it
        code.UpdateLayout();
        code.ScrollIntoView(rows[Math.Max(0, row.Index - 6)]); // and above
        code.UpdateLayout();
        code.ScrollIntoView(row);
    }

    // To a line of the new version of a file, shown even when it is far from any change.
    void GoLine(FileDiff f, int line)
    {
        if (line > 0) Reveal(f, false, line);
        Show(f);
        if (line <= 0) return;
        if (!shown.Any(s => s[0] <= Math.Max(1, line - 8) && s[1] >= line + 8)) shown.Add(new[] { Math.Max(1, line - 8), line + 8 });
        goLine = line;
        Draw();
    }
    int goLine; // to scroll to once the file is read

    void Go(Discussion d)
    {
        going = d.Id;
        FileDiff f = details.Files.FirstOrDefault(x => x.Path == d.Path) ?? details.Files.FirstOrDefault(x => x.OldPath == d.Path);
        if (f == null) { ShowPage("talk"); Say("Its file is no longer changed by this pull request."); return; }
        open.Add("talk:" + d.Id);
        Show(f, "talk:" + d.Id);
        if (rows.Any(r => r.Id == "talk:" + d.Id)) return;
        Reveal(f, d.Old, LineOf(d));
        Show(f, "talk:" + d.Id);
    }

    // N and P: from one open comment to the next, across files.
    void GoOpen(int step)
    {
        List<Discussion> all = details.Discussions.Where(d => d.Path != null && !d.Resolved && details.Files.Any(f => f.Path == d.Path || f.OldPath == d.Path))
            .OrderBy(d => order.FindIndex(f => f.Path == d.Path || f.OldPath == d.Path)).ThenBy(LineOf).ToList();
        if (all.Count == 0) { Say("No open comment on the code."); return; }
        int at = all.FindIndex(d => d.Id == going);
        Go(all[at < 0 ? (step > 0 ? 0 : all.Count - 1) : (at + step + all.Count) % all.Count]);
    }

    int LineOf(Discussion d)
    {
        Area a;
        return d.Now > 0 ? d.Now : !d.Old && areas.TryGetValue(d.Id, out a) ? a.Now : 0;
    }

    // The file's changes since a commit: since a comment, or since it was last viewed.
    void ShowSince(string commit, string what)
    {
        FileDiff f = file;
        since = commit;
        sinceWhat = what;
        sinceHunks = null;
        page = null;
        whole = false;
        shown.Clear();
        from = to = -1;
        asked.Remove("the earlier version");
        Load("the earlier version", d =>
        {
            string then = Text(d, f.Path, commit) ?? Text(d, f.OldPath, commit), now = Text(d, f.Path, d.Head);
            List<Hunk> hunks = Diff.Between(then, now);
            Dispatcher.Invoke(new Action(() => { if (since == commit && file == f) sinceHunks = hunks; }));
        });
        Draw(true);
    }

    // What `src/app.cs:12` in a text opens, when that file is in the pull request.
    Action PlaceOf(string text)
    {
        Match m = Report.Ref.Match(text);
        if (!m.Success || m.Index != 0 || details == null) return null;
        FileDiff f = Report.Find(details.Files, m.Groups[1].Value);
        return f == null ? (Action)null : () => GoLine(f, int.Parse(m.Groups[2].Value));
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) { RefreshAll(); e.Handled = true; return; }
        if (details == null) return;
        bool typing = Keyboard.FocusedElement is TextBoxBase, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.F && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.Control)
        {
            var box = Keyboard.FocusedElement as TextBox;
            string part = Highlighted;
            if (box != null && box != findBox) Search(shift, box.SelectedText.IndexOf('\n') < 0 ? box.SelectedText : null);
            else Search(shift, part, part.Length > 0 ? rows[from].On(ChosenOld) : null, Math.Min(markA, markB));
            e.Handled = true;
            return;
        }
        if (finding && (e.Key == Key.F3 || e.Key == Key.Enter && findBox.IsKeyboardFocused)) { Step(shift ? -1 : 1); e.Handled = true; return; }
        if (finding && e.Key == Key.Escape && (!typing || findBox.IsKeyboardFocused)) { CloseSearch(); e.Handled = true; return; }
        if (typing) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C && page == null && from >= 0)
        {
            CopyLines();
            e.Handled = true;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        int at = order.IndexOf(file);
        if (e.Key == Key.V && page == null && since == null) Check(file, file.Marks, !kept.Has(file));
        else if (e.Key == Key.J || e.Key == Key.K)
        {
            FileDiff next = e.Key == Key.K ? order.Take(Math.Max(0, at)).LastOrDefault(Listed) : order.Skip(page == null ? at + 1 : Math.Max(0, at)).FirstOrDefault(Listed);
            if (next != null) Show(next);
        }
        else if (e.Key == Key.N) GoOpen(1);
        else if (e.Key == Key.P) GoOpen(-1);
        else if (e.Key == Key.C && page == null && from >= 0 && CanComment) CommentOn(rows[to], ChosenOld);
        else if (e.Key == Key.Escape) { from = to = -1; if (Chosen != null) Chosen(); }
        else e.Handled = false;
    }

    // ---- Claude's reports ----

    // Every session started on it, the one on the panel included, newest first.
    void SyncReports()
    {
        Review now = main.ReviewOf(pr.Key);
        if (now != null && !Reviewer.Moves(now.Job) && !kept.Reports.Any(r => r.Session == now.Session)) kept.Reports.Insert(0, now);
        foreach (Review r in kept.Reports.Where(r => !reports.Any(x => x.Review.Session == r.Session)).ToList()) reports.Add(new SeenReport { Review = r });
        reports.Sort((a, b) => b.Review.Started.CompareTo(a.Review.Started));
    }

    async void ReadReports()
    {
        if (readingReports || App.Demo) return;
        readingReports = true;
        SyncReports();
        List<SeenReport> all = reports.ToList();
        Review here = main.ReviewOf(pr.Key);
        bool changed = false, look = page == "claude";
        try
        {
            changed = await Task.Run(() =>
            {
                bool any = false;
                foreach (SeenReport r in all)
                {
                    if (look && (here == null || here.Session != r.Review.Session)) // the panel follows that one
                    {
                        var seen = new Review { Session = r.Review.Session };
                        Reviewer.Update(seen);
                        any |= seen.Status != r.Status;
                        r.Status = seen.Status;
                    }
                    if (r.File == null) r.File = Report.FileOf(r.Review.Session);
                    if (r.File == null || !File.Exists(r.File)) continue;
                    long length = new FileInfo(r.File).Length;
                    if (length == r.Length) continue;
                    List<Turn> turns = Report.Read(r.File);
                    any |= J.Write(turns) != J.Write(r.Turns);
                    r.Turns = turns;
                    r.Length = length;
                }
                return any;
            });
        }
        catch (IOException) { } // read again in a moment
        catch (UnauthorizedAccessException) { }
        readingReports = false;
        if (changed) Reported();
    }

    FrameworkElement lastStart, lastEnd; // on Claude's page, the first and last thing of what the session on it wrote last
    double followed = -1; // where the page was scrolled to follow it

    // There is more in a report. The page goes on with it as long as its end is on screen, or the user did not scroll since it last did.
    void Reported()
    {
        bool follow = page == "claude" && (lastEnd == null || Math.Abs(pageView.VerticalOffset - followed) < 1
            || pageView.IsAncestorOf(lastEnd) && lastEnd.TransformToAncestor(pageView).Transform(new Point(0, lastEnd.ActualHeight)).Y <= pageView.ViewportHeight);
        Digest();
        Draw();
        if (follow) Follow();
    }

    // Down to the end of what was written last, or to its start when it does not fit: it is read from there.
    void Follow()
    {
        if (lastEnd == null || !pageBody.Children.Contains(lastEnd)) return;
        pageView.UpdateLayout();
        double start = lastStart.TransformToAncestor(pageView).Transform(new Point()).Y - 16, end = lastEnd.TransformToAncestor(pageView).Transform(new Point(0, lastEnd.ActualHeight)).Y + 16 - pageView.ViewportHeight;
        if (Math.Min(start, end) > 0) pageView.ScrollToVerticalOffset(pageView.VerticalOffset + Math.Min(start, end));
        pageView.UpdateLayout();
        followed = pageView.VerticalOffset;
    }

    public void SetReport(List<Turn> turns) // the demo's
    {
        SyncReports();
        reports[0].Turns = turns;
        if (details == null) Digest(); else Reported();
    }

    // The findings of each report, placed on the pull request's files.
    void Digest()
    {
        foreach (SeenReport r in reports)
        {
            r.Pieces = null;
            r.Source = null;
            List<Turn> said = r.Turns.Where(x => (r.Review.Job == "review" || r.Review.Job == null) && Reviewer.AsksReview(x.Ask)).ToList();
            r.Verdict = Report.Verdict(said, out r.Judged);
            foreach (Turn t in Report.NewestFirst(said))
            {
                List<Piece> pieces = Report.Pieces(t.Answer, details == null ? new List<FileDiff>() : details.Files);
                if (!pieces.Any(p => p.Finding != null)) continue;
                r.Pieces = pieces;
                r.Source = t;
                break;
            }
        }
        SeenReport newest = reports.FirstOrDefault(r => r.Pieces != null);
        if (newest != null && details != null && newest.Source.At > DateTime.MinValue)
            foreach (Piece p in newest.Pieces.Where(x => x.Finding != null)) p.Finding.Old = details.Versions.Any(v => v.Key > newest.Source.At);
        findings = newest == null ? new List<Finding>() : newest.Pieces.Where(p => p.Finding != null && !kept.Dismissed.Contains(p.Finding.Mark)).Select(p => p.Finding).ToList();
        foreach (ChatBox c in chats.Where(c => Lost(c.Chat.At)).ToList())
        {
            EndChat(c, false);
            Say("A chat with Claude was closed: what it was about is no longer in the pull request, or in the report.");
        }
    }

    bool Lost(Draft at)
    {
        return at.Kind == "finding" ? !reports.Any(r => ReportId(r) == at.On || r.Pieces != null && r.Pieces.Any(p => p.Finding != null && p.Finding.Mark == at.On))
            : at.On != null ? !details.Discussions.Any(d => d.Id == at.On) : !details.Files.Any(f => f.Path == at.Path);
    }

    void Dismiss(Finding f)
    {
        if (!kept.Dismissed.Remove(f.Mark)) kept.Dismissed.Add(f.Mark); // again: puts it back
        kept.Choices.Remove(f.Mark);
        choiceRows.Remove(f.Mark);
        main.SaveKept();
        Digest();
        Draw();
    }

    void CommentFinding(Finding f)
    {
        FileDiff at = f.Path == null ? null : details.Files.FirstOrDefault(x => x.Path == f.Path);
        Draft d = NewDraft(at == null ? null : at.Path);
        d.Text = f.Comment;
        if (at == null || f.Line <= 0) { page = "talk"; Write(d, true, "Comment on the pull request"); pageView.ScrollToEnd(); return; }
        d.OldPath = at.OldPath;
        if (at.Missing && at.Hunks.Count == 0) // the site did not give its lines, they are not read yet
        {
            d.Text = "Line " + f.Line + ": " + d.Text;
            Show(at);
            Write(d, true, "Comment on the file");
            return;
        }
        d.From = Diff.LineAt(at, f.Line);
        d.To = Diff.LineAt(at, f.To);
        if (file != at || page != null) GoLine(at, f.To);
        Write(d, true, "Comment on this line");
    }

    // ---- Drawing ----

    public void PrChanged(Pr now)
    {
        if (now != null) pr = now;
        SyncReports();
        Review r = main.ReviewOf(pr.Key);
        string news = J.Write(pr) + J.Write(kept.Drafts) + main.Pushing(pr) + settings.AutoPush + (r == null ? "" : r.Session + r.Status + r.Worked);
        if (news == told) return;
        told = news;
        auto.IsChecked = settings.AutoPush;
        foreach (Editor e in editors) e.SetAuto(settings.AutoPush);
        Draw();
    }

    public void Say(string text)
    {
        said = text;
        saidAt = DateTime.UtcNow;
        Status();
    }

    public void Status()
    {
        bool talking = said != null && DateTime.UtcNow - saidAt < TimeSpan.FromSeconds(12);
        status.Foreground = !talking && problem != null ? Ui.Yellow : Ui.Sub;
        status.Text = talking ? said : reading && details == null ? "Reading the pull request…" : problem != null ? "⚠ " + problem
            : "Checked " + (DateTime.UtcNow - checkedAt < TimeSpan.FromMinutes(1) ? "just now" : Look.Age(DateTime.UtcNow - checkedAt) + " ago")
                + (pr.State == "open" ? ", again every " + (settings.ViewerMinutes == 1 ? "minute" : settings.ViewerMinutes + " minutes") : "") + (details == null ? "" : "  ·  last commit " + details.Head.Substring(0, Math.Min(8, details.Head.Length)));
        status.ToolTip = problem;
    }

    void Spin(bool on)
    {
        var rotate = (RotateTransform)spinner.RenderTransform;
        rotate.BeginAnimation(RotateTransform.AngleProperty, on ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
        spinner.Foreground = on ? Ui.Accent : Ui.Sub;
    }

    static ScrollViewer Scroller(DependencyObject list)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(list); i++)
        {
            DependencyObject c = VisualTreeHelper.GetChild(list, i);
            ScrollViewer s = c as ScrollViewer ?? Scroller(c);
            if (s != null) return s;
        }
        return null;
    }

    // Everything, from what is known now. top: another file or page, from its start; else what is on screen stays where it is.
    void Draw(bool top = false)
    {
        Editor writing = editors.FirstOrDefault(e => e.Box.IsKeyboardFocused);
        ChatBox chatting = chats.FirstOrDefault(c => c.Box.IsKeyboardFocused);
        var telling = Keyboard.FocusedElement as TextBox; // more about the answer to a finding
        if (telling != null && !choiceRows.Values.Contains(telling.Tag)) telling = null;
        Rights();
        if (finding && findAll) Find();
        DrawHeader();
        DrawNav();
        tree.ItemsSource = TreeRows();
        pageView.Visibility = page != null ? Visibility.Visible : Visibility.Collapsed;
        fileView.Visibility = page == null ? Visibility.Visible : Visibility.Collapsed;
        if (page != null)
        {
            foreach (FrameworkElement e in editors.Select(e => e.Element).Concat(chats.Select(c => c.Element))) Ui.Detach(e);
            pageBody.Children.Clear();
            if (details == null) pageBody.Children.Add(Ui.Para(problem ?? "Reading the pull request…", problem != null ? Ui.Yellow : Ui.Sub));
            else if (page == "talk") DrawTalk(); else if (page == "claude") DrawClaude(); else DrawStatus();
            if (top) pageView.ScrollToTop();
        }
        else
        {
            DrawFileHead();
            ScrollViewer scroll = Scroller(code);
            double offset = scroll == null || top ? 0 : scroll.VerticalOffset, y = 0;
            DiffLine reading = scroll == null || top ? null : OnTop(out y);
            DiffLine first = from >= 0 && from < rows.Count ? rows[from].On(ChosenOld) : null, last = to >= 0 && to < rows.Count ? rows[to].On(ChosenOld) : null;
            rows = FileRows();
            for (int i = 0; i < rows.Count; i++) rows[i].Index = i;
            // The chosen lines may have moved in the list.
            from = first == null ? -1 : rows.FindIndex(r => Alike(r.On(ChosenOld), first));
            to = last == null || from < 0 ? -1 : rows.FindLastIndex(r => Alike(r.On(ChosenOld), last));
            if (to < from) from = to = -1;
            code.ItemsSource = rows;
            if (scroll != null)
            {
                code.UpdateLayout();
                scroll.ScrollToVerticalOffset(offset);
                Row same = reading == null ? null : rows.FirstOrDefault(r => Alike(r.On(false), reading) || Alike(r.On(true), reading))
                    ?? rows.Where(r => reading.New > 0 && r.On(false) != null && r.On(false).New > 0).OrderBy(r => Math.Abs(r.On(false).New - reading.New)).FirstOrDefault(); // hidden now: the closest
                if (same != null) Keep(scroll, same, y);
            }
            string text;
            if (goLine > 0 && Known(file.Path, details.Head, out text))
            {
                Row row = rows.FirstOrDefault(r => r.A != null && r.On(false) != null && r.On(false).Kind != '-' && r.On(false).New == goLine);
                if (row != null) { row.Id = "line"; ScrollTo("line"); from = to = row.Index; ChosenOld = false; markA = markB = 0; }
                goLine = 0;
            }
        }
        if (finding && !findAll) Find();
        DrawFind();
        if (writing != null && editors.Contains(writing)) writing.Focus();
        if (chatting != null && chats.Contains(chatting)) chatting.Focus();
        if (telling != null && choiceRows.Values.Contains(telling.Tag)) Dispatcher.BeginInvoke(new Action(() => telling.Focus()), DispatcherPriority.Input);
        DrawChoiceBar();
    }

    // ---- Answers to Claude's findings ----

    // Those the user chose an answer for, in the reports as they are now.
    List<Finding> Answered()
    {
        Choice c;
        return reports.Where(r => r.Pieces != null).SelectMany(r => r.Pieces).Where(p => p.Finding != null && kept.Choices.TryGetValue(p.Finding.Mark, out c) && c.Do != null).Select(p => p.Finding).GroupBy(f => f.Mark).Select(g => g.First()).ToList();
    }

    void DrawChoiceBar()
    {
        List<Finding> all = pr.State == "open" ? Answered() : new List<Finding>();
        choiceCount.Text = string.Join("  ·  ", new[] { "fix", "ignore", "explain", "investigate" }.Select(what => new { what, n = all.Count(f => kept.Choices[f.Mark].Do == what) }).Where(x => x.n > 0).Select(x => x.n + " to " + (x.what == "explain" ? Explain.ToLowerInvariant() : x.what)));
        choiceBar.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // The user explains nothing to who wrote the code: there it is a question.
    string Explain { get { return pr.CanChange ? "Explain" : "Ask"; } }

    // Once the user may change the pull request, or no longer: what to answer to a finding is not the same.
    bool? could;
    void Rights()
    {
        if (could == pr.CanChange) return;
        could = pr.CanChange;
        choiceRows.Clear();
        if (!pr.CanChange) foreach (Choice c in kept.Choices.Values.Where(c => c.Do == "fix")) c.Do = null; // what was written stays
    }

    // What to answer to a finding: a list to choose from, then a text to say more, whose meaning depends on the choice.
    FrameworkElement ChoiceRow(string mark)
    {
        FrameworkElement there;
        if (choiceRows.TryGetValue(mark, out there)) { Ui.Detach(there); return there; }
        Choice c;
        if (!kept.Choices.TryGetValue(mark, out c)) c = new Choice(); // kept once chosen
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 8) };
        var box = new TextBox { Text = c.Say ?? "", Tag = row, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Padding = new Thickness(8, 5, 8, 5), MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        TextBlock empty = Ui.T("", 12.5, Ui.Dim);
        empty.Margin = new Thickness(19, 0, 0, 0);
        empty.IsHitTestVisible = false;
        empty.VerticalAlignment = VerticalAlignment.Center;
        var more = new Grid();
        more.Children.Add(box);
        more.Children.Add(empty);
        Button list = null;
        Action show = () =>
        {
            list.Content = (c.Do == null ? (c.Sent == null ? "Unanswered" : "Sent: " + (c.Sent == "explain" ? Explain.ToLowerInvariant() : c.Sent)) : c.Do == "fix" ? "Fix" : c.Do == "ignore" ? "Ignore" : c.Do == "investigate" ? "Investigate" : Explain) + "  ▾";
            list.Margin = new Thickness(0, c.Do != null ? 7 : 0, 10, 0); // on the first line of the text
            empty.Text = c.Do == "fix" ? "How to fix it (optional)" : c.Do == "ignore" ? "Why (optional): Claude checks your reason. Without one, it drops the point unchecked"
                : c.Do == "investigate" ? "What to investigate, or how (optional): Claude reproduces the problem, or checks the code around it, to be sure it is real" : (pr.CanChange ? "What to explain" : "What to ask") + " (optional): without a question, Claude goes into more detail";
            empty.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            more.Visibility = c.Do != null ? Visibility.Visible : Visibility.Collapsed;
        };
        list = Plain("", "What Claude does about this point, once you send your choices with the buttons at the bottom. Unanswered: nothing, it comes back in the next version of the report", () =>
        {
            var menu = new ContextMenu { PlacementTarget = list, Placement = PlacementMode.Bottom };
            Action<string, string> item = (name, what) =>
            {
                var i = new MenuItem { Header = name };
                i.Click += delegate
                {
                    c.Do = what;
                    if (what == null) c.Sent = null; // back in the next version of the report
                    kept.Choices[mark] = c;
                    main.SaveKept();
                    show();
                    DrawChoiceBar();
                    if (what != null) Dispatcher.BeginInvoke(new Action(() => box.Focus()), DispatcherPriority.Input);
                };
                menu.Items.Add(i);
            };
            if (pr.CanChange) item("Fix", "fix");
            item("Ignore", "ignore");
            item(Explain, "explain");
            item("Investigate", "investigate");
            item("Unanswered", null);
            menu.IsOpen = true;
        });
        list.Padding = new Thickness(12, 3, 10, 4);
        list.FontSize = 12;
        list.VerticalAlignment = VerticalAlignment.Top;
        box.TextChanged += delegate { c.Say = box.Text; show(); };
        box.LostKeyboardFocus += delegate { main.SaveKept(); };
        show();
        Dock_(row, list, Dock.Left);
        row.Children.Add(more);
        return choiceRows[mark] = row;
    }

    Button Redo()
    {
        return Plain("Redo the report", "Claude writes a new version of its report: the points you have not answered, those you asked it to explain, with more detail, or to investigate, unless they prove wrong, and those you ignore for a reason it does not agree with. "
            + "What it fixed, and what you ignore or dismissed, is left out. Your choices are sent with it.", () => SendChoices(true));
    }

    // redo: for a new version of the newest report, with what the user has not answered, or put away.
    void SendChoices(bool redo)
    {
        List<Finding> points = Answered();
        SeenReport last = reports.FirstOrDefault(r => r.Pieces != null);
        if (redo && last != null) points = last.Pieces.Where(p => p.Finding != null).Select(p => p.Finding).Concat(points).GroupBy(f => f.Mark).Select(g => g.First()).ToList();
        if (points.Count == 0) return;
        foreach (Finding f in points)
        {
            Choice c;
            if (!kept.Choices.TryGetValue(f.Mark, out c)) c = new Choice();
            f.Choice = kept.Dismissed.Contains(f.Mark) ? new Choice { Do = "ignore" } : new Choice { Do = c.Do, Say = c.Say, Sent = c.Sent };
        }
        main.AskReview(pr, redo ? "review" : "fix", redo ? "Redo the report" : "Ask Claude about its findings", false, null, points, () =>
        {
            foreach (Finding f in points.Where(x => x.Choice.Do != null))
            {
                kept.Choices[f.Mark] = new Choice { Sent = f.Choice.Do };
                choiceRows.Remove(f.Mark);
                if (f.Choice.Drops && !kept.Dismissed.Contains(f.Mark)) kept.Dismissed.Add(f.Mark);
            }
            main.SaveKept();
            Digest();
            Draw();
        });
    }

    // The first line of code on screen, and where: rows may come before it (a comment, lines asked for), it must not move under the reader.
    DiffLine OnTop(out double y)
    {
        y = 0;
        for (double at = 2; at < code.ActualHeight; at += 12)
        {
            HitTestResult hit = VisualTreeHelper.HitTest(code, new Point(20, at));
            DependencyObject e = hit == null ? null : hit.VisualHit;
            while (e != null && !(e is ListBoxItem)) e = VisualTreeHelper.GetParent(e);
            var row = e == null ? null : ((ListBoxItem)e).DataContext as Row;
            DiffLine line = row == null ? null : row.On(false) ?? row.On(true);
            if (line == null) continue;
            y = ((ListBoxItem)e).TransformToAncestor(code).Transform(new Point()).Y;
            return line;
        }
        return null;
    }

    void Keep(ScrollViewer scroll, Row row, double y)
    {
        code.UpdateLayout();
        code.ScrollIntoView(row);
        code.UpdateLayout();
        var item = code.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        if (item != null) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + item.TransformToAncestor(code).Transform(new Point()).Y - y);
    }

    static bool Alike(DiffLine a, DiffLine b) { return a != null && b != null && a.Kind == b.Kind && a.Old == b.Old && a.New == b.New; }

    void DrawHeader()
    {
        Title = pr.Repo + " " + pr.Ref() + " · " + pr.Title;
        title.Text = pr.Title;
        title.ToolTip = pr.Title;
        Border draft = pr.State == "open" && IsDraft ? Ui.Pill("Draft", Ui.White, Ui.Hex("#6E7681")) : null;
        if (draft != null) draft.Margin = new Thickness(0, 0, 9, 0);
        draftMark.Child = draft;
        meta.Children.Clear();
        Action<UIElement> add = e => { ((FrameworkElement)e).Margin = new Thickness(0, 0, 10, 2); meta.Children.Add(e); };
        string author = pr.AuthorName ?? pr.Author ?? "?";
        if (pr.Avatar != null) add(main.Face(author, pr.Avatar, "By " + author, null));
        add(Ui.T(author + " · " + pr.Repo + " " + pr.Ref(), 12, Ui.Sub));
        var branches = new StackPanel { Orientation = Orientation.Horizontal };
        branches.Children.Add(MainWindow.Branch(pr.Source));
        TextBlock arrow = Ui.T("→", 12, Ui.Dim);
        arrow.Margin = new Thickness(5, 0, 5, 0);
        branches.Children.Add(arrow);
        branches.Children.Add(MainWindow.Branch(pr.Target));
        add(branches);
        bool isOpen = pr.State == "open";
        if (!isOpen) add(Ui.Pill(pr.State == "merged" ? "Merged" : "Declined", Ui.White, pr.State == "merged" ? Ui.Hex("#6E40C9") : Ui.Hex("#8B2C2C")));
        else
        {
            add(MainWindow.ReviewPill(pr));
            if (pr.Reviewers.Count > 0) add(ToStatus(main.Faces(pr)));
            Draft change = DraftChange;
            if (change != null) add(Ui.Pill(change.Error != null ? "Not pushed: " + change.Error : (IsDraft ? "Draft" : "Ready for review") + ", not pushed", change.Error != null ? Ui.Red : Ui.Yellow, Ui.PillBack));
            if (pr.CanChange)
            {
                bool on = !IsDraft;
                Button mark = LinkButton(on ? "Mark as draft" : "Mark ready for review", settings.AutoPush ? null : "Goes to the site when you push", () => SetDraft(on));
                mark.IsEnabled = change == null || !main.Pushing(pr); // on its way
                add(mark);
            }
            FrameworkElement verdict = VerdictPill(reports.FirstOrDefault(r => r.Verdict != null), 11);
            if (verdict != null)
            {
                verdict.Cursor = Cursors.Hand;
                verdict.MouseLeftButtonUp += delegate { ShowPage("claude"); };
                add(verdict);
            }
            if (Ci != "none") add(ToStatus(Ui.Pill(Ci == "success" ? "Checks passed" : Ci == "pending" ? "Checks running" : "Checks failed", Ci == "success" ? Ui.Green : Ci == "pending" ? Ui.Yellow : Ui.Red, Ui.PillBack)));
            if (pr.Conflicts) add(Ui.Pill("Conflicts with " + pr.Target, Ui.Red, Ui.Hex("#3A1D20")));
            var newest = new Pr { Kind = pr.Kind, Behind = details != null && details.Behind >= 0 ? details.Behind : pr.Behind };
            if (newest.Behind >= 0)
            {
                add(MainWindow.Meta("\uE74B", newest.Behind == 0 ? "Up to date with " + pr.Target : Look.Behind(newest) + " commit" + (newest.Behind == 1 ? "" : "s") + " behind " + pr.Target,
                    newest.Behind > 0 ? Ui.Yellow : Ui.Dim, newest.Behind > 0 && !pr.CanChange ? "Its author can sync it" : null));
                if (newest.Behind > 0 && pr.CanChange && !pr.Conflicts) add(LinkButton("Sync", "Merges " + pr.Target + " into " + pr.Source + " and pushes it", () => main.Sync(new List<Pr> { pr })));
            }
        }

        buttons.Children.Clear();
        Action<Button> put = b => { b.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(b); };
        Ui.Detach(spinner);
        put(main.IconButton("", "Refresh (F5)", RefreshAll));
        ((Button)buttons.Children[0]).Content = spinner;
        if (isOpen && main.Lockable(pr))
        {
            Button bolt = main.IconButton(pr.TakenOver ? "\uE785" : "\uE72E", pr.TakenOver ? "Unlocked: you can change this pull request, though you did not write it. Click to lock it again"
                : "Locked: changing this pull request is up to its author. Click to take it over", () => main.SetLock(pr, !pr.TakenOver));
            if (pr.TakenOver) bolt.Foreground = Ui.Yellow;
            put(bolt);
        }
        put(main.LinkIcon(pr));
        put(main.IconButton("\uE8A7", "Open on the site", () => main.OpenPr(pr)));
        Button actions = null;
        if (pr.State == "open" || main.ReviewOf(pr.Key) != null) put(actions = Plain("Actions ▾", "Everything PR Watch can do with it", () =>
        {
            ContextMenu menu = main.Menu(pr, true);
            menu.PlacementTarget = actions;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }));
        bool pushing = main.Pushing(pr);
        if (kept.ToPush > 0 || !settings.AutoPush)
        {
            Button push = Plain(pushing ? "Pushing…" : kept.ToPush == 0 ? "Nothing to push" : "Push " + kept.ToPush, "Sends your comments, replies, resolutions and draft changes to " + Repo.Parse(pr.Watch).Site, () => Push(false));
            push.IsEnabled = kept.ToPush > 0 && !pushing && details != null;
            if (kept.ToPush > 0)
            {
                Button discard = Plain("Discard…", "Gives up what is not pushed yet: all of it, or what you choose", Discard);
                discard.IsEnabled = push.IsEnabled;
                put(discard);
            }
            if (kept.ToPush > 0) push.Style = (Style)FindResource("Primary");
            put(push);
        }
        if (isOpen && !pr.IsAuthor)
        {
            Button verdict = Plain("Approve or request changes…", kept.ToPush > 0 ? "Pushes your comments first" : null, () => main.VerdictDialog(pr));
            if (kept.ToPush == 0) verdict.Style = (Style)FindResource("Primary");
            put(verdict);
        }
        if (isOpen && !IsDraft && Look.Icon(pr) == "ready")
        {
            Button merge = Plain("Merge…", "Merges it into " + pr.Target, () => main.Merge(pr));
            merge.Style = (Style)FindResource("Primary");
            put(merge);
        }
        foreach (Button b in buttons.Children) b.Focusable = false; // the shortcuts stay with the window
    }

    public static Button Plain(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(12, 5, 12, 5), Focusable = false };
        b.Click += delegate { click(); };
        return b;
    }

    static Button LinkButton(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Style = (Style)Application.Current.FindResource("Link"), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        b.Click += delegate { click(); };
        return b;
    }

    static CheckBox Tick(string text, string tip, bool on, Action<bool> set)
    {
        var c = new CheckBox { Style = (Style)Application.Current.FindResource("Check"), Content = text, ToolTip = tip, IsChecked = on, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        c.Click += delegate { set(c.IsChecked == true); };
        return c;
    }

    // ---- Left: pages, files ----

    void DrawNav()
    {
        nav.Children.Clear();
        int talks = details == null ? 0 : details.Discussions.Count(d => d.CanResolve && !IsResolved(d));
        int notes = details == null ? 0 : details.Discussions.Count(d => !d.CanResolve); // general comments: nobody can resolve them
        nav.Children.Add(NavRow("\uE8F2", "Conversation", talks > 0 ? talks + " open" : notes > 0 ? notes + " comment" + (notes == 1 ? "" : "s") : null, talks > 0 ? Ui.Yellow : Ui.Sub, page == "talk", () => ShowPage("talk")));
        Review now = main.ReviewOf(pr.Key);
        bool working = now != null && !(now.Worked && now.Status == "idle") && !Reviewer.Moves(now.Job);
        nav.Children.Add(NavRow("\uE99A", "Claude", working ? (now.Status == "waiting" ? "waits for you" : "working…") : findings.Count > 0 ? findings.Count + " finding" + (findings.Count == 1 ? "" : "s") : reports.Any(r => r.Review.Job != "pipeline") ? "report" : null,
            working && now.Status == "waiting" ? Ui.Yellow : Ui.Purple, page == "claude", () => ShowPage("claude")));
        int red = details == null ? 0 : details.Steps.Count(s => s.State == "failed");
        nav.Children.Add(NavRow("\uE9D9", "Status", red > 0 ? red + " failed" : Ci == "failed" ? "failed" : Ci == "pending" ? "running…" : Ci == "success" ? "passed" : null, Ci == "failed" ? Ui.Red : Ci == "pending" ? Ui.Yellow : Ui.Green, page == "status", () => ShowPage("status")));
        if (details == null) return;
        int viewed = details.Files.Count(kept.Has), all = details.Files.Count;
        var head = new DockPanel { Margin = new Thickness(8, 14, 8, 6) };
        TextBlock count = Ui.T(viewed + " / " + all + " viewed", 11.5, viewed == all && all > 0 ? Ui.Green : Ui.Sub);
        DockPanel.SetDock(count, Dock.Right);
        head.Children.Add(count);
        head.Children.Add(Ui.T(Ui.Spaced("FILES"), 11, Ui.Sub, true));
        nav.Children.Add(head);
        var bar = new Grid { Height = 4, Margin = new Thickness(8, 0, 8, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(viewed, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(all - viewed, all == 0 ? 1 : 0), GridUnitType.Star) });
        var track = new Border { Background = Ui.PillBack, CornerRadius = new CornerRadius(2) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { Background = Ui.Green, CornerRadius = new CornerRadius(2) });
        nav.Children.Add(bar);
        var tabs = new UniformGrid { Rows = 1, Margin = new Thickness(6, 0, 6, 8) };
        foreach (string[] each in new[] { new[] { "all", "All " + all }, new[] { "open", "To view " + details.Files.Count(f => kept.Part(f, false)) }, new[] { "viewed", "Viewed " + details.Files.Count(f => kept.Part(f, true)) } })
        {
            string which = each[0];
            bool on = tab == which;
            TextBlock name = Ui.T(each[1], 11.5, on ? Ui.Text : Ui.Sub, on);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Border { Child = name, Background = on ? Ui.PillBack : Brushes.Transparent, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 4, 4, 5), Margin = new Thickness(2, 0, 2, 0), Cursor = Cursors.Hand };
            b.MouseLeftButtonUp += delegate { Tab(which); };
            tabs.Children.Add(b);
        }
        nav.Children.Add(tabs);
    }

    static Border NavRow(string glyph, string name, string count, Brush color, bool on, Action click)
    {
        var row = new DockPanel();
        TextBlock icon = Ui.Glyph(glyph, 14, on ? Ui.Text : Ui.Sub);
        icon.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(icon);
        if (count != null)
        {
            Border pill = Ui.Pill(count, color, Ui.PillBack);
            pill.CornerRadius = new CornerRadius(9);
            DockPanel.SetDock(pill, Dock.Right);
            row.Children.Add(pill);
        }
        row.Children.Add(Ui.T(name, 13, on ? Ui.Text : Ui.Sub, on));
        return Clickable(new Border { Child = row, Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6) }, on, click);
    }

    static Border Clickable(Border b, bool on, Action click)
    {
        Brush rest = on ? Ui.CardHover : (Brush)Brushes.Transparent;
        b.Background = rest;
        b.Cursor = Cursors.Hand;
        b.MouseEnter += delegate { b.Background = Ui.CardHover; };
        b.MouseLeave += delegate { b.Background = rest; };
        b.MouseLeftButtonUp += delegate { click(); };
        return b;
    }

    class Folder
    {
        public string Name = "", Path = "";
        public readonly SortedDictionary<string, Folder> Folders = new SortedDictionary<string, Folder>(StringComparer.OrdinalIgnoreCase);
        public readonly List<FileDiff> Files = new List<FileDiff>();
    }

    static Folder TreeOf(IEnumerable<FileDiff> files)
    {
        var root = new Folder();
        foreach (FileDiff f in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            Folder at = root;
            string[] parts = f.Path.Split('/');
            foreach (string part in parts.Take(parts.Length - 1))
            {
                Folder next;
                if (!at.Folders.TryGetValue(part, out next)) at.Folders[part] = next = new Folder { Name = part, Path = at.Path + part + "/" };
                at = next;
            }
            at.Files.Add(f);
        }
        return root;
    }

    static IEnumerable<FileDiff> Walk(Folder f) { return f.Folders.Values.SelectMany(Walk).Concat(f.Files); }

    List<Row> TreeRows()
    {
        var list = new List<Row>();
        bool found = Listing;
        if (details != null) AddFolder(list, TreeOf(details.Files.Where(f => Listed(f) && (!found || hitsOf.Contains(f)))), 0);
        if (list.Count == 0 && details != null) list.Add(new Row { Make = () => { TextBlock t = Ui.T(found ? "Not found in the changes." : tab == "viewed" ? "Nothing viewed yet." : tab == "open" ? "Every file is viewed." : "No file changed.", 12, Ui.Dim); t.Margin = new Thickness(14, 6, 0, 0); return t; } });
        return list;
    }

    // The tree shows what a search in every file found: only the files with some, unfolded, and under each its lines.
    bool Listing { get { return findAll && Sought.Length > 0; } }

    void AddFolder(List<Row> list, Folder folder, int depth)
    {
        foreach (Folder f in folder.Folders.Values)
        {
            Folder at = f;
            string name = f.Name;
            while (at.Files.Count == 0 && at.Folders.Count == 1) { at = at.Folders.Values.First(); name += "/" + at.Name; } // folders with nothing else on one row
            Folder shownFolder = at;
            bool shut = !Listing && folded.Contains(at.Path);
            list.Add(new Row { Make = () => FolderRow(name, shownFolder.Path, shut, depth) });
            if (!shut) AddFolder(list, at, depth + 1);
        }
        foreach (FileDiff f in folder.Files)
        {
            FileDiff one = f;
            list.Add(new Row { Id = f.Path, Make = () => FileRow(one, depth) });
            if (Listing) foreach (int i in hitsOf[f].Where(i => i == 0 || hits[i - 1].Line != hits[i].Line)) { int first = i; list.Add(new Row { Hit = i, Make = () => HitRow(first, depth + 1) }); }
        }
    }

    FrameworkElement FolderRow(string name, string path, bool shut, int depth)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock arrow = Ui.Glyph(shut ? "\uE76C" : "\uE70D", 8, Ui.Dim);
        arrow.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(arrow);
        row.Children.Add(Ui.T(name, 12.5, Ui.Sub));
        return Clickable(new Border { Child = row, Padding = new Thickness(8 + depth * 13, 4, 6, 4), CornerRadius = new CornerRadius(5) }, false, () => { if (Listing) return; if (!folded.Remove(path)) folded.Add(path); Draw(); });
    }

    // A line with what is searched for, from a little before it.
    FrameworkElement HitRow(int i, int depth)
    {
        Hit h = hits[i];
        string text = h.Line.Text;
        int start = Math.Min(h.At, text.Length - text.TrimStart().Length), cut = h.At - start > 24 ? h.At - 20 : start, end = h.At + Sought.Length;
        TextBlock t = Ui.T("", 11.5, Ui.Sub);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.Inlines.Add(new Run((h.Line.Kind == '-' ? h.Line.Old : h.Line.New) + "  ") { Foreground = h.Line.Kind == '-' ? Ui.Red : h.Line.Kind == '+' ? Ui.Green : Ui.Dim });
        t.Inlines.Add(new Run((cut > start ? "…" : "") + text.Substring(cut, h.At - cut)));
        t.Inlines.Add(new Run(text.Substring(h.At, Sought.Length)) { Foreground = Ui.Yellow, FontWeight = FontWeights.SemiBold });
        t.Inlines.Add(new Run(text.Substring(end, Math.Min(200, text.Length - end))));
        return Clickable(new Border { Child = t, Padding = new Thickness(8 + depth * 13, 2, 6, 3), CornerRadius = new CornerRadius(5) }, hit >= 0 && hits[hit].Line == h.Line, () => GoHit(i));
    }

    FrameworkElement FileRow(FileDiff f, int depth)
    {
        bool viewed = kept.Has(f), on = page == null && f == file;
        var row = new DockPanel();
        CheckBox check = Tick(null, viewed ? "Viewed" : "Mark as viewed", viewed, v => Check(f, f.Marks, v));
        check.Margin = new Thickness(6, 0, 2, 0);
        Dock_(row, check, Dock.Right);
        TextBlock lines = Ui.T("", 11, Ui.Dim);
        int added = f.Hunks.Where(Listed).Sum(h => h.Lines.Count(l => l.Kind == '+')), removed = f.Hunks.Where(Listed).Sum(h => h.Lines.Count(l => l.Kind == '-'));
        if (added > 0) lines.Inlines.Add(new Run("+" + added + " ") { Foreground = Ui.Green });
        if (removed > 0) lines.Inlines.Add(new Run("−" + removed) { Foreground = Ui.Red });
        lines.Margin = new Thickness(6, 0, 0, 0);
        Dock_(row, lines, Dock.Right);
        int talks = details.Discussions.Count(d => d.Path != null && (d.Path == f.Path || d.Path == f.OldPath) && !IsResolved(d)), found = findings.Count(x => x.Path == f.Path);
        if (talks > 0) Dock_(row, Small("\uE8F2", talks.ToString(), Ui.Yellow, talks + " open comment" + (talks == 1 ? "" : "s")), Dock.Right);
        if (found > 0) Dock_(row, Small("\uE99A", found.ToString(), Ui.Purple, found + " finding" + (found == 1 ? "" : "s") + " by Claude"), Dock.Right);
        if (kept.Changed(f)) Dock_(row, Small("\uE72C", "", Ui.Accent, "Changed since you viewed it"), Dock.Right);
        string letter = f.Status == "added" ? "A" : f.Status == "deleted" ? "D" : f.Status == "renamed" ? "R" : "M";
        TextBlock state = Ui.T(letter, 11, letter == "A" ? Ui.Green : letter == "D" ? Ui.Red : letter == "R" ? Ui.Blue : Ui.Yellow, true);
        state.Width = 15;
        state.ToolTip = f.Status;
        row.Children.Add(state);
        TextBlock name = Ui.T(f.Path.Substring(f.Path.LastIndexOf('/') + 1), 12.5, viewed ? Ui.Dim : Ui.Text);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = f.Path;
        row.Children.Add(name);
        return Clickable(new Border { Child = row, Padding = new Thickness(8 + depth * 13, 3, 6, 3), CornerRadius = new CornerRadius(5) }, on, () => Show(f));
    }

    static FrameworkElement Small(string glyph, string text, Brush color, string tip)
    {
        Panel p = MainWindow.Meta(glyph, text, color, tip);
        p.Margin = new Thickness(6, 0, 0, 0);
        return p;
    }

    // ---- A file ----

    void DrawFileHead()
    {
        bool viewed = kept.Has(file);
        var row = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Action<UIElement> put = e => { ((FrameworkElement)e).Margin = new Thickness(14, 0, 0, 0); right.Children.Add(e); };
        if (since == null)
        {
            if (kept.Changed(file)) put(LinkButton("Changed since you viewed it", "Shows only what changed since", () => ShowSince(kept.SeenAt[file.Path], "since you viewed it")));
            if (!file.Binary) put(Tick("Whole file", "Shows the file from its first line to its last", whole, v => { whole = v; Draw(); }));
            put(LinkButton("Comment on the file", null, () => { Draft d = NewDraft(file.Path); d.OldPath = file.OldPath; Write(d, true, "Comment on this file"); if (Scroller(code) != null) Scroller(code).ScrollToTop(); }));
        }
        if (shown.Count > 0 && !whole) put(LinkButton("Hide extra lines", "Back to only the lines around each change", () => { shown.Clear(); Draw(); }));
        put(Tick("Side by side", null, settings.ViewerSplit, v => { settings.ViewerSplit = v; App.SaveSettings(settings); from = to = -1; Draw(); }));
        put(Tick("Ignore spaces", "Lines where only spaces changed show as unchanged", settings.ViewerIgnoreSpace, v => { settings.ViewerIgnoreSpace = v; App.SaveSettings(settings); from = to = -1; Draw(); }));
        if (since == null)
        {
            var check = new Border { Child = Tick("Viewed", "Marks all its parts viewed and goes to the next file to view (V). Unchecked: all of them are to view again.", viewed, v => Check(file, file.Marks, v)), Background = viewed ? Ui.Hex("#17321F") : Ui.PillBack, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 5) };
            put(check);
        }
        Dock_(row, right, Dock.Right);
        TextBlock name = Ui.T("", 13, Ui.Text);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        int cut = file.Path.LastIndexOf('/') + 1;
        if (file.Status == "renamed") name.Inlines.Add(new Run(file.OldPath + " → ") { Foreground = Ui.Dim });
        name.Inlines.Add(new Run(file.Path.Substring(0, cut)) { Foreground = Ui.Sub });
        name.Inlines.Add(new Run(file.Path.Substring(cut)) { FontWeight = FontWeights.SemiBold });
        if (since == null)
        {
            name.Inlines.Add(new Run("   +" + file.Added) { Foreground = Ui.Green });
            name.Inlines.Add(new Run(" −" + file.Removed) { Foreground = Ui.Red });
            if (!viewed && kept.Part(file, true)) name.Inlines.Add(new Run("   " + file.Hunks.Count(h => kept.Viewed.Contains(h.Mark)) + " / " + file.Hunks.Count + " viewed") { Foreground = Ui.Dim });
        }
        name.ToolTip = (file.Status == "renamed" ? file.OldPath + " → " : "") + file.Path;
        row.Children.Add(name);
        if (since == null) { fileHead.Child = row; return; }
        var stack = new StackPanel();
        stack.Children.Add(row);
        var banner = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        banner.Children.Add(Ui.Pill("Only what changed " + sinceWhat, Ui.Accent, Ui.PillBack));
        Button back = LinkButton("Back to the whole change", null, () => Show(file));
        back.Margin = new Thickness(12, 0, 0, 0);
        banner.Children.Add(back);
        stack.Children.Add(banner);
        fileHead.Child = stack;
    }

    static Row Info(string text) { return new Row { Make = () => { TextBlock t = Ui.Para(text, Ui.Sub); t.Margin = new Thickness(20, 16, 20, 16); return t; } }; }

    // The rows of the file on screen: its hunks, the unchanged lines asked for, and under each line what is said about it.
    List<Row> FileRows()
    {
        var list = new List<Row>();
        bool only = since != null, split = settings.ViewerSplit;
        FileDiff f = file;
        if (only && sinceHunks == null) { list.Add(Info(asked.Contains("the earlier version") ? "Reading the earlier version…" : "The earlier version could not be read.")); return list; }
        if (!only && f.Missing && f.Hunks.Count == 0 && !f.Binary)
        {
            string what = "both versions of " + f.Path;
            Load(what, d =>
            {
                string a = f.Status == "added" ? "" : Text(d, f.OldPath, d.Base), b = f.Status == "deleted" ? "" : Text(d, f.Path, d.Head);
                bool binary = (a ?? "").IndexOf('\0') >= 0 || (b ?? "").IndexOf('\0') >= 0;
                List<Hunk> found = binary ? new List<Hunk>() : Diff.Between(a, b);
                Dispatcher.Invoke(new Action(() => { f.Hunks = found; f.Binary = found.Count == 0; f.Seal(d.Head); }));
            });
            list.Add(Info(asked.Contains(what) ? "The site does not give the changes of a file this large: comparing its two versions here…" : "Its two versions could not be read."));
            return list;
        }
        List<Hunk> hunks = only ? sinceHunks : f.Hunks;
        if (!only && !Listed(f)) { list.Add(Info(tab == "viewed" ? "Nothing viewed in this file." : "Everything in this file is viewed.")); return list; }
        bool all = only || whole || tab == "all" || hunks.Count == 0; // else only the hunks of the tab, with what is around them
        Func<Hunk, bool?> here = h => h == null ? (bool?)null : all || Listed(h);

        // What hangs under a line, per "n" (new side) or "o" (old side) and its number.
        var under = new Dictionary<string, List<Row>>();
        int resolvedOld = 0;
        Action<bool, int, string, Func<FrameworkElement>> hang = (old, line, id, make) =>
        {
            string at = (old ? "o" : "n") + line;
            List<Row> some;
            if (!under.TryGetValue(at, out some)) under[at] = some = new List<Row>();
            some.Add(new Row { Id = id, Make = () => Hung(make()) });
        };
        if (!only)
        {
            foreach (Discussion d in details.Discussions.Where(d => d.Path != null && (d.Path == f.Path || d.Path == f.OldPath)))
            {
                Discussion one = d;
                if (d.Resolved && d.Now == 0 && !open.Contains("talk:" + d.Id)) resolvedOld++;
                else hang(d.Old, LineOf(d), "talk:" + d.Id, () => Card(one, false));
            }
            foreach (Finding x in findings.Where(x => x.Path == f.Path)) { Finding one = x; hang(false, x.To, "finding:" + x.Mark, () => FindingCard(one, false)); }
            Action<Draft, Func<FrameworkElement>> hangAt = (d, make) => hang(d.OldSide, d.To == null || d.Sha != details.Head ? 0 : d.OldSide ? d.To.Old : d.To.New, null, make);
            foreach (Draft d in kept.Drafts.Where(d => d.Kind == "comment" && d.Path == f.Path && !editors.Any(e => e.Draft == d))) { Draft one = d; hangAt(d, () => DraftCard(one, false)); }
            foreach (Editor e in editors.Where(e => e.Draft.Kind == "comment" && e.Draft.Path == f.Path)) { Editor one = e; hangAt(e.Draft, () => one.Element); }
            foreach (ChatBox c in chats.Where(c => c.Chat.At.On == null && c.Chat.At.Path == f.Path)) { ChatBox one = c; hangAt(c.Chat.At, () => one.Element); }
        }

        // The unchanged lines to show between hunks: those asked for, and some around what hangs outside of them.
        Func<int, bool> changedAround = n => hunks.Any(h => n >= h.First && n < h.First + h.NewCount);
        List<int> alone = under.Keys.Where(k => k[0] == 'n').Select(k => int.Parse(k.Substring(1))).Where(n => n > 0 && !changedAround(n)).ToList();
        string text;
        bool known = Known(f.Path, details.Head, out text);
        if (!known && f.Status != "deleted" && !f.Binary && (whole || shown.Count > 0 || alone.Count > 0 || finding && !findAll && all)) Load(f.Path, d => Text(d, f.Path, d.Head));
        List<string> lines = known && text != null ? Diff.Lines(text) : null;
        Func<int, bool> asked_ = n => shown.Any(s => n >= s[0] && n <= s[1]), near = n => alone.Any(a => Math.Abs(a - n) <= 3), visible = n => whole || asked_(n) || near(n);

        Action<string> place = at =>
        {
            List<Row> some;
            if (!under.TryGetValue(at, out some)) return;
            list.AddRange(some);
            under.Remove(at);
        };
        Action<DiffLine, DiffLine> line_ = (a, b) =>
        {
            var row = new Row { A = a, B = b, Split = split, Path = f.Path };
            row.Make = () => new CodeLine(row, this);
            list.Add(row);
            DiffLine old = split ? a : a.Kind == '+' ? null : a, now = split ? b : a.Kind == '-' ? null : a;
            if (old != null) place("o" + old.Old);
            if (now != null) place("n" + now.New);
        };
        // What hangs under the unchanged lines a to b, or under a hunk, is not on this tab. Returns how much that is.
        Func<IEnumerable<string>, int> drop = keys => keys.Sum(k => { List<Row> some; if (!under.TryGetValue(k, out some)) return 0; under.Remove(k); return some.Count; });
        Action<int, int, int> leave = (a, b, delta) => drop(under.Keys.Where(k =>
        {
            int n = int.Parse(k.Substring(1)), now = k[0] == 'o' ? n - delta : n;
            return n > 0 && now >= a && now <= b;
        }).ToList());
        Action<int, int, int, Hunk, Hunk> between = (first, last, delta, above, below) =>
        {
            if (last < first) return;
            if (!all && here(above) != true && here(below) != true) { leave(first, last, delta); return; }
            bool down = here(above) != false, up = here(below) != false; // 20 more lines next to a hunk that is not here would go with it
            if (lines == null) { list.Add(Expander(first, last, down, up)); return; }
            last = Math.Min(last, lines.Count);
            var gone = new HashSet<int>();
            if (!all) for (int a = first, b; a <= last; a = b + 1)
            {
                b = a;
                if (!visible(a)) continue;
                while (b < last && visible(b + 1)) b++;
                if (Diff.Stays(first, last, a, b, here(above), here(below))) continue;
                gone.UnionWith(Enumerable.Range(a, b - a + 1));
                leave(a, b, delta);
            }
            int hidden = first, bar = -1, barFirst = 0, barLast = -1;
            for (int n = first; n <= last + 1; n++)
            {
                if (n <= last && (!visible(n) || gone.Contains(n))) continue;
                if (n > hidden)
                {
                    bar = list.Count;
                    barFirst = hidden;
                    barLast = n - 1;
                    list.Add(Expander(hidden, n - 1, down || hidden > first, up || n <= last));
                }
                hidden = n + 1;
                if (n > last) break;
                var same = new DiffLine { Old = n + delta, New = n, Text = lines[n - 1] };
                line_(same, split ? same : null);
            }
            int extra = whole ? 0 : Enumerable.Range(first, Math.Max(0, last - first + 1)).Count(n => asked_(n) && !near(n) && !gone.Contains(n));
            if (extra == 0) return;
            Row less = Expander(barFirst, barLast, down || barFirst > first, up || barLast < last, shown.Where(s => s[0] <= last && s[1] >= first && !gone.Contains(Math.Max(s[0], first))).ToList(), extra); // on the last bar there, else on one of its own
            if (bar < 0) list.Add(less); else list[bar] = less;
        };

        int next = 1, shift = 0; // the first line after the last hunk, old number minus new there
        Hunk before = null;
        foreach (Hunk h in hunks)
        {
            Hunk one = h, look = settings.ViewerIgnoreSpace ? Diff.IgnoreSpace(h) : h;
            between(next, h.First - 1, shift, before, h);
            before = h;
            next = h.First + h.NewCount;
            shift = h.OldFirst + h.OldCount - next;
            bool viewed = !only && kept.Viewed.Contains(h.Mark), spaces = look.Lines.All(l => l.Kind == ' ');
            bool folds = !only && viewed != (tab == "viewed") || spaces, shut = folds && !open.Contains("hunk:" + h.Mark); // viewed: only its own tab shows it unfolded
            int said = shut || here(h) == false ? drop(h.Lines.SelectMany(l => new[] { l.Kind == '+' ? "" : "o" + l.Old, l.Kind == '-' ? "" : "n" + l.New })) : 0;
            if (here(h) == false) continue;
            list.Add(new Row { Make = () => HunkRow(one, viewed, folds, shut, spaces, said) });
            if (shut) continue;
            if (!split) foreach (DiffLine l in look.Lines) line_(l, null);
            else foreach (DiffLine[] pair in Pairs(look.Lines)) line_(pair[0], pair[1]);
        }
        if (f.Status != "deleted" && f.Status != "added" && !f.Binary) between(next, int.MaxValue, shift, before, null);

        // What has no line on screen goes first: on the file itself, or on a version whose line is gone.
        List<Row> rest = under.Values.SelectMany(x => x).ToList();
        if (resolvedOld > 0) rest.Add(Info(resolvedOld + " resolved comment" + (resolvedOld == 1 ? " is" : "s are") + " about lines that changed since: see Conversation."));
        if (f.Binary) rest.Add(Info("Nothing to compare as text: a binary file, an empty one, or only its mode changed. Open it on the site to see it."));
        else if (hunks.Count == 0) rest.Add(Info(only ? "Nothing changed in this file " + sinceWhat + "." : "Renamed, its content did not change."));
        list.InsertRange(0, rest);
        return list;
    }

    // Removed and added lines face to face.
    static IEnumerable<DiffLine[]> Pairs(List<DiffLine> lines)
    {
        for (int i = 0; i < lines.Count;)
        {
            if (lines[i].Kind == ' ') { yield return new[] { lines[i], lines[i] }; i++; continue; }
            List<DiffLine> gone = lines.Skip(i).TakeWhile(l => l.Kind == '-').ToList(), come = lines.Skip(i + gone.Count).TakeWhile(l => l.Kind == '+').ToList();
            for (int k = 0; k < Math.Max(gone.Count, come.Count); k++) yield return new[] { k < gone.Count ? gone[k] : null, k < come.Count ? come[k] : null };
            i += gone.Count + come.Count;
        }
    }

    static FrameworkElement Hung(FrameworkElement e)
    {
        Ui.Detach(e);
        var grid = new Grid(); // its column keeps a card on the left when the window is wider
        grid.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = Wide });
        grid.Children.Add(e);
        return new Border { Child = grid, Padding = new Thickness(108, 6, 24, 8), Background = Ui.Hex("#0A0D12") };
    }

    // Shows the lines from first to last (none left: last < first), or hides the extra ones that steps showed around there.
    // last: int.MaxValue when the file was not read yet and nobody knows where it ends. down, up: 20 more can go on from what is above, below.
    Row Expander(int first, int last, bool down, bool up, List<int[]> steps = null, int extra = 0)
    {
        return new Row { Make = () =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(108, 0, 0, 0) };
            int count = last == int.MaxValue ? int.MaxValue : last - first + 1;
            Action<string, Action> link = (name, act) =>
            {
                Button button = LinkButton(name, null, () => { act(); Draw(); });
                button.Margin = new Thickness(0, 0, 18, 0);
                row.Children.Add(button);
            };
            Action<string, int, int> put = (name, a, b) => link(name, () => shown.Add(new[] { a, b }));
            if (count > 25 && first > 1 && down) put("↓ 20 more lines", first, first + 19);
            if (count > 0) put(last == int.MaxValue ? "Show the rest of the file" : "Show " + (count == 1 ? "1 line" : count + " unchanged lines"), first, last);
            if (count > 25 && last != int.MaxValue && up) put("↑ 20 more lines", last - 19, last);
            if (extra > 0 && steps.Count > 1) link("Show fewer", () => shown.Remove(steps.Last()));
            if (extra > 0) link("Hide " + (extra == 1 ? "1 extra line" : extra + " extra lines"), () => shown.RemoveAll(steps.Contains));
            return new Border { Child = row, Background = Ui.Hex("#121A26"), Padding = new Thickness(0, 5, 0, 5) };
        } };
    }

    FrameworkElement HunkRow(Hunk h, bool viewed, bool folds, bool shut, bool spaces, int said)
    {
        var row = new DockPanel { Margin = new Thickness(14, 0, 14, 0) };
        if (since == null)
        {
            CheckBox check = Tick("Viewed", "Marks this part viewed; the file is once all its parts are", viewed, v => Check(file, new[] { h.Mark }, v));
            Dock_(row, check, Dock.Right);
        }
        int added = h.Lines.Count(l => l.Kind == '+'), removed = h.Lines.Count(l => l.Kind == '-');
        string words = "Lines " + h.First + (h.NewCount > 1 ? "–" + (h.First + h.NewCount - 1) : "") + (string.IsNullOrEmpty(h.Title) ? "" : "   " + h.Title)
            + (shut ? "   (+" + added + " −" + removed + (spaces ? ", only spaces" : "") + (said > 0 ? ", " + said + " comment" + (said == 1 ? "" : "s") : "") + ": click to show)" : "");
        TextBlock t = Ui.T(words, 12, viewed ? Ui.Dim : Ui.Hex("#7D93B2"));
        t.FontFamily = Ui.Mono;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(t);
        var bar = new Border { Child = row, Background = Ui.Hex("#121D2F"), Padding = new Thickness(0, 5, 0, 5) };
        if (folds)
        {
            bar.Cursor = Cursors.Hand;
            bar.MouseLeftButtonUp += delegate { string id = "hunk:" + h.Mark; if (!open.Remove(id)) open.Add(id); Draw(); };
        }
        return bar;
    }

    // ---- Cards ----

    static Border Box(UIElement content, Brush edge, Brush back = null)
    {
        return new Border { Child = content, Background = back ?? Ui.Card, BorderBrush = edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 2, 0, 4) };
    }

    public static void Copyable(FrameworkElement e, string text)
    {
        var copy = new MenuItem { Header = "Copy text" };
        copy.Click += delegate { try { Clipboard.SetText(text ?? ""); } catch (System.Runtime.InteropServices.ExternalException) { } };
        e.ContextMenu = new ContextMenu();
        e.ContextMenu.Items.Add(copy);
    }

    bool IsResolved(Discussion d)
    {
        Draft change = kept.Drafts.LastOrDefault(x => x.On == d.Id && (x.Kind == "resolve" || x.Kind == "reopen"));
        return change != null ? change.Kind == "resolve" : d.Resolved;
    }

    FrameworkElement NoteView(Discussion of, Note n, string label)
    {
        Draft change = n.Edit == null ? null : kept.Drafts.Concat(editors.Select(e => e.Draft)).FirstOrDefault(d => d.Kind == "edit" && d.Note == n.Edit);
        Editor writing = change == null ? null : editors.FirstOrDefault(e => e.Draft == change);
        string text = change != null && writing == null ? change.Text : n.Text;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
        if (n.Avatar != null)
        {
            UIElement face = main.Face(n.Who, n.Avatar, n.Who, null);
            ((FrameworkElement)face).Margin = new Thickness(0, 0, 7, 0);
            head.Children.Add(face);
        }
        head.Children.Add(Ui.T(n.Who, 12.5, Ui.Text, true));
        TextBlock age = Ui.T((label == null ? "" : "  " + label) + "  " + Look.Age(DateTime.UtcNow - n.At) + " ago", 11.5, Ui.Dim);
        age.ToolTip = n.At.ToLocalTime().ToString("f");
        head.Children.Add(age);
        Action<FrameworkElement> put = e => { e.Margin = new Thickness(10, 0, 0, 0); head.Children.Add(e); };
        if (n.Edit != null && writing == null)
        {
            Button edit = LinkButton("Edit", null, () => Write(change ?? new Draft { Kind = "edit", On = of.Id, Note = n.Edit, Text = n.Text }, change == null, "Comment"));
            put(edit);
            if (change != null)
            {
                put(Ui.Pill(change.Error != null ? "Not pushed: " + change.Error : change.Unfinished ? "Not finished" : "Edited, not pushed", change.Error != null ? Ui.Red : Ui.Yellow, Ui.PillBack));
                Button undo = LinkButton("Undo", "Back to the text on the site", () => { kept.Drafts.Remove(change); Changed(); });
                put(undo);
                edit.IsEnabled = undo.IsEnabled = !main.Pushing(pr); // its text is on its way
            }
        }
        var body = new StackPanel { Background = Brushes.Transparent };
        body.Children.Add(head);
        if (writing != null) { Ui.Detach(writing.Element); body.Children.Add(writing.Element); }
        else body.Children.Add(markdown.Render(text));
        Copyable(body, text);
        return body;
    }

    // A discussion: what was said, what became of the code since, and what to do with it. alone: on the conversation page, away from its code.
    FrameworkElement Card(Discussion d, bool alone)
    {
        string id = "talk:" + d.Id;
        bool resolved = IsResolved(d);
        Draft change = kept.Drafts.LastOrDefault(x => x.On == d.Id && (x.Kind == "resolve" || x.Kind == "reopen"));
        ChatBox chat = chats.FirstOrDefault(c => c.Chat.At.On == d.Id);
        var body = new StackPanel();
        if (resolved && !open.Contains(id) && chat == null)
        {
            TextBlock line = Ui.T("✓ Resolved" + (change != null ? " (not pushed)" : "") + "  ·  " + (alone && d.Path != null ? d.Path.Substring(d.Path.LastIndexOf('/') + 1) + "  ·  " : "")
                + d.Notes[0].Who + ": " + Regex.Replace(d.Notes[0].Text ?? "", @"\s+", " "), 12, Ui.Sub);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            Border small = Box(line, Ui.Rule);
            small.Padding = new Thickness(12, 6, 12, 6);
            small.ToolTip = "Click to open it";
            return Clickable(small, false, () => { open.Add(id); Draw(); });
        }
        Area area;
        areas.TryGetValue(d.Id, out area);
        if (alone && d.Path != null)
        {
            int at = LineOf(d);
            Button where = LinkButton(d.Path + (at > 0 ? ":" + at : d.Line > 0 ? ":" + d.Line + " (older version)" : ""), "Shows it in the code", () => Go(d));
            where.HorizontalAlignment = HorizontalAlignment.Left;
            where.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(where);
            if (area != null && area.Code.Count > 0) body.Children.Add(Extract(area.Code, d.Path));
        }
        for (int i = 0; i < d.Notes.Count; i++)
        {
            FrameworkElement n = NoteView(d, d.Notes[i], i == 0 ? d.Label : null);
            if (i > 0) n.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(n);
        }
        foreach (Draft r in kept.Drafts.Where(x => x.Kind == "reply" && x.On == d.Id && !editors.Any(e => e.Draft == x))) body.Children.Add(DraftCard(r, false));
        if (d.Path != null) body.Children.Add(Since(d, area));
        Editor writing = editors.FirstOrDefault(e => e.Draft.Kind == "reply" && e.Draft.On == d.Id);
        if (writing != null) { Ui.Detach(writing.Element); body.Children.Add(writing.Element); }
        if (chat != null) { Ui.Detach(chat.Element); body.Children.Add(chat.Element); }
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        Action<Button> put = b => { b.Margin = new Thickness(0, 0, 6, 0); b.Padding = new Thickness(12, 3, 12, 4); b.FontSize = 12; foot.Children.Add(b); };
        if (d.CanReply && writing == null) put(Plain("Reply", null, () => Write(new Draft { Kind = "reply", On = d.Id, Note = d.Notes[0].Id }, true, "Reply")));
        if (chat == null && pr.State == "open") put(Plain("Ask Claude…", "Opens a chat here: Claude looks into this comment and proposes " + (pr.CanChange ? "a fix or an answer" : "an answer") + ". Nothing is changed or posted until you agree.", () => AskClaude(d)));
        if (d.CanResolve)
        {
            Button resolve = Plain(resolved ? "Reopen" : "Resolve", null, () => { open.Remove(id); Resolve(d, !resolved); });
            resolve.IsEnabled = change == null || !main.Pushing(pr); // on its way
            put(resolve);
        }
        if (change != null)
        {
            Border tag = Ui.Pill(change.Error != null ? "Not pushed: " + change.Error : (change.Kind == "resolve" ? "Resolved" : "Reopened") + ", not pushed", change.Error != null ? Ui.Red : Ui.Yellow, Ui.PillBack);
            tag.Margin = new Thickness(0, 0, 8, 0);
            foot.Children.Add(tag);
        }
        if (resolved) put(Plain("Fold", null, () => { open.Remove(id); Draw(); }));
        Button site = main.IconButton("\uE8A7", "Open it on the site", () => main.OpenLink(d.Url, pr));
        site.Width = site.Height = 24;
        site.Focusable = false;
        foot.Children.Add(site);
        body.Children.Add(foot);
        return Box(body, resolved ? Ui.Rule : d.CanResolve ? Ui.Hex("#5C4A1E") : Ui.Edge);
    }

    // Whether the code under a comment changed since, and how: what tells if it was handled.
    UIElement Since(Discussion d, Area area)
    {
        var body = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
        var row = new WrapPanel();
        body.Children.Add(row);
        Action<UIElement> put = e => { ((FrameworkElement)e).Margin = new Thickness(0, 0, 12, 2); row.Children.Add(e); };
        string who = d.Notes[0].Who, id = "since:" + d.Id;
        FileDiff f = details.Files.FirstOrDefault(x => x.Path == d.Path) ?? details.Files.FirstOrDefault(x => x.OldPath == d.Path);
        Action all = () => { Show(f); ShowSince(d.Sha, "since " + who + "'s comment"); };
        if (!Traceable(d)) { if (d.Sha == details.Head) put(Ui.Pill("No new commit since this comment", Ui.Dim, Ui.PillBack)); return body; }
        if (area == null)
        {
            put(LinkButton("What changed here since this comment?", null, async () =>
            {
                PrDetails now = details;
                try { areas[d.Id] = await Task.Run(() => Trace(now, d)); open.Add(id); }
                catch (Exception e) { Say("Could not compare the versions: " + e.Message); }
                Draw();
            }));
            return body;
        }
        if (area.Gone) put(Ui.Pill("The file was deleted since this comment", Ui.Green, Ui.Hex("#17321F")));
        else if (area.Near.Count > 0)
        {
            bool seen = open.Contains(id);
            put(Ui.Pill("Code changed since this comment", Ui.Green, Ui.Hex("#17321F")));
            put(LinkButton(seen ? "Hide what changed" : "See what changed", null, () => { if (!open.Remove(id)) open.Add(id); Draw(); }));
            if (area.Others > 0 && f != null) put(LinkButton("Whole file since then", (area.Others == 1 ? "1 other change" : area.Others + " other changes") + " in this file", all));
            if (seen) foreach (Hunk h in area.Near) body.Children.Add(Extract(h.Lines, d.Path));
        }
        else
        {
            put(Ui.Pill("Code not changed since this comment", Ui.Yellow, Ui.PillBack));
            if (area.Others > 0 && f != null) put(LinkButton(area.Others == 1 ? "1 change elsewhere in this file" : area.Others + " changes elsewhere in this file", null, all));
        }
        return body;
    }

    // Some lines of code in a card. shortcut: the first 80; the whole file opens in one click.
    static UIElement Extract(List<DiffLine> lines, string path)
    {
        var body = new StackPanel();
        foreach (DiffLine l in lines.Take(80)) body.Children.Add(new CodeLine(new Row { A = l, Path = path }, null));
        if (lines.Count > 80) body.Children.Add(Ui.T("  … " + (lines.Count - 80) + " more lines", 12, Ui.Dim));
        return new Border { Child = body, Background = Ui.Hex("#0D1117"), BorderBrush = Ui.Rule, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(0, 4, 0, 4) };
    }

    FrameworkElement DraftCard(Draft d, bool alone)
    {
        var body = new StackPanel();
        var head = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        bool pushing = main.Pushing(pr) && !d.Unfinished && d.Error == null;
        head.Children.Add(Ui.Pill(pushing ? "Pushing…" : d.Unfinished ? "Not finished" : "Not pushed", Ui.Yellow, Ui.Hex("#3A2D12")));
        FileDiff f = d.Path == null ? null : details.Files.FirstOrDefault(x => x.Path == d.Path);
        if (alone && d.Path != null)
        {
            int line = d.To == null ? 0 : d.OldSide ? d.To.Old : d.To.New;
            Button where = LinkButton(d.Path + (line > 0 ? ":" + line : ""), null, () => { if (f != null) GoLine(f, d.To == null ? 0 : d.To.New); });
            where.Margin = new Thickness(10, 0, 0, 0);
            head.Children.Add(where);
        }
        else if (alone && d.Kind != "comment") { TextBlock reply = Ui.T(d.Kind == "reply" ? "Reply" : "New text of a comment that is gone from the site", 12, Ui.Sub); reply.Margin = new Thickness(10, 0, 0, 0); head.Children.Add(reply); }
        if (d.To != null && d.Sha != details.Head) { TextBlock old = Ui.T("The code changed since you wrote it: it goes on the version it is about.", 12, Ui.Sub); old.Margin = new Thickness(10, 0, 0, 0); head.Children.Add(old); }
        body.Children.Add(head);
        if (d.Error != null) body.Children.Add(Ui.Para("Could not be pushed: " + d.Error + (d.Unsure ? " It may be on the site all the same: look there, then discard it here or say it is not." : ""), Ui.Red, 12));
        body.Children.Add(markdown.Render(d.Text));
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        Button edit = Plain("Edit", null, () => { if (alone && d.Path != null && f != null) Show(f); Write(d, false, "Comment"); }), drop = Plain("Discard", "It is only on this PC: it goes for good", () => { kept.Drafts.Remove(d); Changed(); });
        Button absent = Plain("Not on the site", "It can be pushed again", () => { d.Unsure = false; d.Error = null; Changed(); });
        foreach (Button b in d.Unsure ? new[] { absent, edit, drop } : d.Kind == "edit" ? new[] { drop } : new[] { edit, drop })
        {
            b.IsEnabled = !main.Pushing(pr); // its text is on its way
            b.Padding = new Thickness(12, 3, 12, 4);
            b.FontSize = 12;
            b.Margin = new Thickness(0, 0, 6, 0);
            foot.Children.Add(b);
        }
        body.Children.Add(foot);
        return Box(body, Ui.Hex("#6B531D"));
    }

    FrameworkElement FindingCard(Finding f, bool alone)
    {
        bool dismissed = kept.Dismissed.Contains(f.Mark);
        var body = new StackPanel();
        var head = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        Border tag = Ui.Pill(alone ? (f.Weight == "high" ? "Important" : f.Weight == "medium" ? "Medium" : "Minor") : "Claude", f.Weight == "high" ? Ui.Red : f.Weight == "medium" ? Ui.Yellow : Ui.Blue, Ui.PillBack);
        tag.Margin = new Thickness(0, 0, 10, 0);
        head.Children.Add(tag);
        if (alone && f.Path != null)
        {
            FileDiff at = details.Files.FirstOrDefault(x => x.Path == f.Path);
            head.Children.Add(LinkButton(f.Path + ":" + f.Line + (f.To > f.Line ? "-" + f.To : ""), "Shows it in the code", () => GoLine(at, f.Line)));
        }
        else if (!alone && !string.IsNullOrEmpty(f.Section)) head.Children.Add(Ui.T(f.Section, 11.5, Ui.Dim));
        body.Children.Add(head);
        if (f.Old) body.Children.Add(Ui.Para("Commits came after this report: check that the line is still the one it is about.", Ui.Yellow, 12));
        string no = f.Number == null ? "" : f.Number + ". "; // the rest of the report names it by its number
        if (f.Title != "") body.Children.Add(markdown.Render("**" + no + f.Title + "**", 13.5));
        body.Children.Add(markdown.Render(f.Title == "" && no != "" ? "**" + no + "** " + f.Text : f.Text));
        if (pr.State == "open" && !dismissed) body.Children.Add(ChoiceRow(f.Mark));
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        PutAnswer(body, foot, f.Mark, f, reports.FirstOrDefault(r => r.Pieces != null && r.Pieces.Any(p => p.Finding == f)));
        Button comment = Plain("Comment…", "Opens a comment with this text, for you to edit", () => CommentFinding(f)), drop = Plain(dismissed ? "Restore" : "Dismiss", dismissed ? "Shows it on the code again" : "Takes it off the code. Claude is not told: choose Ignore for that", () => Dismiss(f));
        foot.Children.Insert(0, comment);
        foot.Children.Add(drop);
        foreach (Button b in foot.Children) { b.Padding = new Thickness(12, 3, 12, 4); b.FontSize = 12; b.Margin = new Thickness(0, 0, 6, 0); }
        body.Children.Add(foot);
        Copyable(body, f.Title + "\n\n" + f.Text);
        Border box = Box(body, Ui.Hex("#4B3A73"), Ui.Hex("#17142A"));
        if (dismissed) box.Opacity = 0.5;
        return box;
    }

    // ---- Pages ----

    void Section(string name) { TextBlock t = Ui.Caption(name.ToUpperInvariant()); t.Margin = new Thickness(2, 22, 0, 8); pageBody.Children.Add(t); }

    // The new text of a comment that is no longer on the site.
    bool Orphan(Draft d) { return d.Kind == "edit" && !details.Discussions.Any(t => t.Notes.Any(n => n.Edit == d.Note)); }

    void DrawTalk()
    {
        var about = new StackPanel();
        about.Children.Add(string.IsNullOrWhiteSpace(details.Description) ? Ui.Para("No description.", Ui.Dim) : (UIElement)markdown.Render(details.Description));
        Copyable(about, details.Description);
        pageBody.Children.Add(Box(about, Ui.Rule));

        List<Draft> drafts = kept.Drafts.Where(d => (d.Kind == "comment" || d.Kind == "reply" || Orphan(d)) && !editors.Any(e => e.Draft == d)).ToList();
        if (drafts.Count > 0) Section("Not pushed yet (" + drafts.Count + ")");
        foreach (Draft d in drafts) pageBody.Children.Add(DraftCard(d, true));

        List<Discussion> all = details.Discussions.OrderBy(d => d.Path == null ? -1 : order.FindIndex(f => f.Path == d.Path)).ThenBy(d => d.Path == null ? 0 : LineOf(d)).ThenBy(d => d.Notes[0].At).ToList();
        List<Discussion> still = all.Where(d => d.CanResolve && !IsResolved(d)).ToList(), notes = all.Where(d => !d.CanResolve).ToList(), done = all.Where(d => d.CanResolve && IsResolved(d)).ToList();
        if (still.Count > 0) Section("Open (" + still.Count + ")");
        foreach (Discussion d in still) pageBody.Children.Add(Card(d, true));
        if (notes.Count > 0) Section("Comments (" + notes.Count + ")");
        foreach (Discussion d in notes) pageBody.Children.Add(Card(d, true));
        if (done.Count > 0) Section("Resolved (" + done.Count + ")");
        foreach (Discussion d in done) pageBody.Children.Add(Card(d, true));

        Section("Comment on the pull request");
        Editor general = editors.FirstOrDefault(e => e.Draft.Kind == "comment" && e.Draft.Path == null);
        if (general != null) { Ui.Detach(general.Element); pageBody.Children.Add(general.Element); }
        else
        {
            Button add = Plain("Write a comment", null, () => { Write(NewDraft(null), true, "Comment on the pull request"); pageView.ScrollToEnd(); });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            pageBody.Children.Add(add);
        }
    }

    void DrawClaude()
    {
        Review now = main.ReviewOf(pr.Key);
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        Action<string, string, Action> put = (name, tip, act) => { Button b = Plain(name, tip, act); b.Margin = new Thickness(0, 0, 8, 6); row.Children.Add(b); };
        if (now != null && !reports.Any(r => r.Review.Session == now.Session)) put("Show Claude's window", "Where it works, and where you can talk to it", () => main.ShowReview(pr, now));
        if ((now == null || !main.IsReport(pr, now)) && pr.State == "open") put("Ask Claude to review", null, () => main.AskReview(pr, "review", "Ask Claude to review"));
        if (pr.State == "open" && pr.CanChange) put(main.FixName(pr), "By the Claude of the last report, which knows the pull request: its window opens again with that request. A new one when there is none.", () => main.FixComments(pr));
        if (pr.State == "open" && pr.CanChange && pr.Conflicts) put("Ask Claude to resolve conflicts", null, () => main.AskReview(pr, "conflicts", "Ask Claude to resolve conflicts"));
        pageBody.Children.Add(row);
        if (reports.Count == 0) pageBody.Children.Add(Ui.Para("No report yet. Claude's report shows here as it writes it, and each thing it finds shows in the code too, on its line.", Ui.Sub));
        for (int i = 0; i < reports.Count; i++) DrawReport(reports[i], now, i == 0);
    }

    // ---- Its state: who reviews it, its pipeline ----

    readonly Dictionary<string, LogBox> logs = new Dictionary<string, LogBox>(); // open, per CiStep.Key

    string Ci { get { return details == null || details.NoSteps != null ? pr.Ci : CiStep.Sum(details.Steps); } }

    FrameworkElement ToStatus(FrameworkElement e)
    {
        e.Cursor = Cursors.Hand;
        e.MouseLeftButtonUp += delegate { ShowPage("status"); };
        return e;
    }

    void DrawStatus()
    {
        // Who only commented is no reviewer on every site, but the user wants to know.
        List<Person> people = pr.Reviewers.Concat(pr.Events.Where(e => e.Kind == "comment" && e.Who != null && e.Who != pr.Author && !pr.Reviewers.Any(r => r.Who == e.Who))
            .GroupBy(e => e.Who).Select(g => new Person { Who = g.Key, Name = g.Select(e => e.Name).FirstOrDefault(n => n != null) })).ToList();
        Section("Reviewers");
        if (pr.Reviewers.Count == 0) pageBody.Children.Add(Ui.Para("No reviewer yet.", Ui.Sub));
        foreach (Person r in people)
        {
            string what = pr.Did(r), name = r.Name ?? r.Who;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 0, 4) };
            if (r.Avatar != null) row.Children.Add(main.Face("", r.Avatar, null, MainWindow.DidColor(what)));
            TextBlock who = Ui.T(name + (r.Who == pr.Me ? " (you)" : ""), 13, Ui.Text);
            who.Margin = new Thickness(r.Avatar != null ? 9 : 0, 0, 12, 0);
            row.Children.Add(who);
            row.Children.Add(Ui.Pill(MainWindow.Did(what), MainWindow.DidColor(what) ?? Ui.Sub, Ui.PillBack));
            pageBody.Children.Add(row);
        }
        List<CiStep> all = details.Steps;
        Section("Pipeline");
        if (details.NoSteps != null) pageBody.Children.Add(Ui.Para("Its steps could not be read: " + details.NoSteps, Ui.Yellow));
        else if (all.Count == 0) pageBody.Children.Add(Ui.Para("Nothing ran on its last commit.", Ui.Sub));
        else
            pageBody.Children.Add(Ui.Para(string.Join("  ·  ", new[] { "failed", "warning", "running", "waiting", "success", "skipped" }.Select(k => new { k, n = all.Count(s => s.State == k) }).Where(x => x.n > 0)
                .Select(x => x.n + " " + (x.k == "success" ? "passed" : x.k == "warning" ? "failed, allowed to" : x.k))) + "  ·  commit " + details.Head.Substring(0, Math.Min(8, details.Head.Length)), Ui.Sub));
        foreach (var group in all.GroupBy(s => s.Group))
        {
            TextBlock title = Ui.T(group.Key ?? "Other checks", 12.5, Ui.Sub, true);
            title.Margin = new Thickness(2, 14, 0, 4);
            if (all.Any(s => s.Group != null)) pageBody.Children.Add(title);
            foreach (CiStep s in group) DrawStep(s);
        }
    }

    void DrawStep(CiStep s)
    {
        bool bad = s.State == "failed" || s.State == "warning", shown = logs.ContainsKey(s.Key);
        var row = new DockPanel { Background = Brushes.Transparent };
        TextBlock icon = Ui.Glyph(s.State == "success" ? "\uE73E" : s.State == "failed" ? "\uE711" : s.State == "warning" ? "\uE7BA" : s.State == "running" ? "\uE895" : s.State == "waiting" ? "\uE823" : "\uE738", 12,
            s.State == "success" ? Ui.Green : s.State == "failed" ? Ui.Red : bad || s.State == "running" ? Ui.Yellow : Ui.Dim);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.ToolTip = s.State == "warning" ? "failed, but it is allowed to" : s.State;
        row.Children.Add(icon);
        Button site = main.IconButton("\uE8A7", "Open its page", () => main.OpenLink(s.Url, pr));
        site.Width = site.Height = 24;
        site.Focusable = false;
        DockPanel.SetDock(site, Dock.Right);
        row.Children.Add(site);
        if (bad && pr.State == "open")
        {
            Button ask = Plain(pr.CanChange ? "Ask Claude to fix it" : "Ask Claude why", (pr.CanChange ? "Claude looks for the cause and fixes it; it pushes only once you say so. " : "Claude looks for the cause and proposes a fix; it changes nothing. ")
                + "In a window of its own, that you can talk to: the one of its report when there is one.", () => main.FixStep(pr, s));
            ask.Padding = new Thickness(12, 3, 12, 4);
            ask.FontSize = 12;
            ask.Margin = new Thickness(8, 0, 6, 0);
            DockPanel.SetDock(ask, Dock.Right);
            row.Children.Add(ask);
        }
        var text = new TextBlock { FontSize = 13, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        text.Inlines.Add(s.Name);
        string more = (s.Seconds >= 0 ? "   " + CiStep.Time(s.Seconds) : "") + (s.Note != null ? "   " + Regex.Replace(s.Note, @"\s+", " ") : "");
        text.Inlines.Add(new System.Windows.Documents.Run(more) { Foreground = Ui.Sub, FontSize = 12 });
        text.ToolTip = s.Name + more;
        row.Children.Add(text);
        var line = new Border { Child = row, Padding = new Thickness(10, 5, 6, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(-2, 1, 0, 1) };
        if (s.Ran) { Clickable(line, shown, () => OpenLog(s)); line.ToolTip = shown ? "Click to close its log" : "Click to read its log"; }
        pageBody.Children.Add(line);
        if (!shown) return;
        Ui.Detach(logs[s.Key].Element);
        pageBody.Children.Add(logs[s.Key].Element);
    }

    void OpenLog(CiStep s)
    {
        if (!logs.Remove(s.Key)) ReadLog(s, logs[s.Key] = new LogBox());
        Draw();
    }

    async void ReadLog(CiStep s, LogBox box)
    {
        var trusted = new Dictionary<string, string>(settings.Certificates);
        Button page = Plain("Open its page", null, () => main.OpenLink(s.Url, pr));
        try { box.Show(await Task.Run(() => StepLog.Of(s, link.Do(r => r.Log(s, trusted))))); }
        catch (UntrustedException e) { box.Message("Its log could not be read: " + e.Message, page, Plain("Look at the certificate…", "You can trust it, to read the logs there", () => { if (main.Trust(e)) { box.Message("Reading its log…"); ReadLog(s, box); } })); }
        catch (Exception e) { box.Message("Its log could not be read: " + e.Message, page); }
    }

    // Claude's verdict, as an icon and words; null when it gave none.
    FrameworkElement VerdictPill(SeenReport r, double size)
    {
        if (r == null || r.Verdict == null) return null;
        bool ready = r.Verdict.Value, late = details != null && r.Judged.At > DateTime.MinValue && details.Versions.Any(v => v.Key > r.Judged.At);
        Brush color = ready ? Ui.Green : Ui.Red;
        TextBlock robot = Ui.Glyph("\uE99A", size, color), icon = Ui.Glyph(ready ? "\uE73E" : "\uE711", size - 1, color), words = Ui.T((size > 12 ? "" : "Claude: ") + (ready ? "Ready to merge" : "Changes requested") + (late ? ", before the last commits" : ""), size, color, size > 12);
        icon.Margin = new Thickness(size / 2, 0, size / 2, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (TextBlock t in new[] { robot, icon, words }) { t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t); }
        return new Border { Child = row, Background = Ui.PillBack, CornerRadius = new CornerRadius(size > 12 ? 7 : 4), Padding = size > 12 ? new Thickness(12, 7, 14, 8) : new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Claude's verdict" + (r.Judged.At > DateTime.MinValue ? ", " + Look.Age(DateTime.UtcNow - r.Judged.At) + " ago" : "") + (late ? ". Commits came since: Redo the report for a new one" : "") };
    }

    void DrawReport(SeenReport r, Review now, bool newest)
    {
        string id = ReportId(r);
        bool live = now != null && now.Session == r.Review.Session, shut = newest == open.Contains(id); // the newest is open until folded, the others the other way
        string status = live ? now.Status : r.Status;
        string doing = !live && status == null ? "" : status == "waiting" ? "  ·  waits for you" : status == "idle" && (r.Turns.Count > 0 || r.Review.Worked) ? "  ·  done" : "  ·  working…";
        string job = r.Review.Job ?? "review";
        string name = job == "review" ? "Review" : job == "fix" ? "Fixes" : job == "pipeline" ? "Looking into the pipeline" : job == "conflicts" ? "Resolving conflicts" : job == "changes" ? "Requesting changes" : job == "approve" ? "Approval" : job == "sync" ? "Sync" : job;
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock arrow = Ui.Glyph(shut ? "\uE76C" : "\uE70D", 9, Ui.Sub);
        arrow.Margin = new Thickness(0, 0, 9, 0);
        head.Children.Add(arrow);
        head.Children.Add(Ui.T(name, 15, Ui.Text, true));
        head.Children.Add(Ui.T("   " + Look.Age(DateTime.UtcNow - r.Review.Started) + " ago" + doing, 12, Ui.Sub));
        if (status != null)
        {
            Review of = live ? now : r.Review;
            Button show = LinkButton("Show its window", "Where it works, and where you can talk to it", () => main.ShowReview(pr, of)), close = LinkButton("Close it", "Ends it and closes its window; what it wrote stays here", () => main.CloseReview(pr, of));
            show.Margin = new Thickness(16, 0, 0, 0);
            close.Margin = new Thickness(12, 0, 0, 0);
            head.Children.Add(show);
            if (status == "idle") head.Children.Add(close);
        }
        pageBody.Children.Add(Clickable(new Border { Child = head, Padding = new Thickness(8, 8, 8, 8), CornerRadius = new CornerRadius(6), Margin = new Thickness(-8, 10, 0, 4) }, false, () => { if (!open.Remove(id)) open.Add(id); Draw(); }));
        if (shut) return;
        if (r.Turns.Count == 0) pageBody.Children.Add(Ui.Para(live ? "Nothing written yet." : "Its report is no longer on this PC.", Ui.Sub));
        FrameworkElement verdict = VerdictPill(r, 14);
        if (verdict != null)
        {
            verdict.HorizontalAlignment = HorizontalAlignment.Left;
            verdict.Margin = new Thickness(0, 6, 0, 8);
            pageBody.Children.Add(verdict);
        }
        int start = 0, first = r.Source == null ? 0 : r.Turns.IndexOf(r.Source); // the report as it is now comes first, what led to it folds
        string former = "before:" + r.Review.Session;
        if (first > 0)
            pageBody.Children.Add(LinkButton(open.Contains(former) ? "Hide what came before this report" : "Show what came before this report (" + first + (first == 1 ? " answer)" : " answers)"), null,
                () => { if (!open.Remove(former)) open.Add(former); Draw(); }));
        foreach (Turn t in r.Turns.Skip(open.Contains(former) ? 0 : first))
        {
            start = pageBody.Children.Count;
            if (t.Ask != null)
            {
                TextBlock ask = Ui.Para("You: " + (Reviewer.Wrote(t.Ask) ? t.Ask.Split('\n')[0].TrimEnd(':') : t.Ask.Length > 600 ? t.Ask.Substring(0, 600) + "…" : t.Ask), Ui.Sub, 12.5);
                ask.Margin = new Thickness(0, 14, 0, 8);
                pageBody.Children.Add(ask);
            }
            if (t != r.Source) { pageBody.Children.Add(markdown.Render(t.Answer)); continue; }
            foreach (Piece p in r.Pieces)
            {
                FrameworkElement e = p.Finding != null ? FindingCard(p.Finding, true) : markdown.Render(p.Text);
                if (p.Finding == null) e.Margin = new Thickness(0, 10, 0, 0);
                pageBody.Children.Add(e);
            }
        }
        if (r.Turns.Count == 0) return;
        if (live) { lastStart = (FrameworkElement)pageBody.Children[start]; lastEnd = (FrameworkElement)pageBody.Children[pageBody.Children.Count - 1]; }
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        PutAnswer(pageBody, foot, id, null, r);
        if (pr.State == "open" && r == reports.FirstOrDefault(x => x.Pieces != null))
        {
            Button redo = Redo();
            redo.Margin = new Thickness(foot.Children.Count > 0 ? 8 : 0, 0, 0, 0);
            foot.Children.Add(redo);
        }
        pageBody.Children.Add(foot);
    }
}
