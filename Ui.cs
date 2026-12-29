// PR Watch's windows (WPF, built in code; the control styles are XAML parsed at start), its tray icon and its entry point.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using Popup = System.Windows.Controls.Primitives.Popup;
using Forms = System.Windows.Forms;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (Setup.Asked(App.Exe, args)) return Setup.Run(args);
        Claude.Clean();
        if (args.Contains("/selftest")) return SelfTest.Run();
        if (args.Length == 2 && args[0] == "/poll") return PollCommand(args[1]);
        if (args.Length == 2 && args[0] == "/demo") return Demo.Render(args[1]);
        if (args.Length == 1 && args[0] == "/demo") return Demo.Run();
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PRWatch.Show");
        if (!App.TakeSingle(args.Contains("/restart")))
        {
            AllowSetForegroundWindow(-1); // ASFW_ANY: Windows lets only the launched process take the foreground; pass that on
            show.Set(); // already running, maybe hidden in the tray: it comes forward
            return 0;
        }
        try { File.Delete(App.Exe + ".old"); } // left by an update; locked while the old copy was closing
        catch (Exception) { }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = Ui.Resources() };
        app.DispatcherUnhandledException += Failed;
        var main = new MainWindow(args.Contains("/tray"));
        app.SessionEnding += delegate { main.Quit(); };
        new Thread(() => { while (show.WaitOne()) main.Dispatcher.BeginInvoke(new Action(main.ShowPanel)); }) { IsBackground = true }.Start();
        app.Run();
        return 0;
    }

    public static void Failed(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.AppendAllText(Path.Combine(App.Home, "errors.log"), DateTime.Now.ToString("s") + " " + e.Exception + "\r\n\r\n"); }
        catch (Exception) { }
        e.Handled = true; // logged; PR Watch keeps watching
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    // "PRWatch.exe /poll <url>": reads one repository as the app would and prints the result (for checks; output redirected).
    static int PollCommand(string url)
    {
        Settings s = App.LoadSettings();
        PollResult r = Poller.Fetch(s.Hosts, new Watch { Url = Repo.Parse(url).Url, Mode = s.Watches.Where(w => w.Url == Repo.Parse(url).Url).Select(w => w.Mode).FirstOrDefault() ?? "api" }, new List<Pr>());
        Console.Out.Write(J.Write(new Dictionary<string, object> { { "note", r.Note }, { "open", r.Open } }));
        Console.Out.Flush();
        return r.Note == null ? 0 : 1;
    }
}

static class Ui
{
    public static readonly SolidColorBrush Card = Hex("#161B22"), CardHover = Hex("#1C2330"), Rule = Hex("#262C36"), Edge = Hex("#30363D"),
        Text = Hex("#E6EDF3"), Sub = Hex("#8B949E"), Dim = Hex("#6E7681"), Accent = Hex("#D97757"), Green = Hex("#3FB950"), Yellow = Hex("#D29922"),
        Red = Hex("#F85149"), White = Hex("#F0F6FC"), Purple = Hex("#A371F7"), Lit = Hex("#59D97757"), Blue = Hex("#58A6FF"), PillBack = Hex("#21262D");
    public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Mono = new FontFamily("Cascadia Mono, Consolas");

    public static Color Col(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
    public static SolidColorBrush Hex(string hex)
    {
        var b = new SolidColorBrush(Col(hex));
        b.Freeze();
        return b;
    }

    public static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

    public static ImageSource Image(string name)
    {
        using (Stream s = Resource(name)) return s == null ? null : BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    public static System.Drawing.Icon TrayIcon()
    {
        using (Stream s = Resource("icon32.png"))
        {
            if (s == null) return System.Drawing.SystemIcons.Application;
            using (var bitmap = new System.Drawing.Bitmap(s)) return System.Drawing.Icon.FromHandle(bitmap.GetHicon());
        }
    }

    public static TextBlock T(string text, double size, Brush color, bool strong = false)
    {
        return new TextBlock { Text = text, FontSize = size, Foreground = color, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
    }

    public static TextBlock Para(string text, Brush color = null, double size = 13)
    {
        return new TextBlock { Text = text, FontSize = size, Foreground = color ?? Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    }

    public static TextBlock Glyph(string glyph, double size, Brush color)
    {
        return new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center };
    }

    public static string Spaced(string text) { return string.Join(" ", text.ToCharArray()); }

    // How to create a token on r's site, numbered steps behind a link (shown at once when open).
    public static UIElement TokenHelp(Repo r, bool open)
    {
        var steps = new StackPanel { Margin = new Thickness(0, 4, 0, 6), Visibility = open ? Visibility.Visible : Visibility.Collapsed };
        string[] list = Auth.TokenSteps(r);
        for (int i = 0; i < list.Length; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var number = T((i + 1) + ".", 12.5, Accent, true);
            number.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(number);
            var text = Para(list[i], Sub, 12.5);
            text.Margin = new Thickness(0);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            steps.Children.Add(row);
        }
        var toggle = new Button { Style = (Style)Application.Current.FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
        Action label = () => toggle.Content = steps.Visibility == Visibility.Visible ? "Hide the steps" : "How to create one, step by step";
        label();
        toggle.Click += delegate
        {
            steps.Visibility = steps.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            label();
        };
        var panel = new StackPanel();
        panel.Children.Add(toggle);
        panel.Children.Add(steps);
        return panel;
    }

    // A small (i) that explains on hover, in place of a paragraph; screen readers get the text as its help.
    public static TextBlock Info(string tip)
    {
        var i = Glyph("\uE946", 12, Dim);
        i.Margin = new Thickness(6, 0, 0, 0);
        i.Background = Brushes.Transparent;
        i.Cursor = Cursors.Help;
        i.ToolTip = Tip(tip);
        ToolTipService.SetInitialShowDelay(i, 150);
        ToolTipService.SetShowDuration(i, 60000);
        System.Windows.Automation.AutomationProperties.SetHelpText(i, tip);
        return i;
    }

    // A tooltip that wraps: a long string alone would run off the screen.
    public static TextBlock Tip(string tip) { return new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 }; }

    public static TextBlock Caption(string text)
    {
        var t = T(Spaced(text), 11, Sub, true);
        t.Margin = new Thickness(2, 16, 0, 8);
        return t;
    }

    public static Border Pill(string text, Brush fore, Brush back, FontFamily font = null)
    {
        var t = T(text, 11, fore);
        if (font != null) t.FontFamily = font;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return new Border { Background = back, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Child = t, VerticalAlignment = VerticalAlignment.Center };
    }

    // Takes an element off where it is, to show it elsewhere.
    public static void Detach(FrameworkElement e)
    {
        var panel = e.Parent as Panel;
        var one = e.Parent as Decorator;
        var content = e.Parent as ContentControl;
        if (panel != null) panel.Children.Remove(e);
        else if (one != null) one.Child = null;
        else if (content != null) content.Content = null;
    }

    // Rounded dark panel with a soft shadow; the shadow is a sibling, so the text stays crisp.
    public static Grid Frame(UIElement content)
    {
        var shadow = new Border
        {
            Margin = new Thickness(10), CornerRadius = new CornerRadius(12), Background = Hex("#0B0F14"),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.55, Color = Colors.Black }
        };
        var panel = new Border
        {
            Margin = new Thickness(10), CornerRadius = new CornerRadius(12), BorderBrush = Rule, BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(Col("#131922"), Col("#0B0F14"), 90), Child = content, ClipToBounds = true
        };
        var g = new Grid();
        g.Children.Add(shadow);
        g.Children.Add(panel);
        return g;
    }

    // Control styles: dark buttons, toggle switches, text boxes, menus, tooltips and a thin scroll bar.
    public static ResourceDictionary Resources() { return (ResourceDictionary)XamlReader.Parse(Styles); }

    const string Styles = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='Background' Value='#21262D'/>
    <Setter Property='BorderBrush' Value='#30363D'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='14,6'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Button'>
        <Grid>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'/>
          <Border x:Name='Hover' CornerRadius='6' Background='#16FFFFFF' Visibility='Collapsed'/>
          <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Hover' Property='Visibility' Value='Visible'/></Trigger>
          <Trigger Property='IsPressed' Value='True'><Setter TargetName='Hover' Property='Background' Value='#2CFFFFFF'/></Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='Primary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='#D97757'/>
    <Setter Property='BorderBrush' Value='#D97757'/>
    <Setter Property='Foreground' Value='#1C1C1C'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>
  <Style x:Key='IconButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Foreground' Value='#8B949E'/>
    <Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='Width' Value='30'/>
    <Setter Property='Height' Value='30'/>
  </Style>
  <Style x:Key='Link' TargetType='Button'>
    <Setter Property='Foreground' Value='#58A6FF'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Button'>
        <ContentPresenter x:Name='C' VerticalAlignment='Center'/>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='C' Property='Opacity' Value='0.75'/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='Toggle' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='CheckBox'>
        <Grid Background='Transparent'>
          <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
          <ContentPresenter VerticalAlignment='Center' Margin='0,0,14,0'/>
          <Border x:Name='Track' Grid.Column='1' Width='34' Height='18' CornerRadius='9' Background='#30363D' VerticalAlignment='Center'>
            <Ellipse x:Name='Knob' Width='12' Height='12' Fill='#8B949E' HorizontalAlignment='Left' Margin='3,0'/>
          </Border>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='Track' Property='Background' Value='#238636'/>
            <Setter TargetName='Knob' Property='Fill' Value='#FFFFFF'/>
            <Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/>
          </Trigger>
          <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='Check' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Foreground' Value='#8B949E'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='CheckBox'>
        <StackPanel Orientation='Horizontal' Background='Transparent'>
          <Border x:Name='Box' Width='15' Height='15' CornerRadius='4' BorderThickness='1' BorderBrush='#6E7681' Background='Transparent' VerticalAlignment='Center'>
            <TextBlock x:Name='Mark' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='10' Foreground='#FFFFFF' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Collapsed'/>
          </Border>
          <ContentPresenter x:Name='Words' Margin='7,0,0,0' VerticalAlignment='Center'/>
        </StackPanel>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#E6EDF3'/></Trigger>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='Box' Property='Background' Value='#238636'/>
            <Setter TargetName='Box' Property='BorderBrush' Value='#238636'/>
            <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
          </Trigger>
          <Trigger Property='HasContent' Value='False'><Setter TargetName='Words' Property='Margin' Value='0'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='Bare' TargetType='ListBoxItem'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'><ContentPresenter/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='#0D1117'/>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='CaretBrush' Value='#E6EDF3'/>
    <Setter Property='SelectionBrush' Value='#D97757'/>
    <Setter Property='BorderBrush' Value='#30363D'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='TextBox'>
        <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'>
          <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
        </Border>
        <ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='#D97757'/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='PasswordBox'>
    <Setter Property='Background' Value='#0D1117'/>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='CaretBrush' Value='#E6EDF3'/>
    <Setter Property='SelectionBrush' Value='#D97757'/>
    <Setter Property='BorderBrush' Value='#30363D'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='PasswordBox'>
        <Border x:Name='B' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'>
          <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='#D97757'/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='ContextMenu'>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ContextMenu'>
        <Border Background='#1C2128' BorderBrush='#30363D' BorderThickness='1' CornerRadius='8' Padding='4'><ItemsPresenter/></Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='MenuItem'>
        <Grid>
          <Border x:Name='B' Background='Transparent' CornerRadius='5' Padding='12,7'>
            <DockPanel>
              <TextBlock x:Name='More' DockPanel.Dock='Right' Text='&#xE76C;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='9' Foreground='#8B949E' Margin='14,0,0,0' VerticalAlignment='Center' Visibility='Collapsed'/>
              <ContentPresenter ContentSource='Header'/>
            </DockPanel>
          </Border>
          <Popup x:Name='PART_Popup' Placement='Right' AllowsTransparency='True' Focusable='False' IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'>
            <Border Background='#1C2128' BorderBrush='#30363D' BorderThickness='1' CornerRadius='8' Padding='4'><ItemsPresenter/></Border>
          </Popup>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='B' Property='Background' Value='#2D333B'/></Trigger>
          <Trigger Property='HasItems' Value='True'><Setter TargetName='More' Property='Visibility' Value='Visible'/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='#E6EDF3'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ToolTip'>
        <Border Background='#1C2128' BorderBrush='#30363D' BorderThickness='1' CornerRadius='6' Padding='8,5' MaxWidth='340'>
          <ContentPresenter><ContentPresenter.Resources><Style TargetType='TextBlock'><Setter Property='TextWrapping' Value='Wrap'/></Style></ContentPresenter.Resources></ContentPresenter>
        </Border>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='8'/>
    <Setter Property='MinWidth' Value='8'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'>
          <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border CornerRadius='3' Background='#33FFFFFF' Margin='2,0'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
        </Track>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
}

// A small modal window in PR Watch's look. Choice: the index of the button pressed, -1 when closed otherwise.
class Dialog : Window
{
    public int Choice = -1;
    public readonly List<Button> Buttons = new List<Button>();

    public Dialog(Window owner, string title, UIElement content, params string[] buttons)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 480;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Ui.Text;
        Topmost = true;
        UseLayoutRounding = true;
        Icon = Ui.Image("icon32.png");
        if (owner != null && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var stack = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        var head = Ui.T(title, 16, Ui.Text, true);
        head.Margin = new Thickness(0, 0, 0, 12);
        head.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(head);
        stack.Children.Add(content);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            int n = i;
            var b = new Button { Content = buttons[i], Margin = new Thickness(8, 0, 0, 0), MinWidth = 84 };
            if (i == 0) b.Style = (Style)Application.Current.FindResource("Primary");
            b.Click += delegate { Choice = n; Close(); };
            Buttons.Add(b);
            row.Children.Add(b);
        }
        stack.Children.Add(row);
        Content = Ui.Frame(stack);
        MouseLeftButtonDown += delegate { DragMove(); };
        KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public static int Ask(Window owner, string title, string text, params string[] buttons)
    {
        var d = new Dialog(owner, title, Ui.Para(text), buttons);
        d.ShowDialog();
        return d.Choice;
    }
}

class MainWindow : Window
{
    readonly Settings settings;
    readonly State state;
    readonly ViewerState viewed; // what the PR viewer remembers
    readonly Dictionary<string, Viewer> viewers = new Dictionary<string, Viewer>(); // the open ones, per Pr.Key
    readonly HashSet<string> pushing = new HashSet<string>(); // Pr.Key of those whose comments are being sent
    int unsent; // comments not pushed, as the rows last told
    readonly Forms.NotifyIcon tray; // null in a demo
    readonly StackPanel list = new StackPanel();
    readonly TextBlock footer, heading, spinner;
    readonly Button gear;
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
    readonly List<Watch> queued = new List<Watch>();
    readonly List<Action> queuedDone = new List<Action>();
    bool showSettings, busy, quitting, updating, menuOpen, asking, syncing;
    readonly HashSet<string> showHidden = new HashSet<string>(); // folded subgroups (Drafts, Hidden) that are open
    readonly DispatcherTimer reviewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; // runs while Claude reviews something
    Pr balloonPr;
    List<string> balloonOrgs; // a popup about several pull requests: their organisations, shown when it is clicked
    List<string> orgs = new List<string>(); // see Orient
    string focus; // the organisation shown, as in orgs; null: all
    readonly WrapPanel orgBar = new WrapPanel { Margin = new Thickness(14, 10, 14, 0) };
    readonly List<Action> marks = new List<Action>(); // one per row on screen: shows whether it is the last one acted on (see Touch)
    TextBox addBox, notesBox;
    readonly TextBox searchBox = new TextBox { FontSize = 12.5, Padding = new Thickness(8, 4, 52, 4) }; // right: the cross and the (i)
    readonly Grid searchBar = new Grid { Margin = new Thickness(14, 10, 14, 0) };

    // demo: given data, nothing read, polled, saved or shown (see Demo).
    public MainWindow(bool hidden, Settings demoSettings = null, State demoState = null)
    {
        settings = demoSettings ?? App.LoadSettings();
        state = demoState ?? App.LoadState();
        viewed = demoState != null ? new ViewerState() : App.LoadViewer();
        Title = "PR Watch";
        Topmost = settings.Topmost;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 380;
        MinHeight = 320;
        Width = Math.Max(MinWidth, settings.Width);
        Height = Math.Max(MinHeight, settings.Height);
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Ui.Text;
        UseLayoutRounding = true;
        Icon = Ui.Image("icon32.png");
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(8), GlassFrameThickness = new Thickness(0) });
        Rect screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (settings.Placed && screen.Contains(new Point(settings.Left + 40, settings.Top + 20)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = settings.Left;
            Top = settings.Top;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var dock = new DockPanel();
        var header = new Grid { Height = 50, Background = Brushes.Transparent, Margin = new Thickness(14, 0, 8, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 1) DragMove(); };
        header.Children.Add(new Image { Source = Ui.Image("icon256.png"), Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) });
        heading = Ui.T("", 12, Ui.Text, true);
        Grid.SetColumn(heading, 1);
        header.Children.Add(heading);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(tools, 2);
        spinner = Ui.Glyph("", 12, Ui.Sub);
        spinner.RenderTransformOrigin = new Point(0.5, 0.5);
        spinner.RenderTransform = new RotateTransform();
        var refresh = IconButton("", "Refresh now (F5)", delegate { Poll(settings.Watches.ToList(), null); });
        refresh.Content = spinner;
        gear = IconButton("", "Settings", delegate { showSettings = !showSettings; Render(); });
        tools.Children.Add(refresh);
        tools.Children.Add(gear);
        tools.Children.Add(IconButton("", "Minimize", delegate { WindowState = WindowState.Minimized; }));
        tools.Children.Add(IconButton("", "Close", AskClose));
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        var rule = new Border { Height = 1, Background = Ui.Rule };
        DockPanel.SetDock(rule, Dock.Top);
        dock.Children.Add(rule);
        var searchHint = Ui.T("Search title, branch, reviewer…", 12.5, Ui.Dim);
        searchHint.Margin = new Thickness(10, 0, 0, 0);
        searchHint.IsHitTestVisible = false;
        var clear = IconButton("\uE894", "Clear (Esc)", delegate { searchBox.Clear(); searchBox.Focus(); });
        clear.Width = clear.Height = 22;
        clear.FontSize = 10;
        clear.Margin = new Thickness(0, 0, 26, 0);
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.Visibility = Visibility.Collapsed;
        searchBox.TextChanged += delegate
        {
            bool empty = searchBox.Text.Length == 0;
            searchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            Render();
        };
        searchBox.KeyDown += (s, e) => { if (e.Key == Key.Escape) searchBox.Clear(); };
        // The rules on an (i), not on the box: a tooltip on the box would cover the results while typing (it shows on focus too).
        var searchRules = Ui.Info("Finds pull requests by title, branch, repository, number, author or reviewer. Case is ignored.\n\n"
            + "A space means OR: fix login shows those that contain fix, or login.\n\n"
            + "A comma means AND: fix,login shows those that contain both. It goes first: fix,login sam is fix and login, or sam.\n\n"
            + "In \"double\" or 'single' quotes, spaces and commas are kept: \"fix login\" shows only those that contain fix login, as written.\n\n"
            + "Ctrl+F to search, Esc or the cross to clear.");
        searchRules.Margin = new Thickness(0, 0, 10, 0);
        searchRules.HorizontalAlignment = HorizontalAlignment.Right;
        searchBar.Children.Add(searchBox);
        searchBar.Children.Add(searchHint);
        searchBar.Children.Add(clear);
        searchBar.Children.Add(searchRules);
        DockPanel.SetDock(orgBar, Dock.Top);
        dock.Children.Add(orgBar);
        DockPanel.SetDock(searchBar, Dock.Top);
        dock.Children.Add(searchBar);

        var bottom = new Grid { Height = 32, Margin = new Thickness(16, 0, 16, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition());
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer = Ui.T("", 11.5, Ui.Sub);
        footer.TextTrimming = TextTrimming.CharacterEllipsis;
        footer.Cursor = Cursors.Hand;
        footer.MouseLeftButtonUp += delegate { if (state.NeedAccess.Count > 0) { showSettings = true; Render(); } };
        bottom.Children.Add(footer);
        var refreshNow = new Button { Style = (Style)FindResource("Link"), Content = "Refresh now", FontSize = 11.5, Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Check every repository now (F5)" };
        refreshNow.Click += delegate { Poll(settings.Watches.ToList(), null); };
        Grid.SetColumn(refreshNow, 1);
        bottom.Children.Add(refreshNow);
        PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.F5) Poll(settings.Watches.ToList(), null);
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && searchBar.IsVisible) { searchBox.Focus(); searchBox.SelectAll(); e.Handled = true; }
            if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && orgBar.IsVisible) // next organisation, Shift: previous
            {
                var tabs = new List<string> { null };
                tabs.AddRange(orgs);
                ShowOrg(tabs[(tabs.IndexOf(focus) + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? tabs.Count - 1 : 1)) % tabs.Count]);
                e.Handled = true;
            }
        };
        var version = Ui.T("v" + BuildInfo.Version, 11, Ui.Dim);
        Grid.SetColumn(version, 2);
        bottom.Children.Add(version);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        var rule2 = new Border { Height = 1, Background = Ui.Rule };
        DockPanel.SetDock(rule2, Dock.Bottom);
        dock.Children.Add(rule2);

        list.Margin = new Thickness(14, 6, 10, 12);
        dock.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = Ui.Frame(dock);
        if (demoSettings != null)
        {
            Render();
            return;
        }

        tray = new Forms.NotifyIcon { Icon = Ui.TrayIcon(), Text = "PR Watch", Visible = true };
        tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) { if (IsVisible && IsActive) HidePanel(); else ShowPanel(); } };
        tray.BalloonTipClicked += delegate
        {
            if (balloonPr != null) { Open(balloonPr); return; }
            if (balloonOrgs != null && focus != null && balloonOrgs.Any(o => !Same(o, focus))) ShowOrg(balloonOrgs.Count == 1 ? balloonOrgs[0] : null); // what it told is on screen
            ShowPanel();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open PR Watch", null, delegate { ShowPanel(); });
        menu.Items.Add("Check now", null, delegate { Poll(settings.Watches.ToList(), null); });
        menu.Items.Add("Settings", null, delegate { showSettings = true; Render(); ShowPanel(); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, delegate { Quit(); });
        tray.ContextMenuStrip = menu;

        timer.Tick += delegate { Tick(); };
        timer.Start();
        reviewTimer.Tick += delegate { CheckReviews(); };
        if (state.Reviews.Count > 0) reviewTimer.Start();
        Render();
        if (!hidden) Show();
        // Catch up at start: the last state is on screen already, the API (free) is read now, Claude when due.
        Dispatcher.BeginInvoke(new Action(() => { if (settings.Polling) PollDue(true); Evaluate(); }), DispatcherPriority.ApplicationIdle);
    }

    public void ShowSettingsPage(bool on)
    {
        showSettings = on;
        Render();
    }

    public Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, ToolTip = tip };
        b.Click += delegate { click(); };
        return b;
    }

    public void ShowPanel()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; // comes in front of the window that has the focus
        Topmost = settings.Topmost;
    }

    void HidePanel()
    {
        SavePlacement();
        Hide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!quitting)
        {
            e.Cancel = true; // Alt+F4 or the taskbar: asked like the close button, once this closing is over
            Dispatcher.BeginInvoke(new Action(AskClose));
        }
        base.OnClosing(e);
    }

    // The close button: quit, or keep watching from the tray.
    void AskClose()
    {
        if (!IsVisible || asking) return;
        if (App.Demo) { Quit(); return; }
        asking = true;
        int choice = Dialog.Ask(this, "Close PR Watch?", "PR Watch can keep running in the background: its icon stays in the tray (the ^ next "
            + "to the clock), it keeps checking your pull requests and pops up when one needs you. Starting PR Watch again brings this window back.",
            "Keep in background", "Quit", "Cancel");
        asking = false;
        if (choice == 0) HidePanel();
        else if (choice == 1) Quit();
    }

    void SavePlacement()
    {
        if (WindowState != WindowState.Normal || !IsVisible) return;
        settings.Placed = true;
        settings.Left = Left;
        settings.Top = Top;
        settings.Width = ActualWidth;
        settings.Height = ActualHeight;
        App.SaveSettings(settings);
    }

    public void Quit()
    {
        if (quitting) return;
        SavePlacement();
        quitting = true;
        foreach (Viewer v in viewers.Values.ToList()) v.Close(); // keeps what is being written there, ends its chats with Claude
        App.SaveState(state);
        if (tray != null)
        {
            tray.Visible = false;
            tray.Dispose();
        }
        Application.Current.Shutdown();
    }

    void Restart()
    {
        bool visible = IsVisible;
        Quit();
        App.ReleaseSingle();
        Process.Start(App.Exe, "/restart" + (visible ? "" : " /tray"));
    }

    // Every minute: popups due, automatic checks due, update check, ages on screen.
    void Tick()
    {
        Evaluate();
        if (settings.Polling) PollDue(false);
        if (viewers.Count == 0 && DateTime.UtcNow - state.LastUpdateCheck > TimeSpan.FromHours(6)) CheckForUpdate(false); // an update restarts it: not in the middle of a review
        if (!showSettings && !busy && !menuOpen) Render();
        else UpdateFooter();
    }

    TimeSpan Interval(Watch w) { return TimeSpan.FromMinutes(Math.Max(1, w.Mode == "claude" ? settings.ClaudeMinutes : settings.ApiMinutes)); }

    DateTime LastPoll(Watch w)
    {
        DateTime last;
        return state.LastPoll.TryGetValue(w.Url, out last) ? last : DateTime.MinValue;
    }

    void PollDue(bool start)
    {
        DateTime now = DateTime.UtcNow;
        bool present = App.Idle() < TimeSpan.FromMinutes(5);
        var due = settings.Watches.Where(w =>
        {
            if (w.Mode == "claude") return present && now - LastPoll(w) >= Interval(w); // Claude costs: only while the user is at the PC
            return start || now - LastPoll(w) >= Interval(w);
        }).ToList();
        if (due.Count > 0) Poll(due, null);
    }

    // Reads the repositories in the background, then shows and tells what changed. done runs after, on this thread.
    void Poll(List<Watch> watches, Action done)
    {
        if (watches.Count == 0 || App.Demo) { if (done != null) done(); return; }
        if (busy)
        {
            queued.AddRange(watches.Where(w => !queued.Contains(w)));
            if (done != null) queuedDone.Add(done);
            return;
        }
        busy = true;
        Spin(true);
        UpdateFooter();
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        var jobs = watches.Distinct().Select(w =>
        {
            List<Pr> before = state.Open.Where(p => p.Watch == w.Url && p.Group() != null).ToList();
            return Task.Run(() => Poller.Fetch(hosts, w, before));
        }).ToArray();
        Task.WhenAll(jobs).ContinueWith(t =>
        {
            var blocked = new List<PollResult>();
            foreach (Task<PollResult> job in jobs)
            {
                PollResult r = job.Result;
                if (!settings.Watches.Contains(r.Watch)) continue; // removed meanwhile
                if (r.NeedsAccess && !state.NeedAccess.Contains(r.Watch.Url)) blocked.Add(r);
                Apply(r);
            }
            App.SaveState(state);
            busy = false;
            Spin(false);
            Render();
            Evaluate();
            if (blocked.Count > 0 && done == null && settings.Popups)
                Popup("PR Watch needs access", string.Join("\n", blocked.Select(r => Repo.Parse(r.Watch.Url).Slug + ": " + r.Note)) + "\nOpen its settings to fix it.", null);
            if (done != null) done();
            if (queued.Count > 0)
            {
                var next = queued.ToList();
                var after = queuedDone.ToList();
                queued.Clear();
                queuedDone.Clear();
                Poll(next, after.Count == 0 ? null : (Action)(() => { foreach (Action a in after) a(); }));
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Apply(PollResult r)
    {
        string url = r.Watch.Url;
        DateTime now = DateTime.UtcNow;
        state.LastPoll[url] = now; // the attempt counts, so a failing repository is not retried every minute
        if (r.Note != null) state.Notes[url] = r.Note;
        else state.Notes.Remove(url);
        state.NeedAccess.Remove(url);
        if (r.NeedsAccess) state.NeedAccess.Add(url);
        if (r.Open == null) return; // nothing read: the last known PRs stay
        var before = state.Open.Where(p => p.Watch == url).ToDictionary(p => p.Number);
        var ended = new List<Pr>();
        foreach (Pr p in r.Open)
        {
            Pr old;
            if (before.TryGetValue(p.Number, out old)) Notify.Carry(old, p);
            else Notify.Seed(p, now);
        }
        foreach (Pr old in before.Values)
        {
            string end;
            if (r.Open.Any(p => p.Number == old.Number) || old.Group() == null || !r.Closed.TryGetValue(old.Number, out end) || end == "open") continue;
            old.State = end;
            old.ClosedAt = now;
            state.Closed.RemoveAll(c => c.Key == old.Key);
            state.Closed.Add(old);
            ended.Add(old);
        }
        state.Open.RemoveAll(p => p.Watch == url);
        state.Open.AddRange(r.Open);
        if (settings.CloseReports) foreach (Pr p in ended) CloseFinished(p);
    }

    // Popups due now; closed PRs older than a day go.
    void Evaluate()
    {
        DateTime now = DateTime.UtcNow;
        var said = new List<KeyValuePair<Pr, string>>();
        foreach (Pr p in state.Open)
        {
            string message = Notify.Check(p, settings, now);
            if (message != null) said.Add(new KeyValuePair<Pr, string>(p, message));
        }
        state.Closed.RemoveAll(p => now - p.ClosedAt > TimeSpan.FromDays(1));
        App.SaveState(state);
        if (said.Count == 0 || !settings.Popups) return;
        Pr only = said.Count == 1 ? said[0].Key : null;
        bool many = Orgs().Count > 1; // the organisation is told, whichever is shown
        Popup(only != null ? only.Title : said.Count + " pull requests need you",
            string.Join("\n", said.Take(4).Select(x => (many ? OrgOf(x.Key) + "/" : "") + x.Key.Repo + " " + x.Key.Ref() + ": " + x.Value)) + (said.Count > 4 ? "\n…" : ""), only);
        balloonOrgs = said.Select(x => OrgOf(x.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    void Popup(string title, string text, Pr p)
    {
        balloonPr = p;
        balloonOrgs = null;
        tray.ShowBalloonTip(10000, Cut(title, 63), Cut(text, 250), Forms.ToolTipIcon.None);
    }

    static string Cut(string s, int max) { return s.Length <= max ? s : s.Substring(0, max - 1) + "…"; }

    void Spin(bool on)
    {
        var rotate = (RotateTransform)spinner.RenderTransform;
        if (on) rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        else rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        spinner.Foreground = on ? Ui.Accent : Ui.Sub;
    }

    void UpdateFooter()
    {
        footer.Foreground = Ui.Sub;
        if (busy) { footer.Text = "Checking…"; return; }
        int blocked = settings.Watches.Count(w => state.NeedAccess.Contains(w.Url));
        if (blocked > 0)
        {
            footer.Text = "⚠ " + blocked + (blocked == 1 ? " repository needs" : " repositories need") + " access: click to fix";
            footer.Foreground = Ui.Yellow;
            return;
        }
        if (settings.Watches.Count == 0) { footer.Text = "No repository watched yet"; return; }
        DateTime now = DateTime.UtcNow, last = settings.Watches.Max(w => LastPoll(w));
        string text = last == DateTime.MinValue ? "Not checked yet" : "Checked " + Look.Age(now - last) + " ago";
        if (!settings.Polling) text += " · automatic checks off";
        else
        {
            DateTime next = settings.Watches.Min(w => LastPoll(w) == DateTime.MinValue ? now : LastPoll(w) + Interval(w));
            text += " · next in " + Look.Age(next > now ? next - now : TimeSpan.Zero);
        }
        footer.Text = text;
        int ready = state.Open.Count(p => Look.Icon(p) == "ready"), review = state.Open.Count(p => Look.Icon(p) == "pending");
        if (tray != null) tray.Text = Cut("PR Watch" + (ready > 0 ? " · " + ready + " to merge" : "") + (review > 0 ? " · " + review + " to review" : ""), 63);
    }

    void Render()
    {
        foreach (Pr p in state.Open) p.TakenOver = settings.TakesOver(p); // just read, or just changed by the user
        foreach (string key in viewers.Keys.ToList()) viewers[key].PrChanged(state.Open.Concat(state.Closed).FirstOrDefault(p => p.Key == key));
        heading.Text = Ui.Spaced(showSettings ? "SETTINGS" : "PR WATCH");
        gear.Content = showSettings ? "" : "";
        gear.ToolTip = showSettings ? "Back to the pull requests" : "Settings";
        list.Children.Clear();
        marks.Clear();
        UpdateFooter();
        Orient();
        BuildOrgBar();
        searchBar.Visibility = showSettings || settings.Watches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (showSettings) { BuildSettings(); return; }
        if (settings.Watches.Count == 0) { BuildEmpty(); return; }
        Func<Pr, bool> found = p => Look.Matches(p, searchBox.Text);
        var open = state.Open.Where(p => p.State == "open" && Shown(p) && found(p)).ToList();
        AddGroup("author", "Author", open.Where(p => p.Group() == "author").OrderBy(p => Array.IndexOf(new[] { "ready", "changes", "approved", "waiting" }, Look.Icon(p))).ThenBy(p => p.Created));
        AddGroup("assigned", "Assigned", open.Where(p => p.Group() == "assigned").OrderBy(p => Look.Icon(p) == "pending" ? 0 : 1).ThenBy(p => p.Created));
        AddGroup("unassigned", "Unassigned", open.Where(p => p.Group() == "unassigned").OrderBy(p => p.Created));
        AddGroup("closed", "Closed", state.Closed.Where(p => Shown(p) && found(p)).OrderByDescending(p => p.ClosedAt));
    }

    // Organisations: the owner, group or workspace of each watched address (the same name on two sites is one), in the order first
    // watched, so adding one never recolors the others.
    List<string> Orgs() { return settings.Watches.Select(w => Repo.Parse(w.Url).Org).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
    static string OrgOf(Pr p) { return Repo.Parse(p.Watch).Org; }
    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    bool Shown(Pr p) { return focus == null || Same(OrgOf(p), focus); }
    // Not red, green or yellow: those tell a pull request's state.
    static readonly Brush[] OrgColors = { Ui.Blue, Ui.Purple, Ui.Hex("#39C5CF"), Ui.Hex("#DB61A2") };
    Brush OrgColor(string org) { return OrgColors[Math.Max(0, orgs.FindIndex(o => Same(o, org))) % OrgColors.Length]; }
    static Border Dot(Brush color) { return new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = color, VerticalAlignment = VerticalAlignment.Center }; }

    // What is shown: one organisation, or all. A single organisation needs no choice: no tabs, nothing filtered.
    void Orient()
    {
        orgs = Orgs();
        focus = orgs.Count < 2 ? null : orgs.FirstOrDefault(o => Same(o, settings.Org));
        Title = focus == null ? "PR Watch" : "PR Watch · " + focus; // the taskbar and Alt+Tab say it too
    }

    void ShowOrg(string org)
    {
        settings.Org = org;
        App.SaveSettings(settings);
        Render();
    }

    void BuildOrgBar()
    {
        orgBar.Children.Clear();
        orgBar.Visibility = showSettings || orgs.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
        if (orgBar.Visibility == Visibility.Collapsed) return;
        orgBar.Children.Add(OrgTab(null));
        foreach (string o in orgs) orgBar.Children.Add(OrgTab(o));
    }

    // A tab: its color, its name and how many pull requests wait for you there, counted on the tabs not shown too.
    UIElement OrgTab(string org)
    {
        bool on = Same(org, focus);
        int waiting = state.Open.Count(p => (org == null || Same(OrgOf(p), org)) && !settings.Hidden.Contains(p.Key) && Look.NeedsYou(p));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (org != null)
        {
            Border dot = Dot(OrgColor(org));
            dot.Margin = new Thickness(0, 0, 7, 0);
            row.Children.Add(dot);
        }
        row.Children.Add(Ui.T(org ?? "All", 12, on ? Ui.Text : Ui.Sub, on));
        if (waiting > 0)
        {
            var count = Ui.Pill(waiting.ToString(), Ui.White, Ui.Accent);
            count.CornerRadius = new CornerRadius(9);
            count.Margin = new Thickness(7, 0, 0, 0);
            row.Children.Add(count);
        }
        var tab = new Border
        {
            Child = row, CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 6, 4), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = on ? (org == null ? Ui.Accent : OrgColor(org)) : Ui.Rule, Background = on ? Ui.PillBack : Brushes.Transparent,
            ToolTip = (org == null ? "Every organisation" : org) + ": " + waiting + " pull request" + (waiting == 1 ? " waits" : "s wait") + " for you.\n"
                + "All of them are checked and pop up, whichever is shown. Ctrl+Tab: next one."
        };
        tab.MouseLeftButtonUp += delegate { ShowOrg(org); };
        return tab;
    }

    void BuildEmpty()
    {
        var box = new StackPanel { Margin = new Thickness(10, 60, 10, 0), HorizontalAlignment = HorizontalAlignment.Center };
        var image = new Image { Source = Ui.Image("icon256.png"), Width = 64, Height = 64, Opacity = 0.9, Margin = new Thickness(0, 0, 0, 16) };
        box.Children.Add(image);
        var title = Ui.T("Watch a repository", 17, Ui.Text, true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(title);
        var text = Ui.Para("Add the web address of a GitHub, GitLab or Bitbucket repository. PR Watch sorts the pull requests you wrote, "
            + "the ones you review and the ones nobody reviews yet.", Ui.Sub);
        text.TextAlignment = TextAlignment.Center;
        text.MaxWidth = 320;
        text.Margin = new Thickness(0, 8, 0, 18);
        box.Children.Add(text);
        var add = new Button { Content = "Add a repository", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Center };
        add.Click += delegate { showSettings = true; Render(); if (addBox != null) addBox.Focus(); };
        box.Children.Add(add);
        list.Children.Add(box);
    }

    // Each tab folds its groups on its own: the key of a group or subgroup in settings.Collapsed or showHidden. All: the bare key.
    string FoldKey(string key) { return focus == null ? key : focus.ToLowerInvariant() + "/" + key; }

    void AddGroup(string key, string name, IEnumerable<Pr> items)
    {
        List<Pr> all = items.ToList();
        List<Pr> hidden = all.Where(p => settings.Hidden.Contains(p.Key)).ToList();
        List<Pr> drafts = all.Except(hidden).Where(p => p.Draft).ToList(); // a hidden draft stays in Hidden
        List<Pr> prs = all.Except(hidden).Except(drafts).ToList();
        string fold = FoldKey(key);
        bool collapsed = settings.Collapsed.Contains(fold);
        var head = new Grid { Margin = new Thickness(2, list.Children.Count == 0 ? 8 : 16, 2, 8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chevron = Ui.Glyph(collapsed ? "" : "", 9, Ui.Sub);
        chevron.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(chevron);
        var label = Ui.T(Ui.Spaced(name.ToUpperInvariant()), 11, Ui.Sub, true);
        Grid.SetColumn(label, 1);
        head.Children.Add(label);
        var count = Ui.Pill(prs.Count.ToString(), prs.Count > 0 ? Ui.Text : Ui.Dim, Ui.PillBack);
        count.CornerRadius = new CornerRadius(9);
        count.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(count, 2);
        head.Children.Add(count);
        if (key == "closed" && all.Count > 0)
        {
            var clear = new Button { Style = (Style)FindResource("Link"), Content = "Clear all", ToolTip = "Closed pull requests also go by themselves after a day" };
            clear.Click += delegate { state.Closed.RemoveAll(Shown); App.SaveState(state); Render(); }; // another organisation's stay
            Grid.SetColumn(clear, 4);
            head.Children.Add(clear);
        }
        head.MouseLeftButtonUp += delegate
        {
            if (collapsed) settings.Collapsed.Remove(fold); else settings.Collapsed.Add(fold);
            App.SaveSettings(settings);
            Render();
        };
        if (key == "author") SyncMenu(head, all);
        list.Children.Add(head);
        if (collapsed) return;
        if (all.Count == 0)
        {
            var none = Ui.T(searchBox.Text.Trim().Length > 0 ? (focus != null ? "No match in " + focus + "." : "No match.") : key == "closed" ? "Merged and declined pull requests show here for a day." : "Nothing here.", 12, Ui.Dim);
            none.Margin = new Thickness(20, 0, 0, 2);
            list.Children.Add(none);
            return;
        }
        foreach (Pr p in prs) list.Children.Add(Row(p));
        Fold(key + " drafts", "Drafts", "Not ready for review yet: no popup about them.", drafts);
        Fold(key, "Hidden", "Pull requests you hid. Right-click one to unhide it.", hidden);
    }

    // A folded subgroup at the bottom of a group, closed at every start. key: its own, before FoldKey.
    void Fold(string key, string name, string tip, List<Pr> prs)
    {
        if (prs.Count == 0) return;
        string fold = FoldKey(key);
        bool show = showHidden.Contains(fold);
        var sub = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 0, 6), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, ToolTip = tip };
        var arrow = Ui.Glyph(show ? "" : "", 8, Ui.Dim);
        arrow.Margin = new Thickness(0, 0, 8, 0);
        sub.Children.Add(arrow);
        sub.Children.Add(Ui.T(name, 11.5, Ui.Dim));
        var count = Ui.Pill(prs.Count.ToString(), Ui.Dim, Ui.PillBack);
        count.CornerRadius = new CornerRadius(9);
        count.Margin = new Thickness(8, 0, 0, 0);
        sub.Children.Add(count);
        sub.MouseLeftButtonUp += delegate
        {
            if (show) showHidden.Remove(fold); else showHidden.Add(fold);
            Render();
        };
        if (key == "author drafts") SyncMenu(sub, prs);
        list.Children.Add(sub);
        if (show) foreach (Pr p in prs) list.Children.Add(Row(p));
    }

    // The right-click menu of the Author group and of its drafts: syncs every pull request in it.
    void SyncMenu(FrameworkElement head, List<Pr> prs)
    {
        if (prs.Count == 0) return;
        var sync = new MenuItem { Header = "Sync to target branch" };
        sync.Click += delegate { Sync(prs); };
        var menu = new ContextMenu();
        menu.Items.Add(sync);
        menu.Opened += delegate { menuOpen = true; };
        menu.Closed += delegate { menuOpen = false; };
        head.ContextMenu = menu;
    }

    // marks: settings.Hidden, settings.Muted or settings.Unlocked.
    void Mark(List<string> marks, Pr p, bool on)
    {
        marks.Remove(p.Key);
        if (on) marks.Add(p.Key);
        marks.RemoveAll(k => !state.Open.Concat(state.Closed).Any(x => x.Key == k)); // forget pull requests that are gone
        App.SaveSettings(settings);
        Render();
    }

    // Highlights p as the last one acted on, and the button used on it (as State.LastButton). In place: a menu may be open on the row.
    void Touch(Pr p, string button = null)
    {
        state.LastPr = p.Key;
        state.LastButton = button;
        foreach (Action mark in marks) mark();
    }

    UIElement Row(Pr p)
    {
        bool closed = p.State != "open", hidden = settings.Hidden.Contains(p.Key);
        string icon = Look.Icon(p);
        DateTime now = DateTime.UtcNow;
        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 8, 9), Margin = new Thickness(hidden || p.Draft ? 20 : 0, 0, 0, 6), Cursor = Cursors.Hand, Opacity = closed ? 0.5 : 1
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new StackPanel { Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        if (icon != null) status.Children.Add(StateIcon(icon, p));
        if (p.Conflicts && !closed)
        {
            var conflict = Ui.Glyph("", 12, Ui.Red); // warning sign, under the state
            conflict.HorizontalAlignment = HorizontalAlignment.Center;
            conflict.Margin = new Thickness(0, icon != null ? 6 : 0, 0, 0);
            conflict.ToolTip = "Conflicts with " + p.Target + (p.CanChange ? ". Right-click > Ask Claude to resolve conflicts." : ".");
            status.Children.Add(conflict);
        }
        if (status.Children.Count > 0) grid.Children.Add(status);
        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        var title = Ui.T(p.Title, 13.5, closed ? Ui.Sub : Ui.Text, true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.ToolTip = p.Title + "\n" + p.Url;
        text.Children.Add(title);
        Panel comments = null;
        var meta = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        Action<UIElement> add = e => { ((FrameworkElement)e).Margin = new Thickness(0, 0, 8, 2); meta.Children.Add(e); };
        add(Author(p));
        var where = Ui.T(p.Repo + " " + p.Ref(), 11.5, Ui.Sub);
        if (focus == null && orgs.Count > 1) where.Inlines.InsertBefore(where.Inlines.FirstInline, new Run(OrgOf(p) + "/") { Foreground = OrgColor(OrgOf(p)) });
        add(where);
        // The source gets the whole line but the arrow and the target: on its own line if it does not fit after the repository.
        var branches = new DockPanel();
        Border target = Branch(p.Target);
        target.MaxWidth = 170;
        var arrow = new TextBlock { Text = "→", Foreground = Ui.Dim, FontSize = 12, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(target, Dock.Right);
        DockPanel.SetDock(arrow, Dock.Right);
        branches.Children.Add(target);
        branches.Children.Add(arrow);
        branches.Children.Add(Branch(p.Source));
        add(branches);
        if (closed)
        {
            add(Ui.Pill(p.State == "merged" ? "Merged" : "Declined", Ui.White, p.State == "merged" ? Ui.Hex("#6E40C9") : Ui.Hex("#8B2C2C")));
            add(Ui.T(Look.Age(now - p.ClosedAt) + " ago", 11.5, Ui.Dim));
        }
        else
        {
            add(Meta("", Look.Age(now - p.Created), Ui.Sub, "Open for " + Look.Age(now - p.Created)));
            comments = Meta("", p.Unresolved.ToString(), p.Unresolved > 0 ? Ui.Yellow : Ui.Dim,
                p.Unresolved + " open comment" + (p.Unresolved == 1 ? "" : "s") + (p.Threads.Count > 0 ? ": click to read them" : ""));
            if (p.Threads.Count > 0)
            {
                comments.Cursor = Cursors.Hand;
                comments.MouseLeftButtonUp += (s, e) => { e.Handled = true; ShowThreads(p, card); }; // handled: the card would open the PR
            }
            add(comments);
            if (p.Behind >= 0)
                add(Meta("\uE74B", Look.Behind(p), p.Behind > 0 ? Ui.Sub : Ui.Dim, p.Behind == 0 ? "Up to date with " + p.Target
                    : Look.Behind(p) + " commit" + (p.Behind == 1 ? "" : "s") + " behind " + p.Target + (p.CanChange && !p.Conflicts ? ". Right-click > Sync to target branch." : ".")));
            add(ReviewPill(p));
            if (p.Draft) add(Ui.Pill("Draft", Ui.White, Ui.Hex("#6E7681"))); // solid, as GitHub's: a draft must stand out
            if (p.Group() == "unassigned" && !p.Draft && !hidden && settings.Muted.Contains(p.Key))
                add(Meta("\uE74F", "Muted", Ui.Dim, "No popup about it having no reviewer. Right-click > Unmute notifications."));
        }
        if (ToPush(p) > 0) add(Meta("\uE898", ToPush(p) + " not pushed", Ui.Yellow, "Written in the PR viewer, not on the site yet. Right-click > Open in PR viewer."));
        text.Children.Add(meta);
        grid.Children.Add(text);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        // On hover, as in Jira. Hidden, not collapsed: the title keeps its width.
        Button link = LinkIcon(p, () => Touch(p, "link"));
        link.Visibility = Visibility.Hidden;
        right.Children.Add(link);
        Review review = ReviewOf(p.Key);
        Button agent = review == null ? null : AgentIcon(p, review);
        if (agent != null) right.Children.Add(agent);
        if (closed) right.Children.Add(IconButton("", "Remove", delegate { state.Closed.Remove(p); App.SaveState(state); Render(); }));
        card.Child = grid;
        Action mark = () =>
        {
            string button = state.LastPr == p.Key ? state.LastButton : null;
            card.BorderBrush = state.LastPr == p.Key ? Ui.Accent : Ui.Rule;
            link.Background = button == "link" ? Ui.Lit : Brushes.Transparent;
            link.Visibility = button == "link" || card.IsMouseOver ? Visibility.Visible : Visibility.Hidden;
            if (comments != null) comments.Background = button == "comments" ? Ui.Lit : Brushes.Transparent;
            if (agent != null) agent.Background = button == "report" ? Ui.Lit : Brushes.Transparent;
        };
        marks.Add(mark);
        mark();
        card.MouseEnter += delegate { card.Background = Ui.CardHover; mark(); };
        card.MouseLeave += delegate { card.Background = Ui.Card; mark(); };
        card.MouseLeftButtonUp += delegate { Open(p, Keyboard.Modifiers == ModifierKeys.Control); };
        card.ContextMenu = Menu(p, false);
        return card;
    }

    // The review state, whoever reviews: the dot on the left of a row is about what you have to do.
    public static Border ReviewPill(Pr p)
    {
        return p.ChangesRequested ? Ui.Pill("Changes requested", Ui.Red, Ui.Hex("#3A1D20"))
            : p.Approved ? Ui.Pill("Approved", Ui.Green, Ui.Hex("#17321F"))
            : p.Commented() ? Ui.Pill("Commented", Ui.Yellow, Ui.Hex("#3A2D12")) : Ui.Pill("Not reviewed", Ui.Sub, Ui.PillBack);
    }

    // What can be done with p: a row's right-click menu, and the viewer's Actions.
    public ContextMenu Menu(Pr p, bool inViewer)
    {
        bool closed = p.State != "open", hidden = settings.Hidden.Contains(p.Key);
        Review review = ReviewOf(p.Key);
        var menu = new ContextMenu();
        Action<string, Action> item = (header, act) =>
        {
            var m = new MenuItem { Header = header };
            m.Click += delegate { act(); };
            menu.Items.Add(m);
        };
        if (!inViewer) item(OpensViewer(p) ? "Open on " + Repo.Parse(p.Watch).Site : "Open in PR viewer", () => Open(p, true));
        if (Look.Icon(p) == "ready" && !closed) item("Merge to target branch", () => Merge(p));
        if (!closed && p.Group() == "unassigned") item("Assign to me", () => Assign(p));
        Viewer viewer = inViewer ? viewers[p.Key] : null; // there it waits for Push, as the rest
        bool draft = viewer == null ? p.Draft : viewer.IsDraft;
        if (!closed && p.CanChange) item(draft ? "Mark ready for review" : "Mark as draft", () => { if (viewer == null) MarkDraft(p, !draft); else viewer.SetDraft(!draft); });
        if (!closed && p.CanChange && !p.Conflicts) item("Sync to target branch", () => Sync(new List<Pr> { p }));
        if (!closed && !p.IsAuthor)
        {
            if (settings.ReviewActions == "menu")
            {
                // Each a submenu: a second, deliberate click picks how.
                Action<string, string, string> verdict = (header, job, claude) =>
                {
                    var m = new MenuItem { Header = header };
                    var with = new MenuItem { Header = "With Claude: " + claude };
                    with.Click += delegate { Verdict(p, job, true); };
                    var direct = new MenuItem { Header = "Directly: now, " + (job == "approve" ? "no note" : "no summary") };
                    direct.Click += delegate { Verdict(p, job, false); };
                    m.Items.Add(with);
                    m.Items.Add(direct);
                    menu.Items.Add(m);
                };
                if (!p.MyApproved) verdict("Approve", "approve", "checks your comments were addressed, writes a note, waits for your go");
                verdict("Request changes", "changes", "sums up your open comments, waits for your go");
            }
            else item("Approve or request changes…", () => VerdictDialog(p));
        }
        bool report = review != null && IsReport(p, review);
        if (review != null) item(report ? "See agent report" : "See Claude on the pipeline", () => ShowReview(p, review));
        if (!closed && !report) item("Ask Claude to review", () => AskReview(p, "review", "Ask Claude to review"));
        if (!closed && p.CanChange) item(FixName(p), () => FixComments(p));
        // Whenever it has conflicts, even with another Claude session on it: the new one is followed instead.
        if (!closed && p.CanChange && p.Conflicts) item("Ask Claude to resolve conflicts", () => AskReview(p, "conflicts", "Ask Claude to resolve conflicts"));
        if (!inViewer) item("Copy link", () => CopyLink(p)); // a button there
        if (!inViewer && !closed && Lockable(p)) item(p.TakenOver ? "Lock changes" : "Unlock changes…", () => SetLock(p, !p.TakenOver)); // a button there too
        if (!inViewer) item(hidden ? "Unhide" : "Hide PR", () => Mark(settings.Hidden, p, !hidden));
        bool muted = settings.Muted.Contains(p.Key);
        // Drafts and hidden ones are muted by design.
        if (!closed && p.Group() == "unassigned" && !p.Draft && !hidden) item(muted ? "Unmute notifications" : "Mute notifications", () => Mark(settings.Muted, p, !muted));
        menu.Opened += delegate { menuOpen = true; Touch(p); };
        menu.Closed += delegate { menuOpen = false; };
        return menu;
    }

    // Someone else's: locked, or unlocked for this one. With ChangeOthers there is nothing to unlock.
    public bool Lockable(Pr p) { return !p.IsAuthor && !settings.ChangeOthers; }

    public void SetLock(Pr p, bool unlock)
    {
        string who = p.AuthorName ?? p.Author ?? "its author";
        if (unlock && Dialog.Ask(Front, "Unlock " + who + "'s pull request?", "You did not write " + p.Repo + " " + p.Ref() + ": keeping it up to date is up to " + who + ".\n\n"
            + "Unlock it only to take the work over: " + who + " left, or is away and it cannot wait. You can then sync it, mark it as a draft or ready, and ask Claude to fix it or resolve its conflicts. "
            + "What is pushed goes on their branch, " + p.Source + ".", "Unlock", "Cancel") != 0) return;
        Mark(settings.Unlocked, p, unlock);
        Say(p.Repo + " " + p.Ref() + (unlock ? " is unlocked: you can change it." : " is locked again."));
        Watch w = settings.Watches.FirstOrDefault(x => x.Url == p.Watch);
        if (unlock && !App.Demo && p.Kind == "bitbucket" && w != null && w.Mode != "claude") Poll(new List<Watch> { w }, null); // its conflicts were not read so far
    }

    // ---- PR viewer ----

    public Settings Settings { get { return settings; } }
    public Review ReviewOf(string key) { Review r; return state.Reviews.TryGetValue(key, out r) ? r : null; }
    public bool Quitting { get { return quitting; } }
    public List<Pr> Others(Pr p) { return state.Open.Where(o => o.Watch == p.Watch && o.Key != p.Key).ToList(); } // open too, in the same repository
    public bool Pushing(Pr p) { return pushing.Contains(p.Key); }
    int ToPush(Pr p) { Kept k; return viewed.Prs.TryGetValue(p.Key, out k) ? k.ToPush : 0; }
    public Link LinkOf(Pr p) { return new Link(p.Watch, settings.Hosts, App.Demo ? Demo.SiteOf(p) : null); }
    Window Front { get { return viewers.Values.FirstOrDefault(v => v.IsActive) ?? (Window)this; } } // where the user is: owns the dialogs

    // What just happened, at the bottom of the panel and of the viewers.
    void Say(string text)
    {
        footer.Text = text;
        foreach (Viewer v in viewers.Values) v.Say(text);
    }

    // In the demo, says so instead of doing it.
    bool OnlyDemo()
    {
        if (App.Demo) Say("This is sample data: nothing is sent.");
        return App.Demo;
    }

    public Kept KeptOf(Pr p)
    {
        Kept k;
        if (!viewed.Prs.TryGetValue(p.Key, out k)) viewed.Prs[p.Key] = k = new Kept { Opened = DateTime.UtcNow };
        return k;
    }

    public void SaveKept()
    {
        App.SaveViewer(viewed);
        int now = viewed.Prs.Values.Sum(k => k.ToPush);
        if (now == unsent) return;
        unsent = now;
        if (!showSettings && !menuOpen) Render(); // the rows tell what is not pushed
    }

    public void OpenViewer(Pr p)
    {
        Touch(p);
        Viewer v;
        if (viewers.TryGetValue(p.Key, out v))
        {
            if (v.WindowState == WindowState.Minimized) v.WindowState = WindowState.Normal;
            v.Activate();
            return;
        }
        viewers[p.Key] = v = new Viewer(this, p);
        v.Closed += delegate { viewers.Remove(p.Key); };
        if (App.Demo && ReviewOf(p.Key) != null) Demo.Fill(v, ReviewOf(p.Key).Status == "busy");
        v.Show();
        v.Start();
    }

    public void SetAutoPush(bool on)
    {
        settings.AutoPush = on;
        App.SaveSettings(settings);
        Render();
    }

    // Reads p's repository again now. Not through Claude: that costs, and takes minutes.
    public void PollFor(Pr p) { Poll(settings.Watches.Where(w => w.Url == p.Watch && w.Mode != "claude").ToList(), null); }

    // Sends what was written in the viewer, in order. What the site took is forgotten here at once; what it refused stays, with why.
    // auto: what failed before waits for the button. What the site may have already waits for the user to look. only: nothing but that one.
    // False: something was not sent.
    public async Task<bool> Push(Pr p, bool auto = false, Draft only = null)
    {
        if (!pushing.Add(p.Key)) return false;
        Kept k = KeptOf(p);
        Link link = LinkOf(p);
        var failed = new HashSet<Draft>();
        int sent = 0;
        bool together = true;
        try
        {
            Render();
            for (; ; ) // more may be written meanwhile
            {
                List<Draft> next = k.Drafts.Where(d => (only == null || d == only) && !d.Unfinished && !d.Unsure && !failed.Contains(d) && !(auto && d.Error != null)).ToList();
                if (next.Count == 0) break;
                List<Draft> now = !together || next[0].To == null ? new List<Draft>() : next.Where(d => d.Kind == "comment" && d.To != null && d.Sha == next[0].Sha).ToList();
                if (now.Count < 2) now = new List<Draft> { next[0] };
                var going = J.Parse<List<Draft>>(J.Write(now)); // new commits may move the lines of the others meanwhile
                foreach (Draft d in now) d.Sending = true;
                App.SaveViewer(viewed);
                try
                {
                    if (now.Count == 1) await Task.Run(() => link.Do(r => { r.Send(p, going[0]); return true; }));
                    else together = await Task.Run(() => link.Do(r => r.PostTogether(p, going)));
                    if (now.Count == 1 || together)
                    {
                        k.Drafts.RemoveAll(now.Contains);
                        sent += now.Count;
                    }
                    foreach (Draft d in now) d.Sending = false;
                }
                catch (Exception e)
                {
                    foreach (Draft d in now) d.Failed(e.Message, ApiException.MaybeDone(e));
                    failed.UnionWith(now);
                }
                App.SaveViewer(viewed);
            }
        }
        finally { pushing.Remove(p.Key); }
        unsent = viewed.Prs.Values.Sum(x => x.ToPush);
        Render();
        int unsure = k.Drafts.Count(d => d.Unsure && !failed.Contains(d));
        string news = (sent > 0 ? "Pushed " + sent + (sent == 1 ? " change" : " changes") + " to " + p.Repo + " " + p.Ref() + ". " : "") + (failed.Count > 0 ? failed.Count + " could not be pushed: " + failed.First().Error : unsure > 0 ? unsure + " may be on the site already: look there, then say so in the PR viewer." : "");
        if (news != "") Say(news);
        Viewer v;
        if (sent > 0 && viewers.TryGetValue(p.Key, out v)) v.Refresh();
        if (sent > 0) PollFor(p);
        return failed.Count + unsure == 0;
    }

    // A chain that copies the link; a check mark says it did.
    public Button LinkIcon(Pr p, Action used = null)
    {
        Button link = null;
        link = IconButton("", "Copy link", delegate
        {
            if (used != null) used();
            if (!CopyLink(p)) return;
            link.Content = "";
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            back.Tick += delegate { back.Stop(); link.Content = ""; };
            back.Start();
        });
        return link;
    }

    static bool CopyLink(Pr p)
    {
        try { Clipboard.SetText(p.Url); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; } // another app holds the clipboard
    }

    // Authors' pictures by URL, each downloaded once; null: it did not load, the name stands in.
    static readonly Dictionary<string, BitmapImage> avatars = new Dictionary<string, BitmapImage>();

    // The author's picture, or their name; on the user's own pull requests, its reviewers instead: they know who wrote it.
    UIElement Author(Pr p)
    {
        if (!p.IsAuthor)
        {
            string name = p.AuthorName ?? p.Author ?? "?";
            return Face(name, p.Avatar, "By " + name, null);
        }
        return p.Reviewers.Count == 0 ? Ui.T("No reviewer yet", 11.5, Ui.Dim) : (UIElement)Faces(p);
    }

    // What a reviewer did (Pr.Did), in words, and its color.
    public static string Did(string what) { return what == "approve" ? "Approved" : what == "changes" ? "Changes requested" : what == "comment" ? "Commented" : "Not reviewed"; }
    public static Brush DidColor(string what) { return what == "approve" ? Ui.Green : what == "changes" ? Ui.Red : what == "comment" ? Ui.Yellow : null; }

    // Its reviewers, each ringed in the color of what they did.
    public Panel Faces(Pr p)
    {
        var faces = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (Person r in p.Reviewers)
        {
            string name = r.Name ?? r.Who;
            var face = Face(name, r.Avatar, name + ": " + Did(p.Did(r)).ToLowerInvariant(), DidColor(p.Did(r)));
            ((FrameworkElement)face).Margin = new Thickness(0, 0, 4, 0);
            faces.Children.Add(face);
        }
        return faces;
    }

    // A person's picture, or their name when they have none or it does not load. verdict: the ring's (and name's) color, or null.
    public UIElement Face(string name, string avatar, string tip, Brush verdict)
    {
        var box = new Border { ToolTip = tip, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
        BitmapImage image = null;
        Uri uri;
        // http(s) only: a file or UNC address from the server would make Windows open it, or send the user's credentials to it
        if (avatar != null && !avatars.TryGetValue(avatar, out image) && Uri.TryCreate(avatar, UriKind.Absolute, out uri)
            && (uri.Scheme == "https" || uri.Scheme == "http"))
        {
            image = new BitmapImage();
            image.BeginInit();
            image.UriSource = uri;
            image.DecodePixelWidth = 32;
            image.EndInit();
            avatars[avatar] = image;
            // Once per picture, never per row: the cached picture would keep every row ever drawn in memory.
            EventHandler<ExceptionEventArgs> failed = delegate
            {
                avatars[avatar] = null;
                Dispatcher.BeginInvoke(new Action(() => { if (!showSettings && !menuOpen) Render(); })); // else the next Render shows the name
            };
            image.DownloadFailed += failed;
            image.DecodeFailed += failed;
        }
        if (image == null)
        {
            box.Child = new TextBlock { Text = name, FontSize = 11.5, Foreground = verdict ?? Ui.Sub, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
            return box;
        }
        box.Child = new Ellipse { Width = 16, Height = 16, Fill = new ImageBrush(image), Stroke = verdict ?? Ui.Edge, StrokeThickness = verdict == null ? 1 : 1.5 };
        return box;
    }

    public static Border Branch(string name)
    {
        var pill = Ui.Pill(name ?? "?", Ui.Hex("#9DA7B3"), Ui.Hex("#1F2630"), Ui.Mono);
        var text = (TextBlock)pill.Child;
        pill.Child = null; // a child has one parent
        pill.Child = new BranchName(text);
        pill.ToolTip = name;
        return pill;
    }

    public static Panel Meta(string glyph, string text, Brush color, string tip)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = tip, Background = Brushes.Transparent };
        var g = Ui.Glyph(glyph, 10.5, color);
        g.Margin = new Thickness(0, 1, 4, 0);
        s.Children.Add(g);
        s.Children.Add(Ui.T(text, 11.5, color));
        return s;
    }

    // Author: green blinking (ready), green with a yellow core (approved, not ready), yellow (no review), red (changes).
    // Reviewer: white (your review is awaited), green (reviewed).
    static FrameworkElement StateIcon(string icon, Pr p)
    {
        var g = new Grid { Width = 14, Height = 14, ToolTip = Look.Explain(icon, p), Background = Brushes.Transparent };
        Brush fill = icon == "waiting" ? Ui.Yellow : icon == "changes" ? Ui.Red : icon == "pending" ? Ui.White : Ui.Green;
        var dot = new Ellipse { Fill = fill };
        g.Children.Add(dot);
        if (icon == "approved") g.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Ui.Yellow });
        if (icon == "ready")
        {
            dot.Effect = new DropShadowEffect { Color = Ui.Green.Color, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.2, TimeSpan.FromSeconds(0.7)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
        return g;
    }

    // The unresolved threads in a popover under the card, as on GitHub: a click anywhere else closes it, a click on one opens
    // the pull request at that comment. Polls do not redraw the list while it is open (menuOpen).
    void ShowThreads(Pr p, FrameworkElement card)
    {
        Touch(p, "comments");
        Popup popup = null;
        var rows = new StackPanel();
        foreach (Comment c in p.Threads)
        {
            var row = new Border { Padding = new Thickness(10, 7, 10, 8), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var body = new StackPanel();
            body.Children.Add(Ui.T(c.Who ?? "?", 11.5, Ui.Sub, true));
            // At most 3 lines, the last one ends in … when there is more.
            body.Children.Add(new TextBlock { Text = c.Text, FontSize = 12.5, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 3 * 17, Margin = new Thickness(0, 2, 0, 0) });
            row.Child = body;
            row.ToolTip = c.Url;
            row.MouseEnter += delegate { row.Background = Ui.CardHover; };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
            Comment at = c;
            row.MouseLeftButtonUp += delegate { popup.IsOpen = false; if (OpensViewer(p) != (Keyboard.Modifiers == ModifierKeys.Control)) OpenViewer(p); else OpenLink(at.Url, p); };
            rows.Children.Add(row);
        }
        popup = new Popup
        {
            PlacementTarget = card, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Width = card.ActualWidth,
            Child = new Border { Background = Ui.Card, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4),
                Margin = new Thickness(0, 2, 0, 0), Child = new ScrollViewer { Content = rows, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }
        };
        popup.Opened += delegate { menuOpen = true; };
        popup.Closed += delegate { menuOpen = false; };
        popup.IsOpen = true;
    }

    // A link from the site or from Claude: a web address only (a file or program address would run it), else the pull request.
    public void OpenLink(string url, Pr p)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http")) { OpenPr(p); return; }
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception e) { Say("Could not open " + uri.AbsoluteUri + ": " + e.Message); }
    }

    // Repositories (Watch.Url) the browser's account cannot see, until the next start: a click goes to the PR viewer.
    readonly HashSet<string> unseen = new HashSet<string>();

    // What a click does. A repository only Claude reads has no viewer.
    bool OpensViewer(Pr p)
    {
        return (settings.ClickOpens == "viewer" || unseen.Contains(p.Watch)) && HasViewer(p);
    }
    bool HasViewer(Pr p) { return !settings.Watches.Any(w => w.Url == p.Watch && w.Mode == "claude"); }

    // other: not where a click goes, the other one.
    void Open(Pr p, bool other = false)
    {
        if (OpensViewer(p) != other) OpenViewer(p); else OpenPr(p);
    }

    public void OpenPr(Pr p)
    {
        if (OnlyDemo()) return;
        Touch(p);
        Task.Run(() => Browser.Open(p)).ContinueWith(t =>
        {
            if (t.IsFaulted) { Say("Could not open " + p.Url + ": " + t.Exception.InnerException.Message); return; }
            if (t.Result) { if (unseen.Remove(p.Watch)) Render(); return; }
            if (!HasViewer(p)) return;
            unseen.Add(p.Watch);
            Render();
            OpenViewer(p);
            Viewer v = viewers[p.Key];
            v.Topmost = true; // over the browser, which Windows keeps in front
            v.Topmost = false;
            Say("Your browser gets \"not found\" for " + p.Repo + ": it may be signed in to another account. Opened here instead.");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void Merge(Pr p)
    {
        if (OnlyDemo()) return;
        var dependents = state.Open.Where(o => o.Watch == p.Watch && o.Target == p.Source && o.Key != p.Key && o.State == "open").ToList();
        string text = "Merge “" + p.Title + "” (" + p.Repo + " " + p.Ref() + ") into " + p.Target + "?\n\nBranch " + p.Source
            + (p.SameRepo ? " is deleted after the merge." : " lives in a fork and is kept.")
            + (dependents.Count == 0 ? "" : "\n" + string.Join(", ", dependents.Select(d => d.Ref())) + (dependents.Count == 1 ? " targets" : " target")
                + " that branch and will target " + p.Target + ".");
        Watch w = settings.Watches.FirstOrDefault(x => x.Url == p.Watch);
        string board = w == null ? null : w.Board;
        if (board != null) text += "\n\nThen Claude moves its ticket on the board.";
        if (Dialog.Ask(Front, "Merge to target branch", text, "Merge", "Cancel") != 0) return;
        Say("Merging " + p.Repo + " " + p.Ref() + "…");
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        Task.Run(() => Merger.Run(hosts, w, p, dependents)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, "Merge failed", p.Repo + " " + p.Ref() + " was not merged: " + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            Say(t.Result);
            if (settings.CloseReports) CloseFinished(p); // now: the ticket's session below takes its place
            if (t.Result.StartsWith("Merged, but")) Dialog.Ask(Front, "Merged", t.Result, "OK");
            if (w != null) Poll(new List<Watch> { w }, null);
            if (board != null) AskReview(p, "merged", "Move the ticket");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Assign(Pr p)
    {
        if (OnlyDemo()) return;
        Say("Adding you as a reviewer of " + p.Repo + " " + p.Ref() + "…");
        Watch w = settings.Watches.FirstOrDefault(x => x.Url == p.Watch);
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        Task.Run(() => Merger.Assign(hosts, w, p)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, "Assign to me", "You were not added as a reviewer of " + p.Repo + " " + p.Ref() + ": " + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            Say(t.Result);
            if (w != null) Poll(new List<Watch> { w }, null); // it moves to Assigned
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void MarkDraft(Pr p, bool on)
    {
        if (OnlyDemo()) return;
        Say("Marking " + p.Repo + " " + p.Ref() + (on ? " as a draft…" : " ready for review…"));
        Watch w = settings.Watches.FirstOrDefault(x => x.Url == p.Watch);
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        Task.Run(() => Merger.SetDraft(hosts, w, p, on)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, on ? "Mark as draft" : "Mark ready for review", p.Repo + " " + p.Ref() + (on ? " is not a draft: " : " is still a draft: ") + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            Say(t.Result);
            if (w != null) Poll(new List<Watch> { w }, null); // it moves in or out of Drafts
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Merges each one's target branch into it. They are read again first: counts and conflicts may be minutes old. Several are listed for
    // the user's go. asked: as on screen.
    public void Sync(List<Pr> asked)
    {
        if (OnlyDemo()) return;
        if (syncing) { Say("A sync is already running."); return; }
        syncing = true;
        var keys = new HashSet<string>(asked.Select(p => p.Key));
        var watches = settings.Watches.Where(w => asked.Any(p => p.Watch == w.Url)).ToList();
        Poll(watches.Where(w => w.Mode != "claude").ToList(), () => // Claude's reads cost, and take minutes
        {
            List<Pr> prs = state.Open.Where(p => keys.Contains(p.Key) && p.CanChange).ToList(), plan = Syncer.Plan(prs), clash = prs.Where(p => p.Conflicts).ToList();
            string skipped = clash.Count == 0 ? "" : "Skipped, conflicts to resolve first: " + string.Join(", ", clash.Select(p => p.Repo + " " + p.Ref())) + ".";
            if (plan.Count == 0)
            {
                syncing = false;
                Say(skipped.Length > 0 ? skipped : "Nothing to sync: up to date with the target branch.");
                return;
            }
            if (asked.Count > 1 && !ConfirmSync(plan, skipped)) { syncing = false; return; }
            Say("Syncing " + Names(plan) + "…");
            var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
            Task.Run(() => Syncer.Run(hosts, watches, plan)).ContinueWith(t =>
            {
                syncing = false;
                if (t.IsFaulted)
                {
                    Dialog.Ask(Front, "Sync to target branch", "The sync stopped: " + t.Exception.InnerException.Message, "OK");
                    UpdateFooter();
                    return;
                }
                Synced s = t.Result;
                Say(s.Done.Count > 0 ? "Synced " + Names(s.Done) + "." : "Already up to date.");
                if (s.Claude.Count > 0) AskSync(s.Claude);
                if (s.Done.Count > 0) Poll(watches.Where(w => s.Done.Any(p => p.Watch == w.Url)).ToList(), null);
                if (s.Problems.Count > 0) Dialog.Ask(Front, "Sync to target branch", "Not synced:\n" + string.Join("\n", s.Problems), "OK");
            }, TaskScheduler.FromCurrentSynchronizationContext());
        });
    }

    static string Names(List<Pr> prs) { return prs.Count == 1 ? prs[0].Repo + " " + prs[0].Ref() : prs.Count + " pull requests"; }

    bool ConfirmSync(List<Pr> plan, string skipped)
    {
        var rows = new StackPanel();
        foreach (Pr p in plan)
        {
            var row = Ui.Para(p.Repo + " " + p.Ref() + "  " + p.Title, null, 12.5);
            row.Inlines.Add(new LineBreak());
            row.Inlines.Add(new Run(p.Target + " → " + p.Source + (p.Behind > 0 ? ", " + Look.Behind(p) + " behind" : "")) { Foreground = Ui.Sub });
            rows.Children.Add(row);
        }
        var content = new StackPanel();
        content.Children.Add(Ui.Para("Merges the target branch into each of these branches and pushes them, in this order. Through the API where the site has a "
            + "call for it (GitHub); one Claude session does all the others."));
        content.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0) });
        if (skipped.Length > 0) content.Children.Add(Ui.Para(skipped, Ui.Yellow));
        var d = new Dialog(Front, "Sync " + Names(plan) + "?", content, "Sync", "Cancel");
        d.ShowDialog();
        return d.Choice == 0;
    }

    // One Claude session for all of them, followed from each row. A row whose own session is still open keeps it, unless it is the only one.
    void AskSync(List<Pr> prs)
    {
        Say("Starting Claude to sync " + Names(prs) + "…");
        string effort = settings.ReviewEffort;
        bool inLauncher = settings.ReviewInLauncher;
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        Task.Run(() => Reviewer.StartSync(prs, effort, inLauncher, hosts)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, "Sync to target branch", "Claude could not be started: " + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            foreach (Pr p in prs) if (prs.Count == 1 || !state.Reviews.ContainsKey(p.Key)) state.Reviews[p.Key] = t.Result;
            App.SaveState(state);
            reviewTimer.Start();
            Render();
            Say("Claude is syncing " + Names(prs) + " " + t.Result.Where + ", with " + effort + " effort.");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Approve or request changes, in a dialog that names the pull request: no single misclick in the menu does either.
    public void VerdictDialog(Pr p)
    {
        var content = new StackPanel();
        content.Children.Add(Ui.Para("“" + p.Title + "” (" + p.Repo + " " + p.Ref() + ")"));
        if (ToPush(p) > 0) content.Children.Add(Ui.Para("What you wrote in the PR viewer (" + ToPush(p) + " not pushed yet) is pushed first.", Ui.Yellow));
        var claude = new CheckBox { Style = (Style)FindResource("Toggle"), Margin = new Thickness(0, 8, 0, 0),
            Content = Label("With Claude", "A Claude session reads your comments and writes the review's text (to approve, it checks your comments "
                + "were addressed first), then submits it once you agree. Without: done now, with no text.") };
        content.Children.Add(claude);
        Review report = Reviewer.Closable(state, p.Key);
        var close = new CheckBox { Style = (Style)FindResource("Toggle"), Margin = new Thickness(0, 8, 0, 0), IsEnabled = report != null && report.Status == "idle",
            Content = Label("Close the report", "Once approved or requested (with Claude: once its new session starts), ends the finished Claude session of "
                + "this pull request and closes its tab. Greyed when it has no finished report.") };
        content.Children.Add(close);
        var d = new Dialog(Front, "Approve or request changes", content, "Approve", "Request changes", "Cancel");
        if (p.MyApproved)
        {
            d.Buttons[0].IsEnabled = false;
            d.Buttons[0].ToolTip = "You already approved it.";
        }
        d.ShowDialog();
        if (d.Choice == 0 || d.Choice == 1) Verdict(p, d.Choice == 0 ? "approve" : "changes", claude.IsChecked == true, close.IsChecked == true);
    }

    // job: approve or changes. With Claude: a session that writes the text and waits for the user's go. Directly: through the API (Claude
    // when it may not), then a session that moves the ticket when the repository has a board. closeReport: once it worked, close the
    // finished report.
    async void Verdict(Pr p, string job, bool claude, bool closeReport = false)
    {
        bool approve = job == "approve";
        if (Pushing(p)) { Say("Your comments are being pushed: try again in a moment."); return; }
        if (ToPush(p) > 0 && !await Push(p)) // the review comes with its comments
        {
            Dialog.Ask(Front, approve ? "Approve" : "Request changes", "Some of your comments could not be pushed, so " + p.Repo + " " + p.Ref()
                + (approve ? " was not approved." : " was left as it is.") + " They are in the PR viewer, each with the reason.", "OK");
            return;
        }
        if (!OnlyDemo()) Submit(p, job, claude, closeReport);
    }

    void Submit(Pr p, string job, bool claude, bool closeReport)
    {
        bool approve = job == "approve";
        if (claude)
        {
            AskReview(p, job, approve ? "Approve with Claude" : "Request changes with Claude", closeReport);
            return;
        }
        Watch w = settings.Watches.FirstOrDefault(x => x.Url == p.Watch);
        string board = w == null ? null : w.Board;
        Say((approve ? "Approving " : "Requesting changes on ") + p.Repo + " " + p.Ref() + "…");
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        Task.Run(() => approve ? Merger.Approve(hosts, w, p) : Merger.RequestChanges(hosts, w, p)).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, approve ? "Approve" : "Request changes", (approve ? p.Repo + " " + p.Ref() + " was not approved: "
                    : "Changes were not requested on " + p.Repo + " " + p.Ref() + ": ") + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            if (closeReport) CloseFinished(p);
            Say(t.Result);
            if (w != null) Poll(new List<Watch> { w }, null);
            if (board != null) AskReview(p, approve ? "approved" : "requested", "Move the ticket");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // job: as Review.Job. title: the menu item, for errors. closeReport: close the finished report this session replaces.
    // Not a session that only looks into a pipeline: a review can still be asked for then.
    public bool IsReport(Pr p, Review v) { return v.Job != "pipeline" || KeptOf(p).Reports.Any(r => r.Session == v.Session && r.Job != "pipeline"); }

    // Claude finds out why a step of its pipeline failed. It gets what the step wrote, read here with PR Watch's login.
    public async void FixStep(Pr p, CiStep s)
    {
        if (OnlyDemo()) return;
        Say("Reading the log of " + s.Name + "…");
        Link link = LinkOf(p);
        var trusted = new Dictionary<string, string>(settings.Certificates);
        s.File = s.NoLog = null;
        try { s.File = await Task.Run(() => StepLog.Save(StepLog.Of(s, link.Do(r => r.Log(s, trusted))))); }
        catch (Exception e) { s.NoLog = e.Message; } // Claude is told
        AskReview(p, "pipeline", "Ask Claude about a step", false, s);
    }

    // The user is shown a certificate Windows does not trust, and may trust that one, on that host, for the logs of its Jenkins.
    public bool Trust(UntrustedException e)
    {
        if (Dialog.Ask(Front, "Trust " + e.Host + "?", "Windows does not trust this server's certificate: it may be your company's own, or someone in between. Compare it with what your browser shows, or ask who runs the server.\n\n"
            + e.About + "\n\nPR Watch would accept this very certificate, on this server only, to read logs. It sends no login there.", "Trust it", "Cancel") != 0) return false;
        settings.Certificates[e.Host] = e.Print;
        App.SaveSettings(settings);
        return true;
    }

    public string FixName(Pr p) { return (ToPush(p) > 0 ? "Push, then ask" : "Ask") + " Claude to fix the comments"; }

    // Claude reads the comments on the site: what still waits here goes there first.
    public async void FixComments(Pr p)
    {
        if (OnlyDemo()) return;
        if (Pushing(p)) { Say("Your changes are still being pushed: ask again in a moment."); return; }
        if (ToPush(p) > 0 && !await Push(p)) return; // it said why
        AskReview(p, "fix", "Ask Claude to fix the comments");
    }

    readonly HashSet<string> starting = new HashSet<string>(); // per Pr.Key

    public void AskReview(Pr p, string job, string title, bool closeReport = false, CiStep step = null, List<Finding> points = null, Action started = null)
    {
        if (!p.CanChange && (job == "conflicts" || (job == "fix" && points == null) || (points != null && points.Any(f => f.Choice.Do == "fix")))) { Say(p.Repo + " " + p.Ref() + " is locked: changing it is up to its author."); return; }
        if (OnlyDemo()) { if (started != null) started(); return; }
        if (!starting.Add(p.Key)) return; // a second click
        Say("Starting Claude on " + p.Repo + " " + p.Ref() + "…");
        string effort = settings.ReviewEffort, notes = settings.ReviewNotes;
        bool inLauncher = settings.ReviewInLauncher, answer = settings.AnswerUnfixed;
        string board = settings.Watches.Where(w => w.Url == p.Watch).Select(w => w.Board).FirstOrDefault();
        var hosts = new Dictionary<string, HostAuth>(settings.Hosts);
        // What to fix is for the Claude that already knows the pull request, when there is one: the session of its last review, else of another job.
        List<string> known = job != "fix" && job != "pipeline" && points == null ? new List<string>()
            : new[] { ReviewOf(p.Key) }.Concat(KeptOf(p).Reports).Where(r => r != null && !Reviewer.Moves(r.Job) && r.Job != "sync").OrderBy(r => r.Job == null || r.Job == "review" ? 0 : 1).Select(r => r.Session).Distinct().ToList();
        Task.Run(() => Reviewer.Start(p, job, effort, notes, answer, inLauncher, board, hosts, known, step, points)).ContinueWith(t =>
        {
            starting.Remove(p.Key);
            if (t.IsFaulted)
            {
                Dialog.Ask(Front, title, "Claude could not be started: " + t.Exception.InnerException.Message, "OK");
                UpdateFooter();
                return;
            }
            if (closeReport) CloseFinished(p);
            if (started != null) started();
            state.Reviews[p.Key] = t.Result;
            App.SaveState(state);
            if (!Reviewer.Moves(job) && !KeptOf(p).Reports.Any(r => r.Session == t.Result.Session)) // its report stays readable in the viewer once the session is closed
            {
                KeptOf(p).Reports.Insert(0, t.Result);
                App.SaveViewer(viewed);
            }
            reviewTimer.Start();
            Say("Claude is " + Doing(job) + " " + p.Repo + " " + p.Ref() + " " + t.Result.Where + ", with " + effort + " effort.");
            Render();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // What a Claude session does to a pull request, before its name: "Claude is reviewing web #7".
    static string Doing(string job)
    {
        return job == "fix" ? "working on" : job == "pipeline" ? "looking into the pipeline of" : job == "conflicts" ? "resolving the conflicts of" : job == "changes" ? "requesting changes on"
            : job == "approve" ? "approving" : job == "sync" ? "syncing" : Reviewer.Moves(job) ? "moving the ticket of" : "reviewing";
    }

    public void ShowReview(Pr p, Review v)
    {
        if (OnlyDemo()) return;
        Touch(p, "report");
        Task.Run(() => Reviewer.Show(v)).ContinueWith(t =>
        {
            if (t.IsFaulted || !t.Result) Say("Could not bring Claude's window for " + p.Repo + " " + p.Ref() + " forward.");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void CloseReview(Pr p, Review v)
    {
        if (OnlyDemo()) return;
        if (!Reviewer.Close(v))
        {
            Say("Could not close Claude's report on " + p.Repo + " " + p.Ref() + (v.Status == "busy" || v.Status == "waiting" ? ": it is working again." : "."));
            return;
        }
        foreach (string key in state.Reviews.Where(e => e.Value.Session == v.Session).Select(e => e.Key).ToList()) state.Reviews.Remove(key); // a sync has several
        App.SaveState(state);
        if (state.Reviews.Count == 0) reviewTimer.Stop();
        Render();
    }

    // Closes a pull request's report if it is finished: one that works or waits for the user stays.
    void CloseFinished(Pr p)
    {
        Review v = Reviewer.Closable(state, p.Key);
        if (v == null) return;
        Reviewer.Update(v);
        if (v.Status == "idle") CloseReview(p, v);
    }

    // Follows the Claude sessions reviewing PRs: their icon changes when one finishes, and goes when its window closes.
    void CheckReviews()
    {
        bool changed = false;
        foreach (Review v in state.Reviews.Values.Distinct().ToList()) // once each: a sync's is shared by its pull requests
        {
            string before = v.Status;
            bool worked = v.Worked;
            Reviewer.Update(v);
            if (Reviewer.Over(v))
            {
                foreach (string key in state.Reviews.Where(e => e.Value == v).Select(e => e.Key).ToList()) state.Reviews.Remove(key);
                changed = true;
            }
            else if ((v.Status ?? before) != before || v.Worked != worked) changed = true;
        }
        if (!changed) return;
        App.SaveState(state);
        if (state.Reviews.Count == 0) reviewTimer.Stop();
        if (!showSettings && !menuOpen) Render();
    }

    // Spins while Claude works on its review (yellow when it waits for you), a check mark once done. Click: its window. Right-click on
    // the check mark: close it; before that, the row's own menu.
    Button AgentIcon(Pr p, Review v)
    {
        bool done = v.Worked && v.Status == "idle";
        var b = IconButton("", done ? "Claude is done: click to see its report, right-click to close it"
            : v.Status == "waiting" ? "Claude waits for you (a permission or a question): click to see it"
            : "Claude is " + Doing(v.Job) + " this pull request: click to see it",
            () => ShowReview(p, v));
        var glyph = Ui.Glyph(done ? "" : "", 13, done ? Ui.Green : v.Status == "waiting" ? Ui.Yellow : Ui.Accent);
        if (!done)
        {
            var spin = new RotateTransform();
            glyph.RenderTransformOrigin = new Point(0.5, 0.5);
            glyph.RenderTransform = spin;
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            var close = new MenuItem { Header = "Close report" };
            close.Click += delegate { CloseReview(p, v); };
            var menu = new ContextMenu();
            menu.Items.Add(close);
            menu.Opened += delegate { menuOpen = true; Touch(p, "report"); };
            menu.Closed += delegate { menuOpen = false; };
            b.ContextMenu = menu;
        }
        b.Content = glyph;
        return b;
    }

    void CheckForUpdate(bool manual)
    {
        if (OnlyDemo()) return;
        if (updating) return;
        updating = true;
        state.LastUpdateCheck = DateTime.UtcNow;
        if (manual) Say("Checking for update…");
        Task.Run(() =>
        {
            string note;
            Updater.Found found = Updater.Check(out note);
            if (found != null) Updater.Install(found);
            return found != null ? null : note ?? "PR Watch " + BuildInfo.Version + " is up to date.";
        }).ContinueWith(t =>
        {
            updating = false;
            if (t.IsFaulted) { if (manual) Dialog.Ask(Front, "Check for update", "Update failed: " + t.Exception.InnerException.Message, "OK"); return; }
            if (t.Result == null) { Restart(); return; } // updated: the new copy takes over
            if (manual) Say(t.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---- Settings ----

    void BuildSettings()
    {
        Head("REPOSITORIES", "GitHub, GitLab (gitlab.com or your own) or Bitbucket Cloud. PR Watch reads them through their API with the login git "
            + "already uses, else your gh / glab sign-in, else a token you give; when none works, Claude can read them instead.\n\n"
            + "They are grouped by organisation, the owner, group or workspace in their address. With two or more, tabs above the pull "
            + "requests show one or all; every repository is still checked and pops up, whichever is shown.");
        foreach (var org in settings.Watches.GroupBy(w => Repo.Parse(w.Url).Org, StringComparer.OrdinalIgnoreCase))
        {
            if (orgs.Count > 1)
            {
                var caption = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 0, 6) };
                Border dot = Dot(OrgColor(org.Key));
                dot.Margin = new Thickness(0, 0, 7, 0);
                caption.Children.Add(dot);
                caption.Children.Add(Ui.T(org.Key, 12, Ui.Sub, true));
                list.Children.Add(caption);
            }
            foreach (Watch w in org) list.Children.Add(WatchRow(w));
        }
        var add = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        add.ColumnDefinitions.Add(new ColumnDefinition());
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // A poll ending re-renders this page: what is being typed survives it.
        string typed = addBox == null ? "" : addBox.Text;
        bool typing = addBox != null && addBox.IsKeyboardFocused;
        addBox = new TextBox();
        var hint = Ui.T("https://github.com/owner/repo", 13, Ui.Dim);
        hint.Margin = new Thickness(10, 0, 0, 0);
        hint.IsHitTestVisible = false;
        addBox.TextChanged += delegate { hint.Visibility = addBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
        addBox.Text = typed;
        addBox.CaretIndex = typed.Length;
        if (typing) Dispatcher.BeginInvoke(new Action(() => addBox.Focus()), DispatcherPriority.Input);
        var error = Ui.Para("", Ui.Red, 12);
        error.Visibility = Visibility.Collapsed;
        Action submit = () =>
        {
            string problem = AddWatch(addBox.Text);
            error.Text = problem ?? "";
            error.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        };
        addBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) submit(); };
        var box = new Grid();
        box.Children.Add(addBox);
        box.Children.Add(hint);
        add.Children.Add(box);
        var addButton = new Button { Content = "Add", Style = (Style)FindResource("Primary"), Margin = new Thickness(8, 0, 0, 0) };
        addButton.Click += delegate { submit(); };
        Grid.SetColumn(addButton, 1);
        add.Children.Add(addButton);
        list.Children.Add(add);
        error.Margin = new Thickness(2, 6, 0, 0);
        list.Children.Add(error);

        StackPanel popups = Section("POPUPS");
        popups.Children.Add(Toggle("Windows popups", settings.Popups, v => { settings.Popups = v; Render(); }, tip: "At most one per pull request every 30 minutes."));
        popups.Children.Add(Toggle("Waiting on me, quiet for 30 minutes", settings.NotifyStale, v => settings.NotifyStale = v, settings.Popups, 1,
            "Yours when it is your turn, one you review while your review is awaited."));
        popups.Children.Add(Toggle("Activity on my pull requests", settings.NotifyReviews, v => settings.NotifyReviews = v, settings.Popups, 1,
            "Someone commented, approved or requested changes."));
        popups.Children.Add(Toggle("Replies to my reviews", settings.NotifyReplies, v => settings.NotifyReplies = v, settings.Popups, 1));
        popups.Children.Add(Toggle("Others' pull requests nobody reviews", settings.NotifyUnassigned, v => settings.NotifyUnassigned = v, settings.Popups, 1,
            "After 1 hour, 4 hours and 1 day without a reviewer, then once a day on weekdays, at a random time between 9:00 and 17:00 "
            + "(never the same hour two days in a row). Not for muted ones."));

        StackPanel checks = Section("CHECKS");
        Grid.SetIsSharedSizeScope(checks, true); // the minute boxes line up
        checks.Children.Add(Toggle("Check automatically", settings.Polling, v => { settings.Polling = v; Render(); }));
        checks.Children.Add(Minutes("Through the API, every", settings.ApiMinutes, v => settings.ApiMinutes = v));
        checks.Children.Add(Minutes("Through Claude, every", settings.ClaudeMinutes, v => settings.ClaudeMinutes = v,
            "Claude checks cost tokens, so they only run while you use this PC."));

        StackPanel reviews = Section("REVIEWS", "Right-click a pull request to have Claude review it, fix its comments, resolve its conflicts, approve it "
            + "or request changes. Claude posts, pushes and submits nothing until you agree, unless you let it answer comments below. With a board (a repository's Board… button), it also "
            + "moves the ticket.");
        reviews.Children.Add(Choice("Approve and request changes", new[] { "dialog", "Dialog", "menu", "Menu" }, settings.ReviewActions,
            v => settings.ReviewActions = v, "Dialog: one menu item asks which, naming the pull request, so no single misclick does either. "
            + "Menu: Approve and Request changes are submenus, each with Claude or directly."));
        reviews.Children.Add(Choice("Claude's effort", Reviewer.Efforts.SelectMany(e => new[] { e, e }).ToArray(), settings.ReviewEffort,
            v => settings.ReviewEffort = v, "For these sessions only: your other Claude sessions keep their own effort."));
        var notesLabel = Label("What Claude should focus on", "Added to every review request.");
        notesLabel.Margin = new Thickness(2, 8, 2, 6);
        reviews.Children.Add(notesLabel);
        // A poll ending re-renders this page: what is being typed survives it.
        bool notesTyping = notesBox != null && notesBox.IsKeyboardFocused;
        int caret = notesBox == null ? 0 : notesBox.CaretIndex;
        notesBox = new TextBox { Text = settings.ReviewNotes ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        var notesHint = Ui.T("e.g. thread safety first; we target C++17; flag public API changes", 12.5, Ui.Dim);
        notesHint.Margin = new Thickness(10, 6, 0, 0);
        notesHint.VerticalAlignment = VerticalAlignment.Top;
        notesHint.IsHitTestVisible = false;
        notesHint.Visibility = notesBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        notesBox.TextChanged += delegate
        {
            settings.ReviewNotes = notesBox.Text;
            App.SaveSettings(settings);
            notesHint.Visibility = notesBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        if (notesTyping)
        {
            notesBox.CaretIndex = Math.Min(caret, notesBox.Text.Length);
            Dispatcher.BeginInvoke(new Action(() => notesBox.Focus()), DispatcherPriority.Input);
        }
        var notes = new Grid { Margin = new Thickness(2, 0, 2, 4) };
        notes.Children.Add(notesBox);
        notes.Children.Add(notesHint);
        reviews.Children.Add(notes);
        reviews.Children.Add(Toggle("Answer the comments Claude does not fix", settings.AnswerUnfixed, v => settings.AnswerUnfixed = v, tip:
            "Added to \"Ask Claude to fix the comments\": on each open thread it did not fix, it posts a short answer written the way you write, as you, "
            + "without asking first. It still commits and pushes nothing until you agree."));
        reviews.Children.Add(Toggle("Let me change others' pull requests", settings.ChangeOthers, v => { settings.ChangeOthers = v; Render(); }, tip:
            "For who picks up the work of others. On: sync, draft, and asking Claude to fix or resolve conflicts are offered on every pull request, as on yours. "
            + "Off: only on yours, and on those you unlock one by one (the lock in the PR viewer, or right-click > Unlock changes)."));
        reviews.Children.Add(Toggle("Open in Claude Launcher", settings.ReviewInLauncher, v => settings.ReviewInLauncher = v, tip:
            "When Claude Launcher runs and one of its projects is a clone of the repository, the session opens as a tab of that project's window "
            + "and Claude reads the change in that clone. Otherwise it opens in a window of its own, still in that clone when one is known."));
        reviews.Children.Add(Toggle("Close the report when its pull request closes", settings.CloseReports, v => settings.CloseReports = v, tip:
            "Once a pull request is merged or declined, its finished Claude session is ended and its tab closed. One that still works or waits "
            + "for you stays open."));

        StackPanel viewer = Section("PR VIEWER", "A pull request's changes, its comments and Claude's report in one window.");
        viewer.Children.Add(Choice("A click on a pull request opens", new[] { "site", "Its site", "viewer", "PR viewer" }, settings.ClickOpens,
            v => settings.ClickOpens = v, "Ctrl+click opens the other one, and so does the right-click menu. When the browser says \"not found\" (signed in to an account "
            + "that cannot see the repository), the PR viewer opens instead."));
        viewer.Children.Add(Minutes("Look for news every", settings.ViewerMinutes, v => { settings.ViewerMinutes = v; foreach (Viewer open in viewers.Values) open.Status(); },
            "New commits, comments and the rest, while a viewer is open. Its refresh button and F5 look at once."));
        viewer.Children.Add(Toggle("Push my changes automatically", settings.AutoPush, v => { settings.AutoPush = v; Render(); }, tip: "On: each comment, reply, resolution and draft change goes "
            + "to the site as you make it. Off: they stay on this PC until you click Push in the viewer. Approving or requesting changes pushes them first, either way."));

        StackPanel general = Section("GENERAL");
        general.Children.Add(Toggle("Always on top", settings.Topmost, v => { settings.Topmost = v; Topmost = v; }));
        general.Children.Add(Toggle("Start when I sign in to Windows", App.StartWithWindows, v => App.StartWithWindows = v));
        var update = new Grid { Margin = new Thickness(2, 8, 2, 4) };
        update.ColumnDefinitions.Add(new ColumnDefinition());
        update.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        update.Children.Add(Label("Version " + BuildInfo.Version + (Updater.IsDev ? " (dev build " + BuildInfo.Built + ")" : ""), "Updates install by themselves."));
        var check = new Button { Content = "Check for update" };
        check.Click += delegate { CheckForUpdate(true); };
        Grid.SetColumn(check, 1);
        update.Children.Add(check);
        general.Children.Add(update);
        var folder = new Button { Style = (Style)FindResource("Link"), Content = "Open the data folder", ToolTip = "settings.json, state.json and viewer.json",
            Margin = new Thickness(2, 6, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
        folder.Click += delegate { Directory.CreateDirectory(App.Home); Process.Start(App.Home); };
        general.Children.Add(folder);
    }

    // A section's caption, with an (i) when it has more to say.
    void Head(string caption, string tip = null)
    {
        var c = Ui.Caption(caption);
        c.Margin = new Thickness(0);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 22, 0, 8) };
        head.Children.Add(c);
        if (tip != null) head.Children.Add(Ui.Info(tip));
        list.Children.Add(head);
    }

    // A section: its caption, then a card that holds its settings.
    StackPanel Section(string caption, string tip = null)
    {
        Head(caption, tip);
        var body = new StackPanel();
        list.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6, 12, 6), Child = body });
        return body;
    }

    // A setting's text, its (i) after it; the whole line shows the tip too.
    static TextBlock Label(string text, string tip, Brush color = null)
    {
        var t = new TextBlock { FontSize = 13, Foreground = color ?? Ui.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        t.Inlines.Add(new Run(text));
        if (tip != null)
        {
            t.Inlines.Add(new InlineUIContainer(Ui.Info(tip)) { BaselineAlignment = BaselineAlignment.Center });
            t.ToolTip = Ui.Tip(tip);
        }
        return t;
    }

    // Buttons that pick one value. options: value, then its label, for each.
    UIElement Choice(string label, string[] options, string current, Action<string> set, string tip = null)
    {
        var row = new WrapPanel { Margin = new Thickness(2, 6, 2, 6) };
        var text = Label(label, tip);
        text.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(text);
        for (int i = 0; i < options.Length; i += 2)
        {
            string chosen = options[i];
            var b = new Button { Content = options[i + 1], Margin = new Thickness(0, 2, 4, 2), Padding = new Thickness(10, 3, 10, 3) };
            if (chosen == current) b.Style = (Style)FindResource("Primary");
            b.Click += delegate { set(chosen); App.SaveSettings(settings); Render(); };
            row.Children.Add(b);
        }
        return row;
    }

    UIElement Toggle(string label, bool value, Action<bool> set, bool enabled = true, int indent = 0, string tip = null)
    {
        var c = new CheckBox
        {
            Style = (Style)FindResource("Toggle"), IsChecked = value, IsEnabled = enabled, Margin = new Thickness(2 + indent * 16, 5, 2, 5),
            Content = Label(label, tip, indent > 0 ? Ui.Sub : Ui.Text)
        };
        c.Click += delegate { set(c.IsChecked == true); App.SaveSettings(settings); };
        return c;
    }

    UIElement Minutes(string label, int value, Action<int> set, string tip = null)
    {
        var row = new Grid { Margin = new Thickness(2, 5, 2, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "MinutesLabel" });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(Label(label, tip));
        var box = new TextBox { Text = value.ToString(), Width = 52, Margin = new Thickness(10, 0, 8, 0), Padding = new Thickness(6, 3, 6, 3), TextAlignment = TextAlignment.Center };
        Grid.SetColumn(box, 1);
        box.LostFocus += delegate
        {
            int n;
            if (!int.TryParse(box.Text, out n)) n = value;
            n = Math.Min(1440, Math.Max(1, n));
            box.Text = n.ToString();
            set(n);
            App.SaveSettings(settings);
        };
        box.KeyDown += (s, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };
        row.Children.Add(box);
        var unit = Ui.T("minutes", 13, Ui.Sub);
        Grid.SetColumn(unit, 2);
        row.Children.Add(unit);
        return row;
    }

    UIElement WatchRow(Watch w)
    {
        Repo r = Repo.Parse(w.Url);
        string note;
        state.Notes.TryGetValue(w.Url, out note);
        var card = new Border { CornerRadius = new CornerRadius(8), Background = Ui.Card, BorderBrush = Ui.Rule, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 6, 8), Margin = new Thickness(0, 0, 0, 6) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = Ui.Pill(r.Site, Ui.White, r.Kind == "github" ? Ui.Hex("#30363D") : r.Kind == "gitlab" ? Ui.Hex("#8C3A16") : Ui.Hex("#1D4F91"));
        badge.Margin = new Thickness(0, 2, 10, 0);
        badge.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(badge);
        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        var name = Ui.T(r.Slug, 13, Ui.Text, true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = r.Url;
        text.Children.Add(name);
        DateTime last = LastPoll(w);
        string status = w.Mode == "claude" ? "Read by Claude every " + settings.ClaudeMinutes + " min while you use this PC" : "Read through the " + r.Site + " API";
        if (last != DateTime.MinValue) status += " · checked " + Look.Age(DateTime.UtcNow - last) + " ago";
        var line = Ui.T(note != null ? "⚠ " + note : status, 11.5, note != null ? Ui.Yellow : Ui.Sub);
        line.TextWrapping = TextWrapping.Wrap;
        line.Margin = new Thickness(0, 3, 0, 0);
        text.Children.Add(line);
        if (w.Board != null)
        {
            var board = Ui.T("Board: " + w.Board, 11.5, Ui.Sub);
            board.TextTrimming = TextTrimming.CharacterEllipsis;
            board.ToolTip = w.Board;
            board.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(board);
        }
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 0, 2, 0) };
        var boardButton = new Button { Content = "Board…", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, Margin = new Thickness(0, 0, 4, 0), ToolTip = "The Jira, Trello… board its tickets move on" };
        boardButton.Click += delegate { ShowBoard(w); };
        buttons.Children.Add(boardButton);
        var access = new Button { Content = "Access…", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, ToolTip = "Token, CLI sign-in or Claude" };
        access.Click += delegate { ShowAccess(w, note); };
        buttons.Children.Add(access);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        var remove = IconButton("", "Stop watching", delegate
        {
            settings.Watches.Remove(w);
            state.Open.RemoveAll(p => p.Watch == w.Url);
            state.Closed.RemoveAll(p => p.Watch == w.Url);
            state.LastPoll.Remove(w.Url);
            state.Notes.Remove(w.Url);
            state.NeedAccess.Remove(w.Url);
            App.SaveSettings(settings);
            App.SaveState(state);
            Render();
        });
        remove.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);
        card.Child = grid;
        return card;
    }

    // Returns why the address cannot be added, or null.
    string AddWatch(string text)
    {
        Repo r;
        try { r = Repo.Parse(text); }
        catch (FormatException e) { return e.Message; }
        if (settings.Watches.Any(w => w.Url == r.Url)) return "Already watched.";
        var watch = new Watch { Url = r.Url };
        settings.Watches.Add(watch);
        App.SaveSettings(settings);
        addBox.Text = "";
        Render();
        Poll(new List<Watch> { watch }, () => AskAccessIfNeeded(watch));
        return null;
    }

    // The board where the repository's tickets move: Claude sessions on its pull requests move them, Claude finding out how.
    void ShowBoard(Watch w)
    {
        var content = new StackPanel();
        content.Children.Add(Ui.Para("The Jira, Trello or other board where this repository's tickets move. The Claude sessions PR Watch starts "
            + "then move a pull request's ticket too: back to work when you request changes, back to review when the fixes are pushed, on after "
            + "the merge. Claude works out the board's columns, transitions and rules itself, through its connector, its API or the browser.", Ui.Sub, 12.5));
        var box = new TextBox { Text = w.Board ?? "", Margin = new Thickness(0, 10, 0, 0) };
        content.Children.Add(box);
        content.Children.Add(Ui.Para("For example https://yourteam.atlassian.net/jira/software/projects/KEY/boards/1. Empty: no board.", Ui.Dim, 11.5));
        var dialog = new Dialog(this, "Board of " + Repo.Parse(w.Url).Slug, content, "Save", "Cancel");
        // A web address only: it goes into Claude's first message as the board to open.
        Uri uri;
        box.TextChanged += delegate
        {
            string t = box.Text.Trim();
            dialog.Buttons[0].IsEnabled = t.Length == 0 || Uri.TryCreate(t, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http");
        };
        box.Loaded += delegate { box.Focus(); box.CaretIndex = box.Text.Length; };
        dialog.ShowDialog();
        if (dialog.Choice != 0) return;
        w.Board = box.Text.Trim().Length == 0 ? null : box.Text.Trim();
        App.SaveSettings(settings);
        Render();
    }

    void AskAccessIfNeeded(Watch w)
    {
        string note;
        if (settings.Watches.Contains(w) && state.NeedAccess.Contains(w.Url) && state.Notes.TryGetValue(w.Url, out note)) ShowAccess(w, note);
    }

    // How PR Watch can read w: sign in with the site's CLI (installed with winget if missing), a token, or Claude.
    void ShowAccess(Watch w, string reason)
    {
        Repo r = Repo.Parse(w.Url);
        Dialog dialog = null;
        var content = new StackPanel();
        content.Children.Add(Ui.Para(reason != null ? "PR Watch could not read it: " + reason + "." : "Now read " + (w.Mode == "claude" ? "by Claude." : "through the " + r.Site + " API."),
            reason != null ? Ui.Yellow : Ui.Sub));
        string cli = Auth.CliName(r);
        content.Children.Add(Ui.Para("PR Watch tries, in order: a token saved here, git's saved login for " + r.Host + " (what git push uses), "
            + (cli == null ? "" : "your " + cli + " sign-in, ") + "then asks. Git logins made by SSH keys, or limited to push and pull, cannot read pull requests.", Ui.Dim, 11.5));
        if (cli != null)
        {
            content.Children.Add(Ui.Caption("SIGN IN WITH " + (r.Kind == "github" ? "GITHUB CLI" : "GITLAB CLI")));
            bool installed = Cli.Find(cli) != null;
            content.Children.Add(Ui.Para((installed ? "Opens a console window where " + cli + " signs you in to " + r.Host + "."
                : cli + " is not installed: installs it with winget, then signs you in.") + " PR Watch then uses that sign-in.", Ui.Sub, 12.5));
            var go = new Button { Content = installed ? "Sign in with " + cli : "Install " + cli + " and sign in", HorizontalAlignment = HorizontalAlignment.Left };
            go.Click += async delegate
            {
                go.IsEnabled = false;
                go.Content = "Waiting for the console window…";
                await Task.Run(() => Cli.SignIn(r));
                dialog.Choice = 10;
                dialog.Close();
            };
            content.Children.Add(go);
        }
        content.Children.Add(Ui.Caption(cli != null ? "OR PASTE A TOKEN" : "PASTE A TOKEN"));
        var how = Ui.Para(Auth.TokenNeeds(r) + " ", Ui.Sub, 12.5);
        var link = new Hyperlink(new Run("Open the token page")) { Foreground = Ui.Blue };
        link.Click += delegate { Process.Start(new ProcessStartInfo(Auth.TokenPage(r)) { UseShellExecute = true }); };
        how.Inlines.Add(link);
        how.Margin = new Thickness(0, 0, 0, 2);
        content.Children.Add(how);
        content.Children.Add(Ui.TokenHelp(r, false));
        TextBox email = null;
        if (r.Kind == "bitbucket")
        {
            HostAuth saved;
            email = new TextBox { Margin = new Thickness(0, 0, 0, 6), Text = settings.Hosts.TryGetValue(r.Host, out saved) ? saved.Email ?? "" : "" };
            content.Children.Add(Ui.T("Atlassian account email", 12, Ui.Sub));
            content.Children.Add(email);
            content.Children.Add(Ui.T("API token", 12, Ui.Sub));
        }
        var token = new PasswordBox();
        content.Children.Add(token);
        content.Children.Add(Ui.Caption("OR LET CLAUDE READ IT"));
        content.Children.Add(Ui.Para("A hidden Claude Code reads it every " + settings.ClaudeMinutes + " minutes while you use this PC, through your MCP "
            + "connectors, else gh or glab, else Claude in Chrome. It costs tokens; merging works the same way.", Ui.Sub, 12.5));
        dialog = new Dialog(this, "Access to " + r.Slug, content, "Save token", "Use Claude", "Cancel");
        Action enable = () => dialog.Buttons[0].IsEnabled = token.Password.Trim().Length > 0 && (email == null || email.Text.Trim().Length > 0);
        token.PasswordChanged += delegate { enable(); };
        if (email != null) email.TextChanged += delegate { enable(); };
        enable();
        dialog.ShowDialog();
        if (dialog.Choice == 0) settings.Hosts[r.Host] = new HostAuth { Token = Auth.Protect(token.Password.Trim()), Email = email == null ? null : email.Text.Trim() };
        if (dialog.Choice != 0 && dialog.Choice != 1 && dialog.Choice != 10) return;
        w.Mode = dialog.Choice == 1 ? "claude" : "api";
        App.SaveSettings(settings);
        Render();
        Poll(new List<Watch> { w }, () => AskAccessIfNeeded(w));
    }
}

// "PRWatch.exe /demo <folder>": the panel, its settings and the PR viewer with sample data, drawn offscreen to .png files (website, checks).
// "PRWatch.exe /demo": the same, live: everything in the viewer works, on a site that is only in memory.
static class Demo
{
    static readonly Dictionary<string, DemoRepo> sites = new Dictionary<string, DemoRepo>(); // per Pr.Key

    public static DemoRepo SiteOf(Pr p)
    {
        DemoRepo r;
        if (!sites.TryGetValue(p.Key, out r)) sites[p.Key] = r = new DemoRepo { Url = p.Watch, Host = "demo", Slug = "acme/demo", Kind = p.Kind };
        return r;
    }

    public static int Run()
    {
        App.Demo = true;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = Ui.Resources() };
        app.DispatcherUnhandledException += Program.Failed;
        Settings s;
        State st;
        Sample(out s, out st);
        s.Topmost = false;
        var main = new MainWindow(true, s, st);
        main.Show();
        main.Dispatcher.BeginInvoke(new Action(() => main.OpenViewer(st.Open.First(p => p.Number == 1198)))); // once the app runs
        app.Run();
        return 0;
    }

    public static int Render(string folder)
    {
        App.Demo = true;
        new Application { Resources = Ui.Resources() }; // for the styles; never run
        Settings s;
        State st;
        Sample(out s, out st);
        Directory.CreateDirectory(folder);
        var main = new MainWindow(true, s, st);
        Save(main, Path.Combine(folder, "panel.png"));
        main.ShowSettingsPage(true);
        Save(main, Path.Combine(folder, "settings.png"));
        foreach (Watch w in s.Watches)
        {
            Repo r = Repo.Parse(w.Url);
            var help = new Border { Background = Ui.Card, Padding = new Thickness(22), Child = Ui.TokenHelp(r, true) };
            help.Measure(new Size(480, double.PositiveInfinity));
            Save(help, new Size(480, help.DesiredSize.Height), Path.Combine(folder, "token-" + r.Kind + ".png"));
        }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // the viewer reads in the background
        Pr sample = st.Open.First(p => p.Number == 1198);
        var viewer = new Viewer(main, sample);
        Fill(viewer);
        PrDetails read = SiteOf(sample).Detail(sample, null);
        viewer.Take(read);
        var wait = new DispatcherFrame();
        new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Normal, delegate { wait.Continue = false; }, Dispatcher.CurrentDispatcher).Start();
        Dispatcher.PushFrame(wait);
        viewer.Show(read.Files.First(x => x.Path.EndsWith("/StreamDecoder.cs")));
        ((Panel)viewer.Content).Background = viewer.Background; // only the content is drawn
        Save(viewer, Path.Combine(folder, "viewer.png"));
        return 0;
    }

    // Claude's report on the sample pull request. working: it is answering something more, a few lines at a time.
    public static void Fill(Viewer v, bool working = false)
    {
        var turns = new List<Turn> { new Turn { Answer = "# Review: drop late frames\n\n## Must fix\n\n**1. No test covers a late frame**\n\nVerdict: changes requested" },
            new Turn { Ask = Reviewer.RedoStart + "a pull request: the sample", Answer = DemoRepo.Report, At = DateTime.UtcNow.AddMinutes(-12) } };
        v.SetReport(turns);
        if (!working) return;
        int n = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += delegate
        {
            if (++n == 1) turns.Add(new Turn { Ask = "Check every caller of the decoder", Answer = "" });
            turns[2].Answer += "Caller " + n + ": it handles a frame that is dropped.\n\nNothing to change there, its own test covers it.\n\n";
            v.SetReport(turns);
            if (n == 15 || !v.IsVisible) timer.Stop();
        };
        timer.Start();
    }

    static void Sample(out Settings settings, out State state)
    {
        DateTime now = DateTime.UtcNow;
        var s = settings = new Settings { Height = 900 };
        s.Watches.Add(new Watch { Url = "https://github.com/acme/web" });
        s.Watches.Add(new Watch { Url = "https://gitlab.com/acme/platform/api" });
        s.Watches.Add(new Watch { Url = "https://bitbucket.org/acme/engine", Mode = "claude" });
        var st = state = new State();
        foreach (Watch w in s.Watches) st.LastPoll[w.Url] = now.AddMinutes(-3);
        Func<int, int, string, string, string, double, Pr> pr = (site, n, title, source, target, hours) =>
        {
            Pr p = Repo.Parse(s.Watches[site].Url).NewPr(n);
            p.Title = title;
            p.Url = p.Watch + "/pull/" + n;
            p.Source = source;
            p.Target = target;
            p.Created = p.Updated = now.AddHours(-hours);
            p.Me = "me";
            p.Author = "me";
            p.IsAuthor = true;
            return p;
        };
        Pr a = pr(0, 482, "Cache shader variants per material", "feature/shader-cache", "main", 26.4);
        a.Approved = a.Mergeable = true; a.Ci = "success"; a.HasReviewers = true;
        a.Saw("dana", "Dana", null, "approve");
        a.Saw("sam", "Sam", null, "approve");
        Pr b = pr(1, 97, "Retry uploads when the storage times out", "feature/platform/PLAT-212-retry-uploads-when-the-storage-times-out", "develop", 5.2);
        b.Approved = true; b.Ci = "pending"; b.Unresolved = 1; b.HasReviewers = true;
        b.Saw("dana", "Dana", null, "approve");
        Pr c = pr(2, 1204, "Rework the settings dialog layout", "feature/settings-ui", "develop", 2.6);
        c.HasReviewers = true;
        c.Saw("sam", "Sam", null);
        c.Events.Add(new Ev { Who = "sam", Name = "Sam", Kind = "comment", At = now.AddHours(-1) });
        c.AddUnanswered(new[] { new KeyValuePair<Ev, Comment>(c.Events[0], Comment.Of("Sam", "Much clearer. Should Cancel ask first when something was changed?", c.Url)) });
        Pr d = pr(0, 479, "Bump FFmpeg to 7.1", "chore/ffmpeg-7.1", "main", 50.3);
        d.ChangesRequested = true; d.Unresolved = 3; d.HasReviewers = true;
        d.Saw("dana", "Dana", null, "changes");
        Pr e = pr(2, 1198, "Stream decoder: drop late frames", "fix/late-frames", "develop", 0.8);
        Pr f = pr(1, 95, "Fix a crash when a device is unplugged", "fix/unplug-crash", "develop", 30.1);
        f.MyApproved = true; f.Unresolved = 2;
        Pr g = pr(0, 485, "Docs: describe the release flow", "docs/release-flow", "main", 1.5);
        Pr h = pr(2, 1201, "Spike: GPU timeline capture", "spike/gpu-timeline", "develop", 28.2);
        h.Draft = true;
        foreach (Pr p in new[] { e, f }) { p.IsAuthor = false; p.IsReviewer = p.HasReviewers = true; p.Author = "dana"; p.Saw("me", "Alex", null); }
        e.Saw("sam", "Sam", null);
        e.Saw("lee", "Lee", null, "approve");
        e.Events.Add(new Ev { Who = "sam", Name = "Sam", Kind = "comment", At = now.AddMinutes(-20) });
        foreach (Pr p in new[] { g, h }) { p.IsAuthor = false; p.Author = "sam"; }
        Pr i = pr(1, 93, "Pin the CI image to Ubuntu 24.04", "ci/ubuntu-24", "develop", 20);
        i.State = "merged"; i.ClosedAt = now.AddHours(-2);
        Pr j = pr(0, 470, "Experiment: async asset loader", "exp/async-loader", "main", 90);
        j.State = "declined"; j.ClosedAt = now.AddHours(-5);
        st.Open.AddRange(new[] { a, b, c, d, e, f, g, h });
        st.Closed.AddRange(new[] { i, j });
        s.Hidden.Add(h.Key);
        st.Reviews[e.Key] = new Review { Session = "e", Started = now.AddMinutes(-12), Worked = true, Status = "idle" };
        st.Reviews[f.Key] = new Review { Session = "f", Started = now.AddMinutes(-2), Worked = true, Status = "busy" };
        s.ReviewNotes = "Thread safety and error handling first. We target C++17.";
        s.ViewerMinutes = 1; // its new commit comes in soon
    }

    static void Save(Window w, string file) { Save((FrameworkElement)w.Content, new Size(w.Width, w.Height), file); }

    static void Save(FrameworkElement root, Size size, string file)
    {
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(size.Width * 2), (int)(size.Height * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream out_ = File.Create(file)) png.Save(out_);
    }
}

// A branch name that fits the width it is given, shortened by Look.Shorten. Its font is monospaced: the width is per character.
class BranchName : Decorator
{
    readonly TextBlock text;
    readonly string full;
    public BranchName(TextBlock text) { this.text = text; full = text.Text; Child = text; }

    protected override Size MeasureOverride(Size available)
    {
        text.Text = full;
        text.Measure(new Size(double.PositiveInfinity, available.Height));
        double width = text.DesiredSize.Width;
        if (width > available.Width && full.Length > 0) text.Text = Look.Shorten(full, (int)(available.Width * full.Length / width));
        return base.MeasureOverride(available);
    }
}
