using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Murmur;

/// Where engines, models, logs and history live:
///  - MURMUR_HOME, if set
///  - %LOCALAPPDATA%\Murmur otherwise
/// Engine sources ship inside the exe and are unpacked into <root>\engines, keeping installed venvs.
public static class Paths
{
    public static readonly string Root = InitRoot();

    static string InitRoot()
    {
        var env = Environment.GetEnvironmentVariable("MURMUR_HOME");
        return !string.IsNullOrWhiteSpace(env)
            ? Path.GetFullPath(env)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Murmur");
    }

    public static string Engines => Path.Combine(Root, "engines");
    public static string Logs => Path.Combine(Root, "logs");
    public static string History => Path.Combine(Root, "history");
    public static string Bench => Path.Combine(Root, "bench");
    public static string Cache => Path.Combine(Root, "cache");
    public static string Models => Path.Combine(Root, "models", "hf");
    public static string Settings => Path.Combine(Root, "settings.json");

    /// Files whose change means the engine must be reinstalled.
    static readonly string[] InstallInputs = { "requirements.txt", "models.txt", "torch.txt", "gpu.txt", "cpu.txt" };

    /// Engines whose source files changed in this Prepare (an app update): they must be restarted on the new code.
    public static readonly System.Collections.Generic.HashSet<string> ChangedEngines = new();

    public static void Prepare()
    {
        foreach (var d in new[] { Root, Engines, Logs, History, Cache })
            Directory.CreateDirectory(d);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("engines/", StringComparison.Ordinal)))
        {
            var rel = name.Substring("engines/".Length).Replace('\\', '/');
            var dst = Path.Combine(Engines, rel.Replace('/', Path.DirectorySeparatorChar));
            using var s = asm.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var data = ms.ToArray();
            if (File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(data)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            var file = Path.GetFileName(dst);
            if (File.Exists(dst))
            {
                var top = rel.Contains('/') ? rel[..rel.IndexOf('/')] : "*";   // shared files (engine_http.py…) affect every engine
                ChangedEngines.Add(top);
            }
            if (File.Exists(dst) && InstallInputs.Contains(file))
            {
                var marker = Path.Combine(Path.GetDirectoryName(dst)!, ".installed");
                if (File.Exists(marker)) File.Delete(marker);
                Log.Write($"engine inputs changed: {rel}; marked for reinstall");
            }
            File.WriteAllBytes(dst, data);
        }
    }
}

/// Appends a line to <root>\logs\murmur.log. Events only, never what you said.
public static class Log
{
    static readonly object Gate = new();

    public static void Write(string s)
    {
        var line = $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss.fff} {s}{Environment.NewLine}";
        lock (Gate)
        {
            try
            {
                var path = Path.Combine(Paths.Logs, "murmur.log");
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 4_000_000)
                {
                    File.Copy(path, path + ".1", true);
                    File.WriteAllText(path, "");
                }
                File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch { /* logging must never take the app down */ }
        }
    }
}
