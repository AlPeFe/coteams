using System.Globalization;
using Coteams.Contracts;

namespace Coteams.Configuration;

/// <summary>
/// Strongly typed application configuration loaded from .env and environment variables.
/// Environment variables take precedence over .env entries.
/// </summary>
public sealed class AppSettings
{
    // OpenAI-compatible LLM (OpenCode, Mistral, DeepSeek, Ollama, LiteLLM)
    public string LlmBaseUrl { get; set; } = "https://api.mistral.ai/v1";
    public string LlmApiKey { get; set; } = "";
    public string LlmModel { get; set; } = "mistral-small-latest";
    public string LlmDeepModel { get; set; } = "";
    public double LlmTemperature { get; set; } = 0.25;
    public int LlmMaxTokens { get; set; } = 1200;

    // Local STT (CrispASR serving Cohere Transcribe 2 Nano or Parakeet v3 GGUF)
    public string SttUrl { get; set; } = "http://127.0.0.1:8081";
    public string SttApiKey { get; set; } = "";
    public string SttModel { get; set; } = "cohere-transcribe-2-nano-q5_k.gguf";
    public string SttLanguage { get; set; } = "auto";
    public string SttTranscriptMode { get; set; } = "clean"; // "clean" | "verbatim"
    public string CrispAsrBin { get; set; } = "";
    public string CrispAsrModelPath { get; set; } = "./models/cohere-transcribe-2-nano-q5_k.gguf";
    public int CrispAsrThreads { get; set; } = 4;
    public bool CrispAsrAutoStart { get; set; } = true;

    // Audio capture
    public string TeamsProcessName { get; set; } = DefaultTeamsProcess();
    public string AudioRemoteMode { get; set; } = "process"; // "process" | "device" | "mock"
    public string AudioMicDevice { get; set; } = "";
    public string AudioRemoteDevice { get; set; } = "";

    // VAD chunking (low-latency 1.6-5s segments; CrispASR runs at ~25-30x realtime on CPU)
    public double VadMinSpeechSec { get; set; } = 1.6;
    public double VadMaxChunkSec { get; set; } = 5.0;
    public double VadSilenceSplitSec { get; set; } = 0.45;
    public double VadEnergyThreshold { get; set; } = 0.008;
    public string SileroVadOnnx { get; set; } = "./models/silero_vad.onnx";

    // Roles & ADRs
    public RoleName DefaultRole { get; set; } = RoleName.Participant;
    public string AdrDir { get; set; } = "./docs/adr";
    public int AdrFullInjectMaxChars { get; set; } = 48000;
    public int AdrTopK { get; set; } = 5;
    public int RollingSummaryIntervalSec { get; set; } = 180;

    // Server & storage
    public string AppHost { get; set; } = "127.0.0.1";
    public int AppPort { get; set; } = 8765;
    public string DataDir { get; set; } = "./data";
    public string ExportsDir { get; set; } = "./exports";

    public string DbPath => Path.Combine(DataDir, "meetings.db");

    public string EffectiveDeepModel =>
        string.IsNullOrWhiteSpace(LlmDeepModel) ? LlmModel : LlmDeepModel.Trim();

    public static string DefaultTeamsProcess() => "auto";

    public string? ResolveCrispAsrBin()
    {
        if (!string.IsNullOrWhiteSpace(CrispAsrBin))
        {
            var configured = CrispAsrBin.Trim();
            return File.Exists(configured) ? configured : null;
        }

        string[] candidates =
        [
            Path.Combine(".", "bin", "crispasr.exe"),
            Path.Combine(".", "bin", "crispasr"),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static AppSettings Load(string? envFilePath = ".env", IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(envFilePath) && File.Exists(envFilePath))
        {
            foreach (var rawLine in File.ReadLines(envFilePath))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith("export ", StringComparison.OrdinalIgnoreCase))
                {
                    line = line[7..].Trim();
                }

                var eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                {
                    continue;
                }

                var key = line[..eqIdx].Trim();
                var val = line[(eqIdx + 1)..].Trim();

                if (val.Length >= 2 &&
                    ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
                {
                    val = val[1..^1];
                }

                values[key] = val;
            }
        }

        // Process environment variables override .env
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
            {
                values[k] = v;
            }
        }

        // Explicit overrides take highest precedence (useful in tests)
        if (overrides is not null)
        {
            foreach (var kv in overrides)
            {
                if (kv.Value is not null)
                {
                    values[kv.Key] = kv.Value;
                }
            }
        }

        string GetString(string key, string fallback) =>
            values.TryGetValue(key, out var v) ? v.Trim() : fallback;

        string GetNonEmptyString(string key, string fallback) =>
            values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : fallback;

        double GetDouble(string key, double fallback, double min, double max)
        {
            if (values.TryGetValue(key, out var raw) &&
                double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return Math.Clamp(parsed, min, max);
            }

            return fallback;
        }

        int GetInt(string key, int fallback, int min, int max)
        {
            if (values.TryGetValue(key, out var raw) &&
                int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return Math.Clamp(parsed, min, max);
            }

            return fallback;
        }

        bool GetBool(string key, bool fallback)
        {
            if (!values.TryGetValue(key, out var raw))
            {
                return fallback;
            }

            return raw.Trim().ToLowerInvariant() switch
            {
                "1" or "true" or "yes" or "on" => true,
                "0" or "false" or "no" or "off" => false,
                _ => fallback,
            };
        }

        var transcriptMode = GetNonEmptyString("STT_TRANSCRIPT_MODE", "clean").ToLowerInvariant();
        if (transcriptMode is not ("clean" or "verbatim"))
        {
            transcriptMode = "clean";
        }

        var remoteMode = GetNonEmptyString("AUDIO_REMOTE_MODE", "process").ToLowerInvariant();
        if (remoteMode is not ("process" or "device" or "mock"))
        {
            remoteMode = "process";
        }

        var settings = new AppSettings
        {
            LlmBaseUrl = GetNonEmptyString("LLM_BASE_URL", "https://api.mistral.ai/v1").TrimEnd('/'),
            LlmApiKey = GetString("LLM_API_KEY", ""),
            LlmModel = GetNonEmptyString("LLM_MODEL", "mistral-small-latest"),
            LlmDeepModel = GetString("LLM_DEEP_MODEL", ""),
            LlmTemperature = GetDouble("LLM_TEMPERATURE", 0.25, 0.0, 2.0),
            LlmMaxTokens = GetInt("LLM_MAX_TOKENS", 1200, 64, 16384),

            SttUrl = GetNonEmptyString("STT_URL", "http://127.0.0.1:8081").TrimEnd('/'),
            SttApiKey = GetString("STT_API_KEY", ""),
            SttModel = GetNonEmptyString("STT_MODEL", "cohere-transcribe-2-nano-q5_k.gguf"),
            SttLanguage = GetNonEmptyString("STT_LANGUAGE", "auto"),
            SttTranscriptMode = transcriptMode,
            CrispAsrBin = GetString("CRISPASR_BIN", ""),
            CrispAsrModelPath = GetNonEmptyString("CRISPASR_MODEL_PATH", "./models/cohere-transcribe-2-nano-q5_k.gguf"),
            CrispAsrThreads = GetInt("CRISPASR_THREADS", 4, 1, 64),
            CrispAsrAutoStart = GetBool("CRISPASR_AUTO_START", true),

            TeamsProcessName = GetNonEmptyString("TEAMS_PROCESS_NAME", DefaultTeamsProcess()),
            AudioRemoteMode = remoteMode,
            AudioMicDevice = GetString("AUDIO_MIC_DEVICE", ""),
            AudioRemoteDevice = GetString("AUDIO_REMOTE_DEVICE", ""),

            VadMinSpeechSec = GetDouble("VAD_MIN_SPEECH_SEC", 1.6, 0.8, 15.0),
            VadMaxChunkSec = GetDouble("VAD_MAX_CHUNK_SEC", 5.0, 2.5, 30.0),
            VadSilenceSplitSec = GetDouble("VAD_SILENCE_SPLIT_SEC", 0.45, 0.2, 3.0),
            VadEnergyThreshold = GetDouble("VAD_ENERGY_THRESHOLD", 0.008, 0.001, 0.5),
            SileroVadOnnx = GetNonEmptyString("SILERO_VAD_ONNX", "./models/silero_vad.onnx"),

            DefaultRole = EnumApiExtensions.ParseRole(GetNonEmptyString("DEFAULT_ROLE", "participant")),
            AdrDir = GetNonEmptyString("ADR_DIR", "./docs/adr"),
            AdrFullInjectMaxChars = GetInt("ADR_FULL_INJECT_MAX_CHARS", 48000, 2000, 2_000_000),
            AdrTopK = GetInt("ADR_TOP_K", 5, 1, 20),
            RollingSummaryIntervalSec = GetInt("ROLLING_SUMMARY_INTERVAL_SEC", 180, 0, 86400),

            AppHost = GetNonEmptyString("APP_HOST", "127.0.0.1"),
            AppPort = GetInt("APP_PORT", 8765, 1024, 65535),
            DataDir = GetNonEmptyString("DATA_DIR", "./data"),
            ExportsDir = GetNonEmptyString("EXPORTS_DIR", "./exports"),
        };

        return settings;
    }

    /// <summary>
    /// Persists key/value updates into the local .env file atomically (0600 on Unix)
    /// so in-app provider configuration survives restarts.
    /// </summary>
    public static void SaveEnvOverrides(
        IReadOnlyDictionary<string, string> updates,
        string envFilePath = ".env")
    {
        if (updates.Count == 0 ||
            string.Equals(Environment.GetEnvironmentVariable("COTEAMS_SKIP_ENV_SAVE"), "1", StringComparison.Ordinal))
        {
            return;
        }

        var fullPath = Path.GetFullPath(envFilePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        List<string> lines;
        if (File.Exists(fullPath))
        {
            lines = [.. File.ReadAllLines(fullPath)];
        }
        else
        {
            var examplePath = Path.Combine(dir ?? ".", ".env.example");
            lines = File.Exists(examplePath)
                ? [.. File.ReadAllLines(examplePath)]
                : [];
        }

        var remaining = new Dictionary<string, string>(updates, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            var effective = trimmed.StartsWith("export ", StringComparison.OrdinalIgnoreCase)
                ? trimmed[7..].Trim()
                : trimmed;

            var eqIdx = effective.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = effective[..eqIdx].Trim();
            if (remaining.TryGetValue(key, out var newVal))
            {
                lines[i] = $"{key}={FormatEnvValue(newVal)}";
                remaining.Remove(key);
            }
        }

        foreach (var (key, val) in remaining)
        {
            lines.Add($"{key}={FormatEnvValue(val)}");
        }

        var tmpPath = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        File.WriteAllLines(tmpPath, lines, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(tmpPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Ignore if filesystem does not support Unix modes.
            }
        }

        File.Move(tmpPath, fullPath, overwrite: true);
    }

    private static string FormatEnvValue(string value)
    {
        var clean = (value ?? "").Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        if (clean.Length == 0)
        {
            return "";
        }

        if (clean.IndexOfAny([' ', '\t', '#', '"', '\'']) >= 0)
        {
            return $"\"{clean.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        }

        return clean;
    }
}
