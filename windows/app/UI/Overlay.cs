using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Murmur;

public enum OverlayKind { Hidden, Listening, Loading, Transcribing, Rewriting, Done, Message, Error }

public sealed record OverlayState(OverlayKind Kind, string Text = "", int Ms = 0)
{
    public static readonly OverlayState Hidden = new(OverlayKind.Hidden);
    public static readonly OverlayState Listening = new(OverlayKind.Listening);
    public static readonly OverlayState Transcribing = new(OverlayKind.Transcribing);
    public static readonly OverlayState Rewriting = new(OverlayKind.Rewriting);
    public static OverlayState Loading(string name) => new(OverlayKind.Loading, name);
    public static OverlayState Done(int ms) => new(OverlayKind.Done, "", ms);
    public static OverlayState Message(string m) => new(OverlayKind.Message, m);
    public static OverlayState Error(string m) => new(OverlayKind.Error, m);
}

/// The floating pill at the bottom of the screen with the pointer. Click-through and never activated,
/// so it never steals focus from the field you're dictating into.
public sealed class OverlayController
{
    readonly OverlayWindow _w = new();
    DispatcherTimer? _hide;
    OverlayState _state = OverlayState.Hidden;
    double _peak = 0.02;
    long _lastLevelTicks;
    public OverlayState State => _state;
    public event Action? StateChanged;

    public OverlayController()
    {
        // Warm the window once at launch; afterwards the pill only changes opacity.
        _w.Opacity = 0;
        _w.Show();
    }

    public void Set(OverlayState s, double? hideAfter = null)
    {
        _hide?.Stop();
        if (s.Kind == OverlayKind.Listening)
        {
            _w.SetLocked(false);  // every new dictation starts unlocked; a double-tap sets it after
            _w.SetPartial("");
            _w.ResetLevels();
            _peak = 0.02;
        }
        var wasHidden = _state.Kind == OverlayKind.Hidden;
        _state = s;
        StateChanged?.Invoke();
        if (s.Kind == OverlayKind.Hidden)
        {
            _w.Opacity = 0;
            _w.SetLocked(false);
            return;
        }
        _w.Render(s);
        _w.PlaceOnActiveMonitor();
        _w.Opacity = 1;
        if (wasHidden) _w.PopIn();
        if (hideAfter is { } h)
        {
            _hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(h) };
            _hide.Tick += (_, _) => { _hide?.Stop(); Set(OverlayState.Hidden); };
            _hide.Start();
        }
    }

    public void SetLocked(bool locked) => _w.SetLocked(locked);
    public void SetPartial(string text) => _w.SetPartial(_state.Kind == OverlayKind.Listening ? text : "");

    /// From the recorder thread: at most 40 updates a second reach the UI.
    public void PushLevel(float rms)
    {
        var now = Environment.TickCount64;
        if (now - _lastLevelTicks < 25) return;
        _lastLevelTicks = now;
        _peak = Math.Max(Math.Max(_peak * 0.995, rms), 0.02);
        var norm = Math.Min(1, Math.Pow(rms / _peak, 0.7));
        _w.Dispatcher.BeginInvoke(() => _w.PushLevel(norm), DispatcherPriority.Render);
    }
}

sealed class OverlayWindow : Window
{
    const double W = 640, H = 170;
    readonly Border _pill;
    readonly StackPanel _row;
    readonly Border _partialBox;
    readonly TextBlock _partial;
    readonly Rectangle[] _bars = new Rectangle[28];
    readonly double[] _levels = new double[28];
    readonly StackPanel _barsPanel;
    readonly TextBlock _lock;
    readonly ScaleTransform _scale = new(1, 1);
    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly FontFamily Ui = new("Segoe UI Variable Text, Segoe UI");

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Width = W; Height = H;
        Left = -10000; Top = -10000;

        _barsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 22 };
        for (var i = 0; i < _bars.Length; i++)
        {
            _bars[i] = new Rectangle { Width = 2.5, Height = 3, RadiusX = 1.25, RadiusY = 1.25, Fill = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Center };
            _barsPanel.Children.Add(_bars[i]);
        }
        _lock = new TextBlock { Text = "", FontFamily = Icons, FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(205, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _pill = new Border
        {
            Height = 32, CornerRadius = new CornerRadius(16), Padding = new Thickness(15, 0, 15, 0),
            Background = new SolidColorBrush(Color.FromArgb(222, 18, 18, 20)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, Child = _row,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.35 },
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _scale,
        };
        _partial = new TextBlock { FontFamily = Ui, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 540 };
        _partialBox = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 0, 8),
            Background = new SolidColorBrush(Color.FromArgb(184, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Center,
            Child = _partial, Visibility = Visibility.Collapsed,
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 14) };
        stack.Children.Add(_partialBox);
        stack.Children.Add(_pill);
        Content = new Grid { Children = { stack } };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        var ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW);
    }

    public void PlaceOnActiveMonitor()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        Native.GetCursorPos(out var pt);
        var mon = Native.MonitorFromPoint(pt, 2 /* nearest */);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return;
        var scale = 1.0;
        if (Native.GetDpiForMonitor(mon, 0, out var dpi, out _) == 0) scale = dpi / 96.0;
        var wa = mi.rcWork;
        var pw = (int)Math.Round(W * scale);
        var ph = (int)Math.Round(H * scale);
        var x = wa.Left + (wa.Right - wa.Left - pw) / 2;
        var y = wa.Bottom - ph;
        // Taskbars that don't reserve space (auto-hide, custom taskbars) leave the work area at the screen edge:
        // keep the pill clear of where they draw.
        if (wa.Bottom >= mi.rcMonitor.Bottom) y -= (int)Math.Round(52 * scale);
        Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, pw, ph, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void PopIn()
    {
        var d = new Duration(TimeSpan.FromMilliseconds(170));
        var ease = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.85, 1, d) { EasingFunction = ease });
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.85, 1, d) { EasingFunction = ease });
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(120))));
    }

    bool _locked;
    public void SetLocked(bool locked)
    {
        _locked = locked;
        if (_row.Children.Contains(_barsPanel)) Render(OverlayState.Listening);
    }

    public void SetPartial(string text)
    {
        if (string.IsNullOrEmpty(text)) { _partialBox.Visibility = Visibility.Collapsed; return; }
        _partial.Text = text.Length > 110 ? "…" + text[^110..] : text;
        _partialBox.Visibility = Visibility.Visible;
    }

    public void ResetLevels()
    {
        Array.Clear(_levels);
        foreach (var b in _bars) b.Height = 3;
    }

    public void PushLevel(double v)
    {
        Array.Copy(_levels, 1, _levels, 0, _levels.Length - 1);
        _levels[^1] = v;
        for (var i = 0; i < _bars.Length; i++) _bars[i].Height = 3 + _levels[i] * 17;
    }

    static TextBlock PillText(string s, Brush? color = null) => new()
    {
        Text = s, FontFamily = Ui, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
        Foreground = color ?? Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520,
    };

    static TextBlock Icon(string glyph, Color c, double size = 11) => new()
    {
        Text = glyph, FontFamily = Icons, FontSize = size, Foreground = new SolidColorBrush(c),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0),
    };

    static UIElement Dots()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 3; i++)
        {
            var e = new Ellipse { Width = 5, Height = 5, Fill = Brushes.White, Margin = new Thickness(2.5, 0, 2.5, 0), Opacity = 0.3 };
            var a = new DoubleAnimation(0.3, 1, new Duration(TimeSpan.FromMilliseconds(400)))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(130 * i),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            e.BeginAnimation(OpacityProperty, a);
            p.Children.Add(e);
        }
        return p;
    }

    public void Render(OverlayState s)
    {
        _row.Children.Clear();
        switch (s.Kind)
        {
            case OverlayKind.Listening:
                if (_locked) _row.Children.Add(_lock);
                _row.Children.Add(_barsPanel);
                break;
            case OverlayKind.Loading:
                _row.Children.Add(Dots());
                var t = PillText($"Loading {s.Text}…");
                t.Margin = new Thickness(8, 0, 0, 0);
                _row.Children.Add(t);
                break;
            case OverlayKind.Transcribing:
                _row.Children.Add(Dots());
                break;
            case OverlayKind.Rewriting:
                _row.Children.Add(new TextBlock { Text = "✦", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(191, 173, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
                _row.Children.Add(PillText("Writing prompt"));
                var d = Dots();
                ((FrameworkElement)d).Margin = new Thickness(8, 0, 0, 0);
                _row.Children.Add(d);
                break;
            case OverlayKind.Done:
                _row.Children.Add(Icon("", Color.FromRgb(74, 222, 128), 11));
                _row.Children.Add(PillText($"{s.Ms} ms"));
                break;
            case OverlayKind.Message:
                _row.Children.Add(PillText(s.Text));
                break;
            case OverlayKind.Error:
                _row.Children.Add(Icon("", Color.FromRgb(251, 146, 60), 11));
                _row.Children.Add(PillText(s.Text));
                break;
        }
    }
}
