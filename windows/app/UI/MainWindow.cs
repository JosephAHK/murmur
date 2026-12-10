using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Murmur.Kit;

namespace Murmur;

public enum NavPage { Home, Models, History, Dictionary, Snippets, Style, Settings }

/// The main window: a sidebar and one page at a time.
public sealed class MainWindow : Window
{
    readonly Controller _c;
    readonly ContentControl _content = new();
    readonly Dictionary<NavPage, RadioButton> _nav = new();
    readonly StackPanel _hold = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _status = new();
    readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    IPage? _page;
    public NavPage Current { get; private set; } = NavPage.Home;

    static readonly (NavPage Page, string Label, string Glyph)[] Items =
    {
        (NavPage.Home, "Home", ""), (NavPage.Models, "Models", ""), (NavPage.History, "History", ""),
        (NavPage.Dictionary, "Dictionary", ""), (NavPage.Snippets, "Snippets", ""),
        (NavPage.Style, "Style", ""), (NavPage.Settings, "Settings", ""),
    };

    public MainWindow(Controller c)
    {
        _c = c;
        Title = "Murmur";
        Width = 1080; Height = 760; MinWidth = 820; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.B("Page");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Murmur;component/Assets/Murmur.png"));
        WindowLook.Apply(this);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // Sidebar
        var side = new DockPanel { Margin = new Thickness(14, 22, 14, 16) };
        var logo = Row(10,
            new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Murmur;component/Assets/Murmur.png")), Width = 26, Height = 26 },
            T("Murmur", size: 18, weight: FontWeights.Bold));
        logo.Margin = new Thickness(10, 0, 0, 24);
        DockPanel.SetDock(logo, Dock.Top);
        side.Children.Add(logo);

        var foot = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        _status.FontSize = 12;
        _status.FontWeight = FontWeights.SemiBold;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        statusRow.Children.Add(_dot);
        statusRow.Children.Add(_status);
        foot.Children.Add(statusRow);
        foot.Children.Add(_hold);
        DockPanel.SetDock(foot, Dock.Bottom);
        side.Children.Add(foot);

        var nav = new StackPanel();
        foreach (var (page, label, glyph) in Items)
        {
            var rb = new RadioButton { Style = Theme.S("NavButton"), GroupName = "nav" };
            var ic = Icon(glyph, 15, Theme.B("Ink"));
            ic.Width = 22;
            rb.Content = Row(8, ic, T(label));
            var p = page;
            rb.Checked += (_, _) => Navigate(p);
            _nav[page] = rb;
            nav.Children.Add(rb);
        }
        side.Children.Add(nav);
        root.Children.Add(side);

        // The white panel the pages sit in
        var panel = new Border
        {
            Background = Brushes.White, BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = _content, Margin = new Thickness(0, 10, 10, 10),
            ClipToBounds = true,
        };
        Grid.SetColumn(panel, 1);
        root.Children.Add(panel);
        Content = root;

        _c.PropertyChanged += (_, _) => UpdateFooter();
        _c.Engines.Changed += UpdateFooter;
        _c.Prefs.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Prefs.Hotkey) or nameof(Prefs.EngineID)) UpdateFooter(); };
        UpdateFooter();
        _nav[NavPage.Home].IsChecked = true;
        Closed += (_, _) => _page?.Detach();
    }

    void UpdateFooter()
    {
        _hold.Children.Clear();
        var hold = T("Hold", size: 12, color: Theme.B("Sub"));
        hold.Margin = new Thickness(0, 0, 6, 0);
        hold.VerticalAlignment = VerticalAlignment.Center;
        _hold.Children.Add(hold);
        _hold.Children.Add(KeyCaps(_c.Prefs.Hotkey, small: true));
        var to = T("to talk", size: 12, color: Theme.B("Sub"));
        to.VerticalAlignment = VerticalAlignment.Center;
        _hold.Children.Add(to);
        var e = EngineSpec.Get(_c.Prefs.EngineID);
        var st = _c.Engines.State(e.Id);
        _status.Text = st.Status == EngineStatus.Ready ? e.Name : $"{e.Name} · {st.Label}";
        _dot.Fill = st.Status switch
        {
            EngineStatus.Ready => new SolidColorBrush(Color.FromRgb(52, 199, 89)),
            EngineStatus.Starting or EngineStatus.Installing => new SolidColorBrush(Color.FromRgb(234, 179, 8)),
            EngineStatus.Failed => Theme.B("Bad"),
            _ => new SolidColorBrush(Color.FromRgb(190, 190, 190)),
        };
    }

    public void Navigate(NavPage p)
    {
        if (_nav[p].IsChecked != true) { _nav[p].IsChecked = true; return; }  // Checked handler comes back here
        _page?.Detach();
        Current = p;
        _page = p switch
        {
            NavPage.Home => new HomePage(_c, this),
            NavPage.Models => new ModelsPage(_c),
            NavPage.History => new HistoryPage(_c),
            NavPage.Dictionary => new DictionaryPage(_c),
            NavPage.Snippets => new SnippetsPage(_c),
            NavPage.Style => new StylePage(_c),
            _ => new SettingsPage(_c, this),
        };
        _content.Content = _page.View;
    }
}

public interface IPage
{
    UIElement View { get; }
    void Detach();
}
