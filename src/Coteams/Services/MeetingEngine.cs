using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Coteams.Configuration;
using Coteams.Contracts;

namespace Coteams.Services;

/// <summary>
/// Central meeting orchestrator: audio capture -> VAD -> CrispASR STT -> SQLite -> WebSocket -> LLM.
/// </summary>
public sealed class MeetingEngine : IDisposable
{
    public static readonly JsonSerializerOptions ApiJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ILogger<MeetingEngine>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Action<string>> _subscribers = new();

    private CrispAsrProcessManager? _crispAsrProc;
    private CancellationTokenSource? _workerCts;
    private Task? _workerTask;
    private Task? _summaryTask;
    private bool _disposed;

    public AppSettings Settings { get; }
    public MeetingStore Store { get; }
    public AdrStore Adrs { get; }
    public ISttClient Stt { get; }
    public ILlmClient Llm { get; }
    public IAudioCaptureManager CaptureManager { get; }
    public IAudioSourceDiscovery AudioDiscovery { get; }
    public LocalModelInstaller Installer { get; } = new();

    public string? ActiveMeetingId { get; set; }
    public RoleName CurrentRole { get; private set; }
    public string CurrentLanguage { get; private set; }
    public int LastSegmentCountSummarized { get; private set; }
    public CaptureStatusInfo CaptureInfo { get; private set; } = new("idle", null, []);

    [ActivatorUtilitiesConstructor]
    public MeetingEngine(
        AppSettings settings,
        ISttClient sttClient,
        ILlmClient llmClient,
        IAudioCaptureManager captureManager,
        IAudioSourceDiscovery audioDiscovery,
        ILogger<MeetingEngine>? logger = null)
    {
        Settings = settings;
        Store = new MeetingStore(settings.DbPath);
        Adrs = new AdrStore(
            settings.AdrDir,
            fullInjectMaxChars: settings.AdrFullInjectMaxChars,
            topK: settings.AdrTopK);
        Stt = sttClient;
        Llm = llmClient;
        CaptureManager = captureManager;
        AudioDiscovery = audioDiscovery;
        _logger = logger;

        CurrentRole = settings.DefaultRole;
        CurrentLanguage = settings.SttLanguage;
    }

    public async Task StartupAsync(CancellationToken cancellationToken = default)
    {
        if (!Settings.CrispAsrAutoStart)
        {
            return;
        }

        var health = await Stt.HealthAsync(cancellationToken);
        if (health.Ok)
        {
            return;
        }

        var binPath = Settings.ResolveCrispAsrBin();
        if (!string.IsNullOrWhiteSpace(binPath) && File.Exists(Settings.CrispAsrModelPath))
        {
            _crispAsrProc = new CrispAsrProcessManager(
                binaryPath: binPath,
                modelPath: Settings.CrispAsrModelPath,
                sttUrl: Settings.SttUrl,
                threads: Settings.CrispAsrThreads,
                transcriptMode: Settings.SttTranscriptMode);
            var (ok, msg) = _crispAsrProc.Start();
            _logger?.LogInformation("CrispASR auto-start: {Ok} ({Message})", ok, msg);
        }
    }

    public void BroadcastShutdown()
    {
        Broadcast(new { type = "shutdown" });
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        BroadcastShutdown();
        await StopCaptureAsync(markCompleted: false, drainPending: false, cancellationToken: cancellationToken);

        if (_crispAsrProc is not null)
        {
            _crispAsrProc.Stop();
            _crispAsrProc = null;
        }
    }

    public Guid Subscribe(Action<string> onJsonMessage)
    {
        var id = Guid.NewGuid();
        _subscribers[id] = onJsonMessage;
        return id;
    }

    public void Unsubscribe(Guid subscriberId)
    {
        _subscribers.TryRemove(subscriberId, out _);
    }

    private void Broadcast(object evt)
    {
        if (_subscribers.IsEmpty)
        {
            return;
        }

        var json = JsonSerializer.Serialize(evt, ApiJsonOptions);
        foreach (var (_, callback) in _subscribers)
        {
            try
            {
                callback(json);
            }
            catch
            {
                // Ignore individual subscriber delivery failures.
            }
        }
    }

    public MeetingRecord? GetActiveMeeting() =>
        string.IsNullOrWhiteSpace(ActiveMeetingId) ? null : Store.GetMeeting(ActiveMeetingId);

    public async Task<MeetingStartedEvent> StartMeetingAsync(
        string title = "",
        RoleName? role = null,
        string? language = null,
        string? adrDir = null,
        string? remoteMode = null,
        string? processName = null,
        int? targetPid = null,
        string? remoteDevice = null,
        string? micDevice = null,
        bool enableMic = true,
        CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            await StopCaptureCoreAsync(markCompleted: false, drainPending: false);

            if (!string.IsNullOrWhiteSpace(adrDir))
            {
                Adrs.Reload(adrDir.Trim());
            }
            else
            {
                Adrs.Reload();
            }

            if (role.HasValue)
            {
                CurrentRole = role.Value;
            }
            if (!string.IsNullOrWhiteSpace(language))
            {
                CurrentLanguage = language.Trim();
            }

            var meetingTitle = string.IsNullOrWhiteSpace(title)
                ? $"Reunión Teams {DateTime.Now:yyyy-MM-dd HH:mm}"
                : title.Trim();

            var meeting = Store.CreateMeeting(
                title: meetingTitle,
                role: CurrentRole.ToApiString(),
                language: CurrentLanguage,
                adrDir: Adrs.AdrDir);

            ActiveMeetingId = meeting.Id;
            LastSegmentCountSummarized = 0;

            var mode = string.IsNullOrWhiteSpace(remoteMode)
                ? Settings.AudioRemoteMode
                : remoteMode.Trim().ToLowerInvariant();

            var options = new AudioCaptureOptions(
                RemoteMode: mode,
                ProcessName: string.IsNullOrWhiteSpace(processName) ? Settings.TeamsProcessName : processName.Trim(),
                TargetPid: targetPid,
                RemoteDevice: remoteDevice ?? Settings.AudioRemoteDevice,
                MicDevice: micDevice ?? Settings.AudioMicDevice,
                EnableMic: enableMic,
                MinSpeechSec: Settings.VadMinSpeechSec,
                MaxChunkSec: Settings.VadMaxChunkSec,
                SilenceSplitSec: Settings.VadSilenceSplitSec,
                EnergyThreshold: Settings.VadEnergyThreshold,
                SileroOnnxPath: Settings.SileroVadOnnx);

            CaptureInfo = CaptureManager.Start(options);

            _workerCts = new CancellationTokenSource();
            var workerToken = _workerCts.Token;
            _workerTask = Task.Run(() => SttWorkerLoopAsync(workerToken), CancellationToken.None);

            if (Settings.RollingSummaryIntervalSec > 0)
            {
                _summaryTask = Task.Run(() => RollingSummaryLoopAsync(workerToken), CancellationToken.None);
            }

            var payload = new MeetingStartedEvent(
                Type: "meeting_started",
                Meeting: meeting,
                Capture: CaptureInfo,
                AdrCount: Adrs.Docs.Count);

            Broadcast(payload);
            return payload;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<MeetingStoppedEvent> StopCaptureAsync(
        bool markCompleted = false,
        bool drainPending = true,
        CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            return await StopCaptureCoreAsync(markCompleted, drainPending);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task<MeetingStoppedEvent> StopCaptureCoreAsync(bool markCompleted, bool drainPending)
    {
        try
        {
            if (CaptureManager.IsRunning)
            {
                CaptureManager.Stop();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Error stopping audio capture manager");
        }

        if (_workerCts is not null)
        {
            if (drainPending && _workerTask is not null)
            {
                // Allow flushed audio chunks a brief window to finish transcription before cancelling.
                var deadline = DateTime.UtcNow.AddMilliseconds(500);
                while (DateTime.UtcNow < deadline && CaptureManager.Chunks.TryPeek(out _))
                {
                    await Task.Delay(30);
                }
            }

            try
            {
                await _workerCts.CancelAsync();
            }
            catch
            {
                // Ignore cancellation races.
            }
        }

        var tasksToAwait = new List<Task>(2);
        if (_summaryTask is not null)
        {
            tasksToAwait.Add(_summaryTask);
        }
        if (_workerTask is not null)
        {
            tasksToAwait.Add(_workerTask);
        }

        if (tasksToAwait.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasksToAwait).WaitAsync(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // Expected on cancellation or fast shutdown.
            }
        }

        _summaryTask = null;
        _workerTask = null;
        _workerCts?.Dispose();
        _workerCts = null;

        CaptureInfo = new CaptureStatusInfo("stopped", null, []);
        MeetingRecord? meeting = null;
        if (!string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            if (markCompleted)
            {
                var endedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                meeting = Store.UpdateMeeting(ActiveMeetingId, status: "completed", endedAt: endedAt);
            }
            else
            {
                meeting = Store.UpdateMeeting(ActiveMeetingId, status: "paused");
            }
        }

        var evt = new MeetingStoppedEvent(
            Type: "meeting_stopped",
            Meeting: meeting,
            Capture: CaptureInfo);

        Broadcast(evt);
        return evt;
    }

    public RoleChangedEvent SetRole(RoleName role)
    {
        CurrentRole = role;
        MeetingRecord? meeting = null;
        if (!string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            meeting = Store.UpdateMeeting(ActiveMeetingId, role: role.ToApiString());
        }

        var evt = new RoleChangedEvent(
            Type: "role_changed",
            Role: role.ToApiString(),
            Meeting: meeting);
        Broadcast(evt);
        return evt;
    }

    public LanguageChangedEvent SetLanguage(string language)
    {
        var normalized = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        CurrentLanguage = normalized;
        if (!string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            Store.UpdateMeeting(ActiveMeetingId, language: normalized);
        }

        var evt = new LanguageChangedEvent("language_changed", normalized);
        Broadcast(evt);
        return evt;
    }

    public AdrsReloadedEvent ReloadAdrs(string? adrDir = null)
    {
        var count = Adrs.Reload(adrDir);
        if (!string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            Store.UpdateMeeting(ActiveMeetingId, adrDir: Adrs.AdrDir);
        }

        var evt = new AdrsReloadedEvent(
            Type: "adrs_reloaded",
            AdrDir: Adrs.AdrDir,
            Count: count,
            Adrs: Adrs.MetadataList());
        Broadcast(evt);
        return evt;
    }

    public TranscriptSegment AddManualSegment(
        string text,
        string speaker = "Otros",
        string channel = "manual")
    {
        var meetingId = EnsureActiveMeetingId();
        var seg = Store.AddSegment(
            meetingId: meetingId,
            speaker: string.IsNullOrWhiteSpace(speaker) ? "Otros" : speaker.Trim(),
            text: text.Trim(),
            channel: channel,
            language: CurrentLanguage);

        Broadcast(new { type = "transcript", segment = seg });
        return seg;
    }

    public async Task<TranscriptSegment?> IngestWavBytesAsync(
        byte[] wavBytes,
        string speaker = "Otros",
        string channel = "remote",
        CancellationToken cancellationToken = default)
    {
        var res = await Stt.TranscribeAsync(wavBytes, language: CurrentLanguage, cancellationToken: cancellationToken);
        var text = res.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var meetingId = EnsureActiveMeetingId();
        var seg = Store.AddSegment(
            meetingId: meetingId,
            speaker: string.IsNullOrWhiteSpace(speaker) ? "Otros" : speaker.Trim(),
            text: text,
            channel: string.IsNullOrWhiteSpace(channel) ? "remote" : channel.Trim(),
            durationSec: res.DurationSec,
            language: res.Language);

        Broadcast(new { type = "transcript", segment = seg });
        return seg;
    }

    public async IAsyncEnumerable<string> StreamActionAsync(
        ActionName action,
        string userNote = "",
        string? meetingId = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var mid = string.IsNullOrWhiteSpace(meetingId) ? ActiveMeetingId : meetingId.Trim();
        if (string.IsNullOrWhiteSpace(mid))
        {
            throw new InvalidOperationException("No hay ninguna reunión activa.");
        }

        var meeting = Store.GetMeeting(mid)
            ?? throw new KeyNotFoundException($"Reunión no encontrada: {mid}");

        if (!Llm.IsConfigured())
        {
            throw new InvalidOperationException(
                "LLM no configurado. Define LLM_BASE_URL, LLM_API_KEY y LLM_MODEL en .env o en Ajustes.");
        }

        var role = CurrentRole;
        var segments = Store.ListSegments(mid);
        var recentSegments = segments.Count > 25 ? segments.GetRange(segments.Count - 25, 25) : segments;
        var recentForQuery = string.Join(' ', recentSegments.Select(s => s.Text)) + " " + userNote;
        var adrContext = role == RoleName.Participant ? Adrs.BuildContextBlock(recentForQuery) : "";

        var messages = RolePrompts.BuildMessages(
            role: role,
            action: action,
            meetingTitle: meeting.Title,
            rollingSummary: meeting.RollingSummary,
            recentSegments: segments,
            adrContext: adrContext,
            userNote: userNote);

        var chosenModel = action == ActionName.FinalMinutes
            ? Settings.EffectiveDeepModel
            : Llm.Model;

        var accumulated = new StringBuilder();
        await foreach (var token in Llm.StreamCompleteAsync(messages, model: chosenModel, cancellationToken: cancellationToken))
        {
            accumulated.Append(token);
            yield return token;
        }

        var fullText = accumulated.ToString().Trim();
        if (!string.IsNullOrEmpty(fullText))
        {
            var insight = Store.AddInsight(
                meetingId: mid,
                kind: action.ToApiString(),
                role: role.ToApiString(),
                content: fullText,
                promptNote: userNote);

            Broadcast(new { type = "insight", insight });
        }
    }

    public (string OutputPath, string Markdown) ExportMeeting(string? meetingId = null)
    {
        var mid = string.IsNullOrWhiteSpace(meetingId) ? ActiveMeetingId : meetingId.Trim();
        if (string.IsNullOrWhiteSpace(mid))
        {
            throw new InvalidOperationException("No hay reunión activa para exportar.");
        }

        var md = Store.ExportMeetingMarkdown(mid);
        Directory.CreateDirectory(Settings.ExportsDir);
        var outPath = Path.Combine(Settings.ExportsDir, $"meeting-{mid}.md");
        File.WriteAllText(outPath, md, Utf8NoBom);
        return (outPath, md);
    }

    public LlmStatusDto UpdateLlmSettings(
        string? baseUrl = null,
        string? apiKey = null,
        string? model = null,
        string? deepModel = null,
        bool persist = true)
    {
        var envUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            Llm.BaseUrl = baseUrl.Trim().TrimEnd('/');
            Settings.LlmBaseUrl = Llm.BaseUrl;
            envUpdates["LLM_BASE_URL"] = Settings.LlmBaseUrl;
        }
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            Llm.ApiKey = apiKey.Trim();
            Settings.LlmApiKey = Llm.ApiKey;
            envUpdates["LLM_API_KEY"] = Settings.LlmApiKey;
        }
        if (!string.IsNullOrWhiteSpace(model))
        {
            Llm.Model = model.Trim();
            Settings.LlmModel = Llm.Model;
            envUpdates["LLM_MODEL"] = Settings.LlmModel;
        }
        if (deepModel is not null)
        {
            Settings.LlmDeepModel = deepModel.Trim();
            envUpdates["LLM_DEEP_MODEL"] = Settings.LlmDeepModel;
        }

        if (persist && envUpdates.Count > 0)
        {
            try
            {
                AppSettings.SaveEnvOverrides(envUpdates);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Could not persist LLM settings to .env");
            }
        }

        return new LlmStatusDto(
            BaseUrl: Llm.BaseUrl,
            Model: Llm.Model,
            DeepModel: Settings.LlmDeepModel,
            Configured: Llm.IsConfigured());
    }

    public SttConfigDto GetSttConfigDto()
    {
        var local = Installer.GetStatus(Settings);
        var isLocal = SttClient.IsLocalUrl(Stt.BaseUrl);
        var hasKey = !string.IsNullOrWhiteSpace(Stt.ApiKey) &&
                     !string.Equals(Stt.ApiKey.Trim(), "your_api_key_here", StringComparison.OrdinalIgnoreCase);

        return new SttConfigDto(
            Mode: isLocal ? "local" : "external",
            BaseUrl: Stt.BaseUrl,
            Model: Stt.Model,
            ApiKeySet: hasKey,
            Local: local);
    }

    public async Task<(SttConfigDto Config, SttHealthResult Health)> UpdateSttSettingsAsync(
        string? mode = null,
        string? baseUrl = null,
        string? apiKey = null,
        string? model = null,
        string? modelPath = null,
        bool persist = true,
        CancellationToken cancellationToken = default)
    {
        var envUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var normalizedMode = (mode ?? "").Trim().ToLowerInvariant();

        if (normalizedMode == "local")
        {
            var previousModelPath = Settings.CrispAsrModelPath;
            var localUrl = !string.IsNullOrWhiteSpace(baseUrl) && SttClient.IsLocalUrl(baseUrl)
                ? baseUrl.Trim().TrimEnd('/')
                : "http://127.0.0.1:8081";

            if (!string.IsNullOrWhiteSpace(modelPath))
            {
                Settings.CrispAsrModelPath = modelPath.Trim();
                envUpdates["CRISPASR_MODEL_PATH"] = Settings.CrispAsrModelPath;
            }

            var resolvedModel = !string.IsNullOrWhiteSpace(model)
                ? model.Trim()
                : Path.GetFileName(Settings.CrispAsrModelPath);

            Stt.BaseUrl = localUrl;
            Stt.ApiKey = "";
            Stt.Model = string.IsNullOrWhiteSpace(resolvedModel) ? "cohere-transcribe-2-nano-q5_k.gguf" : resolvedModel;

            Settings.SttUrl = Stt.BaseUrl;
            Settings.SttApiKey = "";
            Settings.SttModel = Stt.Model;
            Settings.CrispAsrAutoStart = true;

            envUpdates["STT_URL"] = Settings.SttUrl;
            envUpdates["STT_API_KEY"] = "";
            envUpdates["STT_MODEL"] = Settings.SttModel;
            envUpdates["CRISPASR_AUTO_START"] = "true";

            if (!string.Equals(previousModelPath, Settings.CrispAsrModelPath, StringComparison.Ordinal) &&
                _crispAsrProc is not null)
            {
                _crispAsrProc.Stop();
                _crispAsrProc = null;
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                Stt.BaseUrl = baseUrl.Trim().TrimEnd('/');
                Settings.SttUrl = Stt.BaseUrl;
                envUpdates["STT_URL"] = Settings.SttUrl;
            }
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                Stt.ApiKey = apiKey.Trim();
                Settings.SttApiKey = Stt.ApiKey;
                envUpdates["STT_API_KEY"] = Settings.SttApiKey;
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                Stt.Model = model.Trim();
                Settings.SttModel = Stt.Model;
                envUpdates["STT_MODEL"] = Settings.SttModel;
            }

            if (!SttClient.IsLocalUrl(Stt.BaseUrl))
            {
                Settings.CrispAsrAutoStart = false;
                envUpdates["CRISPASR_AUTO_START"] = "false";
                if (_crispAsrProc is not null)
                {
                    _crispAsrProc.Stop();
                    _crispAsrProc = null;
                }
            }
        }

        if (persist && envUpdates.Count > 0)
        {
            try
            {
                AppSettings.SaveEnvOverrides(envUpdates);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Could not persist STT settings to .env");
            }
        }

        SttHealthResult health;
        if (SttClient.IsLocalUrl(Stt.BaseUrl))
        {
            health = await Stt.HealthAsync(cancellationToken);
            if (!health.Ok)
            {
                health = await EnsureLocalSttStartedAsync(cancellationToken: cancellationToken);
            }
        }
        else
        {
            health = await Stt.HealthAsync(cancellationToken);
        }

        return (GetSttConfigDto(), health);
    }

    public async Task<SttHealthResult> EnsureLocalSttStartedAsync(
        string? modelPath = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(modelPath))
        {
            Settings.CrispAsrModelPath = modelPath.Trim();
            Settings.SttModel = Path.GetFileName(Settings.CrispAsrModelPath);
            Stt.Model = Settings.SttModel;
        }

        if (!SttClient.IsLocalUrl(Stt.BaseUrl))
        {
            Stt.BaseUrl = "http://127.0.0.1:8081";
            Settings.SttUrl = Stt.BaseUrl;
        }

        var existingHealth = await Stt.HealthAsync(cancellationToken);
        if (existingHealth.Ok && string.IsNullOrWhiteSpace(modelPath))
        {
            return existingHealth;
        }

        var binPath = Settings.ResolveCrispAsrBin();
        if (string.IsNullOrWhiteSpace(binPath) || !File.Exists(Settings.CrispAsrModelPath))
        {
            return await Stt.HealthAsync(cancellationToken);
        }

        if (_crispAsrProc is not null)
        {
            _crispAsrProc.Stop();
            _crispAsrProc = null;
        }

        _crispAsrProc = new CrispAsrProcessManager(
            binaryPath: binPath,
            modelPath: Settings.CrispAsrModelPath,
            sttUrl: Settings.SttUrl,
            threads: Settings.CrispAsrThreads,
            transcriptMode: Settings.SttTranscriptMode);

        var (ok, msg) = _crispAsrProc.Start();
        _logger?.LogInformation("CrispASR start: {Ok} ({Message})", ok, msg);
        if (!ok)
        {
            return new SttHealthResult(Ok: false, Url: Settings.SttUrl, Error: msg);
        }

        for (var i = 0; i < 24; i++)
        {
            var h = await Stt.HealthAsync(cancellationToken);
            if (h.Ok)
            {
                return h;
            }
            await Task.Delay(500, cancellationToken);
        }

        return await Stt.HealthAsync(cancellationToken);
    }

    private string EnsureActiveMeetingId()
    {
        if (!string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            return ActiveMeetingId;
        }

        var meeting = Store.CreateMeeting(
            title: $"Reunión Teams {DateTime.Now:yyyy-MM-dd HH:mm}",
            role: CurrentRole.ToApiString(),
            language: CurrentLanguage,
            adrDir: Adrs.AdrDir);
        ActiveMeetingId = meeting.Id;
        return meeting.Id;
    }

    private async Task SttWorkerLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var chunk in CaptureManager.Chunks.ReadAllAsync(cancellationToken))
            {
                var meetingId = ActiveMeetingId;
                if (string.IsNullOrWhiteSpace(meetingId))
                {
                    continue;
                }

                try
                {
                    var res = await Stt.TranscribeAsync(
                        chunk.WavBytes,
                        language: CurrentLanguage,
                        cancellationToken: cancellationToken);

                    var text = res.Text.Trim();
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    var seg = Store.AddSegment(
                        meetingId: meetingId,
                        speaker: chunk.SpeakerLabel,
                        text: text,
                        channel: chunk.Channel,
                        durationSec: chunk.DurationSec,
                        language: res.Language,
                        timestamp: chunk.Timestamp);

                    Broadcast(new { type = "transcript", segment = seg });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "STT transcription error");
                    Broadcast(new { type = "stt_error", error = ex.Message });
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
    }

    private async Task RollingSummaryLoopAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(30, Settings.RollingSummaryIntervalSec));
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, cancellationToken);
                var meetingId = ActiveMeetingId;
                if (string.IsNullOrWhiteSpace(meetingId) || !Llm.IsConfigured())
                {
                    continue;
                }

                var segments = Store.ListSegments(meetingId);
                if (segments.Count <= LastSegmentCountSummarized + 1)
                {
                    continue;
                }

                try
                {
                    var sb = new StringBuilder();
                    await foreach (var tok in StreamActionAsync(ActionName.RollingSummary, meetingId: meetingId, cancellationToken: cancellationToken))
                    {
                        sb.Append(tok);
                    }

                    if (sb.Length > 0)
                    {
                        LastSegmentCountSummarized = segments.Count;
                        Broadcast(new { type = "rolling_summary", content = sb.ToString() });
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Rolling summary skipped");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        _crispAsrProc?.Stop();
        _crispAsrProc = null;
        _workerCts?.Cancel();
        _workerCts?.Dispose();
        Store.Dispose();
        _lifecycleGate.Dispose();
    }
}

public sealed record MeetingStartedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("meeting")] MeetingRecord Meeting,
    [property: JsonPropertyName("capture")] CaptureStatusInfo Capture,
    [property: JsonPropertyName("adr_count")] int AdrCount);

public sealed record MeetingStoppedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("meeting")] MeetingRecord? Meeting,
    [property: JsonPropertyName("capture")] CaptureStatusInfo Capture);

public sealed record RoleChangedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("meeting")] MeetingRecord? Meeting);

public sealed record LanguageChangedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("language")] string Language);

public sealed record AdrsReloadedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("adr_dir")] string AdrDir,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("adrs")] IReadOnlyList<AdrMetadata> Adrs);

public sealed record LlmStatusDto(
    [property: JsonPropertyName("base_url")] string BaseUrl,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("deep_model")] string DeepModel,
    [property: JsonPropertyName("configured")] bool Configured);

public sealed record SttConfigDto(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("base_url")] string BaseUrl,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("api_key_set")] bool ApiKeySet,
    [property: JsonPropertyName("local")] LocalModelStatusDto Local);
