using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Murmur;

/// Owns the tray icon and the app's windows.
public sealed class Shell
{
    public static Shell Current { get; private set; } = null!;
    readonly Controller _c;
    readonly Forms.NotifyIcon _tray;
    readonly Icon _idleIcon, _recIcon;
    MainWindow? _main;
    TrayPanel? _panel;
    WelcomeWindow? _welcome;

    public Shell(Controller c)
    {
        Current = this;
        _c = c;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Murmur.ico")!;
        var size = Forms.SystemInformation.SmallIconSize;
        _idleIcon = new Icon(s, size);
        _recIcon = Badge(_idleIcon, Color.FromArgb(239, 68, 68));
        _tray = new Forms.NotifyIcon { Icon = _idleIcon, Text = "Murmur", Visible = false };
        // Left or right click: the panel, like the Mac menu-bar icon. (It replaces the old right-click menu.)
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right) TogglePanel();
        };
        _c.PropertyChanged += OnControllerChanged;
        _c.Engines.Changed += UpdateTooltip;
    }

    /// The tray icon with a coloured dot in the corner, for "recording".
    static Icon Badge(Icon baseIcon, Color dot)
    {
        using var bmp = baseIcon.ToBitmap();
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var d = bmp.Width * 0.5f;
            using var white = new SolidBrush(Color.White);
            using var red = new SolidBrush(dot);
            g.FillEllipse(white, bmp.Width - d - 1, bmp.Height - d - 1, d + 1, d + 1);
            g.FillEllipse(red, bmp.Width - d, bmp.Height - d, d - 1, d - 1);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        Native.DestroyIcon(h);
        return icon;
    }

    public void Start(bool background)
    {
        _tray.Visible = true;
        UpdateTooltip();
        if (!_c.Prefs.Onboarded) ShowWelcome();
        else if (_c.Prefs.OpenHomeAtLaunch && !background) ShowHome();
    }

    void OnControllerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Controller.Phase))
        {
            _tray.Icon = _c.Phase == Phase.Recording ? _recIcon : _idleIcon;
            UpdateTooltip();
        }
    }

    void UpdateTooltip()
    {
        var e = EngineSpec.Get(_c.Prefs.EngineID);
        var st = _c.Engines.State(e.Id);
        var phase = _c.Phase switch { Phase.Recording => "Listening…", Phase.Transcribing => "Transcribing…", _ => st.Label };
        var text = $"Murmur · {phase}\n{e.Name}\nHold {_c.Prefs.Hotkey.Label} to talk";
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    /// Opens the right-click menu where the pointer is (for `--page menu`).
    public void ShowMenu() => TogglePanel();

    // MARK: tray-click test (`Murmur.exe --page tray-click-test`)

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NOTIFYICONIDENTIFIER { public uint cbSize; public IntPtr hWnd; public uint uID; public Guid guidItem; }
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out Native.RECT rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    /// Clicks Murmur's own tray icon for real (open, close, open, close) and writes the panel's event timeline to
    /// logs\panel-trace.txt. The pointer is put back where it was.
    public async void TrayClickTest()
    {
        var log = new System.Collections.Generic.List<string>();
        try
        {
            var f = typeof(Forms.NotifyIcon).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
            var win = f.First(x => typeof(Forms.NativeWindow).IsAssignableFrom(x.FieldType)).GetValue(_tray) as Forms.NativeWindow;
            var idField = f.First(x => x.Name.Contains("id", StringComparison.OrdinalIgnoreCase) && (x.FieldType == typeof(int) || x.FieldType == typeof(uint)));
            var nid = new NOTIFYICONIDENTIFIER
            {
                cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
                hWnd = win!.Handle, uID = Convert.ToUInt32(idField.GetValue(_tray)),
            };
            var hr = Shell_NotifyIconGetRect(ref nid, out var r);
            if (hr != 0) { log.Add($"tray icon not found (0x{hr:x8}); it may be in the overflow area"); return; }
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            log.Add($"tray icon at {r.Left},{r.Top}-{r.Right},{r.Bottom}");
            Native.GetCursorPos(out var back);
            TrayPanel.TraceLog = log;
            foreach (var step in new[] { "click 1 (open)", "click 2 (close)", "click 3 (open)", "click 4 (close)" })
            {
                log.Add($"--- {step}");
                SetCursorPos(x, y);
                mouse_event(0x01, 0, 0, 0, UIntPtr.Zero);  // a real move, so the taskbar sees the hover
                await System.Threading.Tasks.Task.Delay(60);
                mouse_event(0x02, 0, 0, 0, UIntPtr.Zero);  // left down
                mouse_event(0x04, 0, 0, 0, UIntPtr.Zero);  // left up
                SetCursorPos(back.X, back.Y);
                await System.Threading.Tasks.Task.Delay(900);
                log.Add($"    panel visible: {_panel?.IsVisible == true}");
            }
        }
        catch (Exception e) { log.Add("error: " + e.Message); }
        finally
        {
            TrayPanel.TraceLog = null;
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Logs, "panel-trace.txt"), log);
        }
    }

    /// Where the tray icon is on screen (pixels), or null if Windows won't say (e.g. it's in the overflow area).
    public Native.RECT? TrayIconRect()
    {
        try
        {
            var f = typeof(Forms.NotifyIcon).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
            var win = f.First(x => typeof(Forms.NativeWindow).IsAssignableFrom(x.FieldType)).GetValue(_tray) as Forms.NativeWindow;
            var idField = f.First(x => x.Name.Contains("id", StringComparison.OrdinalIgnoreCase) && (x.FieldType == typeof(int) || x.FieldType == typeof(uint)));
            var nid = new NOTIFYICONIDENTIFIER { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONIDENTIFIER>(), hWnd = win!.Handle, uID = Convert.ToUInt32(idField.GetValue(_tray)) };
            return Shell_NotifyIconGetRect(ref nid, out var r) == 0 ? r : null;
        }
        catch { return null; }
    }

    public void TogglePanel()
    {
        _panel ??= new TrayPanel(_c, this);
        if (_panel.IsVisible) _panel.Hide();
        else if (!_panel.JustHidden) _panel.ShowNearTray();
    }

    public void ShowHome(NavPage? page = null)
    {
        _panel?.Hide();
        if (_main == null)
        {
            _main = new MainWindow(_c);
            _main.Closed += (_, _) => _main = null;
        }
        if (page is { } p) _main.Navigate(p);
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ShowWelcome()
    {
        if (_welcome == null)
        {
            _welcome = new WelcomeWindow(_c);
            _welcome.Closed += (_, _) => _welcome = null;
        }
        _welcome.Show();
        _welcome.Activate();
    }

    public void Quit()
    {
        _tray.Visible = false;
        _tray.Dispose();
        Application.Current.Shutdown();
    }
}

/// Light caption bar on Windows 11, matching the page colour.
public static class WindowLook
{
    public static void Apply(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            var off = 0;
            Native.DwmSetWindowAttribute(h, 20, ref off, 4);            // DWMWA_USE_IMMERSIVE_DARK_MODE = light
            var caption = 0x00FAFAFA;                                     // COLORREF (BGR) #FAFAFA
            Native.DwmSetWindowAttribute(h, 35, ref caption, 4);         // DWMWA_CAPTION_COLOR (Windows 11)
        };
    }
}
