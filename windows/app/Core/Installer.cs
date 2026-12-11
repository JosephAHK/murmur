using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Murmur;

/// The release is one exe. Run from Downloads (or anywhere), it installs itself for the current user — no admin,
/// no prerequisites — then relaunches from there:
///   %LOCALAPPDATA%\Programs\Murmur\Murmur.exe, a Start menu shortcut, an "Apps & features" entry, open at login.
/// `Murmur.exe --uninstall` (what Apps & features runs) removes it again.
/// Tests can redirect it with MURMUR_INSTALL_DIR and skip all registry/shortcut changes with MURMUR_NO_REGISTRY=1.
public static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Murmur";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string InstallDir => Environment.GetEnvironmentVariable("MURMUR_INSTALL_DIR") is { Length: > 0 } d
        ? Path.GetFullPath(d)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Murmur");

    public static string InstalledExe => Path.Combine(InstallDir, "Murmur.exe");
    static bool NoRegistry => Environment.GetEnvironmentVariable("MURMUR_NO_REGISTRY") == "1";
    static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Murmur.lnk");
    static string DesktopShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Murmur.lnk");

    /// Returns false when this process handed over to the installed copy and should exit.
    public static bool EnsureInstalled(string[] args)
    {
        var self = Environment.ProcessPath ?? "";
        if (self.Length == 0 || Environment.GetEnvironmentVariable("MURMUR_NO_SELF_INSTALL") == "1") return true;
        // Developer builds run in place.
        if (self.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) || self.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(Path.GetFullPath(self), InstalledExe, StringComparison.OrdinalIgnoreCase))
        {
            Register(firstInstall: false);  // repair a missing shortcut or uninstall entry
            return true;
        }

        // Never downgrade: an older download opens the newer installed copy instead. Same or newer replaces it.
        var mine = typeof(Installer).Assembly.GetName().Version ?? new Version(0, 0);
        if (File.Exists(InstalledExe) && System.Version.TryParse(FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion, out var theirs) && theirs > mine)
        {
            Log.Write($"installed {theirs} is newer than this {mine}; opening it instead");
            try { Process.Start(new ProcessStartInfo(InstalledExe, args) { UseShellExecute = false, WorkingDirectory = InstallDir }); } catch { return true; }
            return false;
        }
        try
        {
            Directory.CreateDirectory(InstallDir);
            StopInstalledCopy();
            CopyWithRetry(self, InstalledExe);
            try { File.Delete(InstalledExe + ":Zone.Identifier"); } catch { }  // the "downloaded from the internet" mark
            var first = !NoRegistry && Registry.CurrentUser.OpenSubKey(UninstallKey) == null;
            Register(firstInstall: first);
            Log.Write($"installed {Version} to {InstallDir} (from {Path.GetDirectoryName(self)})");
            Process.Start(new ProcessStartInfo(InstalledExe, args.Where(a => a != "--installed").Append("--installed")) { UseShellExecute = false, WorkingDirectory = InstallDir });
            return false;
        }
        catch (Exception e)
        {
            // Installing is a convenience: if anything blocks it (policy, antivirus), just run from here.
            Log.Write($"self-install failed, running in place: {e.Message}");
            return true;
        }
    }

    static void CopyWithRetry(string from, string to)
    {
        for (var i = 0; ; i++)
        {
            try { File.Copy(from, to, true); return; }
            catch (IOException) when (i < 20) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(250); }
        }
    }

    /// An older installed copy may be running: ask it to quit, then make sure.
    static void StopInstalledCopy()
    {
        foreach (var p in Process.GetProcessesByName("Murmur"))
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    if (!string.Equals(p.MainModule?.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase)) continue;
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1500)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
        }
    }

    static void Register(bool firstInstall)
    {
        if (NoRegistry) return;
        try
        {
            if (!File.Exists(ShortcutPath)) CreateShortcut(ShortcutPath, InstalledExe, "Hold a key, talk, let go.");
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Murmur");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "Murmur");
                k.SetValue("DisplayIcon", InstalledExe);
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
                k.SetValue("URLInfoAbout", "https://github.com/JosephAHK/murmur");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }
            // Desktop icon and startup are added once per install (remembered in the uninstall entry), so deleting the
            // icon or turning off "Open at login" isn't undone on the next launch.
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                if (k.GetValue("DesktopIconAdded") == null)
                {
                    if (!File.Exists(DesktopShortcutPath)) CreateShortcut(DesktopShortcutPath, InstalledExe, "Hold a key, talk, let go.");
                    k.SetValue("DesktopIconAdded", 1, RegistryValueKind.DWord);
                }
                // Dictation only works while Murmur runs: on by default, off any time in Settings › General.
                if (k.GetValue("StartupAdded") == null)
                {
                    using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                        run.SetValue("Murmur", $"\"{InstalledExe}\" --background");
                    k.SetValue("StartupAdded", 1, RegistryValueKind.DWord);
                }
            }
        }
        catch (Exception e) { Log.Write($"register: {e.Message}"); }
    }

    static void CreateShortcut(string lnk, string target, string description)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) return;
        dynamic shell = Activator.CreateInstance(t)!;
        dynamic sc = shell.CreateShortcut(lnk);
        sc.TargetPath = target;
        sc.WorkingDirectory = Path.GetDirectoryName(target);
        sc.Description = description;
        sc.IconLocation = target + ",0";
        sc.Save();
    }

    /// `Murmur.exe --uninstall`
    public static int Uninstall()
    {
        var data = Paths.Root;
        var size = 0.0;
        try { size = new DirectoryInfo(data).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1e9; } catch { }
        var preset = Environment.GetEnvironmentVariable("MURMUR_UNINSTALL_ANSWER");  // tests: "yes" | "no"
        var answer = preset == "yes" ? MessageBoxResult.Yes : preset == "no" ? MessageBoxResult.No : MessageBox.Show(
            $"Remove Murmur from this PC?\n\nAlso delete its models, history and settings ({size:F1} GB in {data})?\n\n" +
            "Yes: remove everything.   No: remove the app, keep the models.   Cancel: do nothing.",
            "Uninstall Murmur", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return 1;

        // Stop the speech engines and any running Murmur.
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) })
            foreach (var e in EngineSpec.All)
                try { http.PostAsync($"http://127.0.0.1:{e.Port}/shutdown", new ByteArrayContent(Array.Empty<byte>())).Wait(1500); } catch { }
        foreach (var p in Process.GetProcessesByName("Murmur"))
            using (p)
            {
                try
                {
                    if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase))
                    { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
        Thread.Sleep(800);

        if (!NoRegistry)
        {
            try { using var run = Registry.CurrentUser.OpenSubKey(RunKey, true); run?.DeleteValue("Murmur", false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { File.Delete(ShortcutPath); } catch { }
            try { File.Delete(DesktopShortcutPath); } catch { }
        }
        if (answer == MessageBoxResult.Yes)
        {
            // Engines can take a moment to release their files after exiting: retry for a few seconds.
            for (var i = 0; i < 20 && Directory.Exists(data); i++)
            {
                try { Directory.Delete(data, true); }
                catch { Thread.Sleep(300); }
            }
        }
        // The running exe can't delete itself: a hidden shell removes the folder (and any data left) once we've exited.
        var dir = InstallDir;
        var also = answer == MessageBoxResult.Yes && Directory.Exists(data) ? $" & rmdir /s /q \"{data}\"" : "";
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{dir}\"{also}") { CreateNoWindow = true, UseShellExecute = false });
        return 0;
    }
}
