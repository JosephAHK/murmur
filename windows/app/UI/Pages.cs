using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static Murmur.Kit;

namespace Murmur;

/// App icons for history rows and per-app styles, from the exe itself (cached).
public static class AppIcons
{
    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static FrameworkElement For(string? path, string? name, double size = 22)
    {
        ImageSource? src = null;
        if (!string.IsNullOrEmpty(path))
        {
            if (!Cache.TryGetValue(path, out src))
            {
                try
                {
                    using var ic = System.Drawing.Icon.ExtractAssociatedIcon(path);
                    if (ic != null)
                    {
                        src = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                    }
                }
                catch { src = null; }
                Cache[path] = src;
            }
        }
        if (src != null) return new Image { Source = src, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top };
        // No icon: a letter tile, like the Mac app's fallback.
        var letter = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(5), Background = Theme.B("Well"), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = letter, FontSize = size * 0.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B("Sub"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }
}

static class PageBits
{
    public static string Greeting()
    {
        var h = DateTime.Now.Hour;
        return h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
    }

    /// "Hold [Ctrl] [Win] in any app and talk. Let go, and it's typed."
    public static StackPanel HoldLine(HotkeySpec spec, string after)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var hold = T("Hold", color: Theme.B("Sub"), size: 14);
        hold.Margin = new Thickness(0, 0, 8, 0);
        hold.VerticalAlignment = VerticalAlignment.Center;
        p.Children.Add(hold);
        p.Children.Add(KeyCaps(spec));
        var rest = T(after, color: Theme.B("Sub"), size: 14);
        rest.Margin = new Thickness(4, 0, 0, 0);
        rest.VerticalAlignment = VerticalAlignment.Center;
        p.Children.Add(rest);
        return p;
    }

    public static Border Outline(UIElement child, Thickness? pad = null) => new()
    {
        BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Background = Brushes.White, Padding = pad ?? new Thickness(24, 20, 24, 20), Child = child,
    };

    public static Grid TwoCol(UIElement left, UIElement right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(left);
        Grid.SetColumn(right, 1);
        if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(right);
        return g;
    }

    public static Border Chip(string text) => new()
    {
        Background = Theme.B("Well"), BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
        Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(0, 0, 6, 0), Child = T(text, size: 12, color: Theme.B("Sub"), weight: FontWeights.Medium),
    };

    /// A radio circle: filled accent with a check when selected.
    public static FrameworkElement Radio(bool on)
    {
        if (!on) return new Ellipse { Width = 20, Height = 20, Stroke = new SolidColorBrush(Color.FromRgb(200, 200, 200)), StrokeThickness = 1.3, VerticalAlignment = VerticalAlignment.Center };
        return new Grid
        {
            Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Ellipse { Fill = Theme.B("Accent") },
                new TextBlock { Text = "", FontFamily = Theme.IconFont, FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    public static string Num(int n) => n.ToString("N0", CultureInfo.CurrentCulture);
}

// MARK: Home

public sealed class HomePage : IPage
{
    readonly Controller _c;
    readonly MainWindow _w;
    readonly ContentControl _root = new();
    readonly Refresher _refresh;
    readonly Action _onHistory;
    TextBox? _practice;
    public UIElement View => _root;

    public HomePage(Controller c, MainWindow w)
    {
        _c = c; _w = w;
        _refresh = new Refresher(Build);
        _onHistory = _refresh.Poke;
        _c.History.Changed += _onHistory;
        Build();
    }

    public void Detach() => _c.History.Changed -= _onHistory;

    void Build()
    {
        // Keep what's typed in the practice box across rebuilds.
        var practiceText = _practice?.Text ?? "";
        var hadFocus = _practice?.IsKeyboardFocused == true;
        var body = new StackPanel();
        var u = _c.History.Usage();
        if (u.Dictations < 5) body.Children.Add(GettingStarted(practiceText));
        body.Children.Add(Stats(u));
        body.Children.Add(Activity());
        if (_c.History.Entries.Count > 0) body.Children.Add(Recent());

        var page = Page(PageBits.Greeting(), null, body);
        var col = (StackPanel)page.Tag;
        var hold = PageBits.HoldLine(_c.Prefs.Hotkey, "in any app and talk. Let go, and it's typed.");
        hold.Margin = new Thickness(0, 10, 0, 0);
        col.Children.Insert(1, hold);
        _root.Content = page;
        if (hadFocus && _practice != null) { _practice.Focus(); _practice.CaretIndex = _practice.Text.Length; }
    }

    UIElement GettingStarted(string practiceText)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 28) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });

        _practice = new TextBox { Text = practiceText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(12, 10, 12, 10), FontSize = 15 };
        Placeholder(_practice, $"Click here, hold {_c.Prefs.Hotkey.Label} and talk");
        var practice = PageBits.Outline(Col(0, T("Practice", "H2"), Spaced(T("Click in the box, hold the keys and say a sentence.", "Meta"), 4), Spaced(_practice, 16)));
        g.Children.Add(practice);

        var engine = EngineSpec.Get(_c.Prefs.EngineID);
        var st = _c.Engines.State(engine.Id);
        var steps = new (string Text, bool Done, Action Go)[]
        {
            ("Allow the microphone", _c.MicAuthorized && _c.Audio.IsRunning, () => Shell.Current.ShowWelcome()),
            (st.Status == EngineStatus.Ready ? $"{engine.Name} is ready" : $"Install {engine.Name}", st.Status == EngineStatus.Ready, () => _w.Navigate(NavPage.Models)),
            ("Dictate your first sentence", _c.History.Entries.Count > 0, () => _practice?.Focus()),
            ("Add names you use", _c.Prefs.Vocabulary.Trim().Length > 0, () => _w.Navigate(NavPage.Dictionary)),
            ("Pick a style for your apps", _c.Prefs.DefaultStyle != WritingStyle.Prompt || _c.Prefs.AppStyles.Count != 3, () => _w.Navigate(NavPage.Style)),
            ("Choose your shortcut", _c.Prefs.Hotkey != HotkeySpec.LeftCtrlShift, () => _w.Navigate(NavPage.Settings)),
        };
        var list = new StackPanel();
        list.Children.Add(Spaced(T("Get set up", "H2"), 0, 4));
        for (var i = 0; i < steps.Length; i++)
        {
            var (text, done, go) = steps[i];
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(30, 0, 0, 0) });
            FrameworkElement mark = done
                ? new Grid { Width = 16, Height = 16, Children = { new Ellipse { Fill = Theme.B("Good") }, new TextBlock { Text = "", FontFamily = Theme.IconFont, FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } }
                : new Ellipse { Width = 16, Height = 16, Stroke = new SolidColorBrush(Color.FromRgb(205, 205, 205)), StrokeThickness = 1.2 };
            var label = T(text, size: 13, color: done ? Theme.B("Sub") : Theme.B("Ink"));
            label.Margin = new Thickness(14, 0, 0, 0);
            var row = new DockPanel { Height = 43, Background = Brushes.Transparent, Cursor = done ? Cursors.Arrow : Cursors.Hand };
            if (!done)
            {
                var chev = Icon("", 10, Theme.B("Faint"));
                DockPanel.SetDock(chev, Dock.Right);
                row.Children.Add(chev);
                row.MouseLeftButtonUp += (_, _) => go();
            }
            mark.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(mark);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            list.Children.Add(row);
        }
        var setup = PageBits.Outline(list, new Thickness(22, 18, 20, 6));
        Grid.SetColumn(setup, 2);
        g.Children.Add(setup);

        var tries = new UniformGrid4();
        foreach (var (title, text) in new[]
        {
            ("Hands-free", "Tap the keys once, then press and hold again to keep talking. Press once more to finish."),
            ("New paragraph", "Say “new paragraph” or “new line” while you talk."),
            ("Snippets", $"Say “{_c.Prefs.Snippets.FirstOrDefault()?.Trigger ?? "meeting link"}” on its own to paste it."),
            ("Cancel", "Press Esc while recording and nothing is typed."),
        })
            tries.Add(new Border
            {
                Background = Theme.B("Well"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14),
                Child = Col(6, T(title, size: 13, weight: FontWeights.SemiBold), T(text, "Meta")),
            });
        var things = PageBits.Outline(Col(16, T("Things to try", "H2"), tries.Grid));
        things.Margin = new Thickness(0, 28, 0, 0);

        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 28) };
        g.Margin = new Thickness(0);
        outer.Children.Add(g);
        outer.Children.Add(things);
        return outer;
    }

    static T2 Spaced<T2>(T2 e, double top, double bottom = 0) where T2 : FrameworkElement
    {
        e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, bottom);
        return e;
    }

    UIElement Stats(UsageStats u)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 28) };
        for (var i = 0; i < 5; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 1 ? new GridLength(16) : new GridLength(1, GridUnitType.Star) });
        var faster = _c.Prefs.TypingWPM > 0 && u.Wpm > 0 ? $"{u.Wpm / _c.Prefs.TypingWPM:F1}× faster than typing" : "vs typing";
        var saved = u.MinutesSaved(_c.Prefs.TypingWPM);
        var tiles = new[]
        {
            (PageBits.Num(u.Words), "words dictated", $"{PageBits.Num(u.WordsThisWeek)} this week"),
            (PageBits.Num((int)Math.Round(u.Wpm)), "words per minute", faster),
            (saved < 1 ? "<1 min" : saved < 90 ? $"{saved:F0} min" : $"{saved / 60:F1} h", "saved vs typing", u.StreakDays > 0 ? $"{u.StreakDays}-day streak" : "Start a streak today"),
        };
        for (var i = 0; i < 3; i++)
        {
            var (big, label, accent) = tiles[i];
            var card = PageBits.Outline(Col(0, T(big, "Big"), T(label, size: 13, color: Theme.B("Sub")),
                                            Spaced(T(accent, size: 12, weight: FontWeights.SemiBold, color: Theme.B("Accent")), 14)));
            Grid.SetColumn(card, i * 2);
            g.Children.Add(card);
        }
        return g;
    }

    UIElement Activity()
    {
        var days = _c.History.WordsPerDay(30);
        var total = days.Sum(d => d.Words);
        var max = Math.Max(10, days.Max(d => d.Words));
        var top = NiceCeil(max);
        const double h = 152;
        var chart = new Grid { Height = h + 24, Margin = new Thickness(0, 14, 0, 0) };
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        chart.ColumnDefinitions.Add(new ColumnDefinition());
        // Axis labels and gridlines at 0, half and top.
        foreach (var (v, y) in new[] { (top, 0.0), (top / 2, h / 2), (0, h) })
        {
            var lbl = T(PageBits.Num(v), size: 10.5, color: Theme.B("Faint"));
            lbl.VerticalAlignment = VerticalAlignment.Top;
            lbl.Margin = new Thickness(0, y - 7, 0, 0);
            chart.Children.Add(lbl);
            var line = new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(238, 238, 238)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, y, 0, 0) };
            Grid.SetColumn(line, 1);
            chart.Children.Add(line);
        }
        var bars = new Grid { Height = h, VerticalAlignment = VerticalAlignment.Top };
        for (var i = 0; i < days.Count; i++) bars.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < days.Count; i++)
        {
            var d = days[i];
            var bar = new Border
            {
                Background = Theme.B("Accent"), Width = 15, Height = d.Words == 0 ? 0 : Math.Max(3, h * d.Words / top),
                VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(2, 2, 0, 0),
                ToolTip = $"{PageBits.Num(d.Words)} words on {d.Day:MMM d}",
            };
            var hit = new Border { Background = Brushes.Transparent, Child = bar, ToolTip = bar.ToolTip };
            Grid.SetColumn(hit, i);
            bars.Children.Add(hit);
            if (i % 7 == 0)
            {
                var x = T(d.Day.ToString("MMM d"), size: 10.5, color: Theme.B("Faint"));
                x.VerticalAlignment = VerticalAlignment.Bottom;
                x.Margin = new Thickness(0, 0, -40, -20);
                Grid.SetColumn(x, i);
                bars.Children.Add(x);
            }
        }
        Grid.SetColumn(bars, 1);
        chart.Children.Add(bars);
        var head = PageBits.TwoCol(T("Last 30 days", "H2"), T($"{PageBits.Num(total)} words", size: 12.5, color: Theme.B("Sub"), weight: FontWeights.Medium));
        var card = PageBits.Outline(Col(0, head, chart));
        card.Margin = new Thickness(0, 0, 0, 28);
        return card;
    }

    static int NiceCeil(int v)
    {
        var mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * mag >= v) return (int)(m * mag);
        return v;
    }

    UIElement Recent()
    {
        var list = new StackPanel();
        var head = PageBits.TwoCol(T("Recent", "H2"), Link("View all  ".Replace("", "›"), () => _w.Navigate(NavPage.History)));
        head.Margin = new Thickness(0, 0, 0, 8);
        list.Children.Add(head);
        var items = _c.History.Entries.Take(5).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.B("Line") });
            list.Children.Add(EntryRow(items[i]));
        }
        return PageBits.Outline(list);
    }

    UIElement EntryRow(HistoryEntry e)
    {
        var g = new Grid { Margin = new Thickness(0, 10, 0, 10), Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = AppIcons.For(e.AppPath, e.AppName);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 2, 0, 0);
        g.Children.Add(icon);
        var text = T(e.Text, size: 14, wrap: true);
        text.MaxHeight = 40;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var meta = T($"{e.AppName ?? "Unknown"} · {e.Date:t}", size: 12, color: Theme.B("Sub"));
        var col = Col(3, text, meta);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        var actions = Row(0, IconBtn("", "Copy", () => Copy(e.Text)), IconBtn("", "Delete", () => _c.History.Delete(e.Id), 11));
        actions.Visibility = Visibility.Hidden;
        Grid.SetColumn(actions, 2);
        g.Children.Add(actions);
        g.MouseEnter += (_, _) => actions.Visibility = Visibility.Visible;
        g.MouseLeave += (_, _) => actions.Visibility = Visibility.Hidden;
        return g;
    }
}

/// Four equal columns with gaps.
sealed class UniformGrid4
{
    public readonly Grid Grid = new();
    int _n;
    public UniformGrid4()
    {
        for (var i = 0; i < 7; i++) Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 1 ? new GridLength(14) : new GridLength(1, GridUnitType.Star) });
    }
    public void Add(UIElement e) { Grid.SetColumn(e, _n * 2); Grid.Children.Add(e); _n++; }
}

// MARK: Models

public sealed class ModelsPage : IPage
{
    readonly Controller _c;
    readonly ContentControl _root = new();
    readonly Refresher _refresh;
    readonly Action _poke;
    public UIElement View => _root;

    public ModelsPage(Controller c)
    {
        _c = c;
        _refresh = new Refresher(Build);
        _poke = _refresh.Poke;
        _c.Engines.Changed += _poke;
        _c.Prefs.Changed += OnPref;
        Build();
    }

    void OnPref(string _) => _poke();

    public void Detach()
    {
        _c.Engines.Changed -= _poke;
        _c.Prefs.Changed -= OnPref;
    }

    void Build()
    {
        var body = new StackPanel();
        foreach (var e in EngineSpec.All) body.Children.Add(Card(e));
        var keep = PageBits.Outline(Setting("Keep every model loaded", "Switch instantly, using about 11 GB of GPU memory.", Switch(nameof(Prefs.KeepAllWarm))), new Thickness(24, 12, 24, 12));
        keep.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(keep);
        var where = T($"Models and their Python environments live in {Paths.Root}. Logs: {Paths.Logs}.", "Meta");
        where.Margin = new Thickness(4, 18, 0, 0);
        body.Children.Add(where);
        _root.Content = Page("Models", "Every model runs on this PC. Nothing you say leaves it.", body);
    }

    static string LatencyPhrase(double? p50) => p50 is { } v ? $"Usually {v:F0} ms" : "No dictations yet";

    UIElement Card(EngineSpec e)
    {
        var st = _c.Engines.State(e.Id);
        var inUse = _c.Prefs.EngineID == e.Id;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var radio = PageBits.Radio(inUse);
        radio.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(radio);

        var title = Row(8, T(e.Name, size: 15, weight: FontWeights.SemiBold));
        if (inUse)
            title.Children.Add(new Border
            {
                Background = Theme.B("AccentSoft"), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Child = T("In use", size: 11, weight: FontWeights.SemiBold, color: Theme.B("Accent")),
            });
        var meta = $"{LatencyPhrase(_c.History.Stats(e.Id)?.P50)} · {e.MemoryGB:F1} GB";
        var dev = _c.Engines.Device(e.Id);
        if (st.Status == EngineStatus.Ready && dev.Length > 0) meta += " · " + dev;
        var info = Col(3, title, T(e.BestAt, size: 13, color: Theme.B("Ink")), T(meta, size: 11.5, color: Theme.B("Sub")));
        if (st.Status is EngineStatus.Installing or EngineStatus.Failed or EngineStatus.Starting)
        {
            var lt = T(st.Status == EngineStatus.Starting ? "Loading…" + (e.Id.StartsWith("cohere") ? " (the first start compiles GPU kernels)" : "") : st.Label,
                       size: 11.5, color: st.Status == EngineStatus.Failed ? Theme.B("Bad") : Theme.B("Accent"), wrap: true);
            lt.Margin = new Thickness(0, 3, 0, 0);
            info.Children.Add(lt);
        }
        Grid.SetColumn(info, 1);
        g.Children.Add(info);

        UIElement action = st.Status switch
        {
            EngineStatus.NotInstalled => Btn("Install", () => _c.Engines.Install(e.Id)),
            EngineStatus.Installing => new TextBlock(),
            EngineStatus.Failed => Btn("Retry", () => { if (EngineManager.IsInstalled(e.Id)) { _c.Engines.Stop(e.Id); _c.Engines.Start(e.Id); } else _c.Engines.Install(e.Id); }),
            _ when inUse => new TextBlock(),
            _ => Btn("Use", () => _c.Prefs.EngineID = e.Id),
        };
        var right = Row(4, action);
        if (st.Status is EngineStatus.Ready or EngineStatus.Offline or EngineStatus.Starting)
        {
            var more = IconBtn("", "More", () => { });
            var menu = new ContextMenu();
            if (st.Status == EngineStatus.Offline) menu.Items.Add(MenuItem("Load now", () => _c.Engines.Start(e.Id)));
            else menu.Items.Add(MenuItem("Unload", () => _c.Engines.Stop(e.Id)));
            menu.Items.Add(MenuItem("Open log", () => OpenPath(System.IO.Path.Combine(Paths.Logs, e.Id + ".log"))));
            menu.Items.Add(MenuItem("Reinstall", () => { _c.Engines.Stop(e.Id); _c.Engines.Install(e.Id, inUse); }));
            if (!inUse) menu.Items.Add(MenuItem("Remove", () => _c.Engines.Uninstall(e.Id)));
            more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };
            right.Children.Add(more);
        }
        Grid.SetColumn(right, 2);
        right.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(right);

        var card = PageBits.Outline(g, new Thickness(22, 18, 20, 18));
        card.Margin = new Thickness(0, 0, 0, 16);
        if (!inUse && st.Status is EngineStatus.Ready or EngineStatus.Offline or EngineStatus.Starting)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, ev) => { if (ev.OriginalSource is not Button) _c.Prefs.EngineID = e.Id; };
        }
        return card;
    }

    static MenuItem MenuItem(string header, Action a)
    {
        var m = new MenuItem { Header = header };
        m.Click += (_, _) => a();
        return m;
    }

    static void OpenPath(string p)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true }); } catch { }
    }
}

// MARK: History

public sealed class HistoryPage : IPage
{
    readonly Controller _c;
    readonly Grid _root = new();
    readonly StackPanel _list = new();
    readonly ContentControl _detail = new();
    readonly TextBox _search;
    readonly Refresher _refresh;
    readonly Action _poke, _pokeDetail;
    Guid? _selected;
    readonly Dictionary<string, (string? Text, double? Ms, bool Running, bool Failed)> _bench = new();
    public UIElement View => _root;

    public HistoryPage(Controller c)
    {
        _c = c;
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ListWidth), MinWidth = 300 });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        _root.ColumnDefinitions.Add(new ColumnDefinition());

        // Same edges as every other page (48 from the side, 46 from the top); rows are inset 36 + 12 so their
        // icons and the day labels line up under the title, as on the Mac.
        var left = new DockPanel();
        var clear = Link("Clear all", ConfirmClear);
        clear.Foreground = Theme.B("Sub");
        clear.FontWeight = FontWeights.Medium;
        var head = PageBits.TwoCol(T("History", "Title"), clear);
        head.Margin = new Thickness(48, 46, 42, 16);
        DockPanel.SetDock(head, Dock.Top);
        left.Children.Add(head);
        _search = new TextBox { Padding = new Thickness(30, 0, 10, 0), MinHeight = 34, Height = 34 };
        Placeholder(_search, "Search what you said");
        var searchWrap = new Grid { Margin = new Thickness(48, 0, 48, 12) };
        searchWrap.Children.Add(_search);
        var glass = Icon("", 12, Theme.B("Sub"));
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(12, 0, 0, 0);
        glass.IsHitTestVisible = false;
        searchWrap.Children.Add(glass);
        _search.TextChanged += (_, _) => BuildList();
        DockPanel.SetDock(searchWrap, Dock.Top);
        left.Children.Add(searchWrap);
        _list.Margin = new Thickness(36, 0, 20, 24);
        left.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _root.Children.Add(left);
        // Drag the divider to resize the list, as on the Mac; the width is remembered.
        var sep = new GridSplitter
        {
            Width = 9, Margin = new Thickness(-4, 0, -4, 0), HorizontalAlignment = HorizontalAlignment.Center, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.Transparent, Cursor = Cursors.SizeWE, ShowsPreview = false,
            Template = SplitterTemplate(),
        };
        sep.DragCompleted += (_, _) => ListWidth = _root.ColumnDefinitions[0].ActualWidth;
        Grid.SetColumn(sep, 1);
        Panel.SetZIndex(sep, 10);
        _root.Children.Add(sep);
        _root.SizeChanged += (_, _) => _root.ColumnDefinitions[0].MaxWidth = Math.Max(300, _root.ActualWidth - 380);
        var right = new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(right, 2);
        _root.Children.Add(right);

        _refresh = new Refresher(() => { BuildList(); BuildDetail(); });
        _poke = _refresh.Poke;
        _pokeDetail = () => BuildDetail();
        _c.History.Changed += _poke;
        _c.History.PlaybackChanged += _pokeDetail;
        _selected = _c.History.Entries.FirstOrDefault()?.Id;
        BuildList();
        BuildDetail();
    }

    public void Detach()
    {
        _c.History.Changed -= _poke;
        _c.History.PlaybackChanged -= _pokeDetail;
        _c.History.StopPlayback();
    }

    void ConfirmClear()
    {
        if (_c.History.Entries.Count == 0) return;
        if (MessageBox.Show("Delete every dictation and its recording? This can't be undone.", "Clear history",
                            MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
            _c.History.Clear();
    }

    void BuildList()
    {
        _list.Children.Clear();
        var q = _search.Text.Trim();
        var items = _c.History.Entries.Where(e => q.Length == 0 || e.Text.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(500).ToList();
        if (items.Count == 0)
        {
            var empty = T(q.Length == 0 ? "Your dictations will appear here." : $"Nothing matches “{q}”.", size: 13.5, color: Theme.B("Faint"));
            empty.Margin = new Thickness(12, 30, 0, 0);
            _list.Children.Add(empty);
        }
        DateTime? day = null;
        foreach (var e in items)
        {
            if (day != e.Date.Date)
            {
                day = e.Date.Date;
                var label = day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : e.Date.ToString("dddd, MMMM d");
                var h = T(label, size: 11, weight: FontWeights.SemiBold, color: Theme.B("Faint"));
                h.Margin = new Thickness(12, 18, 0, 6);
                _list.Children.Add(h);
            }
            _list.Children.Add(Row(e));
        }
    }

    UIElement Row(HistoryEntry e)
    {
        var sel = _selected == e.Id;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = AppIcons.For(e.AppPath, e.AppName, 22);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(0, 1, 0, 0);
        g.Children.Add(icon);
        var t = T(e.Text, size: 13.5, wrap: true);
        t.MaxHeight = 38;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        var col = Col(4, t, T(e.Date.ToString("t"), size: 11.5, color: Theme.B("Faint")));
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        var b = new Border { Child = g, Padding = new Thickness(12, 11, 12, 11), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand, Background = sel ? Theme.B("Selected") : Brushes.Transparent };
        b.MouseEnter += (_, _) => { if (_selected != e.Id) b.Background = Theme.B("Card"); };
        b.MouseLeave += (_, _) => { if (_selected != e.Id) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, _) =>
        {
            _selected = e.Id;
            _bench.Clear();
            _c.History.StopPlayback();
            BuildList();
            BuildDetail();
        };
        return b;
    }

    void BuildDetail()
    {
        var e = _c.History.Entries.FirstOrDefault(x => x.Id == _selected);
        if (e == null)
        {
            var none = T("Select a dictation", size: 15, color: Theme.B("Faint"));
            none.HorizontalAlignment = HorizontalAlignment.Center;
            none.Margin = new Thickness(0, 200, 0, 0);
            _detail.Content = none;
            return;
        }
        var p = new StackPanel { Margin = new Thickness(48, 46, 48, 40) };
        var icon = AppIcons.For(e.AppPath, e.AppName, 18);
        icon.VerticalAlignment = VerticalAlignment.Center;
        p.Children.Add(Kit.Row(8, icon, T($"{e.AppName ?? "Unknown"} · {e.Date:dddd, MMMM d} at {e.Date:t}", size: 12.5, color: Theme.B("Sub"))));
        var text = new TextBox
        {
            Text = e.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            // The Mac shows this in Apple's New York serif. Windows has no serif that holds up at this size (Georgia
            // turns heavy and blotchy, worst on long rewritten prompts), so it uses the system UI font: larger for a
            // short quote, body size with roomy lines for long or multi-paragraph text.
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = e.Text.Length > 220 || e.Text.Contains('\n') ? 15 : 19,
            Padding = new Thickness(-2, 0, 0, 0), Margin = new Thickness(0, 16, 0, 0), Foreground = Theme.B("Ink"),
        };
        text.Template = PlainTextBox();
        TextBlock.SetLineHeight(text, text.FontSize * 1.5);
        TextOptions.SetTextFormattingMode(text, TextFormattingMode.Ideal);
        p.Children.Add(text);
        var chips = Kit.Row(0, PageBits.Chip(EngineSpec.Get(e.EngineID).Name), PageBits.Chip($"Typed in {e.LatencyMs:F0} ms"), PageBits.Chip($"{e.AudioSeconds:F1} s of audio"));
        if (e.Chunks > 1) chips.Children.Add(PageBits.Chip($"{e.Chunks} chunks"));
        chips.Margin = new Thickness(0, 16, 0, 0);
        p.Children.Add(chips);

        var hasAudio = e.HasAudio && System.IO.File.Exists(_c.History.AudioPath(e.Id));
        var playing = _c.History.PlayingID == e.Id;
        var actions = new DockPanel { Margin = new Thickness(0, 22, 0, 0), LastChildFill = false };
        actions.Children.Add(Btn("Copy", () => Copy(e.Text), icon: ""));
        if (hasAudio)
        {
            var play = Btn(playing ? "Stop" : "Play", () => { if (playing) _c.History.StopPlayback(); else _c.History.Play(e.Id); }, icon: playing ? "" : "");
            play.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(play);
        }
        var del = Btn("Delete", () => { _c.History.Delete(e.Id); _selected = _c.History.Entries.FirstOrDefault()?.Id; }, icon: "");
        DockPanel.SetDock(del, Dock.Right);
        actions.Children.Add(del);
        p.Children.Add(actions);

        if (e.RawText.Trim() != e.Text.Trim())
        {
            var raw = Col(4, T("What the model heard", size: 12, weight: FontWeights.SemiBold, color: Theme.B("Sub")), T(e.RawText, size: 13, color: Theme.B("Sub"), wrap: true));
            raw.Margin = new Thickness(0, 24, 0, 0);
            p.Children.Add(raw);
        }

        if (hasAudio)
        {
            var head = PageBits.TwoCol(Col(3, T("Benchmark other models", "H2"), T("Each model warms up on this recording first, then is timed, one model at a time.", "Meta")),
                                       Btn("Run all", () => RunAll(e)));
            head.Margin = new Thickness(0, 30, 0, 12);
            p.Children.Add(head);
            var list = new StackPanel();
            var installed = EngineSpec.All.Where(x => EngineManager.IsInstalled(x.Id)).ToList();
            for (var i = 0; i < installed.Count; i++)
            {
                var spec = installed[i];
                if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.B("Line") });
                _bench.TryGetValue(spec.Id, out var r);
                var title = T(spec.Name, size: 13, weight: FontWeights.SemiBold);
                var body = r.Failed ? T("Couldn't run this model. Check it on the Models page.", size: 13, color: Theme.B("Bad"))
                    : T(r.Text ?? (r.Running ? "" : "Not run yet"), size: 13, color: r.Text == null ? Theme.B("Faint") : Theme.B("Ink"), wrap: true);
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(Col(5, title, body));
                // Who won: 1 is the fastest, with its time underneath, right-aligned.
                FrameworkElement? right = null;
                if (r.Running) right = T("running…", size: 11.5, color: Theme.B("Accent"));
                else if (r.Ms is { } ms)
                {
                    var place = _bench.Values.Where(v => v.Ms != null).Count(v => v.Ms < ms) + 1;
                    var badge = new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right,
                        Background = place == 1 ? Theme.B("Accent") : Kit.Well,
                        Child = new TextBlock { Text = place.ToString(), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = place == 1 ? Brushes.White : Theme.B("Sub"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    };
                    var mt = T($"{ms:F0} ms", size: 11.5, color: Theme.B("Faint"));
                    mt.HorizontalAlignment = HorizontalAlignment.Right;
                    right = Col(4, badge, mt);
                }
                if (right != null)
                {
                    right.Margin = new Thickness(16, 0, 0, 0);
                    right.VerticalAlignment = VerticalAlignment.Center;
                    right.MinWidth = 56;
                    Grid.SetColumn(right, 1);
                    row.Children.Add(right);
                }
                list.Children.Add(new Border { Padding = new Thickness(18, 11, 18, 12), Child = row });
            }
            p.Children.Add(new Border { BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = list });
        }
        _detail.Content = p;
    }

    async void RunAll(HistoryEntry e)
    {
        var ids = EngineSpec.All.Where(x => EngineManager.IsInstalled(x.Id)).Select(x => x.Id).ToList();
        foreach (var id in ids) _bench[id] = (null, null, true, false);
        BuildDetail();
        foreach (var id in ids)
        {
            var r = await _c.Benchmark(e, id);
            if (_selected != e.Id) return;
            _bench[id] = r is { } x ? (x.Text, x.Ms, false, false) : (null, null, false, true);
            BuildDetail();
        }
    }

    static double ListWidth
    {
        get => double.TryParse(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Murmur", "HistoryListWidth", null) as string,
                               NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? Math.Max(300, w) : 420;
        set => Microsoft.Win32.Registry.SetValue(@"HKEY_CURRENT_USER\Software\Murmur", "HistoryListWidth", value.ToString(CultureInfo.InvariantCulture));
    }

    /// A hairline that shows an accent grip while you hover or drag it.
    static ControlTemplate SplitterTemplate()
    {
        var t = new ControlTemplate(typeof(GridSplitter));
        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetValue(FrameworkElement.WidthProperty, 1.0);
        line.SetValue(Border.BackgroundProperty, Theme.B("Line"));
        root.AppendChild(line);
        var grip = new FrameworkElementFactory(typeof(Border)) { Name = "grip" };
        grip.SetValue(FrameworkElement.WidthProperty, 5.0);
        grip.SetValue(FrameworkElement.HeightProperty, 40.0);
        grip.SetValue(Border.CornerRadiusProperty, new CornerRadius(2.5));
        grip.SetValue(Border.BackgroundProperty, Theme.B("Accent"));
        grip.SetValue(UIElement.OpacityProperty, 0.0);
        root.AppendChild(grip);
        t.VisualTree = root;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "grip"));
        t.Triggers.Add(hover);
        return t;
    }

    static ControlTemplate PlainTextBox()
    {
        var t = new ControlTemplate(typeof(TextBox));
        var sv = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        t.VisualTree = sv;
        return t;
    }
}

// MARK: Dictionary

public sealed class DictionaryPage : IPage
{
    readonly Controller _c;
    readonly ContentControl _root = new();
    public UIElement View => _root;

    public DictionaryPage(Controller c) { _c = c; Build(); }
    public void Detach() { }

    void Build()
    {
        var prefs = _c.Prefs;
        var words = prefs.VocabularyWords.ToList();
        var chips = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var w in words)
        {
            var x = new Button { Style = Theme.S("IconButton"), Width = 16, Height = 16, Content = Icon("", 8, Theme.B("Sub")), ToolTip = "Remove" };
            var word = w;
            x.Click += (_, _) => { prefs.VocabularyWords = words.Where(v => v != word).ToArray(); Build(); };
            chips.Children.Add(new Border
            {
                Background = Theme.B("AccentSoft"), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 6, 8, 6), Margin = new Thickness(0, 0, 8, 8),
                Child = Kit.Row(6, T(w, size: 13, weight: FontWeights.SemiBold), x),
            });
        }
        var add = new TextBox { Width = 300 };
        Placeholder(add, "Add a word or name");
        var addBtn = Btn("Add", () => { });
        void Commit()
        {
            var v = add.Text.Trim().Trim(',');
            if (v.Length == 0 || words.Any(x => x.Equals(v, StringComparison.OrdinalIgnoreCase))) return;
            prefs.VocabularyWords = words.Append(v).ToArray();
            Build();
        }
        addBtn.Click += (_, _) => Commit();
        add.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        addBtn.IsEnabled = false;
        add.TextChanged += (_, _) => addBtn.IsEnabled = add.Text.Trim().Length > 0;
        var addRow = Kit.Row(10, add, addBtn);
        addRow.Margin = new Thickness(0, words.Count > 0 ? 8 : 16, 0, 0);
        var yours = Col(0, T("Your words", "H2"), Spaced(T("Kept capitalized as written, and given to Whisper as a hint.", "Meta"), 4));
        if (words.Count > 0) yours.Children.Add(chips);
        yours.Children.Add(addRow);

        var sugg = _c.History.VocabularySuggestions(new HashSet<string>(words.Select(w => w.ToLowerInvariant())), 8);
        if (sugg.Count > 0)
        {
            var sp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var s in sugg)
            {
                var b = Btn("+ " + s, () => { prefs.VocabularyWords = words.Append(s).ToArray(); Build(); });
                b.Margin = new Thickness(0, 0, 8, 8);
                sp.Children.Add(b);
            }
            yours.Children.Add(Spaced(T("Suggested from what you've said", size: 13, weight: FontWeights.Medium, color: Theme.B("Sub")), 18));
            yours.Children.Add(sp);
        }

        var reps = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var r in prefs.Replacements)
        {
            var rep = r;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            var from = Field(r.From, v => { rep.From = v; prefs.Replacements = prefs.Replacements.ToList(); }, "Heard");
            var to = Field(r.To, v => { rep.To = v; prefs.Replacements = prefs.Replacements.ToList(); }, "Write");
            g.Children.Add(from);
            var arrow = Icon("", 12, Theme.B("Faint"));
            arrow.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(arrow, 1); g.Children.Add(arrow);
            Grid.SetColumn(to, 2); g.Children.Add(to);
            var del = IconBtn("", "Delete", () => { prefs.Replacements = prefs.Replacements.Where(x => x.Id != rep.Id).ToList(); Build(); }, 12);
            del.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(del, 3); g.Children.Add(del);
            reps.Children.Add(g);
        }
        var addRep = MenuLink("Add replacement", caret: false);
        addRep.Click += (_, _) => { prefs.Replacements = prefs.Replacements.Append(new Replacement()).ToList(); Build(); };
        addRep.HorizontalAlignment = HorizontalAlignment.Left;
        addRep.Margin = new Thickness(-6, 0, 0, 0);
        reps.Children.Add(addRep);
        var replacements = Col(0, T("Replacements", "H2"), Spaced(T("When a model hears the left side, Murmur writes the right side.", "Meta"), 4), reps);

        var body = new StackPanel();
        body.Children.Add(Spaced(PageBits.Outline(yours), 0, 20));
        body.Children.Add(PageBits.Outline(replacements));
        _root.Content = Page("Dictionary", "Names and terms Murmur should always get right.", body);
    }

    static T2 Spaced<T2>(T2 e, double top, double bottom = 0) where T2 : FrameworkElement
    {
        e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, bottom);
        return e;
    }
}

// MARK: Snippets

public sealed class SnippetsPage : IPage
{
    readonly Controller _c;
    readonly ContentControl _root = new();
    Guid? _focusNew;
    public UIElement View => _root;

    public SnippetsPage(Controller c) { _c = c; Build(); }
    public void Detach() { }

    void Build()
    {
        var prefs = _c.Prefs;
        var body = new StackPanel();
        foreach (var s in prefs.Snippets)
        {
            var sn = s;
            var trigger = new TextBox { Text = s.Trigger, FontSize = 15, FontWeight = FontWeights.SemiBold, Background = Brushes.Transparent, Padding = new Thickness(2, 0, 2, 0), MinHeight = 26 };
            Placeholder(trigger, "e.g. meeting link");
            trigger.Background = Brushes.Transparent;
            trigger.TextChanged += (_, _) => { sn.Trigger = trigger.Text; prefs.Snippets = prefs.Snippets.ToList(); if (trigger.Text.Length > 0) trigger.Background = Brushes.Transparent; };
            var text = Field(s.Text, v => { sn.Text = v; prefs.Snippets = prefs.Snippets.ToList(); }, "The text Murmur types", multiline: true);
            text.Height = 80;
            text.Margin = new Thickness(0, 12, 0, 0);
            var uses = _c.History.Entries.Count(e => TextPipeline.SnippetFor(e.RawText, new[] { sn }) != null);
            var say = T("Say", size: 12.5, color: Theme.B("Sub"));
            say.VerticalAlignment = VerticalAlignment.Center;
            var head = new DockPanel();
            var del = IconBtn("", "Delete", () => { prefs.Snippets = prefs.Snippets.Where(x => x.Id != sn.Id).ToList(); Build(); }, 12);
            DockPanel.SetDock(del, Dock.Right);
            head.Children.Add(del);
            if (uses > 0)
            {
                var u = T(uses == 1 ? "used once" : $"used {uses} times", size: 11.5, color: Theme.B("Faint"));
                u.VerticalAlignment = VerticalAlignment.Center;
                u.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(u, Dock.Right);
                head.Children.Add(u);
            }
            head.Children.Add(say);
            trigger.Margin = new Thickness(8, 0, 12, 0);
            head.Children.Add(trigger);
            var card = PageBits.Outline(Col(0, head, text));
            card.Margin = new Thickness(0, 0, 0, 20);
            body.Children.Add(card);
            if (_focusNew == sn.Id) { trigger.Loaded += (_, _) => trigger.Focus(); _focusNew = null; }
        }
        var add = Btn("New snippet", () =>
        {
            var s = new Snippet();
            _focusNew = s.Id;
            prefs.Snippets = prefs.Snippets.Append(s).ToList();
            Build();
        }, icon: "");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(add);
        _root.Content = Page("Snippets", "Say a phrase on its own, and Murmur types the saved text instead.", body);
    }
}

// MARK: Style

public sealed class StylePage : IPage
{
    readonly Controller _c;
    readonly MainWindow _w;
    readonly ContentControl _root = new();
    public UIElement View => _root;

    public StylePage(Controller c, MainWindow w) { _c = c; _w = w; Build(); }

    static T2? FindParent<T2>(DependencyObject d) where T2 : DependencyObject
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x)) if (x is T2 t) return t;
        return null;
    }
    public void Detach() { }

    void Build()
    {
        var prefs = _c.Prefs;
        var body = new StackPanel();
        var head = Col(4, T("Default style", "H2"), T("Used in every app that isn't listed below. Click to choose.", "Meta"));
        head.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Add(head);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        // The default is one of four: Casual, Formal, Raw, Prompt.
        var styles = new[] { WritingStyle.Casual, WritingStyle.Formal, WritingStyle.Raw, WritingStyle.Prompt }.ToList();
        for (var i = 0; i < styles.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition());
            var s = styles[i];
            var sel = prefs.DefaultStyle == s;
            var top = PageBits.TwoCol(T(s.Label(), size: 15, weight: FontWeights.SemiBold), PageBits.Radio(sel));
            var sample = new Border
            {
                Background = sel ? Brushes.White : Theme.B("Well"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 12, 0, 0),
                Child = T(s.Example(), size: 14, color: Theme.B("Ink")),
            };
            ((TextBlock)sample.Child).FontFamily = (FontFamily)Application.Current.FindResource("TitleFont");
            var inner = Col(4, top, T(s.Detail(), size: 12.5, color: Theme.B("Sub"), wrap: true), sample);
            if (s == WritingStyle.Prompt)
            {
                var edit = Link("Edit the prompt  ›", () => _w.Navigate(NavPage.Settings, "AI"));
                edit.HorizontalAlignment = HorizontalAlignment.Left;
                edit.Margin = new Thickness(-6, 10, 0, -6);
                inner.Children.Add(edit);
            }
            var card = new Border
            {
                BorderBrush = sel ? new SolidColorBrush(Color.FromRgb(0xD9, 0xCF, 0xF5)) : Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Background = sel ? new SolidColorBrush(Color.FromRgb(0xF4, 0xF1, 0xFD)) : Brushes.White, Padding = new Thickness(20, 16, 20, 18),
                Margin = new Thickness(0, 0, 0, 16), Cursor = Cursors.Hand,
                Child = inner,
            };
            card.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return; prefs.DefaultStyle = s; Build(); };
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, (i % 2) * 2);
            grid.Children.Add(card);
        }
        body.Children.Add(grid);

        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        for (var i = 0; i < prefs.AppStyles.Count; i++)
        {
            var a = prefs.AppStyles[i];
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(0, 0, 0, 0) });
            var g = new Grid { Height = 54 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            var path = _c.History.Entries.FirstOrDefault(e => string.Equals(e.Exe, a.Exe, StringComparison.OrdinalIgnoreCase) && e.AppPath != null)?.AppPath ?? RunningPath(a.Exe);
            var icon = AppIcons.For(path, a.AppName, 24);
            icon.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(icon);
            var name = Col(1, T(a.AppName, size: 14, weight: FontWeights.Medium), T(a.Exe, size: 11, color: Theme.B("Faint")));
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 1); g.Children.Add(name);
            var app = a;
            var combo = Combo(StyleInfo.All.Select(s => (s.Label(), s)), () => app.Style, v => { app.Style = v; prefs.AppStyles = prefs.AppStyles.ToList(); }, 150);
            combo.MinWidth = 150;
            combo.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(combo, 2); g.Children.Add(combo);
            var rm = IconBtn("", "Remove", () => { prefs.AppStyles = prefs.AppStyles.Where(x => x.Id != app.Id).ToList(); Build(); }, 12);
            rm.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(rm, 3); g.Children.Add(rm);
            list.Children.Add(g);
        }
        var addApp = MenuLink("Add an app");
        var menu = new ContextMenu();
        foreach (var (exe, nm, _) in Candidates().Where(x => prefs.AppStyles.All(a => !a.Exe.Equals(x.Exe, StringComparison.OrdinalIgnoreCase))))
        {
            var mi = new MenuItem { Header = $"{nm}  ({exe})" };
            mi.Click += (_, _) => { prefs.AppStyles = prefs.AppStyles.Append(new AppStyle { Exe = exe, AppName = nm, Style = WritingStyle.Casual }).ToList(); Build(); };
            menu.Items.Add(mi);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Dictate into an app first, or open it", IsEnabled = false });
        addApp.Click += (_, _) => { menu.PlacementTarget = addApp; menu.IsOpen = true; };
        addApp.HorizontalAlignment = HorizontalAlignment.Left;
        addApp.Margin = new Thickness(-6, 10, 0, 0);
        list.Children.Add(addApp);
        var perApp = PageBits.Outline(Col(0, T("Per-app styles", "H2"), Spaced(T("These apps override the default.", "Meta"), 4), list));
        perApp.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(perApp);
        _root.Content = Page("Style", "Write differently in each app: relaxed in chat, polished in email, untouched in code.", body);
    }

    static T2 Spaced<T2>(T2 e, double top) where T2 : FrameworkElement { e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom); return e; }

    static string? RunningPath(string exe)
    {
        try
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(exe);
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
                using (p) { try { return p.MainModule?.FileName; } catch { } }
        }
        catch { }
        return null;
    }

    /// Apps you've dictated into, then apps with a window open now.
    List<(string Exe, string Name, string? Path)> Candidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "murmur.exe", "explorer.exe", "applicationframehost.exe" };
        var list = new List<(string, string, string?)>();
        foreach (var e in _c.History.Entries)
            if (e.Exe is { Length: > 0 } x && seen.Add(x)) list.Add((x, e.AppName ?? x, e.AppPath));
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrEmpty(p.MainWindowTitle)) continue;
                    var path = p.MainModule?.FileName;
                    if (path == null) continue;
                    var exe = System.IO.Path.GetFileName(path).ToLowerInvariant();
                    if (seen.Add(exe)) list.Add((exe, ForegroundApp.FriendlyName(path), path));
                }
                catch { }
            }
        }
        return list.Take(30).ToList();
    }
}
