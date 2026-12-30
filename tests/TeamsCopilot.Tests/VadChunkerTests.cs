using System.Buffers.Binary;
using System.Text;
using TeamsCopilot.Audio;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Tests;

public sealed class VadChunkerTests
{
    private const int SampleRate = 16000;

    private static float[] GenerateSine(double durationSec, float amplitude = 0.25f, double freqHz = 440.0, int sampleRate = SampleRate)
    {
        var count = (int)Math.Round(durationSec * sampleRate);
        var buf = new float[count];
        for (var i = 0; i < count; i++)
        {
            buf[i] = amplitude * MathF.Sin((float)(2.0 * Math.PI * freqHz * i / sampleRate));
        }
        return buf;
    }

    private static float[] GenerateSilence(double durationSec, int sampleRate = SampleRate) =>
        new float[(int)Math.Round(durationSec * sampleRate)];

    [Fact]
    public void Resampler_48kHzStereoFloat32_To_16kHzMonoFloat32_Exact3To1Average()
    {
        // 1 second of 48kHz stereo = 48000 frames * 2 channels = 96000 samples.
        const int frames48k = 48000;
        var stereo = new float[frames48k * 2];
        for (var f = 0; f < frames48k; f++)
        {
            // Left = 0.6, Right = 0.2 -> mono average = 0.4.
            stereo[f * 2] = 0.6f;
            stereo[f * 2 + 1] = 0.2f;
        }

        var mono16k = AudioResampler.ResampleTo16kMono(stereo, sourceSampleRate: 48000, channels: 2);

        Assert.Equal(16000, mono16k.Length);
        Assert.InRange(mono16k[0], 0.399f, 0.401f);
        Assert.InRange(mono16k[^1], 0.399f, 0.401f);
    }

    [Fact]
    public void Resampler_48kHzStereoInt16_AndGeneric44100_WorkAccurately()
    {
        // 3000 frames @ 48kHz stereo -> 1000 samples @ 16kHz mono.
        var stereo16 = new short[3000 * 2];
        for (var f = 0; f < 3000; f++)
        {
            stereo16[f * 2] = 16384;     // +0.5
            stereo16[f * 2 + 1] = -8192; // -0.25 -> average +0.125
        }

        var mono16k = AudioResampler.ResampleInt16To16kMono(stereo16, sourceSampleRate: 48000, channels: 2);
        Assert.Equal(1000, mono16k.Length);
        Assert.InRange(mono16k[500], 0.124f, 0.126f);

        // Generic linear fallback: 44100Hz mono -> 16000Hz mono.
        var tone44k = GenerateSine(1.0, amplitude: 0.5f, freqHz: 200.0, sampleRate: 44100);
        var resampled = AudioResampler.ResampleTo16kMono(tone44k, sourceSampleRate: 44100, channels: 1);
        Assert.InRange(resampled.Length, 15990, 16010);
    }

    [Fact]
    public void Pcm16ToWavBytes_ProducesValidStandard44ByteRiffHeader()
    {
        var pcm = new short[1600]; // 0.1s @ 16kHz mono
        for (var i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)(i % 200);
        }

        var wav = AudioResampler.Pcm16ToWavBytes(pcm, sampleRate: 16000, channels: 1);

        Assert.Equal(44 + pcm.Length * 2, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));     // PCM
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));     // mono
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4))); // sample rate
        Assert.Equal(32000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28, 4))); // byte rate
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32, 2)));     // block align
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));    // bits per sample
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm.Length * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
    }

    [Fact]
    public void VadChunker_MergesShortClipsUnder4s_ThenSplitsOnNaturalPauseOnceAbove4s()
    {
        using var vad = new VadChunker(
            channel: "remote",
            speakerLabel: "Otros",
            minSpeechSec: 4.0,
            maxChunkSec: 12.0,
            silenceSplitSec: 0.65,
            sileroOnnxPath: null);

        Assert.Equal("rms", vad.VadBackend);

        // First short clip (2.2s speech) + short pause (0.8s < longPauseFlushSec 2.2s):
        // must NOT split yet because accumulated speech < 4.0s.
        var emitted1 = vad.Push(GenerateSine(2.2));
        var emitted2 = vad.Push(GenerateSilence(0.8));
        Assert.Empty(emitted1);
        Assert.Empty(emitted2);

        // Second short clip (2.3s speech, total speech ~4.5s >= 4.0s) + natural pause (0.8s >= 0.65s):
        // must merge both clips and emit 1 combined chunk.
        var emitted3 = vad.Push(GenerateSine(2.3));
        Assert.Empty(emitted3);

        var emitted4 = vad.Push(GenerateSilence(0.8));
        var chunk = Assert.Single(emitted4);
        Assert.Equal("remote", chunk.Channel);
        Assert.Equal("Otros", chunk.SpeakerLabel);
        Assert.True(chunk.SpeechSec >= 4.0, $"Expected merged speech >= 4.0s, got {chunk.SpeechSec}");
        Assert.True(chunk.DurationSec >= 4.5, $"Expected merged chunk duration >= 4.5s, got {chunk.DurationSec}");
        Assert.Equal("RIFF", Encoding.ASCII.GetString(chunk.WavBytes, 0, 4));
    }

    [Fact]
    public void VadChunker_SplitsOnPauseAfter4sSpeech()
    {
        using var vad = new VadChunker(
            channel: "local",
            speakerLabel: "Yo",
            minSpeechSec: 4.0,
            maxChunkSec: 12.0,
            silenceSplitSec: 0.65,
            sileroOnnxPath: null);

        var chunks = new List<AudioChunk>();
        chunks.AddRange(vad.Push(GenerateSine(4.5)));
        Assert.Empty(chunks);

        chunks.AddRange(vad.Push(GenerateSilence(0.8)));
        var first = Assert.Single(chunks);
        Assert.Equal("local", first.Channel);
        Assert.Equal("Yo", first.SpeakerLabel);
        Assert.InRange(first.SpeechSec, 4.3, 4.7);
    }

    [Fact]
    public void VadChunker_CapsContinuousSpeechAtMaxChunkSec()
    {
        using var vad = new VadChunker(
            minSpeechSec: 4.0,
            maxChunkSec: 10.0,
            silenceSplitSec: 0.65,
            sileroOnnxPath: null);

        // Push 13s of continuous speech with no silence.
        var emitted = vad.Push(GenerateSine(13.0));

        var chunk = Assert.Single(emitted);
        Assert.InRange(chunk.DurationSec, 9.9, 10.1);
        Assert.True(chunk.WavBytes.Length > 44);
    }

    [Fact]
    public void VadChunker_DropsTinyClicks_UnderMinDropSec()
    {
        using var vad = new VadChunker(
            minSpeechSec: 4.0,
            maxChunkSec: 12.0,
            silenceSplitSec: 0.65,
            longPauseFlushSec: 2.2,
            minShortUtteranceSec: 0.8,
            minDropSec: 0.35,
            sileroOnnxPath: null);

        // 0.15s click followed by long silence (2.5s) -> must be dropped.
        var emittedClick = new List<AudioChunk>();
        emittedClick.AddRange(vad.Push(GenerateSine(0.15)));
        emittedClick.AddRange(vad.Push(GenerateSilence(2.5)));
        Assert.Empty(emittedClick);

        // 0.2s click followed by explicit Flush() -> must also be dropped (< 0.35s).
        Assert.Empty(vad.Push(GenerateSine(0.20)));
        Assert.Null(vad.Flush());
    }

    [Fact]
    public void VadChunker_FlushesShortUtteranceOnLongPause()
    {
        using var vad = new VadChunker(
            minSpeechSec: 4.0,
            maxChunkSec: 12.0,
            silenceSplitSec: 0.65,
            longPauseFlushSec: 2.2,
            minShortUtteranceSec: 0.8,
            sileroOnnxPath: null);

        var emitted = new List<AudioChunk>();
        emitted.AddRange(vad.Push(GenerateSine(1.2)));
        emitted.AddRange(vad.Push(GenerateSilence(2.4)));

        var chunk = Assert.Single(emitted);
        Assert.InRange(chunk.SpeechSec, 1.0, 1.35);
    }
}
