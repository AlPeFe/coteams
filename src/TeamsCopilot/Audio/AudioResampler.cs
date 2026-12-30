using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TeamsCopilot.Audio;

/// <summary>
/// Fast PCM conversion, resampling (optimized 48kHz -&gt; 16kHz 3:1 average + generic linear fallback),
/// and standard 16-bit PCM WAV encoding.
/// </summary>
public static class AudioResampler
{
    public const int TargetSampleRate = 16000;
    private const float Int16ToFloatScale = 1.0f / 32768.0f;

    /// <summary>
    /// Converts interleaved float32 PCM samples at <paramref name="sourceSampleRate"/> and
    /// <paramref name="channels"/> to 16kHz mono float32 PCM.
    /// Uses an exact 3:1 box filter when <paramref name="sourceSampleRate"/> == 48000.
    /// </summary>
    public static float[] ResampleTo16kMono(
        ReadOnlySpan<float> samples,
        int sourceSampleRate,
        int channels = 1)
    {
        return ResampleToMono(samples, sourceSampleRate, TargetSampleRate, channels);
    }

    /// <summary>
    /// Converts interleaved 16-bit signed PCM samples to 16kHz mono float32 PCM.
    /// </summary>
    public static float[] ResampleInt16To16kMono(
        ReadOnlySpan<short> samples,
        int sourceSampleRate,
        int channels = 1)
    {
        if (samples.IsEmpty || sourceSampleRate <= 0)
        {
            return Array.Empty<float>();
        }

        channels = Math.Max(1, channels);
        var frameCount = samples.Length / channels;
        if (frameCount == 0)
        {
            return Array.Empty<float>();
        }

        // Fast path: 16kHz mono int16 -> float32 without intermediate buffer.
        if (sourceSampleRate == TargetSampleRate && channels == 1)
        {
            var output = new float[frameCount];
            for (var i = 0; i < frameCount; i++)
            {
                output[i] = samples[i] * Int16ToFloatScale;
            }
            return output;
        }

        // Fast path: 48kHz stereo int16 -> 16kHz mono float32 (exact 3:1 average).
        if (sourceSampleRate == 48000 && channels == 2)
        {
            var outLen = frameCount / 3;
            if (outLen == 0)
            {
                return Array.Empty<float>();
            }

            var output = new float[outLen];
            const float scale = Int16ToFloatScale / 6.0f;
            for (var i = 0; i < outLen; i++)
            {
                var idx = i * 6;
                var sum = (float)samples[idx]
                          + samples[idx + 1]
                          + samples[idx + 2]
                          + samples[idx + 3]
                          + samples[idx + 4]
                          + samples[idx + 5];
                output[i] = sum * scale;
            }
            return output;
        }

        // Fast path: 48kHz mono int16 -> 16kHz mono float32 (exact 3:1 average).
        if (sourceSampleRate == 48000 && channels == 1)
        {
            var outLen = frameCount / 3;
            if (outLen == 0)
            {
                return Array.Empty<float>();
            }

            var output = new float[outLen];
            const float scale = Int16ToFloatScale / 3.0f;
            for (var i = 0; i < outLen; i++)
            {
                var idx = i * 3;
                output[i] = ((float)samples[idx] + samples[idx + 1] + samples[idx + 2]) * scale;
            }
            return output;
        }

        var mono = DownmixInt16ToMonoFloat(samples, channels);
        return ResampleMonoFloat(mono, sourceSampleRate, TargetSampleRate);
    }

    /// <summary>
    /// Converts raw little-endian s16le bytes to 16kHz mono float32 PCM.
    /// </summary>
    public static float[] ResamplePcm16BytesTo16kMono(
        ReadOnlySpan<byte> pcmBytes,
        int sourceSampleRate,
        int channels = 1)
    {
        var usableBytes = pcmBytes.Length - (pcmBytes.Length % 2);
        if (usableBytes <= 0)
        {
            return Array.Empty<float>();
        }

        var shorts = MemoryMarshal.Cast<byte, short>(pcmBytes[..usableBytes]);
        return ResampleInt16To16kMono(shorts, sourceSampleRate, channels);
    }

    /// <summary>
    /// Converts raw little-endian IEEE float32 bytes to 16kHz mono float32 PCM.
    /// </summary>
    public static float[] ResampleFloat32BytesTo16kMono(
        ReadOnlySpan<byte> floatBytes,
        int sourceSampleRate,
        int channels = 1)
    {
        var usableBytes = floatBytes.Length - (floatBytes.Length % 4);
        if (usableBytes <= 0)
        {
            return Array.Empty<float>();
        }

        var floats = MemoryMarshal.Cast<byte, float>(floatBytes[..usableBytes]);
        return ResampleTo16kMono(floats, sourceSampleRate, channels);
    }

    /// <summary>
    /// Resamples interleaved float32 samples at <paramref name="sourceSampleRate"/> to
    /// <paramref name="targetSampleRate"/> mono float32.
    /// </summary>
    public static float[] ResampleToMono(
        ReadOnlySpan<float> samples,
        int sourceSampleRate,
        int targetSampleRate,
        int channels = 1)
    {
        if (samples.IsEmpty || sourceSampleRate <= 0 || targetSampleRate <= 0)
        {
            return Array.Empty<float>();
        }

        channels = Math.Max(1, channels);
        var frameCount = samples.Length / channels;
        if (frameCount == 0)
        {
            return Array.Empty<float>();
        }

        // Fast path: already target rate & mono.
        if (sourceSampleRate == targetSampleRate && channels == 1)
        {
            return samples[..frameCount].ToArray();
        }

        // Fast path: exact 3:1 average for 48kHz stereo -> 16kHz mono.
        if (sourceSampleRate == 48000 && targetSampleRate == 16000 && channels == 2)
        {
            var outLen = frameCount / 3;
            if (outLen == 0)
            {
                return Array.Empty<float>();
            }

            var output = new float[outLen];
            const float inv6 = 1.0f / 6.0f;
            for (var i = 0; i < outLen; i++)
            {
                var idx = i * 6;
                output[i] = (samples[idx]
                             + samples[idx + 1]
                             + samples[idx + 2]
                             + samples[idx + 3]
                             + samples[idx + 4]
                             + samples[idx + 5]) * inv6;
            }
            return output;
        }

        // Fast path: exact 3:1 average for 48kHz mono -> 16kHz mono.
        if (sourceSampleRate == 48000 && targetSampleRate == 16000 && channels == 1)
        {
            var outLen = frameCount / 3;
            if (outLen == 0)
            {
                return Array.Empty<float>();
            }

            var output = new float[outLen];
            const float inv3 = 1.0f / 3.0f;
            for (var i = 0; i < outLen; i++)
            {
                var idx = i * 3;
                output[i] = (samples[idx] + samples[idx + 1] + samples[idx + 2]) * inv3;
            }
            return output;
        }

        var mono = DownmixFloatToMono(samples, channels);
        return ResampleMonoFloat(mono, sourceSampleRate, targetSampleRate);
    }

    /// <summary>
    /// Converts float32 samples in [-1.0, 1.0] to 16-bit signed PCM.
    /// </summary>
    public static short[] Float32ToPcm16(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return Array.Empty<short>();
        }

        var output = new short[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            var clamped = Math.Clamp(samples[i], -1.0f, 1.0f);
            output[i] = clamped >= 1.0f
                ? short.MaxValue
                : (short)MathF.Round(clamped * 32767.0f);
        }
        return output;
    }

    /// <summary>
    /// Encodes 16-bit signed PCM samples into a standard RIFF/WAVE PCM byte array.
    /// </summary>
    public static byte[] Pcm16ToWavBytes(
        ReadOnlySpan<short> pcm16,
        int sampleRate = TargetSampleRate,
        int channels = 1)
    {
        channels = Math.Max(1, channels);
        if (sampleRate <= 0)
        {
            sampleRate = TargetSampleRate;
        }

        const short bitsPerSample = 16;
        var blockAlign = (short)(channels * (bitsPerSample / 8));
        var byteRate = sampleRate * blockAlign;
        var dataSize = pcm16.Length * sizeof(short);
        var wav = new byte[44 + dataSize];
        var span = wav.AsSpan();

        // RIFF header
        span[0] = (byte)'R';
        span[1] = (byte)'I';
        span[2] = (byte)'F';
        span[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), 36 + dataSize);
        span[8] = (byte)'W';
        span[9] = (byte)'A';
        span[10] = (byte)'V';
        span[11] = (byte)'E';

        // fmt subchunk
        span[12] = (byte)'f';
        span[13] = (byte)'m';
        span[14] = (byte)'t';
        span[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 16); // PCM fmt chunk size
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20, 2), 1);  // AudioFormat = 1 (PCM)
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22, 2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32, 2), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34, 2), bitsPerSample);

        // data subchunk
        span[36] = (byte)'d';
        span[37] = (byte)'a';
        span[38] = (byte)'t';
        span[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), dataSize);

        if (!pcm16.IsEmpty)
        {
            if (BitConverter.IsLittleEndian)
            {
                MemoryMarshal.AsBytes(pcm16).CopyTo(span.Slice(44));
            }
            else
            {
                for (var i = 0; i < pcm16.Length; i++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(span.Slice(44 + i * 2, 2), pcm16[i]);
                }
            }
        }

        return wav;
    }

    /// <summary>
    /// Converts float32 PCM samples in [-1.0, 1.0] directly into a 16-bit PCM WAV byte array.
    /// </summary>
    public static byte[] Float32ToWavBytes(
        ReadOnlySpan<float> samples,
        int sampleRate = TargetSampleRate,
        int channels = 1)
    {
        var pcm16 = Float32ToPcm16(samples);
        return Pcm16ToWavBytes(pcm16, sampleRate, channels);
    }

    private static float[] DownmixFloatToMono(ReadOnlySpan<float> samples, int channels)
    {
        var frameCount = samples.Length / channels;
        var mono = new float[frameCount];
        if (channels == 1)
        {
            samples[..frameCount].CopyTo(mono);
            return mono;
        }

        if (channels == 2)
        {
            for (var i = 0; i < frameCount; i++)
            {
                var idx = i * 2;
                mono[i] = 0.5f * (samples[idx] + samples[idx + 1]);
            }
            return mono;
        }

        var invChannels = 1.0f / channels;
        for (var i = 0; i < frameCount; i++)
        {
            var baseIdx = i * channels;
            var sum = 0.0f;
            for (var c = 0; c < channels; c++)
            {
                sum += samples[baseIdx + c];
            }
            mono[i] = sum * invChannels;
        }
        return mono;
    }

    private static float[] DownmixInt16ToMonoFloat(ReadOnlySpan<short> samples, int channels)
    {
        var frameCount = samples.Length / channels;
        var mono = new float[frameCount];
        if (channels == 1)
        {
            for (var i = 0; i < frameCount; i++)
            {
                mono[i] = samples[i] * Int16ToFloatScale;
            }
            return mono;
        }

        if (channels == 2)
        {
            const float halfScale = Int16ToFloatScale * 0.5f;
            for (var i = 0; i < frameCount; i++)
            {
                var idx = i * 2;
                mono[i] = ((float)samples[idx] + samples[idx + 1]) * halfScale;
            }
            return mono;
        }

        var scale = Int16ToFloatScale / channels;
        for (var i = 0; i < frameCount; i++)
        {
            var baseIdx = i * channels;
            var sum = 0.0f;
            for (var c = 0; c < channels; c++)
            {
                sum += samples[baseIdx + c];
            }
            mono[i] = sum * scale;
        }
        return mono;
    }

    private static float[] ResampleMonoFloat(ReadOnlySpan<float> mono, int sourceRate, int targetRate)
    {
        if (mono.IsEmpty)
        {
            return Array.Empty<float>();
        }

        if (sourceRate == targetRate)
        {
            return mono.ToArray();
        }

        // Exact integer decimation 3:1 (e.g. 48000 -> 16000) via box filter.
        if (sourceRate == targetRate * 3)
        {
            var outLen = mono.Length / 3;
            if (outLen == 0)
            {
                return Array.Empty<float>();
            }

            var output = new float[outLen];
            const float inv3 = 1.0f / 3.0f;
            for (var i = 0; i < outLen; i++)
            {
                var idx = i * 3;
                output[i] = (mono[idx] + mono[idx + 1] + mono[idx + 2]) * inv3;
            }
            return output;
        }

        // Generic linear interpolation fallback.
        var ratio = (double)sourceRate / targetRate;
        var outLength = Math.Max(1, (int)Math.Floor(mono.Length / ratio));
        var result = new float[outLength];
        var lastIndex = mono.Length - 1;

        for (var i = 0; i < outLength; i++)
        {
            var srcPos = i * ratio;
            var idx0 = (int)srcPos;
            if (idx0 >= lastIndex)
            {
                result[i] = mono[lastIndex];
            }
            else
            {
                var frac = (float)(srcPos - idx0);
                result[i] = mono[idx0] + (mono[idx0 + 1] - mono[idx0]) * frac;
            }
        }

        return result;
    }
}
