using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.FileProviders;
using Coteams.Audio;
using Coteams.Configuration;
using Coteams.Contracts;
using Coteams.Services;

var cliJsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
};

// Handle non-server CLI subcommands cleanly before constructing the ASP.NET Core host.
if (args.Length > 0)
{
    var cmd = args[0].Trim().ToLowerInvariant();
    if (cmd is "-h" or "--help" or "help")
    {
        Console.WriteLine("""
            Coteams (.NET C#) — Local Microsoft Teams meeting copilot.

            Usage:
              Coteams [serve] [--host 127.0.0.1] [--port 8765] [--exit-when-idle 5]
              Coteams list-audio
              Coteams check
            """);
        return;
    }

    if (cmd == "list-audio")
    {
        var cfg = AppSettings.Load();
        var discovery = new ProcessDiscovery();
        var output = new
        {
            platform = GetPlatformName(),
            processes = discovery.ListTeamsProcesses(cfg.TeamsProcessName),
            devices = discovery.ListAudioDevices(),
        };
        Console.WriteLine(JsonSerializer.Serialize(output, cliJsonOptions));
        return;
    }

    if (cmd == "check")
    {
        var cfg = AppSettings.Load();
        using var stt = new SttClient(cfg.SttUrl, cfg.SttApiKey, cfg.SttModel);
        var sttHealth = await stt.HealthAsync();
        var adrs = new AdrStore(cfg.AdrDir, cfg.AdrFullInjectMaxChars, cfg.AdrTopK);
        var crispBin = cfg.ResolveCrispAsrBin();
        using var llm = new LlmClient(cfg.LlmBaseUrl, cfg.LlmApiKey, cfg.LlmModel, cfg.LlmTemperature, cfg.LlmMaxTokens);

        var output = new
        {
            platform = GetPlatformName(),
            os_description = RuntimeInformation.OSDescription,
            dotnet_runtime = RuntimeInformation.FrameworkDescription,
            crispasr_bin = crispBin,
            stt_health = sttHealth,
            llm_base_url = cfg.LlmBaseUrl,
            llm_model = cfg.LlmModel,
            llm_api_key_set = !string.IsNullOrWhiteSpace(cfg.LlmApiKey) &&
                              !string.Equals(cfg.LlmApiKey.Trim(), "your_api_key_here", StringComparison.OrdinalIgnoreCase),
            llm_configured = llm.IsConfigured(),
            adr_dir = adrs.AdrDir,
            adr_count = adrs.Docs.Count,
        };
        Console.WriteLine(JsonSerializer.Serialize(output, cliJsonOptions));
        return;
    }
}

// Parse optional `serve [--host H] [--port P] [--exit-when-idle SEC]` flags while preserving standard ASP.NET Core args.
string? cliHost = null;
int? cliPort = null;
int idleShutdownSec = 0;
var forwardedArgs = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (i == 0 && string.Equals(args[i], "serve", StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }
    if (string.Equals(args[i], "--host", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
    {
        cliHost = args[++i];
        continue;
    }
    if (string.Equals(args[i], "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
    {
        if (int.TryParse(args[++i], out var parsedPort) && parsedPort > 0)
        {
            cliPort = parsedPort;
        }
        continue;
    }
    if (string.Equals(args[i], "--exit-when-idle", StringComparison.OrdinalIgnoreCase))
    {
        if (i + 1 < args.Length && int.TryParse(args[i + 1], out var parsedSec) && parsedSec > 0)
        {
            idleShutdownSec = parsedSec;
            i++;
        }
        else
        {
            idleShutdownSec = 5;
        }
        continue;
    }
    forwardedArgs.Add(args[i]);
}

var webRootPath = ResolveWebRootPath();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = forwardedArgs.ToArray(),
    WebRootPath = webRootPath,
});

var initialSettings = AppSettings.Load();
var bindHost = !string.IsNullOrWhiteSpace(cliHost) ? cliHost : initialSettings.AppHost;
var bindPort = cliPort ?? initialSettings.AppPort;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) &&
    !forwardedArgs.Any(a => a.StartsWith("--urls", StringComparison.OrdinalIgnoreCase)))
{
    builder.WebHost.UseUrls($"http://{bindHost}:{bindPort}");
}

builder.Services.Configure<HostOptions>(opts =>
{
    opts.ShutdownTimeout = TimeSpan.FromSeconds(1.5);
});

builder.Services.ConfigureHttpJsonOptions(opts =>
{
    opts.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

builder.Services.AddSingleton(_ => AppSettings.Load());
builder.Services.AddSingleton<ISttClient>(sp =>
{
    var cfg = sp.GetRequiredService<AppSettings>();
    return new SttClient(cfg.SttUrl, cfg.SttApiKey, cfg.SttModel);
});
builder.Services.AddSingleton<ILlmClient>(sp =>
{
    var cfg = sp.GetRequiredService<AppSettings>();
    return new LlmClient(cfg.LlmBaseUrl, cfg.LlmApiKey, cfg.LlmModel, cfg.LlmTemperature, cfg.LlmMaxTokens);
});
builder.Services.AddSingleton<IAudioSourceDiscovery, ProcessDiscovery>();
builder.Services.AddSingleton<IAudioCaptureManager, AudioCaptureManager>();
builder.Services.AddSingleton<MeetingEngine>();
builder.Services.AddHostedService<MeetingEngineHostedService>();
if (idleShutdownSec > 0)
{
    builder.Services.AddHostedService(sp => new IdleShutdownHostedService(
        sp.GetRequiredService<MeetingEngine>(),
        sp.GetRequiredService<IHostApplicationLifetime>(),
        sp.GetRequiredService<ILogger<IdleShutdownHostedService>>(),
        TimeSpan.FromSeconds(idleShutdownSec)));
}

var app = builder.Build();

// Ensure WebSockets exit immediately when Ctrl+C / SIGTERM arrives.
var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
var rootEngine = app.Services.GetRequiredService<MeetingEngine>();
lifetime.ApplicationStopping.Register(() => rootEngine.BroadcastShutdown());

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(20),
});

if (Directory.Exists(webRootPath))
{
    var fileProvider = new PhysicalFileProvider(webRootPath);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider,
        RequestPath = "/static",
    });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider,
    });
}

// === UI Root ===
app.MapGet("/", () =>
{
    var indexPath = Path.Combine(webRootPath, "index.html");
    return File.Exists(indexPath)
        ? Results.File(indexPath, "text/html; charset=utf-8")
        : Results.NotFound("index.html not found");
});

// === Status & Discovery ===
app.MapGet("/api/status", async (MeetingEngine eng, CancellationToken ct) =>
{
    var sttHealth = await eng.Stt.HealthAsync(ct);
    var active = eng.GetActiveMeeting();
    var segments = active is not null ? eng.Store.ListSegments(active.Id) : [];
    var insights = active is not null ? eng.Store.ListInsights(active.Id) : [];

    var totalChars = eng.Adrs.TotalChars;
    var response = new
    {
        platform = GetPlatformName(),
        runtime = RuntimeInformation.FrameworkDescription,
        role = eng.CurrentRole.ToApiString(),
        language = eng.CurrentLanguage,
        capture = eng.CaptureInfo,
        stt = sttHealth,
        stt_config = eng.GetSttConfigDto(),
        llm = new LlmStatusDto(
            BaseUrl: eng.Llm.BaseUrl,
            Model: eng.Llm.Model,
            DeepModel: eng.Settings.LlmDeepModel,
            Configured: eng.Llm.IsConfigured()),
        adrs = new
        {
            dir = eng.Adrs.AdrDir,
            count = eng.Adrs.Docs.Count,
            total_chars = totalChars,
            mode = totalChars <= eng.Adrs.FullInjectMaxChars ? "full" : "index+bm25",
            items = eng.Adrs.MetadataList(),
        },
        defaults = new
        {
            teams_process_name = eng.Settings.TeamsProcessName,
            audio_remote_mode = eng.Settings.AudioRemoteMode,
            audio_mic_device = eng.Settings.AudioMicDevice,
            audio_remote_device = eng.Settings.AudioRemoteDevice,
        },
        active_meeting = active,
        recording_meeting_id = eng.RecordingMeetingId,
        recording_meeting = eng.GetRecordingMeeting(),
        background_jobs = eng.BackgroundMinutesJobs,
        segments,
        insights,
    };

    return Results.Json(response, MeetingEngine.ApiJsonOptions);
});

app.MapGet("/api/audio/sources", (MeetingEngine eng) =>
{
    var procs = eng.AudioDiscovery.ListTeamsProcesses(eng.Settings.TeamsProcessName);
    var devs = eng.AudioDiscovery.ListAudioDevices();
    return Results.Json(new
    {
        platform = GetPlatformName(),
        processes = procs,
        devices = devs,
    }, MeetingEngine.ApiJsonOptions);
});

app.MapGet("/api/adrs/{adrId}", (string adrId, MeetingEngine eng) =>
{
    var doc = eng.Adrs.GetById(adrId);
    if (doc is null)
    {
        return Results.Json(new { detail = "ADR no encontrado" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new
    {
        adr_id = doc.AdrId,
        title = doc.Title,
        status = doc.Status,
        category = doc.Category,
        rel_path = doc.RelPath,
        content = doc.Content,
    }, MeetingEngine.ApiJsonOptions);
});

// === Meetings CRUD ===
app.MapGet("/api/meetings", (MeetingEngine eng) =>
{
    var meetings = eng.Store.ListMeetings(limit: 40);
    return Results.Json(new
    {
        meetings,
        recording_meeting_id = eng.RecordingMeetingId,
        background_jobs = eng.BackgroundMinutesJobs,
    }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings", async (HttpContext ctx, MeetingEngine eng, CancellationToken ct) =>
{
    var req = await ReadOptionalJsonAsync<CreateMeetingRequest>(ctx.Request, ct) ?? new CreateMeetingRequest();
    RoleName? parsedRole = null;
    if (!string.IsNullOrWhiteSpace(req.Role) && EnumApiExtensions.TryParseRole(req.Role, out var r))
    {
        parsedRole = r;
    }

    var meeting = eng.CreateDraftMeeting(
        title: req.Title ?? "",
        role: parsedRole,
        language: req.Language,
        adrDir: req.AdrDir);
    return Results.Json(new { meeting }, MeetingEngine.ApiJsonOptions);
});

app.MapPatch("/api/meetings/{id}", (string id, PatchMeetingRequest req, MeetingEngine eng) =>
{
    if (req.Title is null && req.UserNotes is null && req.FinalMinutes is null)
    {
        return Results.Json(new { detail = "No hay campos para actualizar" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    if (req.Title is not null && string.IsNullOrWhiteSpace(req.Title))
    {
        return Results.Json(new { detail = "Título vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var updated = eng.UpdateMeetingDetails(
        id,
        title: req.Title,
        userNotes: req.UserNotes,
        finalMinutes: req.FinalMinutes);
    if (updated is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new { meeting = updated }, MeetingEngine.ApiJsonOptions);
});

app.MapPatch("/api/segments/{id:long}", (long id, PatchSegmentRequest req, MeetingEngine eng) =>
{
    if (!req.IsImportant.HasValue && req.Speaker is null && req.Text is null)
    {
        return Results.Json(new { detail = "No hay campos para actualizar" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    if (req.Speaker is not null && string.IsNullOrWhiteSpace(req.Speaker))
    {
        return Results.Json(new { detail = "Hablante vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    if (req.Text is not null && string.IsNullOrWhiteSpace(req.Text))
    {
        return Results.Json(new { detail = "Texto vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var updated = eng.UpdateSegment(id, isImportant: req.IsImportant, speaker: req.Speaker, text: req.Text);
    if (updated is null)
    {
        return Results.Json(new { detail = "Segmento no encontrado" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new { segment = updated }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/{id}/rename-speaker", (string id, RenameSpeakerRequest req, MeetingEngine eng) =>
{
    if (string.IsNullOrWhiteSpace(req.OldSpeaker) || string.IsNullOrWhiteSpace(req.NewSpeaker))
    {
        return Results.Json(new { detail = "Debes indicar old_speaker y new_speaker" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var res = eng.RenameSpeaker(id, req.OldSpeaker, req.NewSpeaker);
    if (res is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new
    {
        updated_count = res.Value.UpdatedCount,
        segments = res.Value.Segments,
    }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/{id}/identify-speakers", async (string id, MeetingEngine eng, CancellationToken ct) =>
{
    var res = await eng.IdentifySpeakersAsync(id, ct);
    if (res is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(res, MeetingEngine.ApiJsonOptions);
});

app.MapGet("/api/meetings/{id}/transcript", (string id, MeetingEngine eng) =>
{
    var res = eng.BuildTranscriptPayload(id);
    if (res is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(res, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/{id}/heatmap", async (string id, MeetingEngine eng, CancellationToken ct) =>
{
    var heatmap = await eng.GenerateHeatmapAsync(id, ct);
    if (heatmap is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new
    {
        meeting_id = id,
        heatmap,
    }, MeetingEngine.ApiJsonOptions);
});

app.MapDelete("/api/meetings/{id}", (string id, MeetingEngine eng) =>
{
    if (string.Equals(id, eng.RecordingMeetingId, StringComparison.Ordinal))
    {
        return Results.Json(new { detail = "Detén la escucha antes de borrar la sesión activa." }, MeetingEngine.ApiJsonOptions, statusCode: 409);
    }

    if (!eng.DeleteMeeting(id))
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    return Results.Json(new { deleted = true, meeting_id = id }, MeetingEngine.ApiJsonOptions);
});

app.MapGet("/api/meetings/{id}", (string id, MeetingEngine eng) =>
{
    var m = eng.Store.GetMeeting(id);
    if (m is null)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }

    // Never hijack a live recording when inspecting another meeting in parallel.
    if (string.IsNullOrWhiteSpace(eng.RecordingMeetingId))
    {
        eng.ActiveMeetingId = m.Id;
    }

    return Results.Json(new
    {
        meeting = m,
        recording_meeting_id = eng.RecordingMeetingId,
        background_jobs = eng.BackgroundMinutesJobs,
        segments = eng.Store.ListSegments(m.Id),
        insights = eng.Store.ListInsights(m.Id),
    }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/start", async (HttpContext ctx, MeetingEngine eng, CancellationToken ct) =>
{
    var req = await ReadOptionalJsonAsync<StartMeetingRequest>(ctx.Request, ct) ?? new StartMeetingRequest();

    RoleName? parsedRole = null;
    if (!string.IsNullOrWhiteSpace(req.Role))
    {
        if (!EnumApiExtensions.TryParseRole(req.Role, out var r))
        {
            return Results.Json(new { detail = $"Rol inválido: {req.Role}" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
        }
        parsedRole = r;
    }

    var payload = await eng.StartMeetingAsync(
        title: req.Title ?? "",
        role: parsedRole,
        language: req.Language,
        adrDir: req.AdrDir,
        remoteMode: req.RemoteMode,
        processName: req.ProcessName,
        targetPid: req.TargetPid,
        remoteDevice: req.RemoteDevice,
        micDevice: req.MicDevice,
        enableMic: req.EnableMic ?? true,
        resumeMeetingId: req.MeetingId,
        generateMinutesForPrevious: req.GenerateMinutesForPrevious ?? false,
        cancellationToken: ct);

    return Results.Json(payload, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/next", async (HttpContext ctx, MeetingEngine eng, CancellationToken ct) =>
{
    var req = await ReadOptionalJsonAsync<NextMeetingRequest>(ctx.Request, ct) ?? new NextMeetingRequest();

    RoleName? parsedRole = null;
    if (!string.IsNullOrWhiteSpace(req.Role))
    {
        if (!EnumApiExtensions.TryParseRole(req.Role, out var r))
        {
            return Results.Json(new { detail = $"Rol inválido: {req.Role}" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
        }
        parsedRole = r;
    }

    var payload = await eng.NextMeetingAsync(
        title: req.Title ?? "",
        role: parsedRole,
        language: req.Language,
        targetMeetingId: req.TargetMeetingId,
        generateMinutesForPrevious: req.GenerateMinutesForPrevious ?? true,
        remoteMode: req.RemoteMode,
        processName: req.ProcessName,
        targetPid: req.TargetPid,
        remoteDevice: req.RemoteDevice,
        micDevice: req.MicDevice,
        enableMic: req.EnableMic ?? true,
        cancellationToken: ct);

    return Results.Json(payload, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/meetings/stop", async (HttpContext ctx, MeetingEngine eng, CancellationToken ct) =>
{
    var req = await ReadOptionalJsonAsync<StopMeetingRequest>(ctx.Request, ct) ?? new StopMeetingRequest();
    var payload = await eng.StopCaptureAsync(markCompleted: req.MarkCompleted, cancellationToken: ct);
    return Results.Json(payload, MeetingEngine.ApiJsonOptions);
});

// === Role, Language, ADRs, LLM Settings ===
app.MapPost("/api/role", (RoleUpdateRequest req, MeetingEngine eng) =>
{
    if (!EnumApiExtensions.TryParseRole(req.Role, out var parsed))
    {
        return Results.Json(new { detail = $"Rol inválido: {req.Role}" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    return Results.Json(eng.SetRole(parsed), MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/language", (LanguageUpdateRequest req, MeetingEngine eng) =>
    Results.Json(eng.SetLanguage(req.Language ?? "auto"), MeetingEngine.ApiJsonOptions));

app.MapPost("/api/adrs/reload", async (HttpContext ctx, MeetingEngine eng, CancellationToken ct) =>
{
    var req = await ReadOptionalJsonAsync<AdrReloadRequest>(ctx.Request, ct);
    return Results.Json(eng.ReloadAdrs(req?.AdrDir), MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/settings/llm", (LlmSettingsRequest req, MeetingEngine eng) =>
    Results.Json(eng.UpdateLlmSettings(req.BaseUrl, req.ApiKey, req.Model, req.DeepModel), MeetingEngine.ApiJsonOptions));

app.MapPost("/api/settings/stt", async (SttSettingsRequest req, MeetingEngine eng, CancellationToken ct) =>
{
    var (config, health) = await eng.UpdateSttSettingsAsync(
        mode: req.Mode,
        baseUrl: req.BaseUrl,
        apiKey: req.ApiKey,
        model: req.Model,
        modelPath: req.ModelPath,
        cancellationToken: ct);
    return Results.Json(new { stt_config = config, stt = health }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/stt/install-default", async (HttpContext ctx, MeetingEngine eng) =>
{
    var req = await ReadOptionalJsonAsync<InstallDefaultSttRequest>(ctx.Request, ctx.RequestAborted)
        ?? new InstallDefaultSttRequest();

    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "text/event-stream; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";

    async Task SendEventAsync(object payload)
    {
        var json = JsonSerializer.Serialize(payload, MeetingEngine.ApiJsonOptions);
        await ctx.Response.WriteAsync($"data: {json}\n\n", CancellationToken.None);
        await ctx.Response.Body.FlushAsync(CancellationToken.None);
    }

    var (ok, relModelPath, modelFile, error) = await eng.Installer.InstallDefaultAsync(
        eng.Settings,
        string.IsNullOrWhiteSpace(req.ModelId) ? req.Quant : req.ModelId,
        evt => SendEventAsync(evt),
        ctx.RequestAborted);

    if (!ok)
    {
        return;
    }

    var (config, health) = await eng.UpdateSttSettingsAsync(
        mode: "local",
        baseUrl: "http://127.0.0.1:8081",
        model: modelFile,
        modelPath: relModelPath,
        persist: true,
        cancellationToken: ctx.RequestAborted);

    await SendEventAsync(new
    {
        stage = "done",
        message = health.Ok
            ? $"Modelo local listo ({modelFile})."
            : $"Descargado ({modelFile}). Inicia escucha o comprueba CrispASR.",
        percent = 100,
        done = true,
        stt = health,
        stt_config = config,
    });
});

// === Transcript Manual & Audio Ingest ===
app.MapPost("/api/transcript/manual", (ManualSegmentRequest req, MeetingEngine eng) =>
{
    if (string.IsNullOrWhiteSpace(req.Text))
    {
        return Results.Json(new { detail = "Texto vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var seg = eng.AddManualSegment(
        req.Text,
        speaker: string.IsNullOrWhiteSpace(req.Speaker) ? "Otros" : req.Speaker,
        meetingId: req.MeetingId);
    return Results.Json(new { segment = seg }, MeetingEngine.ApiJsonOptions);
});

app.MapPost("/api/audio/ingest", async (HttpRequest request, MeetingEngine eng, CancellationToken ct) =>
{
    if (!request.HasFormContentType)
    {
        return Results.Json(new { detail = "Se esperaba multipart/form-data" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null || file.Length == 0)
    {
        return Results.Json(new { detail = "Archivo de audio vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var speaker = form.TryGetValue("speaker", out var spVal) && !string.IsNullOrWhiteSpace(spVal)
        ? spVal.ToString()
        : "Otros";
    var channel = form.TryGetValue("channel", out var chVal) && !string.IsNullOrWhiteSpace(chVal)
        ? chVal.ToString()
        : "remote";
    var meetingId = form.TryGetValue("meeting_id", out var midVal) && !string.IsNullOrWhiteSpace(midVal)
        ? midVal.ToString()
        : null;

    await using var ms = new MemoryStream((int)Math.Min(file.Length, int.MaxValue));
    await file.CopyToAsync(ms, ct);
    var wavBytes = ms.ToArray();
    if (wavBytes.Length == 0)
    {
        return Results.Json(new { detail = "Archivo de audio vacío" }, MeetingEngine.ApiJsonOptions, statusCode: 400);
    }

    var seg = await eng.IngestWavBytesAsync(wavBytes, speaker: speaker, channel: channel, meetingId: meetingId, cancellationToken: ct);
    return Results.Json(new { segment = seg }, MeetingEngine.ApiJsonOptions);
}).DisableAntiforgery();

// === Copilot Action (SSE Streaming) ===
app.MapPost("/api/copilot/action", async (HttpContext ctx, CopilotActionRequest req, MeetingEngine eng) =>
{
    if (!EnumApiExtensions.TryParseAction(req.Action, out var parsedAction))
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { detail = $"Acción inválida: {req.Action}" }, MeetingEngine.ApiJsonOptions, ctx.RequestAborted);
        return;
    }

    ctx.Response.StatusCode = 200;
    ctx.Response.ContentType = "text/event-stream; charset=utf-8";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";

    try
    {
        await foreach (var token in eng.StreamActionAsync(
            parsedAction,
            userNote: req.UserNote ?? "",
            meetingId: req.MeetingId,
            cancellationToken: ctx.RequestAborted))
        {
            var payload = JsonSerializer.Serialize(new { token }, MeetingEngine.ApiJsonOptions);
            await ctx.Response.WriteAsync($"data: {payload}\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        }

        await ctx.Response.WriteAsync("data: {\"done\":true}\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
    }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
    {
        // Client disconnected cleanly.
    }
    catch (Exception ex)
    {
        var err = JsonSerializer.Serialize(new { error = ex.Message }, MeetingEngine.ApiJsonOptions);
        await ctx.Response.WriteAsync($"data: {err}\n\n", CancellationToken.None);
        await ctx.Response.Body.FlushAsync(CancellationToken.None);
    }
});

// === Markdown Export ===
app.MapGet("/api/meetings/{id}/export", (string id, HttpContext ctx, MeetingEngine eng) =>
{
    try
    {
        var (outPath, md) = eng.ExportMeeting(id);
        var fileName = Path.GetFileName(outPath);
        ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{fileName}\"";
        ctx.Response.Headers["X-Export-Path"] = outPath;
        return Results.Text(md, "text/markdown; charset=utf-8", Encoding.UTF8);
    }
    catch (KeyNotFoundException)
    {
        return Results.Json(new { detail = "Reunión no encontrada" }, MeetingEngine.ApiJsonOptions, statusCode: 404);
    }
});

// === WebSocket Live Stream ===
app.MapGet("/ws", async (HttpContext ctx, MeetingEngine eng, IHostApplicationLifetime appLifetime) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = 400;
        return;
    }

    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(128)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
    });

    var subId = eng.Subscribe(json => channel.Writer.TryWrite(json));
    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
        ctx.RequestAborted,
        appLifetime.ApplicationStopping);
    var ct = linkedCts.Token;

    async Task SendLoopAsync()
    {
        try
        {
            await foreach (var json in channel.Reader.ReadAllAsync(ct))
            {
                if (json.Contains("\"type\":\"shutdown\"", StringComparison.Ordinal))
                {
                    if (ws.State == WebSocketState.Open)
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                        try
                        {
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "shutdown", closeCts.Token);
                        }
                        catch
                        {
                            // Best-effort close.
                        }
                    }
                    return;
                }

                if (ws.State != WebSocketState.Open)
                {
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(json);
                await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or client disconnect.
        }
        catch (WebSocketException)
        {
            // Client closed abruptly.
        }
    }

    async Task ReceiveLoopAsync()
    {
        var buffer = new byte[4096];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (ws.State == WebSocketState.CloseReceived)
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                        try
                        {
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closing", closeCts.Token);
                        }
                        catch
                        {
                            // Best-effort close.
                        }
                    }
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or client disconnect.
        }
        catch (WebSocketException)
        {
            // Client closed abruptly.
        }
    }

    try
    {
        var sendTask = SendLoopAsync();
        var recvTask = ReceiveLoopAsync();
        await Task.WhenAny(sendTask, recvTask);
        await linkedCts.CancelAsync();
        await Task.WhenAll(sendTask, recvTask);
    }
    finally
    {
        eng.Unsubscribe(subId);
        channel.Writer.TryComplete();
    }
});

await app.RunAsync();

static string GetPlatformName()
{
    if (OperatingSystem.IsWindows()) return "Windows";
    if (OperatingSystem.IsLinux()) return "Linux";
    if (OperatingSystem.IsMacOS()) return "macOS";
    return RuntimeInformation.OSDescription;
}

static string ResolveWebRootPath()
{
    string[] directCandidates =
    [
        Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
        Path.Combine(Directory.GetCurrentDirectory(), "src", "Coteams", "wwwroot"),
    ];

    foreach (var candidate in directCandidates)
    {
        if (File.Exists(Path.Combine(candidate, "index.html")))
        {
            return Path.GetFullPath(candidate);
        }
    }

    // Walk up from BaseDirectory (supports running from test output dirs under WebApplicationFactory<Program>).
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (var depth = 0; depth < 7 && dir is not null; depth++)
    {
        var direct = Path.Combine(dir.FullName, "wwwroot");
        if (File.Exists(Path.Combine(direct, "index.html")))
        {
            return direct;
        }
        var nested = Path.Combine(dir.FullName, "src", "Coteams", "wwwroot");
        if (File.Exists(Path.Combine(nested, "index.html")))
        {
            return nested;
        }
        dir = dir.Parent;
    }

    return Path.Combine(AppContext.BaseDirectory, "wwwroot");
}

static async Task<T?> ReadOptionalJsonAsync<T>(HttpRequest request, CancellationToken ct) where T : class
{
    if (request.ContentLength == 0)
    {
        return null;
    }

    try
    {
        return await JsonSerializer.DeserializeAsync<T>(request.Body, MeetingEngine.ApiJsonOptions, ct);
    }
    catch (JsonException)
    {
        return null;
    }
}

sealed class MeetingEngineHostedService(MeetingEngine engine) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => engine.StartupAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => engine.ShutdownAsync(cancellationToken);
}

sealed class IdleShutdownHostedService(
    MeetingEngine engine,
    IHostApplicationLifetime lifetime,
    ILogger<IdleShutdownHostedService> logger,
    TimeSpan idleGrace) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var startedAt = DateTime.UtcNow;
        var seenAnyClient = false;
        DateTime? idleSince = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(500, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (engine.ConnectedClientCount > 0)
            {
                seenAnyClient = true;
                idleSince = null;
                continue;
            }

            if (!seenAnyClient)
            {
                // If no browser window connects within 60s after launch, exit cleanly to avoid orphan background daemons.
                if ((DateTime.UtcNow - startedAt).TotalSeconds >= 60)
                {
                    logger.LogInformation("No Coteams UI window connected within 60s; shutting down to free resources.");
                    lifetime.StopApplication();
                    return;
                }
                continue;
            }

            // Wait for any background final-minutes or model download job to finish saving before shutting down.
            if (engine.HasPendingBackgroundWork)
            {
                idleSince = null;
                continue;
            }

            idleSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - idleSince.Value >= idleGrace)
            {
                logger.LogInformation("All Coteams windows closed ({IdleSec:F0}s idle); shutting down to release RAM.", idleGrace.TotalSeconds);
                lifetime.StopApplication();
                return;
            }
        }
    }
}

sealed record CreateMeetingRequest(
    [property: JsonPropertyName("title")] string? Title = "",
    [property: JsonPropertyName("role")] string? Role = null,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("adr_dir")] string? AdrDir = null);

sealed record PatchMeetingRequest(
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("user_notes")] string? UserNotes = null,
    [property: JsonPropertyName("final_minutes")] string? FinalMinutes = null);

sealed record PatchSegmentRequest(
    [property: JsonPropertyName("is_important")] bool? IsImportant = null,
    [property: JsonPropertyName("speaker")] string? Speaker = null,
    [property: JsonPropertyName("text")] string? Text = null);

sealed record RenameSpeakerRequest(
    [property: JsonPropertyName("old_speaker")] string? OldSpeaker = null,
    [property: JsonPropertyName("new_speaker")] string? NewSpeaker = null);

sealed record StartMeetingRequest(
    [property: JsonPropertyName("title")] string? Title = "",
    [property: JsonPropertyName("role")] string? Role = null,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("adr_dir")] string? AdrDir = null,
    [property: JsonPropertyName("remote_mode")] string? RemoteMode = null,
    [property: JsonPropertyName("process_name")] string? ProcessName = null,
    [property: JsonPropertyName("target_pid")] int? TargetPid = null,
    [property: JsonPropertyName("remote_device")] string? RemoteDevice = null,
    [property: JsonPropertyName("mic_device")] string? MicDevice = null,
    [property: JsonPropertyName("enable_mic")] bool? EnableMic = true,
    [property: JsonPropertyName("meeting_id")] string? MeetingId = null,
    [property: JsonPropertyName("generate_minutes_previous")] bool? GenerateMinutesForPrevious = false);

sealed record NextMeetingRequest(
    [property: JsonPropertyName("title")] string? Title = "",
    [property: JsonPropertyName("role")] string? Role = null,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("target_meeting_id")] string? TargetMeetingId = null,
    [property: JsonPropertyName("generate_minutes_previous")] bool? GenerateMinutesForPrevious = true,
    [property: JsonPropertyName("remote_mode")] string? RemoteMode = null,
    [property: JsonPropertyName("process_name")] string? ProcessName = null,
    [property: JsonPropertyName("target_pid")] int? TargetPid = null,
    [property: JsonPropertyName("remote_device")] string? RemoteDevice = null,
    [property: JsonPropertyName("mic_device")] string? MicDevice = null,
    [property: JsonPropertyName("enable_mic")] bool? EnableMic = true);

sealed record StopMeetingRequest(
    [property: JsonPropertyName("mark_completed")] bool MarkCompleted = false);

sealed record RoleUpdateRequest(
    [property: JsonPropertyName("role")] string? Role);

sealed record LanguageUpdateRequest(
    [property: JsonPropertyName("language")] string? Language);

sealed record AdrReloadRequest(
    [property: JsonPropertyName("adr_dir")] string? AdrDir);

sealed record ManualSegmentRequest(
    [property: JsonPropertyName("speaker")] string? Speaker = "Otros",
    [property: JsonPropertyName("text")] string? Text = "",
    [property: JsonPropertyName("meeting_id")] string? MeetingId = null);

sealed record CopilotActionRequest(
    [property: JsonPropertyName("action")] string? Action,
    [property: JsonPropertyName("user_note")] string? UserNote = "",
    [property: JsonPropertyName("meeting_id")] string? MeetingId = null);

sealed record LlmSettingsRequest(
    [property: JsonPropertyName("base_url")] string? BaseUrl = null,
    [property: JsonPropertyName("api_key")] string? ApiKey = null,
    [property: JsonPropertyName("model")] string? Model = null,
    [property: JsonPropertyName("deep_model")] string? DeepModel = null);

sealed record SttSettingsRequest(
    [property: JsonPropertyName("mode")] string? Mode = null,
    [property: JsonPropertyName("base_url")] string? BaseUrl = null,
    [property: JsonPropertyName("api_key")] string? ApiKey = null,
    [property: JsonPropertyName("model")] string? Model = null,
    [property: JsonPropertyName("model_path")] string? ModelPath = null);

sealed record InstallDefaultSttRequest(
    [property: JsonPropertyName("model_id")] string? ModelId = null,
    [property: JsonPropertyName("quant")] string? Quant = "q5_k");

public partial class Program { }
