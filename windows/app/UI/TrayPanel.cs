using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using static Murmur.Kit;

namespace Murmur;

/// The panel that opens from the tray icon: the Windows twin of the Mac menu-bar panel (MenuView.swift).
/// One white panel holding tinted #f8f8f8 blocks, near-black ink and the purple accent:
/// header, setup banner, status, models, footer.
public sealed class TrayPanel : Window
{
    readonly Controller _c;
    readonly Shell _shell;
    readonly StackPanel _body = new();
    readonly Border _frame;
    readonly Refresher _refresh;
    bool _copied;

    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59));
    static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xF5, 0xC5, 0x18));
    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
    static readonly Brush Offline = new SolidColorBrush(Color.FromArgb(0x80, 0x9A, 0x9A, 0x9A));

    public TrayPanel(Controller c, Shell shell)
    {
        _c = c;
        _shell = shell;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 410 + 28;
        SizeToContent = SizeToContent.Height;
        // Sharp text: the shadow is its own layer behind the panel. (An Effect on the panel itself would render
        // every glyph through a blurred intermediate bitmap.) Everything snaps to whole pixels.
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);
        var shadow = new Border
        {
            Margin = new Thickness(14), Background = Brushes.White, CornerRadius = new CornerRadius(12),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.16 },
        };
        _frame = new Border
        {
            Margin = new Thickness(14), Background = Brushes.White, CornerRadius = new CornerRadius(12),
            BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), Padding = new Thickness(14),
            Child = _body,
        };
        Content = new Grid { Children = { shadow, _frame } };
        Deactivated += (_, _) =>
        {
            // The taskbar can take focus back a moment after the click that opened us: take it back instead of
            // hiding, or the panel blinks out and in again.
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 400)
            {
                Trace("deactivated early: re-activating");
                Dispatcher.BeginInvoke(() => { Activate(); Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle); });
                return;
            }
            Trace("deactivated: hide");
            _hiddenAt = DateTime.UtcNow;
            Hide();
        };
        IsVisibleChanged += (_, _) => Trace(IsVisible ? "visible" : "hidden");
        LocationChanged += (_, _) => { if (IsVisible) Trace($"moved to {Left:F0},{Top:F0}"); };
        SizeChanged += (_, _) =>
        {
            if (IsVisible) Trace($"resized to {ActualWidth:F0}x{ActualHeight:F0}");
            if (IsVisible && _anchorBottom is { } b) Top = b - ActualHeight;   // keep the edge pinned to the taskbar
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        _refresh = new Refresher(Build);
        _c.PropertyChanged += (_, _) => { if (IsVisible) _refresh.Poke(); };
        _c.Engines.Changed += () => { if (IsVisible) _refresh.Poke(); };
        _c.History.Changed += () => { if (IsVisible) _refresh.Poke(); };
        _c.Prefs.Changed += _ => { if (IsVisible) _refresh.Poke(); };
        Build();
    }

    DateTime _hiddenAt = DateTime.MinValue;

    /// A click on the tray icon while the panel is open first closes it (it loses focus): that same click must not
    /// open it again, or it flickers twice.
    public bool JustHidden => (DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 350;

    DateTime _shownAt = DateTime.MinValue;
    double? _anchorBottom;

    /// Event timeline for the tray-click test (logs\panel-trace.txt); off unless a test turns it on.
    public static System.Collections.Generic.List<string>? TraceLog;
    static readonly System.Diagnostics.Stopwatch TraceClock = System.Diagnostics.Stopwatch.StartNew();
    static void Trace(string e) => TraceLog?.Add($"{TraceClock.ElapsedMilliseconds,6} ms  {e}");

    public void ShowNearTray()
    {
        Trace("open requested");
        _copied = false;
        _shownAt = DateTime.UtcNow;
        Build();
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        Left = -32000; Top = -32000;   // measure off-screen, so it never shows at the old spot first
        Show();
        UpdateLayout();
        // Anchor to the tray icon itself (falling back to the pointer), on that icon's screen, in this window's units.
        var pos = System.Windows.Forms.Control.MousePosition;
        if (_shell.TrayIconRect() is { } icon) pos = new System.Drawing.Point((icon.Left + icon.Right) / 2, (icon.Top + icon.Bottom) / 2);
        var screen = System.Windows.Forms.Screen.FromPoint(pos);
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var tl = m.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        var br = m.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        var p = m.Transform(new Point(pos.X, pos.Y));
        var bottom = br.Y;
        if (screen.WorkingArea.Bottom >= screen.Bounds.Bottom) bottom -= 48;   // a taskbar that doesn't reserve space
        var fromBottom = p.Y > (tl.Y + br.Y) / 2;
        _anchorBottom = fromBottom ? bottom : null;
        Left = Math.Max(tl.X, Math.Min(p.X - ActualWidth / 2, br.X - ActualWidth));
        Top = fromBottom ? bottom - ActualHeight : tl.Y;
        Trace($"placed at {Left:F0},{Top:F0} {ActualWidth:F0}x{ActualHeight:F0}");
        Activate();
        Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        // One quick fade in, nothing else moving.
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(120))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    void Build()
    {
        _body.Children.Clear();
        Add(Header());
        if (!_c.MicAuthorized || !_c.Prefs.Onboarded || _c.Engines.State(_c.Prefs.EngineID).Status == EngineStatus.NotInstalled) Add(SetupBanner());
        Add(StatusSection());
        Add(ModelsSection());
        Add(Footer());
    }

    void Add(UIElement e)
    {
        if (_body.Children.Count > 0 && e is FrameworkElement fe) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + 10, fe.Margin.Right, fe.Margin.Bottom);
        _body.Children.Add(e);
    }

    // MARK: parts

    UIElement Header()
    {
        var g = new Grid { Margin = new Thickness(4, 2, 4, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Murmur;component/Assets/Murmur.png")), Width = 22, Height = 22 };
        g.Children.Add(Row(8, logo, T("Murmur", size: 15, weight: FontWeights.Bold)));
        var buttons = Row(6, RoundIcon("", "Open Murmur", () => _shell.ShowHome(NavPage.Home)),
                             RoundIcon("", "Settings", () => _shell.ShowHome(NavPage.Settings)));
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);
        return g;
    }

    UIElement SetupBanner()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = Icon("", 14, Theme.B("Accent"));
        ic.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(ic);
        var t = T("Finish setup to start dictating", size: 12.5, weight: FontWeights.Medium);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        var chev = Icon("", 9, Theme.B("Faint"));
        Grid.SetColumn(chev, 2);
        g.Children.Add(chev);
        var b = new Border { Background = Theme.B("AccentSoft"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = g, Cursor = Cursors.Hand };
        b.MouseLeftButtonUp += (_, _) => { Hide(); _shell.ShowWelcome(); };
        return b;
    }

    UIElement StatusSection()
    {
        var prefs = _c.Prefs;
        var e = EngineSpec.Get(prefs.EngineID);
        var st = _c.Engines.State(e.Id);
        var col = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = T(e.Name, size: 13, weight: FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(Row(8, Dot(st), name));
        var status = T(StatusText(st, e), size: 11.5, color: Theme.B("Sub"));
        status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(status, 1);
        top.Children.Add(status);
        col.Children.Add(top);

        var hold = Row(6, T("Hold", size: 12.5, color: Theme.B("Sub")), KeyCaps(prefs.Hotkey, small: true), T("to talk", size: 12.5, color: Theme.B("Sub")));
        hold.Margin = new Thickness(0, 12, 0, 0);
        col.Children.Add(hold);

        if (prefs.AppStyles.Any(a => a.Style == WritingStyle.Prompt))
        {
            var sw = Switch(nameof(Prefs.PromptEnabled));
            sw.LayoutTransform = new ScaleTransform(0.78, 0.78);
            var rowG = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            rowG.ColumnDefinitions.Add(new ColumnDefinition());
            rowG.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowG.Children.Add(Row(6, T("✦", size: 11, weight: FontWeights.SemiBold, color: Theme.B("Accent")), T("Prompt rewriting", size: 12.5)));
            Grid.SetColumn(sw, 1);
            rowG.Children.Add(sw);
            col.Children.Add(rowG);
        }

        if (_c.History.Entries.FirstOrDefault() is { } last)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = AppIcons.For(last.AppPath, last.AppName, 18);
            icon.Margin = new Thickness(0, 1, 0, 0);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            g.Children.Add(icon);
            var text = T(last.Text, size: 12.5, wrap: true);
            text.MaxHeight = 36;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var info = Col(3, text, T($"{(int)last.LatencyMs} ms · {last.Date:t}", size: 11, color: Theme.B("Faint")));
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            var copy = RoundIcon(_copied ? "" : "", "Copy", () =>
            {
                Copy(last.Text);
                _copied = true;
                Build();
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                t.Tick += (_, _) => { t.Stop(); _copied = false; if (IsVisible) Build(); };
                t.Start();
            }, white: true);
            copy.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(copy, 2);
            g.Children.Add(copy);
            col.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(0, 12, 0, 0), Child = g });
        }
        if (_c.LastError is { } err)
        {
            var et = T(err, size: 11.5, color: Red, wrap: true);
            et.MaxHeight = 34;
            et.Margin = new Thickness(0, 12, 0, 0);
            col.Children.Add(et);
        }
        return Panel(null, 14, col);
    }

    UIElement ModelsSection()
    {
        var col = new StackPanel();
        foreach (var e in EngineSpec.All) col.Children.Add(ModelRow(e));
        col.Children.Add(new Border { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(8, 4, 8, 4) });
        var sw = Switch(nameof(Prefs.KeepAllWarm));
        sw.LayoutTransform = new ScaleTransform(0.78, 0.78);
        var keep = new Grid { Margin = new Thickness(8, 0, 8, 4) };
        keep.ColumnDefinitions.Add(new ColumnDefinition());
        keep.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lbl = T("Keep every model loaded", size: 12.5);
        lbl.VerticalAlignment = VerticalAlignment.Center;
        keep.Children.Add(lbl);
        Grid.SetColumn(sw, 1);
        keep.Children.Add(sw);
        col.Children.Add(keep);
        return Panel("Model", 6, col);
    }

    UIElement ModelRow(EngineSpec e)
    {
        var selected = _c.Prefs.EngineID == e.Id;
        var st = _c.Engines.State(e.Id);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement check = selected
            ? new Grid { Width = 15, Height = 15, Children = { new Ellipse { Fill = Theme.B("Accent") }, new TextBlock { Text = "", FontFamily = Theme.IconFont, FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } }
            : new Ellipse { Width = 15, Height = 15, Stroke = Theme.B("Line"), StrokeThickness = 1.5 };
        check.HorizontalAlignment = HorizontalAlignment.Left;
        check.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(check);

        var detail = T(e.Detail, size: 10.5, color: Theme.B("Faint"));
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var name = Col(1, T(e.Name, size: 12.5, weight: selected ? FontWeights.SemiBold : FontWeights.Normal), detail);
        Grid.SetColumn(name, 1);
        g.Children.Add(name);

        FrameworkElement right;
        switch (st.Status)
        {
            case EngineStatus.NotInstalled:
                right = new Border
                {
                    Background = Theme.B("AccentSoft"), CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(9, 0, 9, 0),
                    Child = new TextBlock { Text = "Install", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.B("Accent"), VerticalAlignment = VerticalAlignment.Center },
                };
                break;
            case EngineStatus.Installing:
                var step = T(st.Detail, size: 10.5, color: Theme.B("Sub"));
                step.MaxWidth = 80;
                step.TextTrimming = TextTrimming.CharacterEllipsis;
                right = Row(6, Spinner(), step);
                break;
            default:
                var r = Row(6);
                if (_c.History.Stats(e.Id) is { } s) r.Children.Add(T($"{s.P50:F0} ms", size: 11, color: Theme.B("Sub")));
                var dot = Dot(st);
                if (r.Children.Count > 0) dot.Margin = new Thickness(6, 0, 0, 0);
                r.Children.Add(dot);
                right = r;
                break;
        }
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);

        var row = new Border
        {
            Child = g, Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
            Background = selected ? Brushes.White : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2),
        };
        if (!selected)
        {
            row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        }
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (EngineManager.IsInstalled(e.Id)) _c.Prefs.EngineID = e.Id;
            else if (st.Status != EngineStatus.Installing) _c.Engines.Install(e.Id);
        };
        return row;
    }

    UIElement Footer()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var open = new Border
        {
            Background = Theme.B("Accent"), CornerRadius = new CornerRadius(15), Height = 30, Cursor = Cursors.Hand,
            Child = new TextBlock { Text = "Open Murmur", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        open.MouseEnter += (_, _) => open.Background = Theme.B("AccentHover");
        open.MouseLeave += (_, _) => open.Background = Theme.B("Accent");
        open.MouseLeftButtonUp += (_, _) => _shell.ShowHome(NavPage.Home);
        g.Children.Add(open);
        var quit = new TextBlock { Text = "Quit", FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Theme.B("Sub"), Margin = new Thickness(14, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        quit.MouseEnter += (_, _) => quit.Foreground = Theme.B("Ink");
        quit.MouseLeave += (_, _) => quit.Foreground = Theme.B("Sub");
        quit.MouseLeftButtonUp += (_, _) => _shell.Quit();
        Grid.SetColumn(quit, 1);
        g.Children.Add(quit);
        return g;
    }

    // MARK: helpers

    string StatusText(EngineState st, EngineSpec e)
    {
        if (st.Status != EngineStatus.Ready) return st.Label;
        if (_c.LastLatencyMs is { } ms) return $"Ready · {ms} ms";
        return _c.History.Stats(e.Id) is { } s ? $"usually {s.P50:F0} ms" : "Ready";
    }

    static Ellipse Dot(EngineState st) => new()
    {
        Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, ToolTip = st.Label,
        Fill = st.Status switch
        {
            EngineStatus.Ready => Green,
            EngineStatus.Starting or EngineStatus.Installing => Yellow,
            EngineStatus.Failed => Red,
            EngineStatus.NotInstalled => Brushes.Transparent,
            _ => Offline,
        },
    };

    /// A tinted #f8f8f8 block with an optional small title, like the Mac panel's sections.
    static Border Panel(string? title, double padding, UIElement content)
    {
        var col = new StackPanel();
        if (title != null)
        {
            var t = T(title, size: 11.5, weight: FontWeights.SemiBold, color: Theme.B("Sub"));
            t.Margin = new Thickness(6, 4, 0, 6);
            col.Children.Add(t);
        }
        col.Children.Add(content);
        return new Border { Background = Theme.B("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(padding), Child = col };
    }

    /// A 26 px round icon button on a tinted circle.
    static Button RoundIcon(string glyph, string tip, Action a, bool white = false)
    {
        var circle = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = white ? Theme.B("Card") : Theme.B("Card"),
            Child = new TextBlock { Text = glyph, FontFamily = Theme.IconFont, FontSize = 12, Foreground = Theme.B("Sub"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var b = new Button { Style = Theme.S("IconButton"), Width = 26, Height = 26, Content = circle, ToolTip = tip };
        b.MouseEnter += (_, _) => circle.Background = Theme.B("Selected");
        b.MouseLeave += (_, _) => circle.Background = Theme.B("Card");
        b.Click += (_, _) => a();
        return b;
    }

    /// A small spinning arc, for a model that's installing.
    static FrameworkElement Spinner()
    {
        var arc = new Ellipse
        {
            Width = 12, Height = 12, Stroke = Theme.B("Accent"), StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 4, 3 },
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(),
        };
        arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1))) { RepeatBehavior = RepeatBehavior.Forever });
        return arc;
    }
}
