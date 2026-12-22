using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Murmur;

public sealed record EngineSpec(string Id, string Name, string Detail, int BasePort, double MemoryGB, string BestAt)
{
    /// MURMUR_PORT_OFFSET shifts every engine's port, so a test copy never collides with a running Murmur.
    public static readonly int PortOffset = int.TryParse(Environment.GetEnvironmentVariable("MURMUR_PORT_OFFSET"), out var o) ? o : 0;
    public int Port => BasePort + PortOffset;

    public static readonly EngineSpec[] All =
    {
        new("parakeet", "NVIDIA Parakeet TDT v2", "600M · fp32 · ONNX Runtime · English", 8712, 2.5,
            "The fastest here, and loads in seconds. English only."),
        new("cohere-nano", "Cohere Transcribe 2 Nano", "450M · bf16 · CUDA · 14 languages", 8713, 1.3,
            "Fast and multilingual. Reaches full speed a few minutes after starting."),
        new("cohere-2", "Cohere Transcribe 2", "full size · bf16 · CUDA · 14 languages", 8714, 5.0,
            "The most accurate. Needs more memory; reaches full speed a few minutes after starting."),
        new("whisper", "Whisper large-v3-turbo", "809M · fp16 · CTranslate2 · 99 languages", 8711, 2.0,
            "99 languages, and takes your Dictionary as a hint."),
    };

    public static EngineSpec Get(string id) => All.FirstOrDefault(e => e.Id == id) ?? All[0];
}

public enum EngineStatus { NotInstalled, Installing, Offline, Starting, Ready, Failed }

public readonly record struct EngineState(EngineStatus Status, string Detail = "")
{
    public static readonly EngineState NotInstalled = new(EngineStatus.NotInstalled);
    public static readonly EngineState Offline = new(EngineStatus.Offline);
    public static readonly EngineState Starting = new(EngineStatus.Starting);
    public static readonly EngineState Ready = new(EngineStatus.Ready);

    public string Label => Status switch
    {
        EngineStatus.NotInstalled => "Not installed",
        EngineStatus.Installing => Detail,
        EngineStatus.Offline => "Off",
        EngineStatus.Starting => "Loading…",
        EngineStatus.Ready => "Ready",
        EngineStatus.Failed => "Failed: " + Detail,
        _ => "",
    };
}

public sealed class EngineException : Exception
{
    public EngineException(string m) : base(m) { }
}

/// Starts, stops and talks to the engine servers in <root>\engines\<id>. An engine already listening on its
/// port (started by bench.py or by hand) is adopted. All state changes happen on the UI thread.
public sealed class EngineManager
{
    readonly Dictionary<string, EngineState> _states = new();
    readonly Dictionary<string, Process> _procs = new();
    readonly Dictionary<string, string> _devices = new();
    readonly HashSet<string> _optimizing = new();
    readonly System.Windows.Threading.DispatcherTimer _timer;
    public event Action? Changed;

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 4,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(2),
    }) { Timeout = TimeSpan.FromSeconds(180) };

    static readonly HttpClient HealthHttp = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromMilliseconds(500) })
    { Timeout = TimeSpan.FromMilliseconds(800) };

    public EngineManager()
    {
        foreach (var e in EngineSpec.All) _states[e.Id] = IsInstalled(e.Id) ? EngineState.Offline : EngineState.NotInstalled;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => PollAll();
        _timer.Start();
        PollAll();
    }

    public EngineState State(string id) => _states.TryGetValue(id, out var s) ? s : EngineState.Offline;
    public string Device(string id) => _devices.TryGetValue(id, out var d) ? d : "";

    /// Ready and answering, with a faster (compiled) version of the model still loading behind it.
    public bool IsOptimizing(string id) => _optimizing.Contains(id);

    void SetState(string id, EngineState s)
    {
        if (_states.TryGetValue(id, out var old) && old == s) return;
        _states[id] = s;
        Changed?.Invoke();
    }

    public static bool IsInstalled(string id) => File.Exists(Path.Combine(Paths.Engines, id, ".installed"));

    bool _polling;

    public async void PollAll()
    {
        if (_polling) return;
        _polling = true;
        try { await Task.WhenAll(EngineSpec.All.Select(Poll)); }
        finally { _polling = false; }
    }

    /// Asks the engine itself, for when the last known state may be stale.
    public Task Refresh(string id) => Poll(EngineSpec.Get(id));

    async Task<EngineState> Poll(EngineSpec e)
    {
        EngineState? health = null;
        try
        {
            using var doc = JsonDocument.Parse(await HealthHttp.GetStringAsync($"http://127.0.0.1:{e.Port}/health"));
            var r = doc.RootElement;
            if (r.TryGetProperty("device", out var dev) && dev.ValueKind == JsonValueKind.String) _devices[e.Id] = dev.GetString() ?? "";
            if (r.TryGetProperty("optimizing", out var opt) && opt.ValueKind == JsonValueKind.True) _optimizing.Add(e.Id);
            else _optimizing.Remove(e.Id);
            if (r.GetProperty("ready").GetBoolean()) health = EngineState.Ready;
            else if (r.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                health = new EngineState(EngineStatus.Failed, err.GetString() ?? "error");
            else health = EngineState.Starting;
        }
        catch { _optimizing.Remove(e.Id); /* not listening */ }

        var cur = State(e.Id);
        if (cur.Status == EngineStatus.Installing) return cur;
        EngineState s;
        if (health is { } h) s = h;
        else if (!IsInstalled(e.Id)) s = EngineState.NotInstalled;
        else if (_procs.TryGetValue(e.Id, out var p) && !p.HasExited) s = EngineState.Starting;
        else if (cur.Status == EngineStatus.Failed) s = cur;
        else s = EngineState.Offline;
        SetState(e.Id, s);
        return s;
    }

    /// Runs engines\install.ps1 <id> (venv + pinned packages + model download), then starts it.
    public void Install(string id, bool thenStart = true)
    {
        if (State(id).Status == EngineStatus.Installing) return;
        SetState(id, new EngineState(EngineStatus.Installing, "Preparing…"));
        var logPath = Path.Combine(Paths.Logs, $"install-{id}.log");
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Paths.Engines, "install.ps1"), id })
            psi.ArgumentList.Add(a);
        psi.Environment["MURMUR_HOME"] = Paths.Root;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        try
        {
            var log = new StreamWriter(logPath, false, Encoding.UTF8) { AutoFlush = true };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            void OnLine(string? line)
            {
                if (line == null) return;
                lock (log) log.WriteLine(line);
                if (line.StartsWith("STEP ", StringComparison.Ordinal))
                {
                    var step = line.Substring(5);
                    ui.BeginInvoke(() => { if (State(id).Status == EngineStatus.Installing) SetState(id, new EngineState(EngineStatus.Installing, step)); });
                }
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Exited += (_, _) => ui.BeginInvoke(() =>
            {
                p.WaitForExit();
                lock (log) log.Dispose();
                Log.Write($"install {id} exit={p.ExitCode}");
                if (p.ExitCode == 0 && IsInstalled(id))
                {
                    SetState(id, EngineState.Offline);
                    if (thenStart) Start(id);
                }
                else SetState(id, new EngineState(EngineStatus.Failed, $"install failed (see logs\\install-{id}.log)"));
            });
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }
        catch (Exception e)
        {
            SetState(id, new EngineState(EngineStatus.Failed, "couldn't run install.ps1: " + e.Message));
        }
    }

    public void Start(string id)
    {
        var s = State(id);
        if (s.Status is EngineStatus.Ready or EngineStatus.Starting or EngineStatus.Installing) return;
        if (!IsInstalled(id)) { SetState(id, EngineState.NotInstalled); return; }
        // Already running (left from a previous launch, or started by hand): adopt it instead of starting a second one.
        if (IsListening(EngineSpec.Get(id).Port)) { SetState(id, EngineState.Starting); PollAll(); return; }
        var dir = Path.Combine(Paths.Engines, id);
        var py = Path.Combine(dir, ".venv", "Scripts", "python.exe");
        var psi = new ProcessStartInfo(py) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add(Path.Combine(dir, "server.py"));
        psi.Environment["PORT"] = EngineSpec.Get(id).Port.ToString();
        psi.Environment["HF_HOME"] = Paths.Models;
        psi.Environment["HF_HUB_OFFLINE"] = "1";
        psi.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["MURMUR_CACHE"] = Paths.Cache;
        psi.Environment["MURMUR_LOG"] = Path.Combine(Paths.Logs, $"{id}.log");
        try
        {
            var p = Process.Start(psi)!;
            try { p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            _procs[id] = p;
            SetState(id, EngineState.Starting);
            Log.Write($"engine {id} started pid={p.Id}");
        }
        catch (Exception e)
        {
            SetState(id, new EngineState(EngineStatus.Failed, "couldn't launch python: " + e.Message));
        }
    }

    public static bool IsListening(int port)
    {
        try
        {
            using var c = new System.Net.Sockets.TcpClient();
            return c.ConnectAsync("127.0.0.1", port).Wait(150) && c.Connected;
        }
        catch { return false; }
    }

    public void Stop(string id)
    {
        var port = EngineSpec.Get(id).Port;
        _ = Http.PostAsync($"http://127.0.0.1:{port}/shutdown", new ByteArrayContent(Array.Empty<byte>()))
            .ContinueWith(_ => { });
        if (_procs.TryGetValue(id, out var p))
        {
            var proc = p;
            Task.Delay(1500).ContinueWith(_ => { try { if (!proc.HasExited) proc.Kill(); } catch { } });
            _procs.Remove(id);
        }
        SetState(id, IsInstalled(id) ? EngineState.Offline : EngineState.NotInstalled);
    }

    /// Deletes an engine's Python environment (the model weights in the shared cache stay).
    public void Uninstall(string id)
    {
        Stop(id);
        var dir = Path.Combine(Paths.Engines, id);
        Task.Run(async () =>
        {
            await Task.Delay(1800);
            try { File.Delete(Path.Combine(dir, ".installed")); Directory.Delete(Path.Combine(dir, ".venv"), true); }
            catch (Exception e) { Log.Write($"uninstall {id}: {e.Message}"); }
        });
        SetState(id, EngineState.NotInstalled);
    }

    /// On quit, models are left running so the next launch picks them up instantly;
    /// each one exits by itself after 15 minutes without the app checking in.
    public void StopOwned() { }

    /// Wakes the GPU and the model's caches while you're still talking, so the real request
    /// at release doesn't pay for an idle GPU. Fire-and-forget.
    public void Prime(string id)
    {
        if (State(id).Status != EngineStatus.Ready) return;
        var rng = new Random();
        var noise = new float[8000];
        for (var i = 0; i < noise.Length; i++) noise[i] = (rng.Next(2001) - 1000) / 100_000f;
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{EngineSpec.Get(id).Port}/transcribe")
        { Content = new ByteArrayContent(MemoryMarshal.AsBytes(noise.AsSpan()).ToArray()) };
        req.Headers.Add("X-Language", "en");
        _ = Http.SendAsync(req).ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); });
    }

    /// Waits until the engine reports ready (starting it if needed). Call from the UI thread.
    public async Task<bool> WaitReady(string id, double timeoutSec = 300)
    {
        if (State(id).Status == EngineStatus.Ready) return true;
        Start(id);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (DateTime.UtcNow < deadline)
        {
            var s = await Poll(EngineSpec.Get(id));
            if (s.Status == EngineStatus.Ready) return true;
            if (s.Status is EngineStatus.Failed or EngineStatus.NotInstalled) return false;
            await Task.Delay(150);
        }
        return false;
    }

    /// Safe from any thread: hops to the UI thread only when the engine isn't ready yet.
    public async Task<TranscribeResult> Transcribe(string id, float[] samples, string language, bool verbatim, string prompt)
    {
        var spec = EngineSpec.Get(id);
        if (State(id).Status != EngineStatus.Ready)
        {
            var ok = await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => WaitReady(id)).Task.Unwrap();
            if (!ok) throw new EngineException($"{spec.Name} didn't finish loading");
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{spec.Port}/transcribe")
        { Content = new ByteArrayContent(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray()) };
        req.Headers.Add("X-Language", language);
        req.Headers.Add("X-Mode", verbatim ? "verbatim" : "clean");
        if (prompt.Length > 0) req.Headers.Add("X-Prompt", Uri.EscapeDataString(prompt));
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req); }
        catch (Exception e) { throw new EngineException($"{spec.Name}: {e.Message}"); }
        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync();
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch { throw new EngineException($"bad response from {spec.Name}"); }
            using (doc)
            {
                var r = doc.RootElement;
                if (resp.StatusCode != HttpStatusCode.OK)
                    throw new EngineException($"{spec.Name}: {(r.TryGetProperty("error", out var e) ? e.GetString() : "error")}");
                return new TranscribeResult(r.GetProperty("text").GetString() ?? "", r.TryGetProperty("ms", out var ms) ? ms.GetDouble() : 0);
            }
        }
    }
}
