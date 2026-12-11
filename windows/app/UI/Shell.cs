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
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) TogglePanel();
        };
        _tray.ContextMenuStrip = BuildMenu();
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

    /// The right-click menu, with the icon column every Windows menu has: icons for the actions, and the tick
    /// for the model in use.
    Forms.ContextMenuStrip BuildMenu()
    {
        var px = Forms.SystemInformation.SmallIconSize.Width;
        var m = new Forms.ContextMenuStrip
        {
            ShowImageMargin = true, ShowCheckMargin = false, Font = new Font("Segoe UI", 9f),
            ImageScalingSize = new System.Drawing.Size(px, px), RenderMode = Forms.ToolStripRenderMode.System,
        };
        var appIcon = new Icon(_idleIcon, px, px).ToBitmap();
        var gear = Glyph('\uE713', px);
        var history = Glyph('\uE81C', px);
        var quit = Glyph('\uE7E8', px);
        m.Opening += (_, _) =>
        {
            m.Items.Clear();
            var open = new Forms.ToolStripMenuItem("Open Murmur", appIcon, (_, _) => ShowHome()) { Font = new Font(m.Font, System.Drawing.FontStyle.Bold) };
            m.Items.Add(open);
            m.Items.Add(new Forms.ToolStripMenuItem("History", history, (_, _) => ShowHome(NavPage.History)));
            m.Items.Add(new Forms.ToolStripMenuItem("Settings", gear, (_, _) => ShowHome(NavPage.Settings)));
            m.Items.Add(new Forms.ToolStripSeparator());
            foreach (var e in EngineSpec.All)
            {
                var st = _c.Engines.State(e.Id);
                var item = new Forms.ToolStripMenuItem(e.Name + (st.Status == EngineStatus.NotInstalled ? "  (not installed)" : ""))
                {
                    Checked = _c.Prefs.EngineID == e.Id,   // drawn in the icon column
                    Enabled = st.Status != EngineStatus.NotInstalled,
                };
                var id = e.Id;
                item.Click += (_, _) => _c.Prefs.EngineID = id;
                m.Items.Add(item);
            }
            m.Items.Add(new Forms.ToolStripSeparator());
            m.Items.Add(new Forms.ToolStripMenuItem("Quit Murmur", quit, (_, _) => Quit()));
        };
        return m;
    }

    /// A Segoe Fluent / MDL2 icon glyph as a small bitmap, in the menu's text colour.
    static Bitmap Glyph(char glyph, int px)
    {
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var family = new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }
            .FirstOrDefault(f => new System.Drawing.Text.InstalledFontCollection().Families.Any(x => x.Name == f)) ?? "Segoe UI Symbol";
        using var font = new Font(family, px * 0.72f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.FromArgb(51, 51, 51));
        var size = g.MeasureString(glyph.ToString(), font, PointF.Empty, StringFormat.GenericTypographic);
        g.DrawString(glyph.ToString(), font, brush, (px - size.Width) / 2, (px - size.Height) / 2, StringFormat.GenericTypographic);
        return bmp;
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
    public void ShowMenu() =>
        typeof(Forms.NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(_tray, null);

    public void TogglePanel()
    {
        _panel ??= new TrayPanel(_c, this);
        if (_panel.IsVisible) _panel.Hide();
        else _panel.ShowNearTray();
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
