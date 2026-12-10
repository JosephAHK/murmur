using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using static Murmur.Kit;

namespace Murmur;

/// The panel that opens from the tray icon, like the macOS menu-bar panel: switch models, see the last result,
/// open the main window.
public sealed class TrayPanel : Window
{
    readonly Controller _c;
    readonly Shell _shell;
    readonly StackPanel _body = new();
    readonly Refresher _refresh;

    static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x26));
    static readonly Brush Fg = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
    static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9E));
    static readonly Brush Rule = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3C));
    static readonly Brush Hover = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x36));
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59));
    static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xEA, 0xB3, 0x08));
    static readonly Brush Grey = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5E));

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
        Width = 400;
        SizeToContent = SizeToContent.Height;
        Content = new Border
        {
            Margin = new Thickness(14), Background = Bg, CornerRadius = new CornerRadius(12),
            BorderBrush = Rule, BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 12),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.35 },
            Child = _body,
        };
        Deactivated += (_, _) => Hide();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        _refresh = new Refresher(Build);
        _c.PropertyChanged += (_, _) => { if (IsVisible) _refresh.Poke(); };
        _c.Engines.Changed += () => { if (IsVisible) _refresh.Poke(); };
        _c.History.Changed += () => { if (IsVisible) _refresh.Poke(); };
        _c.Prefs.Changed += _ => { if (IsVisible) _refresh.Poke(); };
        Build();
    }

    public void ShowNearTray()
    {
        Build();
        Show();
        UpdateLayout();
        var wa = SystemParameters.WorkArea;
        var pos = System.Windows.Forms.Control.MousePosition;
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var p = m.Transform(new Point(pos.X, pos.Y));
        Left = Math.Max(wa.Left, Math.Min(p.X - ActualWidth / 2, wa.Right - ActualWidth));
        Top = p.Y > wa.Top + wa.Height / 2 ? wa.Bottom - ActualHeight : wa.Top;
        Activate();
    }

    TextBlock D(string s, double size = 12.5, FontWeight? w = null, Brush? color = null) => T(s, size: size, weight: w, color: color ?? Fg);

    static Grid Two(UIElement l, UIElement r)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(l);
        Grid.SetColumn(r, 1);
        if (r is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(r);
        return g;
    }

    Border Line() => new() { Height = 1, Background = Rule, Margin = new Thickness(0, 8, 0, 8) };

    TextBlock Label(string s)
    {
        var t = D(s, 11, FontWeights.SemiBold, Dim);
        t.Margin = new Thickness(0, 0, 0, 6);
        return t;
    }

    Button DarkLink(string text, Action a, Brush? color = null)
    {
        var b = new Button { Style = Theme.S("LinkButton"), Content = D(text, 12.5, color: color ?? Dim) };
        b.Click += (_, _) => a();
        return b;
    }

    void Build()
    {
        _body.Children.Clear();
        var prefs = _c.Prefs;

        // Header: name, hint, and the last release → text time.
        var left = Col(2, D("Murmur", 14, FontWeights.Bold), D($"Hold {prefs.Hotkey.Label} to talk · double-tap to lock", 11, color: Dim));
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (_c.LastLatencyMs is { } ms || _c.History.Entries.FirstOrDefault() is { })
        {
            var v = _c.LastLatencyMs ?? (int)_c.History.Entries[0].LatencyMs;
            var big = D($"{v} ms", 14, FontWeights.Bold);
            big.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(big);
            right.Children.Add(D("last release → text", 11, color: Dim));
        }
        _body.Children.Add(Two(left, right));
        _body.Children.Add(Line());

        if (!prefs.Onboarded || _c.Engines.State(prefs.EngineID).Status == EngineStatus.NotInstalled)
        {
            var setup = Btn("Finish setup to start dictating", () => { Hide(); _shell.ShowWelcome(); }, accent: true);
            setup.Margin = new Thickness(0, 0, 0, 10);
            _body.Children.Add(setup);
        }

        _body.Children.Add(Label("MODEL"));
        foreach (var e in EngineSpec.All) _body.Children.Add(EngineRow(e));
        _body.Children.Add(Line());

        var keep = new CheckBox { IsChecked = prefs.KeepAllWarm, Content = D("Keep every model loaded (instant switching)", 12.5), Foreground = Fg, VerticalContentAlignment = VerticalAlignment.Center };
        keep.Click += (_, _) => prefs.KeepAllWarm = keep.IsChecked == true;
        _body.Children.Add(keep);
        var prompt = new CheckBox { IsChecked = prefs.PromptEnabled, Content = D("Prompt rewriting for Prompt-style apps", 12.5), Margin = new Thickness(0, 6, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        prompt.Click += (_, _) => prefs.PromptEnabled = prompt.IsChecked == true;
        _body.Children.Add(prompt);
        var hk = Two(D("Hotkey", 12.5), Row(6, D(prefs.Hotkey.Label, 12.5, color: Dim), DarkLink("Change", () => _shell.ShowHome(NavPage.Settings))));
        hk.Margin = new Thickness(0, 8, 0, 0);
        _body.Children.Add(hk);

        if (_c.History.Entries.FirstOrDefault() is { } last)
        {
            _body.Children.Add(Line());
            _body.Children.Add(Label("LAST"));
            var txt = D(last.Text, 12.5);
            txt.TextWrapping = TextWrapping.Wrap;
            txt.MaxHeight = 36;
            txt.TextTrimming = TextTrimming.CharacterEllipsis;
            var copy = new Button { Style = Theme.S("IconButton"), Content = Icon("", 12, Dim), ToolTip = "Copy" };
            copy.Click += (_, _) => Copy(last.Text);
            _body.Children.Add(Two(txt, copy));
        }
        if (_c.LastError is { } err)
        {
            var e = D(err, 11.5, color: new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
            e.TextWrapping = TextWrapping.Wrap;
            e.Margin = new Thickness(0, 6, 0, 0);
            _body.Children.Add(e);
        }
        _body.Children.Add(Line());

        var open = new Button
        {
            Height = 30, Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3C)),
            Content = Row(8, Icon("", 12, Fg), D("Open Murmur", 13, FontWeights.Medium)),
        };
        open.Click += (_, _) => _shell.ShowHome(NavPage.Home);
        _body.Children.Add(open);
        var foot = Two(Row(0, DarkLink("History", () => _shell.ShowHome(NavPage.History)), DarkLink("Settings", () => _shell.ShowHome(NavPage.Settings))),
                       DarkLink("Quit", _shell.Quit));
        foot.Margin = new Thickness(-6, 6, -6, 0);
        _body.Children.Add(foot);
    }

    UIElement EngineRow(EngineSpec e)
    {
        var st = _c.Engines.State(e.Id);
        var selected = _c.Prefs.EngineID == e.Id;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement radio = selected
            ? new Grid { Width = 14, Height = 14, Children = { new Ellipse { Fill = Blue }, new Ellipse { Width = 5, Height = 5, Fill = Brushes.White } } }
            : new Ellipse { Width = 14, Height = 14, Stroke = Dim, StrokeThickness = 1 };
        radio.VerticalAlignment = VerticalAlignment.Center;
        radio.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(radio);
        var name = Col(1, D(e.Name, 12.5, FontWeights.SemiBold), D(e.Detail, 10.5, color: Dim));
        Grid.SetColumn(name, 1);
        g.Children.Add(name);
        FrameworkElement right;
        if (st.Status == EngineStatus.NotInstalled)
        {
            var b = new Button { Content = D("Install", 11.5, FontWeights.Medium), Height = 22, Padding = new Thickness(10, 0, 10, 0), Background = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x46)) };
            b.Click += (_, _) => _c.Engines.Install(e.Id);
            right = b;
        }
        else if (st.Status == EngineStatus.Installing)
        {
            var t = D(st.Detail.Length > 24 ? st.Detail[..24] + "…" : st.Detail, 10.5, color: Dim);
            right = t;
        }
        else
        {
            var p50 = _c.History.Stats(e.Id)?.P50;
            var dot = new Ellipse
            {
                Width = 7, Height = 7, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = st.Status switch { EngineStatus.Ready => Green, EngineStatus.Starting => Amber, EngineStatus.Failed => Brushes.IndianRed, _ => Grey },
                ToolTip = st.Label,
            };
            right = Row(0, D(p50 is { } v ? $"{v:F0} ms" : "", 11, color: Dim), dot);
        }
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        var row = new Border { Child = g, Padding = new Thickness(4, 5, 4, 5), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.Background = Hover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => { if (st.Status != EngineStatus.NotInstalled) _c.Prefs.EngineID = e.Id; };
        return row;
    }
}
