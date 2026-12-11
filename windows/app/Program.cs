using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Murmur;

public static class Program
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// Second launches ask the first to show its window, then exit.
    // Per data folder, so a test copy (MURMUR_HOME) runs beside the real one.
    static string InstanceKey
    {
        get
        {
            uint h = 2166136261;  // FNV-1a: stable across processes (string.GetHashCode isn't)
            foreach (var ch in Paths.Root.ToLowerInvariant()) { h ^= ch; h *= 16777619; }
            return "Local\\Murmur.Windows." + h.ToString("x8");
        }
    }
    static string InstanceName => InstanceKey + ".Instance";
    static string ShowEventName => InstanceKey + ".Show";

    [STAThread]
    public static int Main(string[] args)
    {
        var selftest = args.Contains("--selftest");
        var benchText = args.Contains("--bench-text");
        if (selftest || benchText)
        {
            AttachConsole(-1);  // print to the terminal that started us
            Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        if (args.Contains("--uninstall")) return Installer.Uninstall();
        if (!selftest && !benchText && !Installer.EnsureInstalled(args)) return 0;  // handed over to the installed copy
        Paths.Prepare();
        Prefs.Load();

        if (benchText) { SelfTest.BenchText(); return 0; }

        Mutex? single = null;
        EventWaitHandle? showEvent = null;
        if (!selftest)
        {
            single = new Mutex(true, InstanceName, out var first);
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            if (!first)
            {
                // "Murmur.exe --page models" opens that page in the running copy.
                var i = Array.IndexOf(args, "--page");
                try { System.IO.File.WriteAllText(System.IO.Path.Combine(Paths.Root, "show-page"), i >= 0 && i + 1 < args.Length ? args[i + 1] : ""); } catch { }
                showEvent.Set();
                return 0;
            }
        }

        // WPF's Direct3D path draws blank windows on some setups (virtual display adapters, remote sessions).
        // Murmur's windows are simple, so software rendering costs nothing noticeable. MURMUR_GPU_RENDER=1 opts back in.
        if (Environment.GetEnvironmentVariable("MURMUR_GPU_RENDER") != "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Install(app);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write($"unhandled: {e.Exception}");
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"fatal: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write($"unobserved: {e.Exception}"); e.SetObserved(); };

        var exit = 0;
        app.Startup += async (_, _) =>
        {
            var c = new Controller(app.Dispatcher);
            if (selftest)
            {
                try { exit = await SelfTest.Run(args.Where(a => !a.StartsWith("--")).ToArray()); }
                catch (Exception e) { Console.WriteLine(e); exit = 2; }
                app.Shutdown(exit);
                return;
            }
            c.Boot();
            var shell = new Shell(c);
            shell.Start(background: args.Contains("--background"));
            // Second launches (Start menu, desktop shortcut) bring the window up.
            var t = new Thread(() =>
            {
                while (showEvent!.WaitOne())
                {
                    NavPage? page = null;
                    var req = "";
                    try
                    {
                        var f = System.IO.Path.Combine(Paths.Root, "show-page");
                        if (System.IO.File.Exists(f)) req = System.IO.File.ReadAllText(f).Trim();
                        if (Enum.TryParse<NavPage>(req, true, out var p)) page = p;
                        System.IO.File.Delete(f);
                    }
                    catch { }
                    if (req.StartsWith("simulate:")) app.Dispatcher.BeginInvoke(() => c.SimulateDictation(req.Substring(9)));
                    else if (req.StartsWith("install:")) app.Dispatcher.BeginInvoke(() => c.Engines.Install(req.Substring(8)));
                    else if (req == "gesture-test") app.Dispatcher.BeginInvoke(c.RunGestureTest);
                    else if (req == "sound-check") app.Dispatcher.BeginInvoke(Sounds.Check);
                    else if (req == "sound-test") app.Dispatcher.BeginInvoke(async () => { Sounds.PlayStart(); await Task.Delay(600); Sounds.PlayStop(); });
                    else if (req == "tray-click-test") app.Dispatcher.BeginInvoke(shell.TrayClickTest);
                    else if (req == "menu") app.Dispatcher.BeginInvoke(shell.ShowMenu);
                    else if (req == "panel") app.Dispatcher.BeginInvoke(shell.TogglePanel);
                    else app.Dispatcher.BeginInvoke(() => shell.ShowHome(page));
                }
            }) { IsBackground = true, Name = "murmur.instance" };
            t.Start();
        };
        app.Exit += (_, _) => { if (!selftest) Controller.Shared?.Shutdown(); };
        app.Run();
        GC.KeepAlive(single);
        return exit;
    }
}
