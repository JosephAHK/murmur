using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Murmur.Kit;

namespace Murmur;

/// First run: microphone, model, shortcut. Dark, like the macOS welcome window.
public sealed class WelcomeWindow : Window
{
    readonly Controller _c;
    readonly StackPanel _body = new() { Margin = new Thickness(30, 26, 30, 24) };
    readonly Refresher _refresh;
    static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
    static readonly Brush Fg = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
    static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xA8));
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59));

    public WelcomeWindow(Controller c)
    {
        _c = c;
        Title = "Welcome to Murmur";
        Width = 580;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Icon = new BitmapImage(new Uri("pack://application:,,,/Murmur;component/Assets/Murmur.png"));
        SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var on = 1;
            Native.DwmSetWindowAttribute(h, 20, ref on, 4);  // dark title bar
        };
        Content = _body;
        _refresh = new Refresher(Build);
        _c.Engines.Changed += _refresh.Poke;
        _c.PropertyChanged += (_, _) => _refresh.Poke();
        _c.Audio.StateChanged += () => Dispatcher.BeginInvoke(_refresh.Poke);
        Closed += (_, _) => _c.Engines.Changed -= _refresh.Poke;
        // The default model (Parakeet) starts installing straight away: nothing to click, nothing else downloaded.
        if (_c.Engines.State(_c.Prefs.EngineID).Status == EngineStatus.NotInstalled) _c.Engines.Install(_c.Prefs.EngineID);
        Build();
    }

    bool _finishing;

    /// Done: mark setup finished, close, open Home.
    void Finish()
    {
        if (!IsLoaded) return;
        _c.Prefs.Onboarded = true;
        Close();
        Shell.Current.ShowHome(NavPage.Home);
    }

    TextBlock W(string s, double size = 13, FontWeight? weight = null, Brush? color = null)
    {
        var t = T(s, size: size, weight: weight, color: color ?? Fg, wrap: true);
        return t;
    }

    void Build()
    {
        _body.Children.Clear();
        var logo = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Murmur;component/Assets/Murmur.png")), Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Top };
        var head = Row(14, logo, Col(2, W("Murmur", 26, FontWeights.Bold), W("Local, instant dictation. Nothing leaves this PC.", 13, color: Dim)));
        head.Margin = new Thickness(0, 0, 0, 22);
        _body.Children.Add(head);

        var micOk = _c.Audio.IsRunning && !_c.Audio.AccessDenied;
        _body.Children.Add(Step(micOk, "Microphone",
            micOk ? $"To hear you. Using {_c.Audio.ActiveDeviceName}; it stays ready so recording starts the moment you press."
                  : _c.Audio.AccessDenied ? "Windows is blocking desktop apps from the microphone. Turn on “Let desktop apps access your microphone”."
                  : "To hear you. Plug in or turn on a microphone.",
            micOk ? null : Btn(_c.Audio.AccessDenied ? "Open settings" : "Try again", () => { if (_c.Audio.AccessDenied) Controller.OpenMicPrivacySettings(); else _c.Audio.Restart(); })));

        var id = _c.Prefs.EngineID;
        var spec = EngineSpec.Get(id);
        var st = _c.Engines.State(id);
        var modelOk = st.Status == EngineStatus.Ready;
        var detail = st.Status switch
        {
            EngineStatus.Ready => $"{spec.Name} is ready. Switch any time from the tray icon.",
            EngineStatus.Installing => st.Detail,
            EngineStatus.Starting => $"Loading {spec.Name}…",
            EngineStatus.Failed => st.Label,
            _ => $"Setting up {spec.Name}: about 2.5 GB, into its own folder. No Python needed.",
        };
        UIElement? modelAction = st.Status switch
        {
            EngineStatus.Failed => Btn("Retry", () => _c.Engines.Install(id)),
            _ => null,
        };
        _body.Children.Add(Step(modelOk, "Model", detail, modelAction, busy: st.Status is EngineStatus.Installing or EngineStatus.Starting));

        _body.Children.Add(Step(true, "Shortcut", $"Hold {_c.Prefs.Hotkey.Label} to talk. Change it any time in Settings.", null));

        _body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), Margin = new Thickness(0, 6, 0, 16) });
        _body.Children.Add(W($"Hold {_c.Prefs.Hotkey.Label} and talk; let go and the text appears where your cursor is. Double-tap to go hands-free. Esc cancels."));
        // No button: once all three are green it moves on to Home by itself, after a beat to see the ticks.
        if (micOk && modelOk && !_finishing)
        {
            _finishing = true;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            t.Tick += (_, _) => { t.Stop(); Finish(); };
            t.Start();
        }
    }

    UIElement Step(bool ok, string title, string detail, UIElement? action, bool busy = false)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement mark = ok
            ? new Grid { Width = 18, Height = 18, Children = { new System.Windows.Shapes.Ellipse { Fill = Green }, new TextBlock { Text = "", FontFamily = Theme.IconFont, FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } }
            : new System.Windows.Shapes.Ellipse { Width = 18, Height = 18, Stroke = busy ? Theme.B("Accent") : Dim, StrokeThickness = 1.5 };
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.HorizontalAlignment = HorizontalAlignment.Left;
        mark.Margin = new Thickness(0, 1, 0, 0);
        g.Children.Add(mark);
        var text = Col(3, W(title, 14, FontWeights.SemiBold), W(detail, 12.5, color: Dim));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        if (action != null)
        {
            if (action is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(16, 0, 0, 0); }
            Grid.SetColumn(action, 2);
            g.Children.Add(action);
        }
        return g;
    }
}
