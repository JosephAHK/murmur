using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Dsp;
using NAudio.Wave;

namespace Murmur;

public readonly record struct InputDevice(string Id, string Name);

/// Captures the microphone as 16 kHz mono float32 through WASAPI in event mode with a ~10 ms buffer,
/// so the last word is in hand the moment you let go.
public sealed class AudioCapture : IMMNotificationClient
{
    readonly object _lock = new();
    readonly MMDeviceEnumerator _enum = new();
    WasapiCapture? _cap;
    WdlResampler? _rs;
    WaveFormat? _fmt;
    float[] _mono = new float[4096];
    float[] _out = new float[4096];
    bool _registered;
    DateTime _lastRestart = DateTime.MinValue;
    int _generation;

    public bool IsRunning { get; private set; }
    public bool AccessDenied { get; private set; }
    public string ActiveDeviceName { get; private set; } = "";
    public string DeviceId = "";
    public Action<float[]>? OnSamples;
    public Action<string>? OnError;
    public event Action? StateChanged;

    public static List<InputDevice> Inputs()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => new InputDevice(d.ID, d.FriendlyName)).ToList();
        }
        catch { return new(); }
    }

    public static string DefaultInputName()
    {
        try { using var en = new MMDeviceEnumerator(); return en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console).FriendlyName; }
        catch { return ""; }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (IsRunning) return;
            if (!_registered) { try { _enum.RegisterEndpointNotificationCallback(this); _registered = true; } catch { } }
            MMDevice? dev = null;
            try
            {
                if (DeviceId.Length > 0)
                {
                    try { dev = _enum.GetDevice(DeviceId); if (dev.State != DeviceState.Active) dev = null; } catch { dev = null; }
                }
                dev ??= _enum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            }
            catch
            {
                ActiveDeviceName = "";
                OnError?.Invoke("No microphone found");
                return;
            }
            ActiveDeviceName = dev.FriendlyName;
            var gen = ++_generation;
            try
            {
                var cap = new WasapiCapture(dev, true, 10);
                _fmt = cap.WaveFormat;
                _rs = null;
                if (_fmt.SampleRate != Recorder.Rate)
                {
                    _rs = new WdlResampler();
                    _rs.SetMode(true, 2, false);
                    _rs.SetFilterParms();
                    _rs.SetFeedMode(true);
                    _rs.SetRates(_fmt.SampleRate, Recorder.Rate);
                }
                cap.DataAvailable += (_, e) => { if (gen == _generation) Handle(e.Buffer, e.BytesRecorded); };
                cap.RecordingStopped += (_, e) =>
                {
                    if (gen != _generation || e.Exception == null) return;
                    Log.Write($"audio stopped: {e.Exception.Message}");
                    Task.Delay(800).ContinueWith(_ => Restart());
                };
                cap.StartRecording();
                _cap = cap;
                IsRunning = true;
                AccessDenied = false;
                Log.Write($"audio start device=\"{ActiveDeviceName}\" {_fmt.SampleRate}Hz/{_fmt.Channels}ch {_fmt.Encoding}/{_fmt.BitsPerSample}");
            }
            catch (Exception e) when (e is UnauthorizedAccessException || (e is COMException ce && (uint)ce.HResult == 0x80070005))
            {
                AccessDenied = true;
                Log.Write("audio start: microphone access denied by Windows privacy settings");
                OnError?.Invoke("Windows is blocking the microphone");
            }
            catch (Exception e)
            {
                Log.Write($"audio start failed: {e.Message}");
                OnError?.Invoke("Microphone failed to start: " + e.Message);
            }
        }
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!IsRunning) return;
            _generation++;
            var cap = _cap;
            _cap = null;
            IsRunning = false;
            try { cap?.StopRecording(); } catch { }
            Task.Run(() => { Thread.Sleep(200); try { cap?.Dispose(); } catch { } });
            Log.Write("audio stop");
        }
        StateChanged?.Invoke();
    }

    public void Restart()
    {
        _lastRestart = DateTime.UtcNow;
        Stop();
        Start();
    }

    void Handle(byte[] buf, int bytes)
    {
        var fmt = _fmt;
        if (fmt == null || bytes <= 0) return;
        var ch = fmt.Channels;
        var bps = fmt.BitsPerSample / 8;
        var frames = bytes / (bps * ch);
        if (frames == 0) return;
        if (_mono.Length < frames) _mono = new float[frames * 2];
        var isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                      || (fmt is WaveFormatExtensible x && x.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        // Average the channels into mono.
        for (var i = 0; i < frames; i++)
        {
            float s = 0;
            for (var c = 0; c < ch; c++)
            {
                var o = (i * ch + c) * bps;
                s += isFloat && bps == 4 ? BitConverter.ToSingle(buf, o)
                    : bps == 2 ? BitConverter.ToInt16(buf, o) / 32768f
                    : bps == 3 ? ((buf[o] << 8 | buf[o + 1] << 16 | buf[o + 2] << 24) >> 8) / 8388608f
                    : bps == 4 ? BitConverter.ToInt32(buf, o) / 2147483648f
                    : 0;
            }
            _mono[i] = s / ch;
        }
        float[] result;
        if (_rs == null)
        {
            result = new float[frames];
            Array.Copy(_mono, result, frames);
        }
        else
        {
            var outCap = (int)((long)frames * Recorder.Rate / fmt.SampleRate) + 64;
            if (_out.Length < outCap) _out = new float[outCap * 2];
            _rs.ResamplePrepare(frames, 1, out var inBuf, out var inOff);
            Array.Copy(_mono, 0, inBuf, inOff, frames);
            var n = _rs.ResampleOut(_out, 0, frames, outCap, 1);
            if (n <= 0) return;
            result = new float[n];
            Array.Copy(_out, result, n);
        }
        OnSamples?.Invoke(result);
    }

    // MARK: device changes — follow the system default mic when it changes (headset plugged in, AirPods connect).

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow != DataFlow.Capture || role != Role.Console || DeviceId.Length > 0 || !IsRunning) return;
        Log.Write("default input changed; restarting audio");
        Task.Delay(300).ContinueWith(_ => Restart());
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
        if (!IsRunning) return;
        if (deviceId == DeviceId || (DeviceId.Length > 0 && newState == DeviceState.Active))
        {
            Log.Write($"input device state changed ({newState}); restarting audio");
            Task.Delay(500).ContinueWith(_ => Restart());
        }
    }

    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}
