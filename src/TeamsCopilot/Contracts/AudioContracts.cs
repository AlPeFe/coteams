using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace TeamsCopilot.Contracts;

public sealed record AudioChunk(
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("speaker_label")] string SpeakerLabel,
    [property: JsonIgnore] byte[] WavBytes,
    [property: JsonPropertyName("duration_sec")] double DurationSec,
    [property: JsonPropertyName("speech_sec")] double SpeechSec,
    [property: JsonPropertyName("timestamp")] double Timestamp);

public sealed record ProcessCandidate(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("cmdline_hint")] string CmdlineHint = "",
    [property: JsonPropertyName("is_recommended")] bool IsRecommended = false);

public sealed record AudioDeviceInfo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("channels")] int Channels,
    [property: JsonPropertyName("sample_rate")] int SampleRate,
    [property: JsonPropertyName("is_default")] bool IsDefault = false);

public sealed record AudioCaptureOptions(
    string RemoteMode = "process",
    string ProcessName = "",
    int? TargetPid = null,
    string RemoteDevice = "",
    string MicDevice = "",
    bool EnableMic = true,
    double MinSpeechSec = 4.0,
    double MaxChunkSec = 12.0,
    double SilenceSplitSec = 0.65,
    double EnergyThreshold = 0.012,
    string SileroOnnxPath = "./models/silero_vad.onnx");

public sealed record CaptureStatusInfo(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("pid")] int? Pid,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
    [property: JsonPropertyName("vad_backend")] string VadBackend = "rms");

public interface IAudioSourceDiscovery
{
    IReadOnlyList<ProcessCandidate> ListTeamsProcesses(string preferredName = "");
    int? FindTargetPid(string processName);
    IReadOnlyList<AudioDeviceInfo> ListAudioDevices();
}

/// <summary>
/// Dual-channel audio capture manager (remote Teams audio = "Otros", local mic = "Yo")
/// feeding VAD chunkers into a bounded Channel&lt;AudioChunk&gt;.
/// </summary>
public interface IAudioCaptureManager : IDisposable
{
    bool IsRunning { get; }
    string StatusMessage { get; }
    int? ResolvedPid { get; }
    ChannelReader<AudioChunk> Chunks { get; }

    /// <summary>
    /// Starts remote and optional local microphone capture using the specified options.
    /// Calling Start resets internal VAD state and prepares the output channel for consumers.
    /// </summary>
    CaptureStatusInfo Start(AudioCaptureOptions options);

    /// <summary>
    /// Stops active OS capture backends, flushes buffered speech to Chunks, and releases native handles.
    /// </summary>
    void Stop();

    /// <summary>
    /// Feeds synthetic/recorded float32 PCM samples (used in mock mode and automated tests).
    /// </summary>
    void InjectPcm(
        ReadOnlySpan<float> samples,
        int sampleRate = 16000,
        int channels = 1,
        string channel = "remote");

    /// <summary>
    /// Feeds synthetic/recorded 16-bit integer PCM samples (used in mock mode and automated tests).
    /// </summary>
    void InjectPcm16(
        ReadOnlySpan<short> samples,
        int sampleRate = 16000,
        int channels = 1,
        string channel = "remote");

    /// <summary>
    /// Forces both remote and local VAD chunkers to flush any buffered speech into Chunks.
    /// </summary>
    void FlushAll();
}
