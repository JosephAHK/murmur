using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Murmur;

public static class Theme
{
    public static void Install(Application app)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Murmur;component/UI/Theme.xaml", UriKind.Absolute),
        });
    }

    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static Style S(string key) => (Style)Application.Current.FindResource(key);
    public static FontFamily IconFont => (FontFamily)Application.Current.FindResource("IconFont");
}

/// Tiny builders for the code-defined pages.
public static class Kit
{
    public static TextBlock T(string text, string? style = null, Brush? color = null, double? size = null, FontWeight? weight = null, bool wrap = false)
    {
        var t = new TextBlock { Text = text };
        if (style != null) t.Style = Theme.S(style);
        if (color != null) t.Foreground = color;
        if (size != null) t.FontSize = size.Value;
        if (weight != null) t.FontWeight = weight.Value;
        if (wrap) t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    public static TextBlock Icon(string glyph, double size = 14, Brush? color = null) =>
        new() { Text = glyph, Style = Theme.S("Icon"), FontSize = size, Foreground = color ?? Theme.B("Sub") };

    public static StackPanel Row(double gap, params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement fe && i > 0) fe.Margin = new Thickness(fe.Margin.Left + gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            if (children[i] is FrameworkElement f2 && f2.VerticalAlignment == VerticalAlignment.Stretch) f2.VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(children[i]);
        }
        return p;
    }

    public static StackPanel Col(double gap, params UIElement[] children)
    {
        var p = new StackPanel();
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement fe && i > 0) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + gap, fe.Margin.Right, fe.Margin.Bottom);
            p.Children.Add(children[i]);
        }
        return p;
    }

    public static Border Card(UIElement content, bool outline = false, Thickness? padding = null)
    {
        var b = new Border { Style = Theme.S(outline ? "OutlineCard" : "CardBorder"), Child = content };
        if (padding != null) b.Padding = padding.Value;
        return b;
    }

    public static Button Btn(string text, Action onClick, bool accent = false, string? icon = null)
    {
        object content = text;
        if (icon != null)
        {
            var ic = Icon(icon, 12, accent ? Brushes.White : Theme.B("Ink"));
            ic.Margin = new Thickness(0, 1, 7, 0);
            content = Row(0, ic, T(text, color: accent ? Brushes.White : Theme.B("Ink"), size: 13, weight: accent ? FontWeights.SemiBold : FontWeights.Medium));
        }
        var b = new Button { Content = content };
        if (accent) b.Style = Theme.S("AccentButton");
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Button Link(string text, Action onClick)
    {
        var b = new Button { Content = text, Style = Theme.S("LinkButton") };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// An accent "+ Label ⌄" link for menus: real icons, centred on the text (a text caret sits low on the baseline).
    public static Button MenuLink(string text, bool caret = true)
    {
        var plus = Icon("\uE710", 11, Theme.B("Accent"));
        plus.Margin = new Thickness(0, 1, 7, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(plus);
        var label = T(text, size: 13.5, weight: FontWeights.SemiBold, color: Theme.B("Accent"));
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        if (caret)
        {
            var chev = Icon("\uE70D", 9, Theme.B("Accent"));
            chev.Margin = new Thickness(6, 2, 0, 0);
            row.Children.Add(chev);
        }
        return new Button { Style = Theme.S("LinkButton"), Content = row };
    }

    public static Button IconBtn(string glyph, string tip, Action onClick, double size = 13)
    {
        var b = new Button { Style = Theme.S("IconButton"), Content = Icon(glyph, size), ToolTip = tip };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// A switch bound two-way to a Prefs property.
    public static CheckBox Switch(string prefsProperty)
    {
        var c = new CheckBox { Style = Theme.S("Switch") };
        c.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(prefsProperty) { Source = Prefs.Shared, Mode = BindingMode.TwoWay });
        return c;
    }

    public static CheckBox Switch(Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { Style = Theme.S("Switch"), IsChecked = get() };
        c.Click += (_, _) => set(c.IsChecked == true);
        return c;
    }

    /// Title and explanation on the left, the control on the right.
    public static Grid Setting(string title, string? detail, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        left.Children.Add(T(title, size: 14));
        if (detail != null) { var d = T(detail, "Meta"); d.Margin = new Thickness(0, 2, 0, 0); left.Children.Add(d); }
        g.Children.Add(left);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// A titled group of settings rows in an outlined card, hairlines between rows (the macOS Settings look).
    public static StackPanel Group(string? title, params UIElement[] rows)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        if (title != null)
        {
            var t = T(title, size: 12.5, weight: FontWeights.SemiBold, color: Theme.B("Sub"));
            t.Margin = new Thickness(4, 0, 0, 8);
            outer.Children.Add(t);
        }
        var inner = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) inner.Children.Add(new Border { Height = 1, Background = Theme.B("Line") });
            var r = new Border { Padding = new Thickness(0, 6, 0, 6), Child = rows[i] };
            inner.Children.Add(r);
        }
        outer.Children.Add(new Border
        {
            BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 4, 20, 4), Background = Brushes.White, Child = inner,
        });
        return outer;
    }

    public static Border Hairline() => new() { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(0, 4, 0, 4) };

    public static ComboBox Combo<T>(IEnumerable<(string Label, T Value)> items, Func<T> get, Action<T> set, double width = 240)
    {
        var list = items.ToList();
        var c = new ComboBox { Width = width };
        foreach (var (label, _) in list) c.Items.Add(new ComboBoxItem { Content = label });
        var cur = get();
        c.SelectedIndex = Math.Max(0, list.FindIndex(x => EqualityComparer<T>.Default.Equals(x.Value, cur)));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(list[c.SelectedIndex].Value); };
        return c;
    }

    public static TextBox Field(string text, Action<string> onChange, string? placeholder = null, double? width = null, bool multiline = false)
    {
        var t = new TextBox { Text = text };
        if (width != null) t.Width = width.Value;
        if (multiline)
        {
            t.AcceptsReturn = true;
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalContentAlignment = VerticalAlignment.Top;
            t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        t.TextChanged += (_, _) => onChange(t.Text);
        if (placeholder != null) Placeholder(t, placeholder);
        return t;
    }

    /// Grey hint text inside an empty box, drawn on an adorner so the box keeps its own background.
    public static void Placeholder(TextBox t, string hint)
    {
        void Attach()
        {
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(t);
            if (layer == null) return;
            var a = new HintAdorner(t, hint);
            layer.Add(a);
            t.TextChanged += (_, _) => a.InvalidateVisual();
            t.SizeChanged += (_, _) => a.InvalidateVisual();
        }
        if (t.IsLoaded) Attach(); else t.Loaded += (_, _) => Attach();
    }

    sealed class HintAdorner : System.Windows.Documents.Adorner
    {
        readonly TextBox _t;
        readonly string _hint;
        public HintAdorner(TextBox t, string hint) : base(t) { _t = t; _hint = hint; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            if (_t.Text.Length > 0) return;
            var ft = new FormattedText(_hint, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(_t.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), _t.FontSize, Theme.B("Faint"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            // Start exactly where typed text starts (the caret's spot), so the cursor sits before the hint, not inside it.
            var r = _t.GetRectFromCharacterIndex(0);
            double x, y;
            if (r.IsEmpty || double.IsInfinity(r.X)) { x = _t.Padding.Left + 3; y = _t.AcceptsReturn ? _t.Padding.Top + 1 : (_t.ActualHeight - ft.Height) / 2; }
            else { x = r.X + 1; y = r.Top + (r.Height - ft.Height) / 2; }
            dc.DrawText(ft, new Point(x, y));
        }
    }

    public static readonly Brush Well = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));  // tinted wells (chips, badges), not inputs

    public static Border KeyCap(string key, bool small = false) => new()
    {
        Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xD6, 0xD6)), BorderThickness = new Thickness(1, 1, 1, 1.5),
        CornerRadius = new CornerRadius(5), Padding = small ? new Thickness(5, 0, 5, 1) : new Thickness(7, 1, 7, 2),
        Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = T(key, size: small ? 11 : 12, weight: FontWeights.SemiBold),
    };

    public static StackPanel KeyCaps(HotkeySpec spec, bool small = false)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var k in spec.DisplayKeys) p.Children.Add(KeyCap(k, small));
        return p;
    }

    public static ScrollViewer Page(string title, string? subtitle, UIElement body)
    {
        // Like the Mac pages: content fills the panel at any width, 48 pt from the sides.
        var col = new StackPanel { Margin = new Thickness(48, 46, 48, 40) };
        col.Children.Add(T(title, "Title"));
        if (subtitle != null) { var s = T(subtitle, "Meta", size: 13.5); s.Margin = new Thickness(0, 8, 0, 0); col.Children.Add(s); }
        if (body is FrameworkElement fe) fe.Margin = new Thickness(0, 26, 0, 0);
        col.Children.Add(body);
        var g = new Grid();
        g.Children.Add(col);
        return new ScrollViewer { Content = g, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Tag = col };
    }

    public static StackPanel Section(string title, string? detail = null)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        p.Children.Add(T(title, "H2"));
        if (detail != null) { var d = T(detail, "Meta"); d.Margin = new Thickness(0, 3, 0, 0); p.Children.Add(d); }
        return p;
    }

    public static void Copy(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return; }
            catch { System.Threading.Thread.Sleep(20); }
        }
    }

    public static string Ago(DateTime d)
    {
        var s = DateTime.Now - d;
        if (s.TotalMinutes < 1) return "just now";
        if (s.TotalHours < 1) return $"{(int)s.TotalMinutes} min ago";
        if (d.Date == DateTime.Today) return d.ToString("t");
        if (d.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + d.ToString("t");
        return d.ToString("MMM d, t");
    }
}

/// Re-runs a refresh when any of the given sources change (UI thread, coalesced).
public sealed class Refresher
{
    readonly Action _refresh;
    bool _queued;
    public Refresher(Action refresh) => _refresh = refresh;

    public void Poke()
    {
        if (_queued) return;
        _queued = true;
        Application.Current.Dispatcher.BeginInvoke(() => { _queued = false; _refresh(); }, System.Windows.Threading.DispatcherPriority.Background);
    }
}
