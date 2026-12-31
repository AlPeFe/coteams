using System.Threading.Channels;
using Coteams.Contracts;

namespace Coteams.Audio;

/// <summary>
/// Dual-channel audio capture manager:
/// - <c>remote</c> ("Otros"): captures Teams process audio (WASAPI Process Loopback on Windows,
///   PipeWire/PulseAudio per-process or monitor on Linux, or mock).
/// - <c>local</c> ("Yo"): captures local microphone audio (WinMM on Windows, PipeWire/PulseAudio on Linux).
/// Each channel feeds an independent <see cref="VadChunker"/> that emits completed <see cref="AudioChunk"/>
/// instances into a bounded <see cref="Channel{T}"/>.
/// </summary>
public sealed class AudioCaptureManager : IAudioCaptureManager
{
    private const int ChannelCapacity = 128;

    private readonly IAudioSourceDiscovery _discovery;
    private readonly Channel<AudioChunk> _channel;
    private readonly object _sync = new();

    private VadChunker? _remoteVad;
    private VadChunker? _localVad;

    private WindowsWasapiProcessLoopback? _winRemoteLoopback;
    private WindowsWaveInCapture? _winRemoteDevice;
    private WindowsWaveInCapture? _winMicCapture;
    private LinuxPipeWireCapture? _linuxRemoteCapture;
    private LinuxPipeWireCapture? _linuxMicCapture;

    private bool _disposed;

    public AudioCaptureManager(IAudioSourceDiscovery? discovery = null)
    {
        _discovery = discovery ?? new ProcessDiscovery();
        _channel = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false,
        });
    }

    public bool IsRunning { get; private set; }
    public string StatusMessage { get; private set; } = "idle";
    public int? ResolvedPid { get; private set; }
    public ChannelReader<AudioChunk> Chunks => _channel.Reader;

    public CaptureStatusInfo Start(AudioCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            StopBackendsLocked(flushPending: false);
            DrainChannel();

            DisposeVadChunkersLocked();
            _remoteVad = CreateVadChunker("remote", "Otros", options);
            _localVad = CreateVadChunker("local", "Yo", options);

            var warnings = new List<string>();
            if (!string.IsNullOrWhiteSpace(_remoteVad.BackendWarning))
            {
                warnings.Add(_remoteVad.BackendWarning);
            }

            var mode = (options.RemoteMode ?? "process").Trim().ToLowerInvariant();
            ResolvedPid = null;

            if (mode == "mock")
            {
                IsRunning = true;
                StatusMessage = "mock-ready";
                return new CaptureStatusInfo(
                    Status: StatusMessage,
                    Pid: null,
                    Warnings: warnings,
                    VadBackend: _remoteVad.VadBackend);
            }

            if (mode == "device")
            {
                StartRemoteDeviceLocked(options, warnings);
            }
            else
            {
                StartRemoteProcessLocked(options, warnings);
            }

            if (options.EnableMic)
            {
                StartLocalMicLocked(options, warnings);
            }

            IsRunning = StatusMessage.StartsWith("process-loopback", StringComparison.Ordinal) ||
                        StatusMessage.StartsWith("pipewire", StringComparison.Ordinal) ||
                        StatusMessage.StartsWith("pulse", StringComparison.Ordinal) ||
                        StatusMessage.StartsWith("device:", StringComparison.Ordinal) ||
                        StatusMessage.StartsWith("fallback-device", StringComparison.Ordinal) ||
                        StatusMessage == "mock-ready";

            return new CaptureStatusInfo(
                Status: StatusMessage,
                Pid: ResolvedPid,
                Warnings: warnings,
                VadBackend: _remoteVad.VadBackend);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopBackendsLocked(flushPending: true);
            IsRunning = false;
            StatusMessage = "idle";
            ResolvedPid = null;
        }
    }

    public void InjectPcm(
        ReadOnlySpan<float> samples,
        int sampleRate = AudioResampler.TargetSampleRate,
        int channels = 1,
        string channel = "remote")
    {
        if (samples.IsEmpty)
        {
            return;
        }

        var mono16k = AudioResampler.ResampleTo16kMono(samples, sampleRate, channels);
        if (mono16k.Length == 0)
        {
            return;
        }

        FeedResampled16k(mono16k, channel);
    }

    public void InjectPcm16(
        ReadOnlySpan<short> samples,
        int sampleRate = AudioResampler.TargetSampleRate,
        int channels = 1,
        string channel = "remote")
    {
        if (samples.IsEmpty)
        {
            return;
        }

        var mono16k = AudioResampler.ResampleInt16To16kMono(samples, sampleRate, channels);
        if (mono16k.Length == 0)
        {
            return;
        }

        FeedResampled16k(mono16k, channel);
    }

    public void FlushAll()
    {
        VadChunker? remote;
        VadChunker? local;
        lock (_sync)
        {
            remote = _remoteVad;
            local = _localVad;
        }

        EmitIfPresent(remote?.Flush());
        EmitIfPresent(local?.Flush());
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopBackendsLocked(flushPending: false);
            DisposeVadChunkersLocked();
            IsRunning = false;
            StatusMessage = "idle";
            ResolvedPid = null;
            _channel.Writer.TryComplete();
        }
    }

    private void StartRemoteProcessLocked(AudioCaptureOptions options, List<string> warnings)
    {
        int? pid = options.TargetPid;
        if (pid.HasValue && pid.Value == Environment.ProcessId)
        {
            warnings.Add("Ignored TargetPid pointing to Coteams itself.");
            pid = null;
        }

        pid ??= _discovery.FindTargetPid(options.ProcessName);
        ResolvedPid = pid;

        if (!pid.HasValue)
        {
            if (!string.IsNullOrWhiteSpace(options.RemoteDevice))
            {
                warnings.Add("Teams process not found; falling back to configured remote device.");
                StartRemoteDeviceLocked(options, warnings, isFallback: true);
                return;
            }

            StatusMessage = "process-unavailable";
            var expected = string.IsNullOrWhiteSpace(options.ProcessName) ||
                           options.ProcessName.Equals("auto", StringComparison.OrdinalIgnoreCase)
                ? "Microsoft Teams (Desktop o PWA)"
                : options.ProcessName;
            warnings.Add($"No se encontró proceso activo para '{expected}'. Abre Teams (Desktop o PWA) o elige un dispositivo/simulador.");
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                _winRemoteLoopback = new WindowsWasapiProcessLoopback(
                    onSamples16kMono: samples => FeedResampled16k(samples, "remote"),
                    onWarning: msg => warnings.Add(msg));
                _winRemoteLoopback.Start(pid.Value);
                StatusMessage = $"process-loopback:pid={pid.Value}";
                return;
            }
            catch (Exception ex)
            {
                _winRemoteLoopback?.Dispose();
                _winRemoteLoopback = null;
                warnings.Add($"Windows WASAPI process loopback failed for PID {pid.Value}: {ex.Message}");

                if (!string.IsNullOrWhiteSpace(options.RemoteDevice))
                {
                    StartRemoteDeviceLocked(options, warnings, isFallback: true);
                    return;
                }

                StatusMessage = "process-unavailable";
                return;
            }
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                _linuxRemoteCapture = new LinuxPipeWireCapture(
                    onSamples16kMono: samples => FeedResampled16k(samples, "remote"),
                    onWarning: msg => warnings.Add(msg));
                StatusMessage = _linuxRemoteCapture.StartProcessCapture(pid.Value, options.RemoteDevice);
                return;
            }
            catch (Exception ex)
            {
                _linuxRemoteCapture?.Dispose();
                _linuxRemoteCapture = null;
                warnings.Add($"Linux process audio capture failed for PID {pid.Value}: {ex.Message}");
                StatusMessage = "process-unavailable";
                return;
            }
        }

        StatusMessage = "process-unavailable";
        warnings.Add("Per-process audio capture is only supported on Windows 10/11 and Linux.");
    }

    private void StartRemoteDeviceLocked(AudioCaptureOptions options, List<string> warnings, bool isFallback = false)
    {
        var prefix = isFallback ? "fallback-device" : "device";

        if (OperatingSystem.IsLinux())
        {
            try
            {
                _linuxRemoteCapture = new LinuxPipeWireCapture(
                    onSamples16kMono: samples => FeedResampled16k(samples, "remote"),
                    onWarning: msg => warnings.Add(msg));
                var backendStatus = _linuxRemoteCapture.StartDeviceCapture(options.RemoteDevice, isMicrophone: false);
                StatusMessage = isFallback && !backendStatus.StartsWith("fallback-device", StringComparison.Ordinal)
                    ? $"{prefix}:{options.RemoteDevice}"
                    : backendStatus;
                return;
            }
            catch (Exception ex)
            {
                _linuxRemoteCapture?.Dispose();
                _linuxRemoteCapture = null;
                warnings.Add($"Linux remote device capture failed: {ex.Message}");
                StatusMessage = "device-unavailable";
                return;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                _winRemoteDevice = new WindowsWaveInCapture(
                    onSamples16kMono: samples => FeedResampled16k(samples, "remote"),
                    onWarning: msg => warnings.Add(msg));
                _winRemoteDevice.Start(options.RemoteDevice);
                var label = string.IsNullOrWhiteSpace(options.RemoteDevice) ? "default" : options.RemoteDevice.Trim();
                StatusMessage = $"{prefix}:{label}";
                return;
            }
            catch (Exception ex)
            {
                _winRemoteDevice?.Dispose();
                _winRemoteDevice = null;
                warnings.Add($"Windows remote device capture failed: {ex.Message}");
                StatusMessage = "device-unavailable";
                return;
            }
        }

        StatusMessage = "device-unavailable";
        warnings.Add("Device audio capture is only supported on Windows and Linux.");
    }

    private void StartLocalMicLocked(AudioCaptureOptions options, List<string> warnings)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                _winMicCapture = new WindowsWaveInCapture(
                    onSamples16kMono: samples => FeedResampled16k(samples, "local"),
                    onWarning: msg => warnings.Add(msg));
                _winMicCapture.Start(options.MicDevice);
            }
            catch (Exception ex)
            {
                _winMicCapture?.Dispose();
                _winMicCapture = null;
                warnings.Add($"Local microphone capture unavailable: {ex.Message}");
            }

            return;
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                _linuxMicCapture = new LinuxPipeWireCapture(
                    onSamples16kMono: samples => FeedResampled16k(samples, "local"),
                    onWarning: msg => warnings.Add(msg));
                _linuxMicCapture.StartDeviceCapture(options.MicDevice, isMicrophone: true);
            }
            catch (Exception ex)
            {
                _linuxMicCapture?.Dispose();
                _linuxMicCapture = null;
                warnings.Add($"Local microphone capture unavailable: {ex.Message}");
            }
        }
    }

    private void FeedResampled16k(float[] mono16k, string channel)
    {
        var isLocal = channel.Equals("local", StringComparison.OrdinalIgnoreCase);
        VadChunker vad;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            // Lazily ensure VAD chunkers exist so InjectPcm works even in standalone tests without Start().
            if (isLocal)
            {
                _localVad ??= CreateVadChunker("local", "Yo", new AudioCaptureOptions());
                vad = _localVad;
            }
            else
            {
                _remoteVad ??= CreateVadChunker("remote", "Otros", new AudioCaptureOptions());
                vad = _remoteVad;
            }
        }

        var chunks = vad.Push(mono16k);
        foreach (var chunk in chunks)
        {
            _channel.Writer.TryWrite(chunk);
        }
    }

    private void EmitIfPresent(AudioChunk? chunk)
    {
        if (chunk is not null)
        {
            _channel.Writer.TryWrite(chunk);
        }
    }

    private void StopBackendsLocked(bool flushPending)
    {
        try { _winRemoteLoopback?.Dispose(); } catch { }
        _winRemoteLoopback = null;

        try { _winRemoteDevice?.Dispose(); } catch { }
        _winRemoteDevice = null;

        try { _winMicCapture?.Dispose(); } catch { }
        _winMicCapture = null;

        try { _linuxRemoteCapture?.Dispose(); } catch { }
        _linuxRemoteCapture = null;

        try { _linuxMicCapture?.Dispose(); } catch { }
        _linuxMicCapture = null;

        if (flushPending)
        {
            EmitIfPresent(_remoteVad?.Flush());
            EmitIfPresent(_localVad?.Flush());
        }
    }

    private void DisposeVadChunkersLocked()
    {
        _remoteVad?.Dispose();
        _remoteVad = null;
        _localVad?.Dispose();
        _localVad = null;
    }

    private void DrainChannel()
    {
        while (_channel.Reader.TryRead(out _))
        {
        }
    }

    private static VadChunker CreateVadChunker(string channel, string speakerLabel, AudioCaptureOptions options) =>
        new(
            channel: channel,
            speakerLabel: speakerLabel,
            sampleRate: AudioResampler.TargetSampleRate,
            minSpeechSec: options.MinSpeechSec,
            maxChunkSec: options.MaxChunkSec,
            silenceSplitSec: options.SilenceSplitSec,
            longPauseFlushSec: Math.Clamp(options.SilenceSplitSec * 2.2, 0.85, 1.35),
            minShortUtteranceSec: 0.6,
            energyThreshold: options.EnergyThreshold,
            sileroOnnxPath: options.SileroOnnxPath);
}
