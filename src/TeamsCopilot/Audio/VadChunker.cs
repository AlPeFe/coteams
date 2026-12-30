using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Audio;

/// <summary>
/// Smart Voice Activity Detection (VAD) chunker tuned for Cohere Transcribe 2 Nano:
/// - Merges short speech utterances &lt; MinSpeechSec (default 4.0s)
/// - Splits on natural pauses &gt;= SilenceSplitSec (default 0.65s) once speech &gt;= MinSpeechSec
/// - Flushes shorter utterances (&gt;= 0.8s) on long pauses (&gt;= 2.2s)
/// - Hard-caps chunks at MaxChunkSec (default 12.0s)
/// - Drops tiny clicks/artifacts &lt; 0.35s
/// Supports Silero VAD v5 (and v4) ONNX via Microsoft.ML.OnnxRuntime when the model exists,
/// falling back cleanly to RMS energy VAD.
/// </summary>
public sealed class VadChunker : IDisposable
{
    public const int FrameSamples = 512; // 32ms at 16kHz (native Silero VAD v5 frame size)
    private const int PreRollFrames = 8; // ~256ms pre-roll so word starts are preserved
    private const int TrailingKeepFrames = 5; // ~160ms trailing silence kept after speech

    private readonly object _sync = new();
    private readonly List<float> _pendingResidual = new(FrameSamples * 2);
    private readonly Queue<float[]> _preRoll = new(PreRollFrames + 1);
    private readonly List<float> _segmentBuffer = new(AudioResampler.TargetSampleRate * 12);

    private SileroVadOnnx? _silero;
    private bool _hasActiveSegment;
    private int _speechFrames;
    private int _trailingSilenceFrames;
    private double _segmentStartTimestamp;
    private bool _disposed;

    public VadChunker(
        string channel = "remote",
        string speakerLabel = "Otros",
        int sampleRate = AudioResampler.TargetSampleRate,
        double minSpeechSec = 4.0,
        double maxChunkSec = 12.0,
        double silenceSplitSec = 0.65,
        double longPauseFlushSec = 2.2,
        double minShortUtteranceSec = 0.8,
        double minDropSec = 0.35,
        double energyThreshold = 0.012,
        float sileroThreshold = 0.45f,
        string? sileroOnnxPath = "./models/silero_vad.onnx")
    {
        Channel = string.IsNullOrWhiteSpace(channel) ? "remote" : channel;
        SpeakerLabel = string.IsNullOrWhiteSpace(speakerLabel) ? "Otros" : speakerLabel;
        SampleRate = sampleRate > 0 ? sampleRate : AudioResampler.TargetSampleRate;
        MinSpeechSec = Math.Max(0.5, minSpeechSec);
        MaxChunkSec = Math.Max(MinSpeechSec, maxChunkSec);
        SilenceSplitSec = Math.Max(0.1, silenceSplitSec);
        LongPauseFlushSec = Math.Max(SilenceSplitSec, longPauseFlushSec);
        MinShortUtteranceSec = Math.Max(0.35, minShortUtteranceSec);
        MinDropSec = Math.Max(0.05, minDropSec);
        EnergyThreshold = Math.Max(0.0005, energyThreshold);
        SileroThreshold = Math.Clamp(sileroThreshold, 0.05f, 0.95f);

        TryInitializeSilero(sileroOnnxPath);
    }

    public string Channel { get; }
    public string SpeakerLabel { get; }
    public int SampleRate { get; }
    public double MinSpeechSec { get; }
    public double MaxChunkSec { get; }
    public double SilenceSplitSec { get; }
    public double LongPauseFlushSec { get; }
    public double MinShortUtteranceSec { get; }
    public double MinDropSec { get; }
    public double EnergyThreshold { get; }
    public float SileroThreshold { get; }

    /// <summary>
    /// Active VAD backend: "silero" when ONNX loaded cleanly, otherwise "rms".
    /// </summary>
    public string VadBackend => _silero is not null ? "silero" : "rms";

    /// <summary>
    /// Optional non-fatal diagnostic when Silero ONNX was requested but could not be loaded.
    /// </summary>
    public string? BackendWarning { get; private set; }

    /// <summary>
    /// Pushes 16kHz mono float32 PCM samples into the VAD state machine and returns any completed chunks.
    /// </summary>
    public IReadOnlyList<AudioChunk> Push(ReadOnlySpan<float> samples16kMono, double? timestamp = null)
    {
        if (samples16kMono.IsEmpty)
        {
            return Array.Empty<AudioChunk>();
        }

        List<AudioChunk>? emitted = null;
        var now = timestamp ?? NowUnixSeconds();

        lock (_sync)
        {
            if (_disposed)
            {
                return Array.Empty<AudioChunk>();
            }

            foreach (var sample in samples16kMono)
            {
                _pendingResidual.Add(sample);
            }

            var frame = new float[FrameSamples];
            var consumed = 0;

            while (_pendingResidual.Count - consumed >= FrameSamples)
            {
                _pendingResidual.CopyTo(consumed, frame, 0, FrameSamples);
                consumed += FrameSamples;

                var chunk = ProcessFrame(frame, now);
                if (chunk is not null)
                {
                    emitted ??= new List<AudioChunk>(2);
                    emitted.Add(chunk);
                }
            }

            if (consumed > 0)
            {
                _pendingResidual.RemoveRange(0, consumed);
            }
        }

        return emitted is null ? Array.Empty<AudioChunk>() : emitted;
    }

    /// <summary>
    /// Forces emission of any buffered speech (&gt;= MinDropSec), discarding clicks/noise below MinDropSec.
    /// </summary>
    public AudioChunk? Flush(double? timestamp = null)
    {
        var now = timestamp ?? NowUnixSeconds();

        lock (_sync)
        {
            if (_disposed)
            {
                return null;
            }

            // Process any tail samples padded to a frame if we already have an active segment.
            if (_hasActiveSegment && _pendingResidual.Count > 0)
            {
                _segmentBuffer.AddRange(_pendingResidual);
            }
            _pendingResidual.Clear();

            if (!_hasActiveSegment || _segmentBuffer.Count == 0)
            {
                ResetSegmentState();
                return null;
            }

            var speechSec = (_speechFrames * FrameSamples) / (double)SampleRate;
            AudioChunk? result = null;
            if (speechSec >= MinDropSec)
            {
                result = BuildChunk(trimExcessSilence: true, fallbackTimestamp: now);
            }

            ResetSegmentState();
            return result;
        }
    }

    /// <summary>
    /// Resets all internal audio buffers and Silero recurrent state.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            _pendingResidual.Clear();
            _preRoll.Clear();
            ResetSegmentState();
            _silero?.ResetState();
        }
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
            _silero?.Dispose();
            _silero = null;
            _pendingResidual.Clear();
            _preRoll.Clear();
            _segmentBuffer.Clear();
        }
    }

    private AudioChunk? ProcessFrame(float[] frame, double now)
    {
        var isSpeech = DetectSpeech(frame);

        if (!_hasActiveSegment)
        {
            if (isSpeech)
            {
                _hasActiveSegment = true;
                _segmentBuffer.Clear();
                while (_preRoll.Count > 0)
                {
                    _segmentBuffer.AddRange(_preRoll.Dequeue());
                }
                _segmentBuffer.AddRange(frame);
                _speechFrames = 1;
                _trailingSilenceFrames = 0;
                _segmentStartTimestamp = now;
            }
            else
            {
                var copy = new float[FrameSamples];
                Array.Copy(frame, copy, FrameSamples);
                _preRoll.Enqueue(copy);
                while (_preRoll.Count > PreRollFrames)
                {
                    _preRoll.Dequeue();
                }
            }

            return null;
        }

        // Currently accumulating an active speech segment.
        _segmentBuffer.AddRange(frame);

        if (isSpeech)
        {
            _speechFrames++;
            _trailingSilenceFrames = 0;
        }
        else
        {
            _trailingSilenceFrames++;
        }

        var totalSec = _segmentBuffer.Count / (double)SampleRate;
        var speechSec = (_speechFrames * FrameSamples) / (double)SampleRate;
        var trailingSilenceSec = (_trailingSilenceFrames * FrameSamples) / (double)SampleRate;

        // Rule 1: Hard cap at MaxChunkSec (12.0s) so STT latency stays bounded.
        if (totalSec >= MaxChunkSec)
        {
            AudioChunk? chunk = speechSec >= MinDropSec
                ? BuildChunk(trimExcessSilence: false, fallbackTimestamp: now)
                : null;
            ResetSegmentState();
            return chunk;
        }

        // Rule 2: Natural pause split once accumulated speech >= MinSpeechSec (4.0s).
        if (trailingSilenceSec >= SilenceSplitSec && speechSec >= MinSpeechSec)
        {
            var chunk = BuildChunk(trimExcessSilence: true, fallbackTimestamp: now);
            ResetSegmentState();
            return chunk;
        }

        // Rule 3: Long-pause flush (>= 2.2s) for shorter utterances (>= 0.8s); drop tiny clicks (< 0.8s).
        if (trailingSilenceSec >= LongPauseFlushSec)
        {
            AudioChunk? chunk = speechSec >= MinShortUtteranceSec
                ? BuildChunk(trimExcessSilence: true, fallbackTimestamp: now)
                : null;
            ResetSegmentState();
            return chunk;
        }

        return null;
    }

    private AudioChunk BuildChunk(bool trimExcessSilence, double fallbackTimestamp)
    {
        var count = _segmentBuffer.Count;
        if (trimExcessSilence && _trailingSilenceFrames > TrailingKeepFrames)
        {
            var trimSamples = (_trailingSilenceFrames - TrailingKeepFrames) * FrameSamples;
            count = Math.Max(FrameSamples, count - trimSamples);
        }

        var samples = new float[count];
        _segmentBuffer.CopyTo(0, samples, 0, count);

        var wavBytes = AudioResampler.Float32ToWavBytes(samples, SampleRate, channels: 1);
        var durationSec = count / (double)SampleRate;
        var speechSec = (_speechFrames * FrameSamples) / (double)SampleRate;
        var ts = _segmentStartTimestamp > 0 ? _segmentStartTimestamp : fallbackTimestamp;

        return new AudioChunk(
            Channel: Channel,
            SpeakerLabel: SpeakerLabel,
            WavBytes: wavBytes,
            DurationSec: Math.Round(durationSec, 3),
            SpeechSec: Math.Round(speechSec, 3),
            Timestamp: ts);
    }

    private void ResetSegmentState()
    {
        _hasActiveSegment = false;
        _segmentBuffer.Clear();
        _speechFrames = 0;
        _trailingSilenceFrames = 0;
        _segmentStartTimestamp = 0;
        _preRoll.Clear();
    }

    private bool DetectSpeech(ReadOnlySpan<float> frame)
    {
        if (_silero is not null)
        {
            try
            {
                var prob = _silero.PredictProbability(frame, SampleRate);
                return prob >= SileroThreshold;
            }
            catch (Exception ex)
            {
                // Gracefully degrade to RMS VAD if ONNX runtime inference fails at runtime.
                BackendWarning = $"Silero VAD inference failed ({ex.Message}); switched to RMS VAD.";
                _silero.Dispose();
                _silero = null;
            }
        }

        return ComputeRms(frame) >= EnergyThreshold;
    }

    internal static double ComputeRms(ReadOnlySpan<float> frame)
    {
        if (frame.IsEmpty)
        {
            return 0.0;
        }

        double sumSq = 0.0;
        for (var i = 0; i < frame.Length; i++)
        {
            double s = frame[i];
            sumSq += s * s;
        }
        return Math.Sqrt(sumSq / frame.Length);
    }

    private void TryInitializeSilero(string? sileroOnnxPath)
    {
        if (string.IsNullOrWhiteSpace(sileroOnnxPath))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(sileroOnnxPath);
            if (!File.Exists(fullPath))
            {
                return;
            }

            _silero = new SileroVadOnnx(fullPath);
        }
        catch (Exception ex)
        {
            BackendWarning = $"Could not load Silero VAD ONNX from '{sileroOnnxPath}': {ex.Message}. Falling back to RMS VAD.";
            _silero = null;
        }
    }

    private static double NowUnixSeconds() =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>
    /// Thin wrapper around Microsoft.ML.OnnxRuntime for Silero VAD v5 (input + state + sr)
    /// and v4 (input + h + c + sr) ONNX models.
    /// </summary>
    private sealed class SileroVadOnnx : IDisposable
    {
        private const int V5ContextSize = 64;
        private readonly InferenceSession _session;
        private readonly bool _isV5;
        private readonly bool _srIsScalar;
        private readonly string _inputName;
        private readonly string _srName;

        // Silero v5 state: [2, 1, 128] + 64-sample context window
        private float[] _stateV5 = new float[2 * 1 * 128];
        private readonly float[] _contextV5 = new float[V5ContextSize];

        // Silero v4 state: h/c [2, 1, 64]
        private float[] _hV4 = new float[2 * 1 * 64];
        private float[] _cV4 = new float[2 * 1 * 64];

        public SileroVadOnnx(string modelPath)
        {
            using var options = new Microsoft.ML.OnnxRuntime.SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_BASIC,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            };

            _session = new InferenceSession(modelPath, options);
            var inputs = _session.InputMetadata;

            _inputName = inputs.ContainsKey("input") ? "input" : inputs.Keys.First();
            _srName = inputs.ContainsKey("sr") ? "sr" : "sr";
            _isV5 = inputs.ContainsKey("state");

            if (inputs.TryGetValue(_srName, out var srMeta))
            {
                _srIsScalar = srMeta.Dimensions.Length == 0;
            }
        }

        public float PredictProbability(ReadOnlySpan<float> frame512, int sampleRate)
        {
            var srTensor = _srIsScalar
                ? new DenseTensor<long>(new[] { (long)sampleRate }, ReadOnlySpan<int>.Empty)
                : new DenseTensor<long>(new[] { (long)sampleRate }, new[] { 1 });

            if (_isV5)
            {
                // Official Silero VAD v5 prepends 64 context samples to each 512-sample 16kHz window.
                var inputBuf = new float[V5ContextSize + frame512.Length];
                Array.Copy(_contextV5, 0, inputBuf, 0, V5ContextSize);
                frame512.CopyTo(inputBuf.AsSpan(V5ContextSize));
                frame512.Slice(frame512.Length - V5ContextSize, V5ContextSize).CopyTo(_contextV5);

                var inputTensor = new DenseTensor<float>(inputBuf, new[] { 1, inputBuf.Length });
                var stateTensor = new DenseTensor<float>(_stateV5, new[] { 2, 1, 128 });

                var feeds = new List<NamedOnnxValue>(3)
                {
                    NamedOnnxValue.CreateFromTensor(_inputName, inputTensor),
                    NamedOnnxValue.CreateFromTensor("state", stateTensor),
                    NamedOnnxValue.CreateFromTensor(_srName, srTensor),
                };

                using var outputs = _session.Run(feeds);
                var prob = 0.0f;
                foreach (var item in outputs)
                {
                    if (item.Name.Equals("stateN", StringComparison.OrdinalIgnoreCase) ||
                        item.Name.Equals("state", StringComparison.OrdinalIgnoreCase))
                    {
                        var nextState = item.AsEnumerable<float>().ToArray();
                        if (nextState.Length == _stateV5.Length)
                        {
                            _stateV5 = nextState;
                        }
                    }
                    else
                    {
                        prob = item.AsEnumerable<float>().FirstOrDefault();
                    }
                }
                return prob;
            }
            else
            {
                var inputBuf = frame512.ToArray();
                var inputTensor = new DenseTensor<float>(inputBuf, new[] { 1, inputBuf.Length });
                var hTensor = new DenseTensor<float>(_hV4, new[] { 2, 1, 64 });
                var cTensor = new DenseTensor<float>(_cV4, new[] { 2, 1, 64 });

                var feeds = new List<NamedOnnxValue>(4)
                {
                    NamedOnnxValue.CreateFromTensor(_inputName, inputTensor),
                    NamedOnnxValue.CreateFromTensor("h", hTensor),
                    NamedOnnxValue.CreateFromTensor("c", cTensor),
                    NamedOnnxValue.CreateFromTensor(_srName, srTensor),
                };

                using var outputs = _session.Run(feeds);
                var prob = 0.0f;
                foreach (var item in outputs)
                {
                    if (item.Name.Equals("hn", StringComparison.OrdinalIgnoreCase))
                    {
                        var nextH = item.AsEnumerable<float>().ToArray();
                        if (nextH.Length == _hV4.Length) _hV4 = nextH;
                    }
                    else if (item.Name.Equals("cn", StringComparison.OrdinalIgnoreCase))
                    {
                        var nextC = item.AsEnumerable<float>().ToArray();
                        if (nextC.Length == _cV4.Length) _cV4 = nextC;
                    }
                    else
                    {
                        prob = item.AsEnumerable<float>().FirstOrDefault();
                    }
                }
                return prob;
            }
        }

        public void ResetState()
        {
            Array.Clear(_stateV5);
            Array.Clear(_contextV5);
            Array.Clear(_hV4);
            Array.Clear(_cV4);
        }

        public void Dispose() => _session.Dispose();
    }
}
