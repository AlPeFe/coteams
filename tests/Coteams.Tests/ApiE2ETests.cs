using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Coteams.Audio;
using Coteams.Configuration;
using Coteams.Contracts;

namespace Coteams.Tests;

public sealed class ApiE2ETests : IDisposable
{
    private readonly string _tempDir;
    private readonly FakeSttClient _fakeStt;
    private readonly FakeLlmClient _fakeLlm;
    private readonly TestWebAppFactory _factory;

    public ApiE2ETests()
    {
        Environment.SetEnvironmentVariable("COTEAMS_SKIP_ENV_SAVE", "1");
        _tempDir = Path.Combine(Path.GetTempPath(), $"tc-api-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _fakeStt = new FakeSttClient();
        _fakeLlm = new FakeLlmClient();
        _factory = new TestWebAppFactory(_tempDir, _fakeStt, _fakeLlm);
    }

    private sealed class FakeSttClient : ISttClient
    {
        public string BaseUrl { get; set; } = "http://127.0.0.1:8081";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "cohere-transcribe-2-nano-q8_0.gguf";
        public string NextText { get; set; } = "Propongo migrar la API principal a un microservicio Python separado.";
        public int TranscribeCalls { get; private set; }

        public Task<SttHealthResult> HealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SttHealthResult(Ok: true, Url: BaseUrl, Backend: BaseUrl.Contains("127.0.0.1") ? "mock-cpu" : $"api ({Model})"));

        public Task<TranscriptionResult> TranscribeAsync(
            byte[] wavBytes,
            string language = "auto",
            string responseFormat = "verbose_json",
            CancellationToken cancellationToken = default)
        {
            TranscribeCalls++;
            return Task.FromResult(new TranscriptionResult(
                Text: NextText,
                Language: language == "auto" ? "es" : language,
                DurationSec: 4.2));
        }

        public void Dispose() { }
    }

    private sealed class FakeLlmClient : ILlmClient
    {
        public string BaseUrl { get; set; } = "http://127.0.0.1:11434/v1";
        public string ApiKey { get; set; } = "test-key";
        public string Model { get; set; } = "mock-llm";
        public double Temperature { get; set; } = 0.2;
        public int MaxTokens { get; set; } = 512;

        public List<IReadOnlyList<ChatMessage>> CapturedCalls { get; } = [];
        public string[] NextTokens { get; set; } = ["Según ", "ADR-0004 ", "mantenemos .NET C#."];
        public bool Configured { get; set; } = true;

        public bool IsConfigured() => Configured;

        public Task<string> CompleteAsync(
            IReadOnlyList<ChatMessage> messages,
            string? model = null,
            double? temperature = null,
            int? maxTokens = null,
            CancellationToken cancellationToken = default)
        {
            CapturedCalls.Add(messages.ToList());
            return Task.FromResult(string.Concat(NextTokens));
        }

        public async IAsyncEnumerable<string> StreamCompleteAsync(
            IReadOnlyList<ChatMessage> messages,
            string? model = null,
            double? temperature = null,
            int? maxTokens = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            CapturedCalls.Add(messages.ToList());
            foreach (var tok in NextTokens)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return tok;
            }
        }

        public void Dispose() { }
    }

    private sealed class TestWebAppFactory(string tempDir, FakeSttClient stt, FakeLlmClient llm)
        : WebApplicationFactory<Program>
    {
        public string ExportsDir { get; } = Path.Combine(tempDir, "exports");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var adrDir = FindRepoAdrDir();
            var settings = new AppSettings
            {
                DataDir = Path.Combine(tempDir, "data"),
                ExportsDir = ExportsDir,
                AdrDir = adrDir,
                CrispAsrAutoStart = false,
                AudioRemoteMode = "mock",
                RollingSummaryIntervalSec = 0,
                LlmBaseUrl = llm.BaseUrl,
                LlmApiKey = llm.ApiKey,
                LlmModel = llm.Model,
            };

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<AppSettings>();
                services.RemoveAll<ISttClient>();
                services.RemoveAll<ILlmClient>();

                services.AddSingleton(settings);
                services.AddSingleton<ISttClient>(stt);
                services.AddSingleton<ILlmClient>(llm);
            });
        }

        private static string FindRepoAdrDir()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "docs", "adr");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
            return "./docs/adr";
        }
    }

    [Fact]
    public async Task RootAndStatusEndpoints_ReturnUiAndHealthyJson()
    {
        using var client = _factory.CreateClient();

        var rootResp = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, rootResp.StatusCode);
        Assert.Equal("text/html", rootResp.Content.Headers.ContentType?.MediaType);
        var html = await rootResp.Content.ReadAsStringAsync();
        Assert.Contains("Coteams", html);

        var statusResp = await client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using var doc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        Assert.True(root.GetProperty("stt").GetProperty("ok").GetBoolean());
        Assert.Equal("local", root.GetProperty("stt_config").GetProperty("mode").GetString());
        var catalog = root.GetProperty("stt_config").GetProperty("local").GetProperty("catalog");
        Assert.True(catalog.GetArrayLength() >= 5);
        Assert.Equal("cohere-q5_k", catalog[0].GetProperty("id").GetString());
        Assert.True(catalog[0].GetProperty("is_default").GetBoolean());
        Assert.Contains(catalog.EnumerateArray(), m => m.GetProperty("id").GetString() == "parakeet-v3-q8_0");
        Assert.True(root.GetProperty("llm").GetProperty("configured").GetBoolean());
        Assert.True(root.GetProperty("adrs").GetProperty("count").GetInt32() >= 4);
        Assert.Equal("participant", root.GetProperty("role").GetString());

        // Verify in-app STT and LLM provider updates work live.
        var sttUpdateResp = await client.PostAsJsonAsync("/api/settings/stt", new
        {
            mode = "external",
            base_url = "https://api.mistral.ai/v1",
            api_key = "test-stt-key",
            model = "voxtral-mini-latest",
        });
        Assert.Equal(HttpStatusCode.OK, sttUpdateResp.StatusCode);
        using (var sttDoc = JsonDocument.Parse(await sttUpdateResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("external", sttDoc.RootElement.GetProperty("stt_config").GetProperty("mode").GetString());
            Assert.Equal("voxtral-mini-latest", sttDoc.RootElement.GetProperty("stt_config").GetProperty("model").GetString());
            Assert.True(sttDoc.RootElement.GetProperty("stt_config").GetProperty("api_key_set").GetBoolean());
        }

        var llmUpdateResp = await client.PostAsJsonAsync("/api/settings/llm", new
        {
            base_url = "https://opencode.ai/zen/v1",
            api_key = "test-opencode-key",
            model = "grok-code",
            deep_model = "deepseek-reasoner",
        });
        Assert.Equal(HttpStatusCode.OK, llmUpdateResp.StatusCode);
        using (var llmDoc = JsonDocument.Parse(await llmUpdateResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("https://opencode.ai/zen/v1", llmDoc.RootElement.GetProperty("base_url").GetString());
            Assert.Equal("grok-code", llmDoc.RootElement.GetProperty("model").GetString());
            Assert.Equal("deepseek-reasoner", llmDoc.RootElement.GetProperty("deep_model").GetString());
        }

        var adrResp = await client.GetAsync("/api/adrs/ADR-0001");
        Assert.Equal(HttpStatusCode.OK, adrResp.StatusCode);
        using var adrDoc = JsonDocument.Parse(await adrResp.Content.ReadAsStringAsync());
        Assert.Equal("ADR-0001", adrDoc.RootElement.GetProperty("adr_id").GetString());
        Assert.Contains("Cohere Transcribe 2 Nano", adrDoc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public async Task FullMeetingLifecycle_AudioIngestWebSocket_DualRoleAdrInjection_AndExport()
    {
        using var client = _factory.CreateClient();

        // 1. Connect live WebSocket /ws before starting meeting & ingesting audio.
        var wsClient = _factory.Server.CreateWebSocketClient();
        using var ws = await wsClient.ConnectAsync(new Uri(_factory.Server.BaseAddress, "/ws"), CancellationToken.None);

        // 2. Start meeting in mock mode with participant role.
        var startResp = await client.PostAsJsonAsync("/api/meetings/start", new
        {
            title = "Revisión Arquitectura E2E",
            role = "participant",
            language = "es",
            remote_mode = "mock",
            enable_mic = false,
        });
        Assert.Equal(HttpStatusCode.OK, startResp.StatusCode);

        string meetingId;
        using (var startDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync()))
        {
            meetingId = startDoc.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
            Assert.Equal("mock-ready", startDoc.RootElement.GetProperty("capture").GetProperty("status").GetString());
            Assert.True(startDoc.RootElement.GetProperty("adr_count").GetInt32() >= 4);
        }

        // Expect meeting_started event on WebSocket (StartMeetingAsync may emit meeting_stopped first while resetting capture).
        var startedEvt = await ReceiveWsEventOfTypeAsync(ws, "meeting_started");
        Assert.Equal(meetingId, startedEvt.GetProperty("meeting").GetProperty("id").GetString());

        // 3. POST /api/audio/ingest multipart WAV -> invokes fake STT, stores segment, broadcasts over /ws.
        var wavBytes = AudioResampler.Pcm16ToWavBytes(new short[3200], sampleRate: 16000, channels: 1);
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(fileContent, "file", "clip.wav");
        form.Add(new StringContent("Otros"), "speaker");
        form.Add(new StringContent("remote"), "channel");

        var ingestResp = await client.PostAsync("/api/audio/ingest", form);
        Assert.Equal(HttpStatusCode.OK, ingestResp.StatusCode);
        Assert.Equal(1, _fakeStt.TranscribeCalls);

        using (var ingestDoc = JsonDocument.Parse(await ingestResp.Content.ReadAsStringAsync()))
        {
            var seg = ingestDoc.RootElement.GetProperty("segment");
            Assert.Equal("Otros", seg.GetProperty("speaker").GetString());
            Assert.Equal(_fakeStt.NextText, seg.GetProperty("text").GetString());
        }

        // Verify live WebSocket received the exact transcript broadcast.
        var transcriptEvt = await ReceiveWsJsonAsync(ws);
        Assert.Equal("transcript", transcriptEvt.GetProperty("type").GetString());
        Assert.Equal(_fakeStt.NextText, transcriptEvt.GetProperty("segment").GetProperty("text").GetString());

        // 4. Participant mode copilot action -> SSE stream + ADR context injected in system prompt.
        var participantSse = await PostSseActionAsync(client, "adr_check", "¿Choca con algún ADR?", meetingId);
        Assert.Contains("ADR-0004", participantSse);
        Assert.Contains("\"done\":true", participantSse);

        Assert.Single(_fakeLlm.CapturedCalls);
        var participantSysPrompt = _fakeLlm.CapturedCalls[0][0].Content;
        Assert.Contains("PARTICIPANT", participantSysPrompt);
        Assert.Contains("ADR-0004", participantSysPrompt);
        Assert.Contains("ADR-0001", participantSysPrompt);

        // Drain the insight event broadcast on WS.
        var insightEvt = await ReceiveWsJsonAsync(ws);
        Assert.Equal("insight", insightEvt.GetProperty("type").GetString());

        // 5. Switch role to transcriber -> verify neutrality (NO ADR context injected).
        var roleResp = await client.PostAsJsonAsync("/api/role", new { role = "transcriber" });
        Assert.Equal(HttpStatusCode.OK, roleResp.StatusCode);
        var roleEvt = await ReceiveWsJsonAsync(ws);
        Assert.Equal("role_changed", roleEvt.GetProperty("type").GetString());
        Assert.Equal("transcriber", roleEvt.GetProperty("role").GetString());

        _fakeLlm.NextTokens = ["- **Temas tratados**: Discusión de arquitectura."];
        var transcriberSse = await PostSseActionAsync(client, "rolling_summary", "", meetingId);
        Assert.Contains("Temas tratados", transcriberSse);
        Assert.Contains("\"done\":true", transcriberSse);

        Assert.Equal(2, _fakeLlm.CapturedCalls.Count);
        var transcriberSysPrompt = _fakeLlm.CapturedCalls[1][0].Content;
        Assert.Contains("TRANSCRIBER", transcriberSysPrompt);
        Assert.DoesNotContain("### ADRs vigentes", transcriberSysPrompt);
        Assert.DoesNotContain("ADR-0004", transcriberSysPrompt);

        // 6. Export Markdown endpoint returns attachment and writes to EXPORTS_DIR.
        var exportResp = await client.GetAsync($"/api/meetings/{meetingId}/export");
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        Assert.Equal("text/markdown", exportResp.Content.Headers.ContentType?.MediaType);
        var md = await exportResp.Content.ReadAsStringAsync();

        Assert.Contains("# Revisión Arquitectura E2E", md);
        Assert.Contains(_fakeStt.NextText, md);
        Assert.Contains("## Resumen rodante", md);
        Assert.Contains("## Intervenciones y análisis ADR durante la reunión", md);

        Assert.True(exportResp.Headers.TryGetValues("X-Export-Path", out var exportPaths));
        var exportedFile = Assert.Single(exportPaths);
        Assert.True(File.Exists(exportedFile), $"Expected exported markdown file at {exportedFile}");

        // Close WebSocket cleanly.
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "test-done", CancellationToken.None);
    }

    [Fact]
    public async Task BackToBackAndParallelSessions_SwitchWithoutHijackingLiveRecording_AndGenerateBackgroundMinutes()
    {
        using var client = _factory.CreateClient();

        // 1. Start Meeting A and add a transcript segment.
        var startA = await client.PostAsJsonAsync("/api/meetings/start", new
        {
            title = "Reunión A",
            role = "participant",
            language = "es",
            remote_mode = "mock",
            enable_mic = false,
        });
        Assert.Equal(HttpStatusCode.OK, startA.StatusCode);
        string meetingAId;
        using (var doc = JsonDocument.Parse(await startA.Content.ReadAsStringAsync()))
        {
            meetingAId = doc.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
        }

        var segA = await client.PostAsJsonAsync("/api/transcript/manual", new
        {
            speaker = "Otros",
            text = "En la reunión A acordamos revisar ADR-0001 el lunes.",
        });
        Assert.Equal(HttpStatusCode.OK, segA.StatusCode);

        // 2. Back-to-back switch to Meeting B with automatic background final minutes for Meeting A.
        _fakeLlm.NextTokens = ["## Acta final A\n- Revisar ADR-0001 el lunes."];
        var nextB = await client.PostAsJsonAsync("/api/meetings/next", new
        {
            title = "Reunión B",
            generate_minutes_previous = true,
        });
        Assert.Equal(HttpStatusCode.OK, nextB.StatusCode);

        string meetingBId;
        using (var doc = JsonDocument.Parse(await nextB.Content.ReadAsStringAsync()))
        {
            meetingBId = doc.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
            Assert.NotEqual(meetingAId, meetingBId);
            Assert.Equal("mock-ready", doc.RootElement.GetProperty("capture").GetProperty("status").GetString());
            Assert.Equal("completed", doc.RootElement.GetProperty("previous_meeting").GetProperty("status").GetString());
        }

        // 3. View Meeting A while Meeting B is recording -> MUST NOT hijack recording_meeting_id!
        string? minutesA = null;
        for (var i = 0; i < 30; i++)
        {
            var viewA = await client.GetAsync($"/api/meetings/{meetingAId}");
            Assert.Equal(HttpStatusCode.OK, viewA.StatusCode);
            using var doc = JsonDocument.Parse(await viewA.Content.ReadAsStringAsync());
            Assert.Equal(meetingBId, doc.RootElement.GetProperty("recording_meeting_id").GetString());
            minutesA = doc.RootElement.GetProperty("meeting").GetProperty("final_minutes").GetString();
            if (!string.IsNullOrWhiteSpace(minutesA))
            {
                break;
            }
            await Task.Delay(50);
        }
        Assert.Contains("Acta final A", minutesA);

        // 4. Ingest live audio while user is inspecting Meeting A -> must land in Meeting B!
        _fakeStt.NextText = "Audio en vivo perteneciente a la reunión B.";
        var wavBytes = AudioResampler.Pcm16ToWavBytes(new short[1600], sampleRate: 16000, channels: 1);
        using (var form = new MultipartFormDataContent())
        {
            var fileContent = new ByteArrayContent(wavBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(fileContent, "file", "clipB.wav");
            var ingestB = await client.PostAsync("/api/audio/ingest", form);
            Assert.Equal(HttpStatusCode.OK, ingestB.StatusCode);
            using var doc = JsonDocument.Parse(await ingestB.Content.ReadAsStringAsync());
            Assert.Equal(meetingBId, doc.RootElement.GetProperty("segment").GetProperty("meeting_id").GetString());
        }

        // 5. Create draft Meeting C in parallel without stopping Meeting B, then move live capture into Meeting C.
        var draftC = await client.PostAsJsonAsync("/api/meetings", new { title = "Reunión C (preparada)" });
        Assert.Equal(HttpStatusCode.OK, draftC.StatusCode);
        string meetingCId;
        using (var doc = JsonDocument.Parse(await draftC.Content.ReadAsStringAsync()))
        {
            meetingCId = doc.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
        }

        var statusMid = await client.GetAsync("/api/status");
        using (var doc = JsonDocument.Parse(await statusMid.Content.ReadAsStringAsync()))
        {
            Assert.Equal(meetingBId, doc.RootElement.GetProperty("recording_meeting_id").GetString());
        }

        var switchC = await client.PostAsJsonAsync("/api/meetings/next", new
        {
            target_meeting_id = meetingCId,
            generate_minutes_previous = false,
        });
        Assert.Equal(HttpStatusCode.OK, switchC.StatusCode);
        using (var doc = JsonDocument.Parse(await switchC.Content.ReadAsStringAsync()))
        {
            Assert.Equal(meetingCId, doc.RootElement.GetProperty("meeting").GetProperty("id").GetString());
            Assert.Equal("Reunión C (preparada)", doc.RootElement.GetProperty("meeting").GetProperty("title").GetString());
        }

        // 6. Deleting an inactive meeting succeeds; deleting the live recording meeting returns 409 Conflict.
        var delLive = await client.DeleteAsync($"/api/meetings/{meetingCId}");
        Assert.Equal(HttpStatusCode.Conflict, delLive.StatusCode);

        var delA = await client.DeleteAsync($"/api/meetings/{meetingAId}");
        Assert.Equal(HttpStatusCode.OK, delA.StatusCode);

        var checkA = await client.GetAsync($"/api/meetings/{meetingAId}");
        Assert.Equal(HttpStatusCode.NotFound, checkA.StatusCode);

        // 7. Calling POST /api/meetings or POST /api/meetings/next repeatedly while empty never creates infinite blank sessions.
        var draft1 = await client.PostAsJsonAsync("/api/meetings", new { title = "Borrador 1" });
        var draft2 = await client.PostAsJsonAsync("/api/meetings", new { title = "Borrador 2" });
        string d1Id, d2Id;
        using (var d1 = JsonDocument.Parse(await draft1.Content.ReadAsStringAsync()))
            d1Id = d1.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
        using (var d2 = JsonDocument.Parse(await draft2.Content.ReadAsStringAsync()))
            d2Id = d2.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
        Assert.Equal(d1Id, d2Id);

        // Live Meeting C has 0 segments -> calling /api/meetings/next reuses Meeting C instead of spawning another blank session.
        var nextOnEmpty = await client.PostAsJsonAsync("/api/meetings/next", new { title = "Reunión C renombrada" });
        Assert.Equal(HttpStatusCode.OK, nextOnEmpty.StatusCode);
        using (var doc = JsonDocument.Parse(await nextOnEmpty.Content.ReadAsStringAsync()))
        {
            Assert.Equal(meetingCId, doc.RootElement.GetProperty("meeting").GetProperty("id").GetString());
        }
    }

    [Fact]
    public async Task V2Endpoints_NotesMinutesSegmentsSpeakersExplainContextTranscriptAndHeatmap_WorkEndToEnd()
    {
        using var client = _factory.CreateClient();
        var wsClient = _factory.Server.CreateWebSocketClient();
        using var ws = await wsClient.ConnectAsync(new Uri(_factory.Server.BaseAddress, "/ws"), CancellationToken.None);

        // 1. Create a draft meeting and add segments.
        var createResp = await client.PostAsJsonAsync("/api/meetings", new
        {
            title = "Comité Arquitectura V2",
            role = "participant",
            language = "es",
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
        string meetingId;
        using (var doc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync()))
        {
            meetingId = doc.RootElement.GetProperty("meeting").GetProperty("id").GetString()!;
        }

        long seg1Id, seg2Id, seg3Id;
        using (var r1 = await client.PostAsJsonAsync("/api/transcript/manual", new
        {
            meeting_id = meetingId,
            speaker = "Otros",
            text = "Hola soy Carlos, propongo revisar ADR-0001 para reducir latencia.",
        }))
        using (var d1 = JsonDocument.Parse(await r1.Content.ReadAsStringAsync()))
            seg1Id = d1.RootElement.GetProperty("segment").GetProperty("id").GetInt64();

        using (var r2 = await client.PostAsJsonAsync("/api/transcript/manual", new
        {
            meeting_id = meetingId,
            speaker = "Otros",
            text = "También veo un riesgo de bloqueo si migramos el servicio sin pruebas.",
        }))
        using (var d2 = JsonDocument.Parse(await r2.Content.ReadAsStringAsync()))
            seg2Id = d2.RootElement.GetProperty("segment").GetProperty("id").GetInt64();

        using (var r3 = await client.PostAsJsonAsync("/api/transcript/manual", new
        {
            meeting_id = meetingId,
            speaker = "Yo",
            text = "Gracias Carlos, acordamos mantener .NET C# y preparar la tarea para el lunes.",
        }))
        using (var d3 = JsonDocument.Parse(await r3.Content.ReadAsStringAsync()))
            seg3Id = d3.RootElement.GetProperty("segment").GetProperty("id").GetInt64();

        // 2. PATCH /api/meetings/{id} updating title, user_notes, and final_minutes -> broadcasts meeting_updated.
        var patchMeetingResp = await client.PatchAsJsonAsync($"/api/meetings/{meetingId}", new
        {
            title = "Comité Arquitectura V2 (Editado)",
            user_notes = "- Confirmar presupuesto con Carlos.\n- Citar ADR-0001 en el acta.",
            final_minutes = "## Acta Final Editada\n- Se mantiene .NET C#.",
        });
        Assert.Equal(HttpStatusCode.OK, patchMeetingResp.StatusCode);
        using (var doc = JsonDocument.Parse(await patchMeetingResp.Content.ReadAsStringAsync()))
        {
            var m = doc.RootElement.GetProperty("meeting");
            Assert.Equal("Comité Arquitectura V2 (Editado)", m.GetProperty("title").GetString());
            Assert.Contains("presupuesto con Carlos", m.GetProperty("user_notes").GetString());
            Assert.Contains("Acta Final Editada", m.GetProperty("final_minutes").GetString());
        }

        var meetingUpdatedEvt = await ReceiveWsEventOfTypeAsync(ws, "meeting_updated", maxMessages: 10);
        Assert.Equal(meetingId, meetingUpdatedEvt.GetProperty("meeting_id").GetString());
        Assert.Contains("Acta Final Editada", meetingUpdatedEvt.GetProperty("meeting").GetProperty("final_minutes").GetString());

        // 3. PATCH /api/segments/{id} marking important + editing text -> broadcasts segment_updated.
        var patchSegResp = await client.PatchAsJsonAsync($"/api/segments/{seg1Id}", new
        {
            is_important = true,
            text = "Hola soy Carlos, propongo revisar ADR-0001 para reducir latencia p95.",
        });
        Assert.Equal(HttpStatusCode.OK, patchSegResp.StatusCode);
        using (var doc = JsonDocument.Parse(await patchSegResp.Content.ReadAsStringAsync()))
        {
            var seg = doc.RootElement.GetProperty("segment");
            Assert.True(seg.GetProperty("is_important").GetBoolean());
            Assert.Contains("latencia p95", seg.GetProperty("text").GetString());
        }

        var segUpdatedEvt = await ReceiveWsEventOfTypeAsync(ws, "segment_updated", maxMessages: 10);
        Assert.Equal(meetingId, segUpdatedEvt.GetProperty("meeting_id").GetString());
        Assert.Equal(seg1Id, segUpdatedEvt.GetProperty("segment").GetProperty("id").GetInt64());
        Assert.True(segUpdatedEvt.GetProperty("segment").GetProperty("is_important").GetBoolean());

        // 4. POST /api/meetings/{id}/identify-speakers with LLM configured -> applies conservative JSON & broadcasts segments_replaced.
        _fakeLlm.NextTokens = [$"[{{\"id\": {seg1Id}, \"speaker\": \"Carlos\"}}]"];
        var identifyResp = await client.PostAsync($"/api/meetings/{meetingId}/identify-speakers", null);
        Assert.Equal(HttpStatusCode.OK, identifyResp.StatusCode);
        using (var doc = JsonDocument.Parse(await identifyResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("updated_count").GetInt32());
            var segs = doc.RootElement.GetProperty("segments");
            Assert.Equal("Carlos", segs[0].GetProperty("speaker").GetString());
            Assert.Equal("Otros", segs[1].GetProperty("speaker").GetString());
        }

        var identifiedEvt = await ReceiveWsEventOfTypeAsync(ws, "segments_replaced", maxMessages: 10);
        Assert.Equal(meetingId, identifiedEvt.GetProperty("meeting_id").GetString());

        // 5. POST /api/meetings/{id}/rename-speaker -> renames remaining "Otros" to "María" & broadcasts segments_replaced.
        var renameResp = await client.PostAsJsonAsync($"/api/meetings/{meetingId}/rename-speaker", new
        {
            old_speaker = "Otros",
            new_speaker = "María",
        });
        Assert.Equal(HttpStatusCode.OK, renameResp.StatusCode);
        using (var doc = JsonDocument.Parse(await renameResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("updated_count").GetInt32());
            var segs = doc.RootElement.GetProperty("segments");
            Assert.Contains(segs.EnumerateArray(), s => s.GetProperty("id").GetInt64() == seg2Id && s.GetProperty("speaker").GetString() == "María");
        }

        var renamedEvt = await ReceiveWsEventOfTypeAsync(ws, "segments_replaced", maxMessages: 10);
        Assert.Equal(meetingId, renamedEvt.GetProperty("meeting_id").GetString());

        // 6. Contextual AI action explain_context via SSE -> injects user notes, [★ IMPORTANTE], and ADR context.
        _fakeLlm.CapturedCalls.Clear();
        _fakeLlm.NextTokens = ["- **Qué significa aquí**: Latencia p95 del pipeline STT según ADR-0001."];
        var explainSse = await PostSseActionAsync(client, "explain_context", "latencia p95", meetingId);
        Assert.Contains("ADR-0001", explainSse);
        Assert.Contains("\"done\":true", explainSse);

        Assert.Single(_fakeLlm.CapturedCalls);
        var explainUserPrompt = _fakeLlm.CapturedCalls[0][1].Content;
        Assert.Contains("## Notas manuales del usuario", explainUserPrompt);
        Assert.Contains("Confirmar presupuesto con Carlos.", explainUserPrompt);
        Assert.Contains("[★ IMPORTANTE]", explainUserPrompt);
        Assert.Contains("latencia p95", explainUserPrompt);

        // 7. GET /api/meetings/{id}/transcript -> complete formatted transcript with speakers, [★], and user notes.
        var transcriptResp = await client.GetAsync($"/api/meetings/{meetingId}/transcript");
        Assert.Equal(HttpStatusCode.OK, transcriptResp.StatusCode);
        using (var doc = JsonDocument.Parse(await transcriptResp.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            Assert.Equal(meetingId, root.GetProperty("meeting_id").GetString());
            Assert.Equal("Comité Arquitectura V2 (Editado)", root.GetProperty("title").GetString());
            Assert.Equal(1, root.GetProperty("important_count").GetInt32());
            Assert.Equal(3, root.GetProperty("segment_count").GetInt32());
            var speakers = root.GetProperty("speakers").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains("Carlos", speakers);
            Assert.Contains("María", speakers);
            Assert.Contains("Yo", speakers);
            var md = root.GetProperty("markdown").GetString()!;
            Assert.Contains("## Mis notas", md);
            Assert.Contains("Confirmar presupuesto con Carlos.", md);
            Assert.Contains("[★] **Carlos:**", md);
            Assert.Contains("**María:**", md);
        }

        // 8. POST /api/meetings/{id}/heatmap with LLM returning valid JSON -> normalizes, sorts desc, persists heatmap_json.
        _fakeLlm.NextTokens =
        [
            """
            {
              "generated_at": 1735600123,
              "summary": "El calor se concentró en latencia ADR-0001 y riesgo de migración.",
              "topics": [
                {
                  "title": "Plan de tareas lunes",
                  "intensity": 62,
                  "category": "action",
                  "summary": "Preparar pruebas el lunes.",
                  "speakers": ["Yo"],
                  "adr_ids": [],
                  "important_quotes": 0,
                  "time_slot": "09:15"
                },
                {
                  "title": "Latencia STT y ADR-0001",
                  "intensity": 92,
                  "category": "adr",
                  "summary": "Revisión crítica de latencia p95.",
                  "speakers": ["Carlos", "Yo"],
                  "adr_ids": ["ADR-0001"],
                  "important_quotes": 1,
                  "time_slot": "09:10"
                }
              ],
              "timeline": [
                { "label": "09:10", "intensity": 92, "topic": "ADR-0001" },
                { "label": "09:15", "intensity": 62, "topic": "Tareas" }
              ]
            }
            """,
        ];
        var heatmapResp = await client.PostAsync($"/api/meetings/{meetingId}/heatmap", null);
        Assert.Equal(HttpStatusCode.OK, heatmapResp.StatusCode);
        using (var doc = JsonDocument.Parse(await heatmapResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(meetingId, doc.RootElement.GetProperty("meeting_id").GetString());
            var hm = doc.RootElement.GetProperty("heatmap");
            Assert.Equal(1735600123L, hm.GetProperty("generated_at").GetInt64());
            var topics = hm.GetProperty("topics");
            Assert.Equal(2, topics.GetArrayLength());
            // Sorted descending by intensity!
            Assert.Equal(92, topics[0].GetProperty("intensity").GetInt32());
            Assert.Equal("Latencia STT y ADR-0001", topics[0].GetProperty("title").GetString());
            Assert.Equal(62, topics[1].GetProperty("intensity").GetInt32());
        }

        // Verify heatmap_json was persisted in GET /api/meetings/{id}.
        var getAfterHm = await client.GetAsync($"/api/meetings/{meetingId}");
        using (var doc = JsonDocument.Parse(await getAfterHm.Content.ReadAsStringAsync()))
        {
            var hmJson = doc.RootElement.GetProperty("meeting").GetProperty("heatmap_json").GetString()!;
            Assert.Contains("Latencia STT y ADR-0001", hmJson);
        }

        // 9. Test unconfigured LLM fallback paths for both identify-speakers and heatmap!
        _fakeLlm.Configured = false;
        var identifyNoLlm = await client.PostAsync($"/api/meetings/{meetingId}/identify-speakers", null);
        Assert.Equal(HttpStatusCode.OK, identifyNoLlm.StatusCode);
        using (var doc = JsonDocument.Parse(await identifyNoLlm.Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("updated_count").GetInt32());
            Assert.Equal(
                "Configura un proveedor IA para identificar hablantes automáticamente.",
                doc.RootElement.GetProperty("note").GetString());
        }

        var fallbackHeatmapResp = await client.PostAsync($"/api/meetings/{meetingId}/heatmap", null);
        Assert.Equal(HttpStatusCode.OK, fallbackHeatmapResp.StatusCode);
        using (var doc = JsonDocument.Parse(await fallbackHeatmapResp.Content.ReadAsStringAsync()))
        {
            var hm = doc.RootElement.GetProperty("heatmap");
            Assert.True(hm.GetProperty("generated_at").GetInt64() > 0);
            Assert.False(string.IsNullOrWhiteSpace(hm.GetProperty("summary").GetString()));
            var topics = hm.GetProperty("topics");
            Assert.True(topics.GetArrayLength() >= 2);
            var prevIntensity = 101;
            foreach (var t in topics.EnumerateArray())
            {
                var intensity = t.GetProperty("intensity").GetInt32();
                Assert.InRange(intensity, 1, 100);
                Assert.True(intensity <= prevIntensity, "Topics must be sorted descending by intensity.");
                prevIntensity = intensity;
            }
            Assert.True(hm.GetProperty("timeline").GetArrayLength() >= 1);
            Assert.True(seg3Id > 0);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "v2-test-done", CancellationToken.None);
    }

    private static async Task<string> PostSseActionAsync(HttpClient client, string action, string userNote, string meetingId)
    {
        var resp = await client.PostAsJsonAsync("/api/copilot/action", new
        {
            action,
            user_note = userNote,
            meeting_id = meetingId,
        });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType);
        return await resp.Content.ReadAsStringAsync();
    }

    private static async Task<JsonElement> ReceiveWsEventOfTypeAsync(WebSocket ws, string expectedType, int maxMessages = 5)
    {
        for (var i = 0; i < maxMessages; i++)
        {
            var evt = await ReceiveWsJsonAsync(ws);
            if (evt.TryGetProperty("type", out var t) && t.GetString() == expectedType)
            {
                return evt;
            }
        }

        throw new Xunit.Sdk.XunitException($"Did not receive WebSocket event of type '{expectedType}' within {maxMessages} messages.");
    }

    private static async Task<JsonElement> ReceiveWsJsonAsync(WebSocket ws)
    {
        var buffer = new byte[16 * 1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(buffer, cts.Token);
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        var text = Encoding.UTF8.GetString(ms.ToArray());
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    public void Dispose()
    {
        _factory.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
