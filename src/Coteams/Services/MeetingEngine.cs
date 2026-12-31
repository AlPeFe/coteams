using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
    private static readonly Regex AdrIdRegex = new(@"\bADR-\d{3,4}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly string[] DecisionKeywords = ["acordamos", "decisión", "decision", "decidimos", "aprobado", "cerramos", "confirmamos", "mantener", "elegimos", "definimos", "acuerdo", "consenso"];
    private static readonly string[] RiskKeywords = ["riesgo", "bloqueo", "problema", "choca", "conflicto", "alerta", "fallo", "deuda", "incidencia", "cuidado", "migrar", "peligro", "urgente", "crítico", "critico"];
    private static readonly string[] ActionKeywords = ["acción", "accion", "tarea", "revisar", "lunes", "martes", "miércoles", "miercoles", "jueves", "viernes", "responsable", "entregar", "preparar", "enviar", "crear", "pendiente", "próximo", "proximo"];
    private static readonly HashSet<string> ValidHeatmapCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "decision", "risk", "action", "adr", "context",
    };

    private readonly ILogger<MeetingEngine>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Action<string>> _subscribers = new();
    private readonly ConcurrentDictionary<string, byte> _backgroundMinutesJobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _lastSummarizedByMeeting = new(StringComparer.Ordinal);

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
    public string? RecordingMeetingId { get; private set; }
    public RoleName CurrentRole { get; private set; }
    public string CurrentLanguage { get; private set; }
    public int LastSegmentCountSummarized { get; private set; }
    public CaptureStatusInfo CaptureInfo { get; private set; } = new("idle", null, []);
    public IReadOnlyList<string> BackgroundMinutesJobs => [.. _backgroundMinutesJobs.Keys];
    public int ConnectedClientCount => _subscribers.Count;
    public bool HasPendingBackgroundWork => !_backgroundMinutesJobs.IsEmpty || Installer.IsInstallInProgress;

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

    public MeetingRecord? GetActiveMeeting()
    {
        var id = !string.IsNullOrWhiteSpace(RecordingMeetingId) ? RecordingMeetingId : ActiveMeetingId;
        return string.IsNullOrWhiteSpace(id) ? null : Store.GetMeeting(id);
    }

    public MeetingRecord? GetRecordingMeeting() =>
        string.IsNullOrWhiteSpace(RecordingMeetingId) ? null : Store.GetMeeting(RecordingMeetingId);

    /// <summary>
    /// Creates a draft meeting session without interrupting any live recording running in parallel.
    /// Reuses an existing empty non-recording meeting so empty sessions can never pile up infinitely.
    /// </summary>
    public MeetingRecord CreateDraftMeeting(
        string title = "",
        RoleName? role = null,
        string? language = null,
        string? adrDir = null)
    {
        var resolvedRole = role ?? CurrentRole;
        var resolvedLang = string.IsNullOrWhiteSpace(language) ? CurrentLanguage : language.Trim();
        var resolvedAdrDir = string.IsNullOrWhiteSpace(adrDir) ? Adrs.AdrDir : adrDir.Trim();

        var emptyReusable = FindReusableEmptyMeeting(excludeMeetingId: RecordingMeetingId);
        if (emptyReusable is not null)
        {
            var nextTitle = string.IsNullOrWhiteSpace(title) ? emptyReusable.Title : title.Trim();
            var reused = Store.UpdateMeeting(
                emptyReusable.Id,
                title: nextTitle,
                role: resolvedRole.ToApiString(),
                language: resolvedLang,
                adrDir: resolvedAdrDir) ?? emptyReusable;

            if (string.IsNullOrWhiteSpace(ActiveMeetingId))
            {
                ActiveMeetingId = reused.Id;
            }

            return reused;
        }

        var meetingTitle = string.IsNullOrWhiteSpace(title)
            ? $"Reunión Teams {DateTime.Now:yyyy-MM-dd HH:mm}"
            : title.Trim();

        var meeting = Store.CreateMeeting(
            title: meetingTitle,
            role: resolvedRole.ToApiString(),
            language: resolvedLang,
            adrDir: resolvedAdrDir);

        if (string.IsNullOrWhiteSpace(ActiveMeetingId))
        {
            ActiveMeetingId = meeting.Id;
        }

        Broadcast(new { type = "meeting_created", meeting });
        return meeting;
    }

    private bool IsMeetingEmpty(string meetingId)
    {
        var m = Store.GetMeeting(meetingId);
        if (m is null)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(m.RollingSummary) &&
               string.IsNullOrWhiteSpace(m.FinalMinutes) &&
               string.IsNullOrWhiteSpace(m.UserNotes) &&
               Store.ListSegments(meetingId).Count == 0 &&
               Store.ListInsights(meetingId).Count == 0;
    }

    private MeetingRecord? FindReusableEmptyMeeting(string? excludeMeetingId = null)
    {
        foreach (var m in Store.ListMeetings(limit: 20))
        {
            if (!string.IsNullOrWhiteSpace(excludeMeetingId) &&
                string.Equals(m.Id, excludeMeetingId, StringComparison.Ordinal))
            {
                continue;
            }

            if (IsMeetingEmpty(m.Id))
            {
                return m;
            }
        }

        return null;
    }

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
        string? resumeMeetingId = null,
        bool generateMinutesForPrevious = false,
        CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            var prevId = RecordingMeetingId;
            MeetingRecord? prevMeeting = null;

            if (!string.IsNullOrWhiteSpace(prevId) &&
                !string.Equals(prevId, resumeMeetingId, StringComparison.Ordinal))
            {
                await StopCaptureCoreAsync(markCompleted: true, drainPending: true);
                prevMeeting = Store.GetMeeting(prevId);
                if (generateMinutesForPrevious)
                {
                    TriggerBackgroundFinalMinutes(prevId);
                }
            }
            else
            {
                await StopCaptureCoreAsync(markCompleted: false, drainPending: false);
            }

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

            var captureLive = IsCaptureStatusLive(CaptureInfo.Status);
            if (!captureLive)
            {
                try
                {
                    if (CaptureManager.IsRunning)
                    {
                        CaptureManager.Stop();
                    }
                }
                catch
                {
                    // Ignore stop cleanup errors.
                }

                // Never create empty zombie meeting rows when Teams/audio capture could not start.
                var existing = !string.IsNullOrWhiteSpace(resumeMeetingId)
                    ? Store.GetMeeting(resumeMeetingId.Trim())
                    : GetActiveMeeting();

                var failPayload = new MeetingStartedEvent(
                    Type: "meeting_start_failed",
                    Meeting: existing,
                    Capture: CaptureInfo,
                    AdrCount: Adrs.Docs.Count,
                    PreviousMeeting: prevMeeting);

                Broadcast(failPayload);
                return failPayload;
            }

            MeetingRecord meeting;
            var resolvedResumeId = resumeMeetingId?.Trim();
            if (string.IsNullOrWhiteSpace(resolvedResumeId))
            {
                // Reuse any existing empty non-recording meeting so blank sessions never accumulate.
                var emptyReusable = FindReusableEmptyMeeting();
                if (emptyReusable is not null)
                {
                    resolvedResumeId = emptyReusable.Id;
                }
            }

            if (!string.IsNullOrWhiteSpace(resolvedResumeId) &&
                Store.GetMeeting(resolvedResumeId) is { } existingMeeting)
            {
                var updatedTitle = string.IsNullOrWhiteSpace(title) ? existingMeeting.Title : title.Trim();
                meeting = Store.UpdateMeeting(
                    existingMeeting.Id,
                    title: updatedTitle,
                    role: CurrentRole.ToApiString(),
                    language: CurrentLanguage,
                    status: "active",
                    adrDir: Adrs.AdrDir) ?? existingMeeting;
            }
            else
            {
                var meetingTitle = string.IsNullOrWhiteSpace(title)
                    ? $"Reunión Teams {DateTime.Now:yyyy-MM-dd HH:mm}"
                    : title.Trim();

                meeting = Store.CreateMeeting(
                    title: meetingTitle,
                    role: CurrentRole.ToApiString(),
                    language: CurrentLanguage,
                    adrDir: Adrs.AdrDir);
            }

            ActiveMeetingId = meeting.Id;
            RecordingMeetingId = meeting.Id;
            LastSegmentCountSummarized = Store.ListSegments(meeting.Id).Count;
            _lastSummarizedByMeeting[meeting.Id] = LastSegmentCountSummarized;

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
                AdrCount: Adrs.Docs.Count,
                PreviousMeeting: prevMeeting);

            Broadcast(payload);
            return payload;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Seamless back-to-back session switch: completes the current recording session (optionally generating
    /// its final minutes in the background in parallel) and routes live Teams audio to a new or target session
    /// without tearing down the active audio capture stream.
    /// </summary>
    public async Task<MeetingStartedEvent> NextMeetingAsync(
        string title = "",
        RoleName? role = null,
        string? language = null,
        string? targetMeetingId = null,
        bool generateMinutesForPrevious = true,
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
            // If capture is not running yet, start normally.
            if (!CaptureManager.IsRunning || _workerTask is null)
            {
                _lifecycleGate.Release();
                try
                {
                    return await StartMeetingAsync(
                        title: title,
                        role: role,
                        language: language,
                        remoteMode: remoteMode,
                        processName: processName,
                        targetPid: targetPid,
                        remoteDevice: remoteDevice,
                        micDevice: micDevice,
                        enableMic: enableMic,
                        resumeMeetingId: targetMeetingId,
                        generateMinutesForPrevious: generateMinutesForPrevious,
                        cancellationToken: cancellationToken);
                }
                finally
                {
                    await _lifecycleGate.WaitAsync(cancellationToken);
                }
            }

            var prevId = RecordingMeetingId ?? ActiveMeetingId;

            // If the current recording session has zero content and no explicit different target was chosen,
            // keep recording in the current empty session instead of creating infinite empty sessions.
            if (!string.IsNullOrWhiteSpace(prevId) &&
                string.IsNullOrWhiteSpace(targetMeetingId) &&
                IsMeetingEmpty(prevId))
            {
                var current = Store.GetMeeting(prevId)!;
                var updated = !string.IsNullOrWhiteSpace(title)
                    ? Store.UpdateMeeting(prevId, title: title.Trim()) ?? current
                    : current;

                return new MeetingStartedEvent(
                    Type: "meeting_started",
                    Meeting: updated,
                    Capture: CaptureInfo,
                    AdrCount: Adrs.Docs.Count,
                    PreviousMeeting: null);
            }

            // Flush any buffered speech into the previous meeting before switching target ID.
            try
            {
                CaptureManager.FlushAll();
                var deadline = DateTime.UtcNow.AddMilliseconds(350);
                while (DateTime.UtcNow < deadline && CaptureManager.Chunks.TryPeek(out _))
                {
                    await Task.Delay(25, cancellationToken);
                }
            }
            catch
            {
                // Non-fatal flush race.
            }

            MeetingRecord? prevMeeting = null;
            if (!string.IsNullOrWhiteSpace(prevId) &&
                !string.Equals(prevId, targetMeetingId, StringComparison.Ordinal))
            {
                var endedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                prevMeeting = Store.UpdateMeeting(prevId, status: "completed", endedAt: endedAt);
            }

            if (role.HasValue)
            {
                CurrentRole = role.Value;
            }
            if (!string.IsNullOrWhiteSpace(language))
            {
                CurrentLanguage = language.Trim();
            }

            MeetingRecord nextMeeting;
            var resolvedTargetId = targetMeetingId?.Trim();
            if (string.IsNullOrWhiteSpace(resolvedTargetId))
            {
                var emptyReusable = FindReusableEmptyMeeting(excludeMeetingId: prevId);
                if (emptyReusable is not null)
                {
                    resolvedTargetId = emptyReusable.Id;
                }
            }

            if (!string.IsNullOrWhiteSpace(resolvedTargetId) &&
                Store.GetMeeting(resolvedTargetId) is { } existingTarget)
            {
                var updatedTitle = string.IsNullOrWhiteSpace(title) ? existingTarget.Title : title.Trim();
                nextMeeting = Store.UpdateMeeting(
                    existingTarget.Id,
                    title: updatedTitle,
                    role: CurrentRole.ToApiString(),
                    language: CurrentLanguage,
                    status: "active",
                    adrDir: Adrs.AdrDir) ?? existingTarget;
            }
            else
            {
                var nextTitle = string.IsNullOrWhiteSpace(title)
                    ? $"Reunión Teams {DateTime.Now:yyyy-MM-dd HH:mm}"
                    : title.Trim();

                nextMeeting = Store.CreateMeeting(
                    title: nextTitle,
                    role: CurrentRole.ToApiString(),
                    language: CurrentLanguage,
                    adrDir: Adrs.AdrDir);
            }

            ActiveMeetingId = nextMeeting.Id;
            RecordingMeetingId = nextMeeting.Id;
            LastSegmentCountSummarized = Store.ListSegments(nextMeeting.Id).Count;
            _lastSummarizedByMeeting[nextMeeting.Id] = LastSegmentCountSummarized;

            if (generateMinutesForPrevious && prevMeeting is not null)
            {
                TriggerBackgroundFinalMinutes(prevMeeting.Id);
            }

            var payload = new MeetingStartedEvent(
                Type: "meeting_started",
                Meeting: nextMeeting,
                Capture: CaptureInfo,
                AdrCount: Adrs.Docs.Count,
                PreviousMeeting: prevMeeting);

            Broadcast(payload);
            return payload;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public bool DeleteMeeting(string meetingId)
    {
        if (string.IsNullOrWhiteSpace(meetingId) ||
            string.Equals(meetingId, RecordingMeetingId, StringComparison.Ordinal))
        {
            return false;
        }

        var deleted = Store.DeleteMeeting(meetingId);
        if (deleted)
        {
            if (string.Equals(ActiveMeetingId, meetingId, StringComparison.Ordinal))
            {
                ActiveMeetingId = Store.ListMeetings(limit: 1).FirstOrDefault()?.Id;
            }

            Broadcast(new { type = "meeting_deleted", meeting_id = meetingId });
        }

        return deleted;
    }

    private static bool IsCaptureStatusLive(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return false;
        }

        return status.StartsWith("process-loopback", StringComparison.Ordinal) ||
               status.StartsWith("pipewire", StringComparison.Ordinal) ||
               status.StartsWith("pulse", StringComparison.Ordinal) ||
               status.StartsWith("device:", StringComparison.Ordinal) ||
               status.StartsWith("fallback-device", StringComparison.Ordinal) ||
               status == "mock-ready";
    }

    private void TriggerBackgroundFinalMinutes(string meetingId)
    {
        if (string.IsNullOrWhiteSpace(meetingId) || !Llm.IsConfigured())
        {
            return;
        }

        if (Store.ListSegments(meetingId).Count == 0)
        {
            return;
        }

        if (!_backgroundMinutesJobs.TryAdd(meetingId, 1))
        {
            return;
        }

        Broadcast(new { type = "background_job", meeting_id = meetingId, kind = "final_minutes", status = "running" });

        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var _ in StreamActionAsync(ActionName.FinalMinutes, meetingId: meetingId))
                {
                    // StreamActionAsync persists final_minutes to SQLite and broadcasts the insight event.
                }
                Broadcast(new { type = "background_job", meeting_id = meetingId, kind = "final_minutes", status = "done" });
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Background final minutes failed for meeting {MeetingId}", meetingId);
                Broadcast(new { type = "background_job", meeting_id = meetingId, kind = "final_minutes", status = "error", error = ex.Message });
            }
            finally
            {
                _backgroundMinutesJobs.TryRemove(meetingId, out _);
            }
        });
    }

    public async Task<MeetingStoppedEvent> StopCaptureAsync(
        bool markCompleted = false,
        bool drainPending = true,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return new MeetingStoppedEvent("meeting_stopped", null, new CaptureStatusInfo("stopped", null, []));
        }

        await _lifecycleGate.WaitAsync(cancellationToken);
        try
        {
            return await StopCaptureCoreAsync(markCompleted, drainPending);
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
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
        var targetStopId = RecordingMeetingId ?? ActiveMeetingId;
        RecordingMeetingId = null;
        MeetingRecord? meeting = null;
        if (!string.IsNullOrWhiteSpace(targetStopId))
        {
            if (markCompleted)
            {
                var endedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                meeting = Store.UpdateMeeting(targetStopId, status: "completed", endedAt: endedAt);
            }
            else
            {
                meeting = Store.UpdateMeeting(targetStopId, status: "paused");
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
        string channel = "manual",
        string? meetingId = null)
    {
        var targetId = !string.IsNullOrWhiteSpace(meetingId) ? meetingId.Trim() : EnsureActiveMeetingId();
        var seg = Store.AddSegment(
            meetingId: targetId,
            speaker: string.IsNullOrWhiteSpace(speaker) ? "Otros" : speaker.Trim(),
            text: text.Trim(),
            channel: channel,
            language: CurrentLanguage);

        Broadcast(new { type = "transcript", meeting_id = targetId, segment = seg });
        return seg;
    }

    public async Task<TranscriptSegment?> IngestWavBytesAsync(
        byte[] wavBytes,
        string speaker = "Otros",
        string channel = "remote",
        string? meetingId = null,
        CancellationToken cancellationToken = default)
    {
        var res = await Stt.TranscribeAsync(wavBytes, language: CurrentLanguage, cancellationToken: cancellationToken);
        var text = res.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var targetId = !string.IsNullOrWhiteSpace(meetingId) ? meetingId.Trim() : EnsureActiveMeetingId();
        var seg = Store.AddSegment(
            meetingId: targetId,
            speaker: string.IsNullOrWhiteSpace(speaker) ? "Otros" : speaker.Trim(),
            text: text,
            channel: string.IsNullOrWhiteSpace(channel) ? "remote" : channel.Trim(),
            durationSec: res.DurationSec,
            language: res.Language);

        Broadcast(new { type = "transcript", meeting_id = targetId, segment = seg });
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
        var recentForQuery = string.Join(' ', recentSegments.Select(s => s.Text)) + " " + meeting.UserNotes + " " + userNote;
        var adrContext = role == RoleName.Participant ? Adrs.BuildContextBlock(recentForQuery) : "";

        var messages = RolePrompts.BuildMessages(
            role: role,
            action: action,
            meetingTitle: meeting.Title,
            rollingSummary: meeting.RollingSummary,
            recentSegments: segments,
            adrContext: adrContext,
            userNote: userNote,
            userNotes: meeting.UserNotes);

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

            Broadcast(new { type = "insight", meeting_id = mid, insight });
        }
    }

    public MeetingRecord? UpdateMeetingDetails(
        string meetingId,
        string? title = null,
        string? userNotes = null,
        string? finalMinutes = null)
    {
        var updated = Store.UpdateMeeting(
            meetingId,
            title: title?.Trim(),
            userNotes: userNotes,
            finalMinutes: finalMinutes);
        if (updated is null)
        {
            return null;
        }

        Broadcast(new { type = "meeting_updated", meeting_id = updated.Id, meeting = updated });
        return updated;
    }

    public TranscriptSegment? UpdateSegment(
        long segmentId,
        bool? isImportant = null,
        string? speaker = null,
        string? text = null)
    {
        var updated = Store.UpdateSegment(
            segmentId,
            isImportant: isImportant,
            speaker: speaker?.Trim(),
            text: text?.Trim());
        if (updated is null)
        {
            return null;
        }

        Broadcast(new { type = "segment_updated", meeting_id = updated.MeetingId, segment = updated });
        return updated;
    }

    public (int UpdatedCount, List<TranscriptSegment> Segments)? RenameSpeaker(
        string meetingId,
        string oldSpeaker,
        string newSpeaker)
    {
        if (Store.GetMeeting(meetingId) is null)
        {
            return null;
        }

        var updatedCount = Store.RenameSpeaker(meetingId, oldSpeaker.Trim(), newSpeaker.Trim());
        var segments = Store.ListSegments(meetingId);
        Broadcast(new { type = "segments_replaced", meeting_id = meetingId, segments });
        return (updatedCount, segments);
    }

    public async Task<IdentifySpeakersResult?> IdentifySpeakersAsync(
        string meetingId,
        CancellationToken cancellationToken = default)
    {
        var meeting = Store.GetMeeting(meetingId);
        if (meeting is null)
        {
            return null;
        }

        var segments = Store.ListSegments(meetingId);
        if (!Llm.IsConfigured())
        {
            return new IdentifySpeakersResult(
                UpdatedCount: 0,
                Segments: segments,
                Note: "Configura un proveedor IA para identificar hablantes automáticamente.");
        }

        var genericById = segments
            .Where(s => IsGenericSpeaker(s.Speaker))
            .ToDictionary(s => s.Id);

        if (genericById.Count == 0)
        {
            return new IdentifySpeakersResult(
                UpdatedCount: 0,
                Segments: segments,
                Note: "No hay segmentos genéricos de 'Otros' para identificar.");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Reunión: {meeting.Title}");
        if (!string.IsNullOrWhiteSpace(meeting.UserNotes))
        {
            sb.AppendLine();
            sb.AppendLine("## Notas del usuario");
            sb.AppendLine(meeting.UserNotes.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("## Segmentos");
        foreach (var seg in segments)
        {
            var ts = FormatLocalTime(seg.Timestamp, "HH:mm:ss");
            sb.AppendLine($"[id={seg.Id}] [{ts}] {seg.Speaker}: {seg.Text}");
        }

        var messages = new List<ChatMessage>
        {
            new(
                "system",
                "Eres un analizador conservador de transcripciones de reuniones. " +
                "Tu tarea es inferir el nombre real del hablante ÚNICAMENTE para segmentos marcados como 'Otros' " +
                "cuando existan pistas conversacionales claras y de alta confianza (por ejemplo: 'gracias Carlos', " +
                "'como decía María', autopresentaciones o turnos dirigidos inequívocos). " +
                "No adivines ni renombres segmentos si hay duda. " +
                "Responde EXCLUSIVAMENTE con un array JSON válido sin texto adicional ni bloques markdown: " +
                "[{\"id\": 12, \"speaker\": \"Carlos\"}] o [] si no hay asignaciones con alta confianza."),
            new("user", sb.ToString()),
        };

        string raw;
        try
        {
            raw = await Llm.CompleteAsync(messages, temperature: 0.1, maxTokens: 1024, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Speaker identification LLM call failed for meeting {MeetingId}", meetingId);
            return new IdentifySpeakersResult(
                UpdatedCount: 0,
                Segments: segments,
                Note: $"No se pudo consultar el proveedor IA: {ex.Message}");
        }

        var candidates = ParseSpeakerIdentifications(raw);
        var updatedCount = 0;
        foreach (var (segId, proposedSpeaker) in candidates)
        {
            if (!genericById.ContainsKey(segId))
            {
                continue;
            }

            var cleanSpeaker = proposedSpeaker.Trim();
            if (string.IsNullOrWhiteSpace(cleanSpeaker) ||
                cleanSpeaker.Length > 60 ||
                IsGenericSpeaker(cleanSpeaker))
            {
                continue;
            }

            if (Store.UpdateSegment(segId, speaker: cleanSpeaker) is not null)
            {
                updatedCount++;
            }
        }

        var refreshed = Store.ListSegments(meetingId);
        if (updatedCount > 0)
        {
            Broadcast(new { type = "segments_replaced", meeting_id = meetingId, segments = refreshed });
        }

        var note = updatedCount > 0
            ? $"Se identificaron {updatedCount} segmentos con alta confianza."
            : "No se encontraron pistas conversacionales con suficiente confianza para renombrar hablantes.";

        return new IdentifySpeakersResult(updatedCount, refreshed, note);
    }

    public MeetingTranscriptResult? BuildTranscriptPayload(string meetingId)
    {
        var meeting = Store.GetMeeting(meetingId);
        if (meeting is null)
        {
            return null;
        }

        var segments = Store.ListSegments(meetingId);
        var speakers = segments
            .Select(s => s.Speaker)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var importantCount = segments.Count(s => s.IsImportant);

        var started = FormatLocalTime(meeting.CreatedAt, "yyyy-MM-dd HH:mm");
        var lines = new List<string>
        {
            $"# {meeting.Title}",
            "",
            $"- **Fecha:** {started}",
            $"- **Intervenciones:** {segments.Count}",
            $"- **Destacadas [★]:** {importantCount}",
        };

        if (speakers.Count > 0)
        {
            lines.Add($"- **Hablantes:** {string.Join(", ", speakers)}");
        }
        lines.Add("");

        if (!string.IsNullOrWhiteSpace(meeting.UserNotes))
        {
            lines.Add("## Mis notas");
            lines.Add("");
            lines.Add(meeting.UserNotes.Trim());
            lines.Add("");
        }

        lines.Add("## Transcripción completa");
        lines.Add("");
        if (segments.Count == 0)
        {
            lines.Add("_Sin segmentos transcritos._");
        }
        else
        {
            foreach (var seg in segments)
            {
                var ts = FormatLocalTime(seg.Timestamp, "HH:mm:ss");
                var star = seg.IsImportant ? "[★] " : "";
                lines.Add($"- `[{ts}]` {star}**{seg.Speaker}:** {seg.Text}");
            }
        }
        lines.Add("");

        return new MeetingTranscriptResult(
            MeetingId: meeting.Id,
            Title: meeting.Title,
            Markdown: string.Join('\n', lines),
            Speakers: speakers,
            ImportantCount: importantCount,
            SegmentCount: segments.Count);
    }

    public async Task<MeetingHeatmap?> GenerateHeatmapAsync(
        string meetingId,
        CancellationToken cancellationToken = default)
    {
        var meeting = Store.GetMeeting(meetingId);
        if (meeting is null)
        {
            return null;
        }

        var segments = Store.ListSegments(meetingId);
        var insights = Store.ListInsights(meetingId);
        var deterministic = BuildDeterministicHeatmap(meeting, segments, insights);

        MeetingHeatmap? finalHeatmap = null;
        var hasContent = segments.Count > 0 ||
                         !string.IsNullOrWhiteSpace(meeting.UserNotes) ||
                         !string.IsNullOrWhiteSpace(meeting.RollingSummary) ||
                         !string.IsNullOrWhiteSpace(meeting.FinalMinutes);

        if (Llm.IsConfigured() && hasContent)
        {
            finalHeatmap = await TryGenerateHeatmapWithLlmAsync(meeting, segments, deterministic, cancellationToken);
        }

        finalHeatmap ??= deterministic;

        var heatmapJson = JsonSerializer.Serialize(finalHeatmap, ApiJsonOptions);
        var updated = Store.UpdateMeeting(meetingId, heatmapJson: heatmapJson);
        if (updated is not null)
        {
            Broadcast(new { type = "meeting_updated", meeting_id = updated.Id, meeting = updated });
        }

        return finalHeatmap;
    }

    private async Task<MeetingHeatmap?> TryGenerateHeatmapWithLlmAsync(
        MeetingRecord meeting,
        List<TranscriptSegment> segments,
        MeetingHeatmap fallback,
        CancellationToken cancellationToken)
    {
        var transcriptBlock = RolePrompts.FormatTranscript(segments, maxChars: 18000);
        var userPrompt = new StringBuilder();
        userPrompt.AppendLine($"Reunión: {meeting.Title}");
        if (!string.IsNullOrWhiteSpace(meeting.RollingSummary))
        {
            userPrompt.AppendLine();
            userPrompt.AppendLine("## Resumen");
            userPrompt.AppendLine(meeting.RollingSummary.Trim());
        }
        if (!string.IsNullOrWhiteSpace(meeting.UserNotes))
        {
            userPrompt.AppendLine();
            userPrompt.AppendLine("## Notas manuales del usuario");
            userPrompt.AppendLine(meeting.UserNotes.Trim());
        }
        userPrompt.AppendLine();
        userPrompt.AppendLine("## Transcripción");
        userPrompt.AppendLine(transcriptBlock);

        var messages = new List<ChatMessage>
        {
            new(
                "system",
                "Genera un mapa de calor (heatmap) de importancia de la reunión en español. " +
                "Responde EXCLUSIVAMENTE con un objeto JSON válido (sin markdown ni texto extra) con este esquema exacto:\n" +
                "{\n" +
                "  \"generated_at\": 1735600000,\n" +
                "  \"summary\": \"Resumen de 1-2 líneas sobre dónde se concentró la importancia\",\n" +
                "  \"topics\": [\n" +
                "    {\n" +
                "      \"title\": \"Nombre corto del tema\",\n" +
                "      \"intensity\": 88,\n" +
                "      \"category\": \"decision|risk|action|adr|context\",\n" +
                "      \"summary\": \"Explicación clara en 1-2 frases\",\n" +
                "      \"speakers\": [\"Yo\", \"Carlos\"],\n" +
                "      \"adr_ids\": [\"ADR-0001\"],\n" +
                "      \"important_quotes\": 2,\n" +
                "      \"time_slot\": \"09:12\"\n" +
                "    }\n" +
                "  ],\n" +
                "  \"timeline\": [\n" +
                "    { \"label\": \"09:00\", \"intensity\": 35, \"topic\": \"Inicio y contexto\" }\n" +
                "  ]\n" +
                "}\n" +
                "Reglas: intensity es un entero 1-100; ordena topics de mayor a menor intensity; " +
                "prioriza segmentos marcados con [★ IMPORTANTE], ADRs citados, decisiones, riesgos y acciones."),
            new("user", userPrompt.ToString()),
        };

        try
        {
            var raw = await Llm.CompleteAsync(messages, temperature: 0.2, maxTokens: 1400, cancellationToken: cancellationToken);
            return ParseAndNormalizeHeatmap(raw, fallback);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Heatmap LLM generation failed; falling back to deterministic heatmap");
            return null;
        }
    }

    private static MeetingHeatmap? ParseAndNormalizeHeatmap(string raw, MeetingHeatmap fallback)
    {
        var json = ExtractJsonBlock(raw, '{', '}');
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var generatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (root.TryGetProperty("generated_at", out var genEl) &&
                genEl.ValueKind == JsonValueKind.Number &&
                genEl.TryGetInt64(out var parsedTs) &&
                parsedTs > 1_000_000_000)
            {
                generatedAt = parsedTs;
            }

            var summary = root.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.String
                ? sumEl.GetString()?.Trim() ?? ""
                : "";

            var topics = new List<HeatmapTopic>();
            if (root.TryGetProperty("topics", out var topicsEl) && topicsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in topicsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var title = item.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String
                        ? tEl.GetString()?.Trim() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        continue;
                    }

                    var intensity = 50;
                    if (item.TryGetProperty("intensity", out var iEl) && iEl.ValueKind == JsonValueKind.Number)
                    {
                        intensity = iEl.TryGetInt32(out var iv) ? iv : (int)Math.Round(iEl.GetDouble());
                    }
                    intensity = Math.Clamp(intensity, 1, 100);

                    var rawCat = item.TryGetProperty("category", out var cEl) && cEl.ValueKind == JsonValueKind.String
                        ? cEl.GetString()?.Trim().ToLowerInvariant() ?? "context"
                        : "context";
                    var category = ValidHeatmapCategories.Contains(rawCat) ? rawCat : "context";

                    var topicSummary = item.TryGetProperty("summary", out var tsEl) && tsEl.ValueKind == JsonValueKind.String
                        ? tsEl.GetString()?.Trim() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(topicSummary))
                    {
                        topicSummary = title;
                    }

                    var speakers = ReadStringArray(item, "speakers");
                    var adrIds = ReadStringArray(item, "adr_ids")
                        .Select(a => a.ToUpperInvariant())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var importantQuotes = 0;
                    if (item.TryGetProperty("important_quotes", out var iqEl) &&
                        iqEl.ValueKind == JsonValueKind.Number &&
                        iqEl.TryGetInt32(out var iqVal))
                    {
                        importantQuotes = Math.Max(0, iqVal);
                    }

                    var timeSlot = item.TryGetProperty("time_slot", out var slotEl) && slotEl.ValueKind == JsonValueKind.String
                        ? slotEl.GetString()?.Trim() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(timeSlot))
                    {
                        timeSlot = fallback.Topics.FirstOrDefault()?.TimeSlot ?? "00:00";
                    }

                    topics.Add(new HeatmapTopic(
                        Title: title,
                        Intensity: intensity,
                        Category: category,
                        Summary: topicSummary,
                        Speakers: speakers,
                        AdrIds: adrIds,
                        ImportantQuotes: importantQuotes,
                        TimeSlot: timeSlot));
                }
            }

            if (topics.Count == 0)
            {
                return null;
            }

            topics.Sort((a, b) => b.Intensity.CompareTo(a.Intensity));

            var timeline = new List<HeatmapTimelinePoint>();
            if (root.TryGetProperty("timeline", out var tlEl) && tlEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var pt in tlEl.EnumerateArray())
                {
                    if (pt.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var label = pt.TryGetProperty("label", out var lEl) && lEl.ValueKind == JsonValueKind.String
                        ? lEl.GetString()?.Trim() ?? ""
                        : "";
                    var ptTopic = pt.TryGetProperty("topic", out var tpEl) && tpEl.ValueKind == JsonValueKind.String
                        ? tpEl.GetString()?.Trim() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(ptTopic))
                    {
                        continue;
                    }

                    var ptIntensity = 40;
                    if (pt.TryGetProperty("intensity", out var piEl) && piEl.ValueKind == JsonValueKind.Number)
                    {
                        ptIntensity = piEl.TryGetInt32(out var piv) ? piv : (int)Math.Round(piEl.GetDouble());
                    }

                    timeline.Add(new HeatmapTimelinePoint(
                        Label: label,
                        Intensity: Math.Clamp(ptIntensity, 1, 100),
                        Topic: ptTopic));
                }
            }

            if (timeline.Count == 0)
            {
                timeline.AddRange(fallback.Timeline);
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = fallback.Summary;
            }

            return new MeetingHeatmap(
                GeneratedAt: generatedAt,
                Summary: summary,
                Topics: topics,
                Timeline: timeline);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static MeetingHeatmap BuildDeterministicHeatmap(
        MeetingRecord meeting,
        List<TranscriptSegment> segments,
        List<InsightRecord> insights)
    {
        var generatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var defaultSlot = FormatLocalTime(meeting.CreatedAt, "HH:mm");

        if (segments.Count == 0)
        {
            var noteAdrs = ExtractAdrIds($"{meeting.UserNotes} {meeting.RollingSummary} {meeting.FinalMinutes}");
            var hasNotes = !string.IsNullOrWhiteSpace(meeting.UserNotes) ||
                           !string.IsNullOrWhiteSpace(meeting.RollingSummary) ||
                           !string.IsNullOrWhiteSpace(meeting.FinalMinutes);
            var baseIntensity = hasNotes ? (noteAdrs.Count > 0 ? 68 : 45) : 25;
            var category = noteAdrs.Count > 0 ? "adr" : "context";
            var summaryText = hasNotes
                ? "Aún no hay transcripción de voz; el mapa refleja las notas y resúmenes registrados."
                : "Reunión sin transcripción todavía; listo para registrar momentos clave.";

            var singleTopic = new HeatmapTopic(
                Title: hasNotes ? "Notas y contexto inicial" : "Inicio de reunión",
                Intensity: baseIntensity,
                Category: category,
                Summary: hasNotes ? TruncateSnippet(meeting.UserNotes.Length > 0 ? meeting.UserNotes : meeting.RollingSummary, 160) : $"Sesión '{meeting.Title}' preparada.",
                Speakers: [],
                AdrIds: noteAdrs,
                ImportantQuotes: 0,
                TimeSlot: defaultSlot);

            return new MeetingHeatmap(
                GeneratedAt: generatedAt,
                Summary: summaryText,
                Topics: [singleTopic],
                Timeline: [new HeatmapTimelinePoint(defaultSlot, baseIntensity, singleTopic.Title)]);
        }

        // Classify each segment and score its heat deterministically.
        var grouped = new Dictionary<string, List<(TranscriptSegment Seg, int Score, List<string> Adrs)>>(StringComparer.Ordinal);
        var scoredSegments = new List<(TranscriptSegment Seg, string Category, int Score, List<string> Adrs)>(segments.Count);

        foreach (var seg in segments)
        {
            var lower = seg.Text.ToLowerInvariant();
            var adrs = ExtractAdrIds(seg.Text);
            var decisionHits = CountKeywordHits(lower, DecisionKeywords);
            var riskHits = CountKeywordHits(lower, RiskKeywords);
            var actionHits = CountKeywordHits(lower, ActionKeywords);

            string category;
            if (adrs.Count > 0)
            {
                category = "adr";
            }
            else if (riskHits > 0 && riskHits >= decisionHits)
            {
                category = "risk";
            }
            else if (decisionHits > 0)
            {
                category = "decision";
            }
            else if (actionHits > 0)
            {
                category = "action";
            }
            else
            {
                category = "context";
            }

            var score = 35
                + (seg.IsImportant ? 28 : 0)
                + (adrs.Count * 16)
                + (decisionHits * 12)
                + (riskHits * 14)
                + (actionHits * 10)
                + Math.Min(12, seg.Text.Length / 45);
            score = Math.Clamp(score, 15, 100);

            scoredSegments.Add((seg, category, score, adrs));
            if (!grouped.TryGetValue(category, out var bucket))
            {
                bucket = [];
                grouped[category] = bucket;
            }
            bucket.Add((seg, score, adrs));
        }

        var noteAdrIds = ExtractAdrIds(meeting.UserNotes);
        var insightAdrIds = insights.SelectMany(i => ExtractAdrIds(i.Content)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var topics = new List<HeatmapTopic>();
        foreach (var (category, items) in grouped)
        {
            var peak = items.OrderByDescending(x => x.Score).First();
            var avgScore = items.Average(x => x.Score);
            var importantCount = items.Count(x => x.Seg.IsImportant);
            var densityBonus = Math.Min(15, (items.Count - 1) * 4);
            var intensity = Math.Clamp((int)Math.Round(peak.Score * 0.65 + avgScore * 0.35 + densityBonus), 1, 100);

            var speakers = items
                .Select(x => x.Seg.Speaker)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var adrs = items
                .SelectMany(x => x.Adrs)
                .Concat(category == "adr" ? noteAdrIds.Concat(insightAdrIds) : [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var title = category switch
            {
                "adr" => adrs.Count > 0 ? $"Impacto arquitectónico ({string.Join(", ", adrs.Take(2))})" : "Impacto en ADRs",
                "decision" => "Decisiones y acuerdos",
                "risk" => "Riesgos y puntos de fricción",
                "action" => "Acciones y próximos pasos",
                _ => "Contexto y seguimiento",
            };

            var summarySnippet = TruncateSnippet(peak.Seg.Text, 150);
            var topicSummary = items.Count == 1
                ? $"{peak.Seg.Speaker}: {summarySnippet}"
                : $"{items.Count} intervenciones clave (pico de {peak.Seg.Speaker}: \"{summarySnippet}\").";

            topics.Add(new HeatmapTopic(
                Title: title,
                Intensity: intensity,
                Category: category,
                Summary: topicSummary,
                Speakers: speakers,
                AdrIds: adrs,
                ImportantQuotes: importantCount,
                TimeSlot: FormatLocalTime(peak.Seg.Timestamp, "HH:mm")));
        }

        if (!string.IsNullOrWhiteSpace(meeting.UserNotes))
        {
            var noteSnippet = TruncateSnippet(meeting.UserNotes, 150);
            var noteIntensity = Math.Clamp(60 + noteAdrIds.Count * 12, 1, 100);
            topics.Add(new HeatmapTopic(
                Title: "Notas manuales destacadas",
                Intensity: noteIntensity,
                Category: noteAdrIds.Count > 0 ? "adr" : "context",
                Summary: noteSnippet,
                Speakers: ["Yo"],
                AdrIds: noteAdrIds,
                ImportantQuotes: 0,
                TimeSlot: defaultSlot));
        }

        topics.Sort((a, b) => b.Intensity.CompareTo(a.Intensity));

        // Build chronological timeline (up to 6 evenly spaced slots).
        var bucketCount = Math.Min(6, scoredSegments.Count);
        var timeline = new List<HeatmapTimelinePoint>(bucketCount);
        for (var i = 0; i < bucketCount; i++)
        {
            var start = (int)Math.Floor(i * (double)scoredSegments.Count / bucketCount);
            var end = (int)Math.Floor((i + 1) * (double)scoredSegments.Count / bucketCount);
            if (end <= start)
            {
                end = Math.Min(scoredSegments.Count, start + 1);
            }

            var slice = scoredSegments.GetRange(start, end - start);
            var peakItem = slice.OrderByDescending(x => x.Score).First();
            var label = FormatLocalTime(slice[0].Seg.Timestamp, "HH:mm");
            var pointTopic = peakItem.Category switch
            {
                "adr" => peakItem.Adrs.Count > 0 ? $"Revisión {peakItem.Adrs[0]}" : "Contraste ADR",
                "decision" => "Acuerdo / decisión",
                "risk" => "Riesgo detectado",
                "action" => "Acción pendiente",
                _ => TruncateSnippet(peakItem.Seg.Text, 36),
            };
            timeline.Add(new HeatmapTimelinePoint(
                Label: label,
                Intensity: Math.Clamp(peakItem.Score, 1, 100),
                Topic: pointTopic));
        }

        var topTopic = topics[0];
        var totalImportant = segments.Count(s => s.IsImportant);
        var allAdrs = topics.SelectMany(t => t.AdrIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var summaryParts = new List<string>
        {
            $"Mayor intensidad en \"{topTopic.Title}\" ({topTopic.Intensity}/100) sobre {segments.Count} intervenciones.",
        };
        if (totalImportant > 0 || allAdrs.Count > 0)
        {
            var extras = new List<string>();
            if (totalImportant > 0)
            {
                extras.Add($"{totalImportant} citas marcadas [★]");
            }
            if (allAdrs.Count > 0)
            {
                extras.Add($"ADRs citados: {string.Join(", ", allAdrs.Take(3))}");
            }
            summaryParts.Add(string.Join(" · ", extras) + ".");
        }

        return new MeetingHeatmap(
            GeneratedAt: generatedAt,
            Summary: string.Join(' ', summaryParts),
            Topics: topics,
            Timeline: timeline);
    }

    private static bool IsGenericSpeaker(string? speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker))
        {
            return true;
        }

        var norm = speaker.Trim().ToLowerInvariant();
        return norm is "otros" or "otro" or "remoto" or "unknown" or "desconocido" or "speaker";
    }

    private static List<(long Id, string Speaker)> ParseSpeakerIdentifications(string raw)
    {
        var result = new List<(long, string)>();
        var json = ExtractJsonBlock(raw, '[', ']');
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!item.TryGetProperty("id", out var idEl) ||
                    idEl.ValueKind != JsonValueKind.Number ||
                    !idEl.TryGetInt64(out var segId))
                {
                    continue;
                }

                if (!item.TryGetProperty("speaker", out var spEl) ||
                    spEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var speaker = spEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(speaker))
                {
                    result.Add((segId, speaker));
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed LLM output.
        }

        return result;
    }

    private static string ExtractJsonBlock(string raw, char openChar, char closeChar)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        var trimmed = raw.Trim();
        var start = trimmed.IndexOf(openChar);
        var end = trimmed.LastIndexOf(closeChar);
        if (start < 0 || end <= start)
        {
            return "";
        }

        return trimmed[start..(end + 1)];
    }

    private static List<string> ReadStringArray(JsonElement obj, string propertyName)
    {
        var list = new List<string>();
        if (!obj.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var val = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    list.Add(val);
                }
            }
        }

        return list;
    }

    private static List<string> ExtractAdrIds(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return AdrIdRegex
            .Matches(text)
            .Select(m => m.Value.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int CountKeywordHits(string lowerText, string[] keywords)
    {
        var count = 0;
        foreach (var kw in keywords)
        {
            if (lowerText.Contains(kw, StringComparison.Ordinal))
            {
                count++;
            }
        }
        return count;
    }

    private static string TruncateSnippet(string text, int maxLen)
    {
        var clean = Regex.Replace(text.Trim(), @"\s+", " ");
        if (clean.Length <= maxLen)
        {
            return clean;
        }
        return clean[..(maxLen - 1)].TrimEnd() + "…";
    }

    private static string FormatLocalTime(double epochSec, string format)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds((long)(epochSec * 1000.0)).ToLocalTime();
        return dto.ToString(format, CultureInfo.InvariantCulture);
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
        if (!string.IsNullOrWhiteSpace(RecordingMeetingId))
        {
            return RecordingMeetingId;
        }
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
                var meetingId = RecordingMeetingId ?? ActiveMeetingId;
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

                    Broadcast(new { type = "transcript", meeting_id = meetingId, segment = seg });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "STT transcription error");
                    Broadcast(new { type = "stt_error", meeting_id = meetingId, error = ex.Message });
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
                var meetingId = RecordingMeetingId ?? ActiveMeetingId;
                if (string.IsNullOrWhiteSpace(meetingId) || !Llm.IsConfigured())
                {
                    continue;
                }

                var segments = Store.ListSegments(meetingId);
                var prevCount = _lastSummarizedByMeeting.GetOrAdd(meetingId, 0);
                if (segments.Count <= prevCount + 1)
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
                        _lastSummarizedByMeeting[meetingId] = segments.Count;
                        LastSegmentCountSummarized = segments.Count;
                        Broadcast(new { type = "rolling_summary", meeting_id = meetingId, content = sb.ToString() });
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
        try { _workerCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _workerCts?.Dispose(); } catch (ObjectDisposedException) { }
        Store.Dispose();
    }
}

public sealed record MeetingStartedEvent(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("meeting")] MeetingRecord? Meeting,
    [property: JsonPropertyName("capture")] CaptureStatusInfo Capture,
    [property: JsonPropertyName("adr_count")] int AdrCount,
    [property: JsonPropertyName("previous_meeting")] MeetingRecord? PreviousMeeting = null);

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

public sealed record IdentifySpeakersResult(
    [property: JsonPropertyName("updated_count")] int UpdatedCount,
    [property: JsonPropertyName("segments")] IReadOnlyList<TranscriptSegment> Segments,
    [property: JsonPropertyName("note")] string Note);

public sealed record MeetingTranscriptResult(
    [property: JsonPropertyName("meeting_id")] string MeetingId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("markdown")] string Markdown,
    [property: JsonPropertyName("speakers")] IReadOnlyList<string> Speakers,
    [property: JsonPropertyName("important_count")] int ImportantCount,
    [property: JsonPropertyName("segment_count")] int SegmentCount);
