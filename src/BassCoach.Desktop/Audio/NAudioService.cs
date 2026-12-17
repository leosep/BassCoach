using BassCoach.Core.Audio;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace BassCoach.Desktop.Audio;

/// <summary>Windows audio (WASAPI, shared mode) through NAudio.</summary>
internal sealed class NAudioService : IAudioService
{
    public IReadOnlyList<AudioDevice> GetInputDevices() => List(DataFlow.Capture);

    public IReadOnlyList<AudioDevice> GetOutputDevices() => List(DataFlow.Render);

    public IAudioInput OpenInput(string? deviceId) => new NAudioInput(deviceId);

    public IAudioOutput OpenOutput(string? deviceId) => new NAudioOutput(deviceId);

    private static IReadOnlyList<AudioDevice> List(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<AudioDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            using (device)
            {
                // One broken driver must not hide every other device.
                try { devices.Add(new AudioDevice(device.ID, device.FriendlyName)); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error(ex); }
            }
        }
        return devices;
    }

    internal static MMDevice GetDevice(MMDeviceEnumerator enumerator, DataFlow flow, string? id)
    {
        if (string.IsNullOrEmpty(id)) return enumerator.GetDefaultAudioEndpoint(flow, Role.Console);
        var device = enumerator.GetDevice(id);
        if (device.State == DeviceState.Active) return device;
        device.Dispose();
        throw new AudioDeviceException($"The selected {Name(flow)} device is not connected.");
    }

    /// <summary>Replaces raw Windows error codes with something the player can act on.</summary>
    internal static Exception Explain(Exception ex, DataFlow flow)
    {
        if (ex is AudioDeviceException) return ex;
        string? message = unchecked((uint)ex.HResult) switch
        {
            0x80070490 => $"The {Name(flow)} device was not found.",
            0x80070005 => "Windows is blocking access to the device. Turn on microphone access for desktop apps in Windows Settings > Privacy > Microphone.",
            0x88890004 => $"The {Name(flow)} device was disconnected.",
            0x88890008 => $"The {Name(flow)} device does not support the required audio format.",
            0x8889000A => $"Another program is using the {Name(flow)} device exclusively.",
            0x88890010 => "The Windows Audio service is not running.",
            _ => null,
        };
        return message is null && ex is not COMException
            ? ex
            : new AudioDeviceException(message ?? $"The {Name(flow)} device reported an error (0x{ex.HResult:X8}).", ex);
    }

    private static string Name(DataFlow flow) => flow == DataFlow.Capture ? "input" : "output";
}

/// <summary>Captures the device's first channel as mono float. Plug the bass into input 1.</summary>
internal sealed class NAudioInput : IAudioInput
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDevice? _device;
    private readonly WasapiCapture? _capture;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private float[] _mono = new float[4096];
    private volatile bool _disposed;

    public NAudioInput(string? deviceId)
    {
        try
        {
            _device = NAudioService.GetDevice(_enumerator, DataFlow.Capture, deviceId);
            _capture = new WasapiCapture(_device, true, 20);
            var format = _capture.WaveFormat;
            SampleRate = format.SampleRate;
            _channels = Math.Max(1, format.Channels);
            _bytesPerSample = format.BitsPerSample / 8;
            _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
            if (_bytesPerSample is < 2 or > 4) throw new AudioDeviceException($"The input device uses an unsupported format ({format}).");
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += OnStopped;
        }
        catch (Exception ex)
        {
            Dispose();
            throw NAudioService.Explain(ex, DataFlow.Capture);
        }
    }

    public int SampleRate { get; }

    public event Action<float[], int>? SamplesAvailable;

    public event Action<Exception>? Failed;

    public void Start()
    {
        try { _capture!.StartRecording(); }
        catch (Exception ex) { throw NAudioService.Explain(ex, DataFlow.Capture); }
    }

    public void Stop()
    {
        if (!_disposed) _capture!.StopRecording();
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (!_disposed && e.Exception is { } ex) Failed?.Invoke(NAudioService.Explain(ex, DataFlow.Capture));
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        int frames = e.BytesRecorded / (_bytesPerSample * _channels);
        if (frames == 0) return;
        if (_mono.Length < frames) _mono = new float[frames];
        for (int frame = 0; frame < frames; frame++)
            _mono[frame] = ReadSample(e.Buffer, frame * _channels * _bytesPerSample);
        SamplesAvailable?.Invoke(_mono, frames);
    }

    // WASAPI shared mode almost always delivers 32-bit float; 16 and 24-bit integer are handled as a fallback.
    private float ReadSample(byte[] buffer, int offset) => _bytesPerSample switch
    {
        4 => _isFloat ? BitConverter.ToSingle(buffer, offset) : BitConverter.ToInt32(buffer, offset) / 2147483648f,
        2 => BitConverter.ToInt16(buffer, offset) / 32768f,
        3 => ((buffer[offset] << 8 | buffer[offset + 1] << 16 | buffer[offset + 2] << 24) >> 8) / 8388608f,
        _ => 0f,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnData;
            try { _capture.StopRecording(); } catch (Exception ex) { Log.Error(ex); }
            try { _capture.Dispose(); } catch (Exception ex) { Log.Error(ex); }
        }
        _device?.Dispose();
        _enumerator.Dispose();
    }
}

internal sealed class NAudioOutput : IAudioOutput
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDevice? _device;
    private WasapiOut? _out;
    private volatile bool _disposed;

    public NAudioOutput(string? deviceId)
    {
        try
        {
            _device = NAudioService.GetDevice(_enumerator, DataFlow.Render, deviceId);
            SampleRate = _device.AudioClient.MixFormat.SampleRate;
        }
        catch (Exception ex)
        {
            Dispose();
            throw NAudioService.Explain(ex, DataFlow.Render);
        }
    }

    public int SampleRate { get; }

    public void Play(ISampleSource source)
    {
        try
        {
            var provider = new MonoToStereoProvider(source);
            _out = new WasapiOut(_device, AudioClientShareMode.Shared, true, 40);
            _out.PlaybackStopped += OnStopped;
            _out.Init(new SampleToWaveProvider(provider));
            _out.Play();
        }
        catch (Exception ex) { throw NAudioService.Explain(ex, DataFlow.Render); }
    }

    public event Action<Exception>? Failed;

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (!_disposed && e.Exception is { } ex) Failed?.Invoke(NAudioService.Explain(ex, DataFlow.Render));
    }

    public void Stop() => _out?.Stop();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _out?.Stop(); } catch (Exception ex) { Log.Error(ex); }
        try { _out?.Dispose(); } catch (Exception ex) { Log.Error(ex); }
        _device?.Dispose();
        _enumerator.Dispose();
    }

    private sealed class MonoToStereoProvider : ISampleProvider
    {
        private readonly ISampleSource _source;
        private float[] _mono = new float[2048];

        public MonoToStereoProvider(ISampleSource source)
        {
            _source = source;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            if (_mono.Length < frames) _mono = new float[frames];
            _source.Read(_mono.AsSpan(0, frames));
            for (int i = 0; i < frames; i++)
            {
                buffer[offset + 2 * i] = _mono[i];
                buffer[offset + 2 * i + 1] = _mono[i];
            }
            return frames * 2;
        }
    }
}
