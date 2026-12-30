using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Audio;

/// <summary>
/// Native Windows 10 (2004+) / Windows 11 WASAPI Process Loopback capture via
/// <c>ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK)</c> with
/// <c>PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE = 0</c>.
/// Captures ONLY audio rendered by the target Teams process tree into 16kHz mono float32 PCM.
/// Zero external NuGet packages; compiles cleanly on Linux (guarded by <c>OperatingSystem.IsWindows()</c>).
/// </summary>
public sealed class WindowsWasapiProcessLoopback : IDisposable
{
    public const string VirtualAudioDeviceProcessLoopback = "VAD\\Process_Loopback";
    private const uint AudClientActivationTypeProcessLoopback = 1;
    private const uint ProcessLoopbackModeIncludeTargetProcessTree = 0;

    private const uint AudClientShareModeShared = 0;
    private const uint AudClientStreamFlagsLoopback = 0x00020000;
    private const uint AudClientStreamFlagsEventCallback = 0x00040000;
    private const uint AudClientStreamFlagsAutoConvertPcm = 0x80000000;
    private const uint AudClientStreamFlagsSrcDefaultQuality = 0x08000000;
    private const uint AudClientBufferFlagsSilent = 0x00000002;
    private const ushort VtBlob = 65;
    private const ushort WaveFormatPcm = 1;
    private const uint CoInitMultithreaded = 0x0;
    private const uint WaitObject0 = 0x00000000;

    private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    private readonly Action<float[]> _onSamples16kMono;
    private readonly Action<string>? _onWarning;
    private Thread? _captureThread;
    private IntPtr _stopEvent;
    private volatile bool _running;
    private bool _disposed;

    public WindowsWasapiProcessLoopback(
        Action<float[]> onSamples16kMono,
        Action<string>? onWarning = null)
    {
        _onSamples16kMono = onSamples16kMono ?? throw new ArgumentNullException(nameof(onSamples16kMono));
        _onWarning = onWarning;
    }

    public bool IsRunning => _running;

    public void Start(int targetPid)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WASAPI Process Loopback is only supported on Windows 10/11.");
        }

        if (targetPid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetPid), "Target PID must be positive.");
        }

        StartWindows(targetPid);
    }

    public void Stop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        StopWindows();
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

    [SupportedOSPlatform("windows")]
    private void StartWindows(int targetPid)
    {
        StopWindows();

        var stopEvent = CreateEventW(IntPtr.Zero, true, false, null);
        if (stopEvent == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create Win32 stop event for WASAPI loopback.");
        }

        _stopEvent = stopEvent;
        _running = true;

        using var readySignal = new ManualResetEventSlim(false);
        Exception? initError = null;

        var thread = new Thread(() =>
        {
            RunCaptureLoopWindows(targetPid, stopEvent, readySignal, ex => initError = ex);
        })
        {
            IsBackground = true,
            Name = $"WasapiProcessLoopback-{targetPid}",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        _captureThread = thread;

        if (!readySignal.Wait(TimeSpan.FromSeconds(5)))
        {
            StopWindows();
            throw new TimeoutException($"Timed out activating WASAPI process loopback for PID {targetPid}.");
        }

        if (initError is not null)
        {
            StopWindows();
            throw initError;
        }
    }

    [SupportedOSPlatform("windows")]
    private void StopWindows()
    {
        _running = false;
        var stopEvent = Interlocked.Exchange(ref _stopEvent, IntPtr.Zero);
        if (stopEvent != IntPtr.Zero)
        {
            SetEvent(stopEvent);
        }

        var thread = Interlocked.Exchange(ref _captureThread, null);
        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        if (stopEvent != IntPtr.Zero)
        {
            CloseHandle(stopEvent);
        }
    }

    [SupportedOSPlatform("windows")]
    private void RunCaptureLoopWindows(
        int targetPid,
        IntPtr stopEvent,
        ManualResetEventSlim readySignal,
        Action<Exception> setInitError)
    {
        var comInitHr = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
        var comInitialized = comInitHr >= 0;

        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        IntPtr audioEvent = IntPtr.Zero;
        IntPtr activationMem = IntPtr.Zero;
        IntPtr formatMem = IntPtr.Zero;

        try
        {
            var activationParams = new AudioClientActivationParams
            {
                ActivationType = AudClientActivationTypeProcessLoopback,
                ProcessLoopbackParams = new AudioClientProcessLoopbackParams
                {
                    TargetProcessId = unchecked((uint)targetPid),
                    ProcessLoopbackMode = ProcessLoopbackModeIncludeTargetProcessTree,
                },
            };

            var paramsSize = Marshal.SizeOf<AudioClientActivationParams>();
            activationMem = Marshal.AllocHGlobal(paramsSize);
            Marshal.StructureToPtr(activationParams, activationMem, false);

            var propVariant = new PropVariantBlob
            {
                vt = VtBlob,
                blob = new Blob
                {
                    cbSize = unchecked((uint)paramsSize),
                    pBlobData = activationMem,
                },
            };

            using var handler = new ActivationCompletionHandler();
            var iid = IidIAudioClient;
            var hr = ActivateAudioInterfaceAsync(
                VirtualAudioDeviceProcessLoopback,
                in iid,
                ref propVariant,
                handler,
                out var asyncOp);

            if (hr < 0)
            {
                throw Marshal.GetExceptionForHR(hr) ?? new COMException("ActivateAudioInterfaceAsync failed.", hr);
            }

            try
            {
                if (!handler.Wait(TimeSpan.FromSeconds(4)))
                {
                    throw new TimeoutException("ActivateAudioInterfaceAsync completion handler timed out.");
                }

                audioClient = handler.GetAudioClient();
            }
            finally
            {
                if (asyncOp is not null)
                {
                    Marshal.ReleaseComObject(asyncOp);
                }
            }

            // Prefer 16kHz mono 16-bit PCM with WASAPI auto-conversion; fall back to 48kHz stereo 16-bit PCM.
            int captureRate = AudioResampler.TargetSampleRate;
            int captureChannels = 1;
            var initialized = TryInitializeClient(
                audioClient,
                captureRate,
                captureChannels,
                AudClientStreamFlagsLoopback | AudClientStreamFlagsEventCallback | AudClientStreamFlagsAutoConvertPcm | AudClientStreamFlagsSrcDefaultQuality,
                out formatMem,
                out var initHr);

            if (!initialized)
            {
                captureRate = 48000;
                captureChannels = 2;
                initialized = TryInitializeClient(
                    audioClient,
                    captureRate,
                    captureChannels,
                    AudClientStreamFlagsLoopback | AudClientStreamFlagsEventCallback,
                    out formatMem,
                    out initHr);
            }

            if (!initialized)
            {
                throw Marshal.GetExceptionForHR(initHr) ?? new COMException($"IAudioClient.Initialize failed (0x{initHr:X8}).", initHr);
            }

            audioEvent = CreateEventW(IntPtr.Zero, false, false, null);
            if (audioEvent == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to create WASAPI sample-ready event.");
            }

            var setEventHr = audioClient.SetEventHandle(audioEvent);
            if (setEventHr < 0)
            {
                throw Marshal.GetExceptionForHR(setEventHr) ?? new COMException("IAudioClient.SetEventHandle failed.", setEventHr);
            }

            var capIid = IidIAudioCaptureClient;
            var getServiceHr = audioClient.GetService(in capIid, out var serviceObj);
            if (getServiceHr < 0 || serviceObj is not IAudioCaptureClient cap)
            {
                throw Marshal.GetExceptionForHR(getServiceHr) ?? new COMException("IAudioClient.GetService(IAudioCaptureClient) failed.", getServiceHr);
            }
            captureClient = cap;

            var startHr = audioClient.Start();
            if (startHr < 0)
            {
                throw Marshal.GetExceptionForHR(startHr) ?? new COMException("IAudioClient.Start failed.", startHr);
            }

            readySignal.Set();

            var waitHandles = new[] { stopEvent, audioEvent };
            var blockAlign = captureChannels * sizeof(short);

            while (_running)
            {
                var waitResult = WaitForMultipleObjects(2, waitHandles, false, 100);
                if (waitResult == WaitObject0 || !_running)
                {
                    break;
                }

                while (_running)
                {
                    var packetHr = captureClient.GetNextPacketSize(out var packetFrames);
                    if (packetHr < 0 || packetFrames == 0)
                    {
                        break;
                    }

                    var bufHr = captureClient.GetBuffer(
                        out var dataPtr,
                        out var numFrames,
                        out var flags,
                        out _,
                        out _);

                    if (bufHr < 0)
                    {
                        break;
                    }

                    try
                    {
                        if (numFrames > 0)
                        {
                            var totalSamples = checked((int)numFrames * captureChannels);
                            if ((flags & AudClientBufferFlagsSilent) != 0 || dataPtr == IntPtr.Zero)
                            {
                                var silentOutCount = captureRate == AudioResampler.TargetSampleRate
                                    ? (int)numFrames
                                    : Math.Max(1, (int)((long)numFrames * AudioResampler.TargetSampleRate / captureRate));
                                _onSamples16kMono(new float[silentOutCount]);
                            }
                            else
                            {
                                var byteCount = checked((int)numFrames * blockAlign);
                                var pcmBytes = new byte[byteCount];
                                Marshal.Copy(dataPtr, pcmBytes, 0, byteCount);
                                var samples16k = AudioResampler.ResamplePcm16BytesTo16kMono(pcmBytes, captureRate, captureChannels);
                                if (samples16k.Length > 0)
                                {
                                    _onSamples16kMono(samples16k);
                                }
                            }
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFrames);
                    }
                }
            }

            audioClient.Stop();
        }
        catch (Exception ex)
        {
            if (!readySignal.IsSet)
            {
                setInitError(ex);
                readySignal.Set();
            }
            else
            {
                _onWarning?.Invoke($"WASAPI process loopback stopped: {ex.Message}");
            }
        }
        finally
        {
            _running = false;
            if (captureClient is not null) Marshal.ReleaseComObject(captureClient);
            if (audioClient is not null) Marshal.ReleaseComObject(audioClient);
            if (audioEvent != IntPtr.Zero) CloseHandle(audioEvent);
            if (formatMem != IntPtr.Zero) Marshal.FreeHGlobal(formatMem);
            if (activationMem != IntPtr.Zero) Marshal.FreeHGlobal(activationMem);
            if (comInitialized) CoUninitialize();
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryInitializeClient(
        IAudioClient audioClient,
        int sampleRate,
        int channels,
        uint streamFlags,
        out IntPtr formatMem,
        out int hr)
    {
        var fmt = CreatePcm16WaveFormat(sampleRate, channels);
        formatMem = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
        Marshal.StructureToPtr(fmt, formatMem, false);

        // 100ms buffer in 100-nanosecond units (1_000_000).
        hr = audioClient.Initialize(
            AudClientShareModeShared,
            streamFlags,
            hnsBufferDuration: 1_000_000,
            hnsPeriodicity: 0,
            pFormat: formatMem,
            audioSessionGuid: IntPtr.Zero);

        if (hr < 0)
        {
            Marshal.FreeHGlobal(formatMem);
            formatMem = IntPtr.Zero;
            return false;
        }

        return true;
    }

    private static WaveFormatEx CreatePcm16WaveFormat(int sampleRate, int channels)
    {
        var blockAlign = (ushort)(channels * sizeof(short));
        return new WaveFormatEx
        {
            wFormatTag = WaveFormatPcm,
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
            nBlockAlign = blockAlign,
            wBitsPerSample = 16,
            cbSize = 0,
        };
    }

    #region WASAPI COM & Win32 P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    internal struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public uint ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public uint ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint cbSize;
        public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariantBlob
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public Blob blob;
    }

    [ComImport]
    [Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(
            out int activateResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            uint shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint numBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long phnsLatency);

        [PreserveSig]
        int GetCurrentPadding(out uint numPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(uint shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr data,
            out uint numFramesToRead,
            out uint flags,
            out ulong devicePosition,
            out ulong qpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }

    [SupportedOSPlatform("windows")]
    private sealed class ActivationCompletionHandler :
        IActivateAudioInterfaceCompletionHandler,
        IAgileObject,
        IDisposable
    {
        private readonly ManualResetEventSlim _completed = new(false);
        private int _activateHr;
        private IAudioClient? _client;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                var hr = activateOperation.GetActivateResult(out var activateResult, out var activated);
                _activateHr = hr < 0 ? hr : activateResult;
                if (_activateHr >= 0 && activated is IAudioClient audioClient)
                {
                    _client = audioClient;
                }
            }
            catch (Exception ex)
            {
                _activateHr = ex.HResult != 0 ? ex.HResult : unchecked((int)0x80004005);
            }
            finally
            {
                _completed.Set();
            }

            return 0;
        }

        public bool Wait(TimeSpan timeout) => _completed.Wait(timeout);

        public IAudioClient GetAudioClient()
        {
            if (_activateHr < 0)
            {
                throw Marshal.GetExceptionForHR(_activateHr)
                      ?? new COMException($"WASAPI process loopback activation failed (0x{_activateHr:X8}).", _activateHr);
            }

            return _client ?? throw new InvalidOperationException("Activated interface did not implement IAudioClient.");
        }

        public void Dispose() => _completed.Dispose();
    }

    [SupportedOSPlatform("windows")]
    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        in Guid riid,
        ref PropVariantBlob activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation? activationOperation);

    [SupportedOSPlatform("windows")]
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [SupportedOSPlatform("windows")]
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(
        IntPtr lpEventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
        string? lpName);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr hEvent);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount,
        [MarshalAs(UnmanagedType.LPArray)] IntPtr[] lpHandles,
        [MarshalAs(UnmanagedType.Bool)] bool bWaitAll,
        uint dwMilliseconds);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion
}

/// <summary>
/// Native Windows default/indexed microphone (or audio input device) capture using WinMM
/// <c>waveInOpen</c>/<c>waveInAddBuffer</c> with 16kHz mono 16-bit PCM and zero external NuGet dependencies.
/// </summary>
public sealed class WindowsWaveInCapture : IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const uint MmSysErrNoError = 0;
    private const int BufferCount = 4;
    private const int SamplesPerBuffer = 1024; // 64ms at 16kHz
    private const uint WaitObject0 = 0x00000000;

    private readonly Action<float[]> _onSamples16kMono;
    private readonly Action<string>? _onWarning;
    private Thread? _readerThread;
    private IntPtr _stopEvent;
    private volatile bool _running;
    private bool _disposed;

    public WindowsWaveInCapture(
        Action<float[]> onSamples16kMono,
        Action<string>? onWarning = null)
    {
        _onSamples16kMono = onSamples16kMono ?? throw new ArgumentNullException(nameof(onSamples16kMono));
        _onWarning = onWarning;
    }

    public bool IsRunning => _running;

    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<AudioDeviceInfo> EnumerateInputDevices()
    {
        var list = new List<AudioDeviceInfo>();
        var count = waveInGetNumDevs();
        var capsSize = (uint)Marshal.SizeOf<WaveInCapsW>();

        for (uint i = 0; i < count; i++)
        {
            if (waveInGetDevCapsW((nuint)i, out var caps, capsSize) == MmSysErrNoError)
            {
                list.Add(new AudioDeviceInfo(
                    Id: i.ToString(),
                    Name: string.IsNullOrWhiteSpace(caps.szPname) ? $"Microphone #{i}" : caps.szPname.Trim(),
                    Kind: "input",
                    Channels: Math.Max(1, (int)caps.wChannels),
                    SampleRate: AudioResampler.TargetSampleRate,
                    IsDefault: i == 0));
            }
        }

        return list;
    }

    public void Start(string? deviceId = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WinMM microphone capture is only supported on Windows.");
        }

        StartWindows(deviceId);
    }

    public void Stop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        StopWindows();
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

    [SupportedOSPlatform("windows")]
    private void StartWindows(string? deviceId)
    {
        StopWindows();

        var resolvedId = ResolveDeviceId(deviceId);
        var stopEvent = CreateEventW(IntPtr.Zero, true, false, null);
        if (stopEvent == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create Win32 stop event for WinMM capture.");
        }

        _stopEvent = stopEvent;
        _running = true;

        using var ready = new ManualResetEventSlim(false);
        Exception? initError = null;

        var thread = new Thread(() =>
        {
            RunWaveInLoop(resolvedId, stopEvent, ready, ex => initError = ex);
        })
        {
            IsBackground = true,
            Name = $"WinMmWaveIn-{resolvedId}",
        };
        thread.Start();
        _readerThread = thread;

        if (!ready.Wait(TimeSpan.FromSeconds(3)))
        {
            StopWindows();
            throw new TimeoutException("Timed out opening Windows microphone via WinMM.");
        }

        if (initError is not null)
        {
            StopWindows();
            throw initError;
        }
    }

    [SupportedOSPlatform("windows")]
    private void StopWindows()
    {
        _running = false;
        var stopEvent = Interlocked.Exchange(ref _stopEvent, IntPtr.Zero);
        if (stopEvent != IntPtr.Zero)
        {
            SetEvent(stopEvent);
        }

        var thread = Interlocked.Exchange(ref _readerThread, null);
        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        if (stopEvent != IntPtr.Zero)
        {
            CloseHandle(stopEvent);
        }
    }

    [SupportedOSPlatform("windows")]
    private static uint ResolveDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) ||
            deviceId.Equals("default", StringComparison.OrdinalIgnoreCase) ||
            deviceId == "-1")
        {
            return WaveMapper;
        }

        if (uint.TryParse(deviceId.Trim(), out var numericId))
        {
            return numericId;
        }

        // Match by name substring against available WinMM input devices.
        var devices = EnumerateInputDevices();
        foreach (var dev in devices)
        {
            if (dev.Name.Contains(deviceId.Trim(), StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(dev.Id, out var matchedId))
            {
                return matchedId;
            }
        }

        return WaveMapper;
    }

    [SupportedOSPlatform("windows")]
    private void RunWaveInLoop(
        uint deviceId,
        IntPtr stopEvent,
        ManualResetEventSlim ready,
        Action<Exception> setInitError)
    {
        IntPtr waveInHandle = IntPtr.Zero;
        IntPtr dataEvent = IntPtr.Zero;
        var buffers = new byte[BufferCount][];
        var bufferHandles = new GCHandle[BufferCount];
        var headerPtrs = new IntPtr[BufferCount];
        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
        var bufferBytes = SamplesPerBuffer * sizeof(short);

        try
        {
            dataEvent = CreateEventW(IntPtr.Zero, false, false, null);
            if (dataEvent == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to create WinMM buffer event.");
            }

            var format = new WindowsWasapiProcessLoopback.WaveFormatEx
            {
                wFormatTag = 1, // WAVE_FORMAT_PCM
                nChannels = 1,
                nSamplesPerSec = AudioResampler.TargetSampleRate,
                nAvgBytesPerSec = AudioResampler.TargetSampleRate * sizeof(short),
                nBlockAlign = sizeof(short),
                wBitsPerSample = 16,
                cbSize = 0,
            };

            var openRes = waveInOpen(
                out waveInHandle,
                deviceId,
                ref format,
                (nuint)dataEvent,
                0,
                CallbackEvent);

            if (openRes != MmSysErrNoError)
            {
                throw new InvalidOperationException($"waveInOpen failed with MMRESULT={openRes}.");
            }

            for (var i = 0; i < BufferCount; i++)
            {
                buffers[i] = new byte[bufferBytes];
                bufferHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                var hdr = new WaveHdr
                {
                    lpData = bufferHandles[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)bufferBytes,
                };
                headerPtrs[i] = Marshal.AllocHGlobal((int)headerSize);
                Marshal.StructureToPtr(hdr, headerPtrs[i], false);

                var prepRes = waveInPrepareHeader(waveInHandle, headerPtrs[i], headerSize);
                if (prepRes != MmSysErrNoError)
                {
                    throw new InvalidOperationException($"waveInPrepareHeader failed with MMRESULT={prepRes}.");
                }

                var addRes = waveInAddBuffer(waveInHandle, headerPtrs[i], headerSize);
                if (addRes != MmSysErrNoError)
                {
                    throw new InvalidOperationException($"waveInAddBuffer failed with MMRESULT={addRes}.");
                }
            }

            var startRes = waveInStart(waveInHandle);
            if (startRes != MmSysErrNoError)
            {
                throw new InvalidOperationException($"waveInStart failed with MMRESULT={startRes}.");
            }

            ready.Set();

            var handles = new[] { stopEvent, dataEvent };
            while (_running)
            {
                var waitRes = WaitForMultipleObjects(2, handles, false, 100);
                if (waitRes == WaitObject0 || !_running)
                {
                    break;
                }

                for (var i = 0; i < BufferCount && _running; i++)
                {
                    var hdr = Marshal.PtrToStructure<WaveHdr>(headerPtrs[i]);
                    if ((hdr.dwFlags & WhdrDone) == 0)
                    {
                        continue;
                    }

                    if (hdr.dwBytesRecorded > 0)
                    {
                        var recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)buffers[i].Length);
                        var samples16k = AudioResampler.ResamplePcm16BytesTo16kMono(
                            buffers[i].AsSpan(0, recorded),
                            AudioResampler.TargetSampleRate,
                            channels: 1);
                        if (samples16k.Length > 0)
                        {
                            _onSamples16kMono(samples16k);
                        }
                    }

                    hdr.dwBytesRecorded = 0;
                    hdr.dwFlags &= ~WhdrDone;
                    Marshal.StructureToPtr(hdr, headerPtrs[i], false);
                    waveInAddBuffer(waveInHandle, headerPtrs[i], headerSize);
                }
            }
        }
        catch (Exception ex)
        {
            if (!ready.IsSet)
            {
                setInitError(ex);
                ready.Set();
            }
            else
            {
                _onWarning?.Invoke($"Windows microphone capture stopped: {ex.Message}");
            }
        }
        finally
        {
            _running = false;
            if (waveInHandle != IntPtr.Zero)
            {
                waveInStop(waveInHandle);
                waveInReset(waveInHandle);
                for (var i = 0; i < BufferCount; i++)
                {
                    if (headerPtrs[i] != IntPtr.Zero)
                    {
                        waveInUnprepareHeader(waveInHandle, headerPtrs[i], headerSize);
                    }
                }
                waveInClose(waveInHandle);
            }

            for (var i = 0; i < BufferCount; i++)
            {
                if (headerPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(headerPtrs[i]);
                if (bufferHandles[i].IsAllocated) bufferHandles[i].Free();
            }

            if (dataEvent != IntPtr.Zero) CloseHandle(dataEvent);
        }
    }

    #region WinMM P/Invoke

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCapsW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;

        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nuint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public nuint reserved;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint waveInGetDevCapsW(nuint uDeviceID, out WaveInCapsW pwic, uint cbwic);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInOpen(
        out IntPtr phwi,
        uint uDeviceID,
        ref WindowsWasapiProcessLoopback.WaveFormatEx pwfx,
        nuint dwCallback,
        nuint dwInstance,
        uint fdwOpen);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInStart(IntPtr hwi);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInStop(IntPtr hwi);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInReset(IntPtr hwi);

    [SupportedOSPlatform("windows")]
    [DllImport("winmm.dll")]
    private static extern uint waveInClose(IntPtr hwi);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(
        IntPtr lpEventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
        string? lpName);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr hEvent);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount,
        [MarshalAs(UnmanagedType.LPArray)] IntPtr[] lpHandles,
        [MarshalAs(UnmanagedType.Bool)] bool bWaitAll,
        uint dwMilliseconds);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion
}
