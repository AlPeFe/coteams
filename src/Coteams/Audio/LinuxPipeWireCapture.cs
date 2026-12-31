using System.Diagnostics;
using System.Runtime.Versioning;

namespace Coteams.Audio;

/// <summary>
/// Linux audio capture backend using PipeWire (<c>pw-record</c>) and PulseAudio/PipeWire-Pulse
/// (<c>parec</c>) to stream 16kHz mono s16le PCM without Python or native C wrappers.
/// Supports per-process remote stream capture and local microphone capture.
/// </summary>
public sealed class LinuxPipeWireCapture : IDisposable
{
    private const int ReadChunkBytes = 2048; // 1024 samples = 64ms at 16kHz s16le mono

    private readonly Action<float[]> _onSamples16kMono;
    private readonly Action<string>? _onWarning;
    private readonly object _sync = new();

    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _readerTask;
    private bool _disposed;

    public LinuxPipeWireCapture(
        Action<float[]> onSamples16kMono,
        Action<string>? onWarning = null)
    {
        _onSamples16kMono = onSamples16kMono ?? throw new ArgumentNullException(nameof(onSamples16kMono));
        _onWarning = onWarning;
    }

    public bool IsRunning => _process is { HasExited: false };
    public string ActiveBackend { get; private set; } = string.Empty;

    /// <summary>
    /// Starts per-process remote audio capture for <paramref name="targetPid"/> (and its child tree).
    /// Tries PipeWire node capture via <c>pw-record</c>, then PulseAudio <c>parec --monitor-stream</c>,
    /// then optional monitor device fallback.
    /// Returns the status prefix (e.g. <c>pipewire:pid=1234</c>, <c>pulse:sink-input=42</c>, or <c>fallback-device:...</c>).
    /// </summary>
    public string StartProcessCapture(int targetPid, string? fallbackMonitorDevice = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("LinuxPipeWireCapture is only supported on Linux.");
        }

        return StartProcessCaptureLinux(targetPid, fallbackMonitorDevice);
    }

    /// <summary>
    /// Starts capturing a named monitor/input device (or default source when empty) via <c>parec</c> or <c>pw-record</c>.
    /// </summary>
    public string StartDeviceCapture(string? deviceId, bool isMicrophone = false)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("LinuxPipeWireCapture is only supported on Linux.");
        }

        return StartDeviceCaptureLinux(deviceId, isMicrophone);
    }

    public void Stop()
    {
        Process? proc;
        CancellationTokenSource? cts;
        Task? reader;

        lock (_sync)
        {
            proc = _process;
            _process = null;
            cts = _cts;
            _cts = null;
            reader = _readerTask;
            _readerTask = null;
            ActiveBackend = string.Empty;
        }

        try { cts?.Cancel(); } catch { }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
                proc.WaitForExit(500);
            }
            catch
            {
                // Ignore race on exit.
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (reader is not null)
        {
            try { reader.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        }

        cts?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    [SupportedOSPlatform("linux")]
    private string StartProcessCaptureLinux(int targetPid, string? fallbackMonitorDevice)
    {
        Stop();

        var hasPwRecord = CommandExists("pw-record");
        var hasParec = CommandExists("parec");

        if (!hasPwRecord && !hasParec)
        {
            throw new InvalidOperationException("Neither 'pw-record' nor 'parec' was found in PATH.");
        }

        var treePids = ProcessDiscovery.GetProcessTreePids(targetPid);
        var sinkInputsText = ProcessDiscovery.RunCommandOutput("pactl", "list sink-inputs");
        var allStreams = ProcessDiscovery.ParsePulseSinkInputs(sinkInputsText ?? string.Empty);

        // Priority for browser Teams PWA (e.g. Chrome/Edge/Brave/Firefox):
        // 1) Active Teams stream inside the target process tree (isolates Teams PWA from YouTube/Spotify tabs)
        // 2) Any active stream inside the target process tree
        // 3) Any active stream explicitly mentioning Teams (handles Flatpak/sandboxed browser PID namespaces)
        var matchedStream =
            allStreams.FirstOrDefault(s => treePids.Contains(s.Pid) && ProcessDiscovery.IsTeamsStream(s))
            ?? allStreams.FirstOrDefault(s => treePids.Contains(s.Pid))
            ?? allStreams.FirstOrDefault(ProcessDiscovery.IsTeamsStream);

        // Strategy 1: pw-record --raw targeting the PipeWire object serial of the Teams Stream/Output/Audio node.
        // IMPORTANT: Do NOT pass stream.capture.sink=true for a client playback stream (Stream/Output/Audio);
        // omitting it links directly to Chromium:output_FL/FR, and --raw outputs pure s16le PCM (no .snd AU header!).
        if (hasPwRecord && matchedStream is not null && !string.IsNullOrWhiteSpace(matchedStream.PipeWireNodeSerial))
        {
            var args = new[]
            {
                "--raw",
                "--rate=16000",
                "--channels=1",
                "--format=s16",
                $"--target={matchedStream.PipeWireNodeSerial}",
                "-",
            };

            if (TrySpawnReader("pw-record", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = $"pipewire:pid={targetPid}:serial={matchedStream.PipeWireNodeSerial}";
                return ActiveBackend;
            }
        }

        // Strategy 2: parec --monitor-stream=<index> captures only the exact PulseAudio/PipeWire sink-input.
        if (hasParec && matchedStream is not null)
        {
            var args = new[]
            {
                "--format=s16le",
                "--rate=16000",
                "--channels=1",
                "--raw",
                $"--monitor-stream={matchedStream.Index}",
            };

            if (TrySpawnReader("parec", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = $"pulse:sink-input={matchedStream.Index}:pid={targetPid}";
                return ActiveBackend;
            }
        }

        // Strategy 3: pw-record --raw targeting the app/node name (e.g. Chromium) if stream serial wasn't found yet.
        if (hasPwRecord && matchedStream is not null && !string.IsNullOrWhiteSpace(matchedStream.AppName))
        {
            var args = new[]
            {
                "--raw",
                "--rate=16000",
                "--channels=1",
                "--format=s16",
                $"--target={matchedStream.AppName}",
                "-",
            };

            if (TrySpawnReader("pw-record", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = $"pipewire:pid={targetPid}:node={matchedStream.AppName}";
                return ActiveBackend;
            }
        }

        // Strategy 4: Explicit fallback monitor device (or default sink monitor).
        var monitor = !string.IsNullOrWhiteSpace(fallbackMonitorDevice)
            ? fallbackMonitorDevice.Trim()
            : ResolveDefaultMonitorSource();

        if (!string.IsNullOrWhiteSpace(monitor))
        {
            if (hasParec)
            {
                var args = new[]
                {
                    "--format=s16le",
                    "--rate=16000",
                    "--channels=1",
                    "--raw",
                    $"--device={monitor}",
                };

                if (TrySpawnReader("parec", args, stripOptionalWavHeader: false))
                {
                    ActiveBackend = $"fallback-device:{monitor}";
                    return ActiveBackend;
                }
            }

            if (hasPwRecord)
            {
                var args = new[]
                {
                    "--raw",
                    "--rate=16000",
                    "--channels=1",
                    "--format=s16",
                    "-P",
                    "{ stream.capture.sink=true }",
                    $"--target={monitor}",
                    "-",
                };

                if (TrySpawnReader("pw-record", args, stripOptionalWavHeader: false))
                {
                    ActiveBackend = $"fallback-device:{monitor}";
                    return ActiveBackend;
                }
            }
        }

        throw new InvalidOperationException(
            $"Could not attach PipeWire/PulseAudio capture to PID {targetPid} and no monitor fallback succeeded.");
    }

    [SupportedOSPlatform("linux")]
    private string StartDeviceCaptureLinux(string? deviceId, bool isMicrophone)
    {
        Stop();

        var hasPwRecord = CommandExists("pw-record");
        var hasParec = CommandExists("parec");

        if (!hasPwRecord && !hasParec)
        {
            throw new InvalidOperationException("Neither 'pw-record' nor 'parec' was found in PATH.");
        }

        var target = deviceId?.Trim() ?? string.Empty;

        // Handle sink-input:<index> IDs returned by ProcessDiscovery.ListAudioDevices().
        if (target.StartsWith("sink-input:", StringComparison.OrdinalIgnoreCase) && hasParec)
        {
            var streamIndex = target["sink-input:".Length..].Trim();
            var args = new[]
            {
                "--format=s16le",
                "--rate=16000",
                "--channels=1",
                "--raw",
                $"--monitor-stream={streamIndex}",
            };
            if (TrySpawnReader("parec", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = $"pulse:sink-input={streamIndex}";
                return ActiveBackend;
            }
        }

        // Prefer parec for deterministic raw s16le output when available, else pw-record.
        if (hasParec)
        {
            var args = new List<string>
            {
                "--format=s16le",
                "--rate=16000",
                "--channels=1",
                "--raw",
            };

            if (!string.IsNullOrEmpty(target) && !target.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                args.Add($"--device={target}");
            }
            else if (!isMicrophone)
            {
                var defaultMonitor = ResolveDefaultMonitorSource();
                if (!string.IsNullOrWhiteSpace(defaultMonitor))
                {
                    args.Add($"--device={defaultMonitor}");
                    target = defaultMonitor;
                }
            }

            if (TrySpawnReader("parec", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = string.IsNullOrEmpty(target) ? "device:default" : $"device:{target}";
                return ActiveBackend;
            }
        }

        if (hasPwRecord)
        {
            var args = new List<string>
            {
                "--raw",
                "--rate=16000",
                "--channels=1",
                "--format=s16",
            };

            if (!string.IsNullOrEmpty(target) && !target.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                args.Add($"--target={target}");
            }

            args.Add("-");

            if (TrySpawnReader("pw-record", args, stripOptionalWavHeader: false))
            {
                ActiveBackend = string.IsNullOrEmpty(target) ? "pipewire:default" : $"pipewire:{target}";
                return ActiveBackend;
            }
        }

        throw new InvalidOperationException($"Failed to start Linux audio capture for device '{target}'.");
    }

    [SupportedOSPlatform("linux")]
    private bool TrySpawnReader(string executable, IEnumerable<string> arguments, bool stripOptionalWavHeader)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? proc = null;
        try
        {
            proc = new Process { StartInfo = psi };
            if (!proc.Start())
            {
                proc.Dispose();
                return false;
            }

            // Brief check to catch immediate CLI argument/target rejections.
            if (proc.WaitForExit(80))
            {
                proc.Dispose();
                return false;
            }

            var cts = new CancellationTokenSource();
            lock (_sync)
            {
                _process = proc;
                _cts = cts;
                _readerTask = Task.Run(() => ReadStreamLoop(proc, stripOptionalWavHeader, cts.Token));
            }

            return true;
        }
        catch
        {
            proc?.Dispose();
            return false;
        }
    }

    private void ReadStreamLoop(Process proc, bool stripOptionalWavHeader, CancellationToken ct)
    {
        var buffer = new byte[ReadChunkBytes];
        var checkedHeader = !stripOptionalWavHeader;
        byte carryByte = 0;
        var hasCarry = false;

        try
        {
            var stream = proc.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                var offset = 0;
                var count = read;

                // pw-record writing to '-' emits a 44-byte RIFF/WAVE header before raw s16le samples.
                if (!checkedHeader)
                {
                    checkedHeader = true;
                    if (count >= 44 &&
                        buffer[0] == (byte)'R' &&
                        buffer[1] == (byte)'I' &&
                        buffer[2] == (byte)'F' &&
                        buffer[3] == (byte)'F')
                    {
                        offset = 44;
                        count -= 44;
                    }
                }

                if (count <= 0)
                {
                    continue;
                }

                ReadOnlySpan<byte> slice;
                byte[]? alignedBuf = null;

                if (hasCarry)
                {
                    alignedBuf = new byte[count + 1];
                    alignedBuf[0] = carryByte;
                    Buffer.BlockCopy(buffer, offset, alignedBuf, 1, count);
                    hasCarry = false;
                    slice = alignedBuf;
                }
                else
                {
                    slice = buffer.AsSpan(offset, count);
                }

                if ((slice.Length & 1) != 0)
                {
                    carryByte = slice[^1];
                    hasCarry = true;
                    slice = slice[..^1];
                }

                if (slice.Length >= 2)
                {
                    var samples16k = AudioResampler.ResamplePcm16BytesTo16kMono(
                        slice,
                        AudioResampler.TargetSampleRate,
                        channels: 1);
                    if (samples16k.Length > 0)
                    {
                        _onSamples16kMono(samples16k);
                    }
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _onWarning?.Invoke($"Linux audio reader stopped: {ex.Message}");
        }
    }

    private static string? ResolveDefaultMonitorSource()
    {
        var defaultSink = ProcessDiscovery.RunCommandOutput("pactl", "get-default-sink")?.Trim();
        if (!string.IsNullOrWhiteSpace(defaultSink))
        {
            return $"{defaultSink}.monitor";
        }

        var sources = ProcessDiscovery.RunCommandOutput("pactl", "list short sources");
        if (string.IsNullOrWhiteSpace(sources))
        {
            return null;
        }

        foreach (var line in sources.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cols = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 2 && cols[1].EndsWith(".monitor", StringComparison.OrdinalIgnoreCase))
            {
                return cols[1].Trim();
            }
        }

        return null;
    }

    private static bool CommandExists(string command)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, command);
            if (File.Exists(candidate))
            {
                return true;
            }
        }

        return false;
    }
}
