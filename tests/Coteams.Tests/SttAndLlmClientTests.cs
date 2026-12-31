using System.Net;
using System.Text;
using System.Text.Json;
using Coteams.Contracts;
using Coteams.Services;

namespace Coteams.Tests;

public sealed class SttAndLlmClientTests
{
    private sealed class MockHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    [Fact]
    public async Task SttClient_HealthAsync_HandlesHealthyUnhealthyAndNetworkError()
    {
        using var okHandler = new MockHttpHandler((req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("http://127.0.0.1:8081/health", req.RequestUri?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"ok","backend":"vulkan"}""", Encoding.UTF8, "application/json"),
            });
        });

        using var sttOk = new SttClient("http://127.0.0.1:8081", handler: okHandler);
        var okRes = await sttOk.HealthAsync();
        Assert.True(okRes.Ok);
        Assert.Equal("vulkan", okRes.Backend);

        using var failHandler = new MockHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var sttFail = new SttClient("http://127.0.0.1:8081", handler: failHandler);
        var failRes = await sttFail.HealthAsync();
        Assert.False(failRes.Ok);
        Assert.Equal(503, failRes.StatusCode);

        using var errHandler = new MockHttpHandler((_, _) =>
            throw new HttpRequestException("Connection refused"));
        using var sttErr = new SttClient("http://127.0.0.1:8081", handler: errHandler);
        var errRes = await sttErr.HealthAsync();
        Assert.False(errRes.Ok);
        Assert.Contains("Connection refused", errRes.Error);
    }

    [Fact]
    public async Task SttClient_TranscribeAsync_SendsMultipartWavAndParsesVerboseJson()
    {
        var wavBytes = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WAVEfmt ");
        string? capturedAuth = null;
        string? capturedContentType = null;
        string? capturedBody = null;

        using var handler = new MockHttpHandler(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("http://127.0.0.1:8081/v1/audio/transcriptions", req.RequestUri?.ToString());
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedContentType = req.Content?.Headers.ContentType?.ToString();
            capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"text":"  Hola desde CrispASR  ","language":"es","duration":4.25}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });

        using var stt = new SttClient(
            baseUrl: "http://127.0.0.1:8081/",
            apiKey: "secret-stt",
            model: "cohere-transcribe-2-nano-q8_0.gguf",
            handler: handler);

        var result = await stt.TranscribeAsync(wavBytes, language: "es", responseFormat: "verbose_json");

        Assert.Equal("Bearer secret-stt", capturedAuth);
        Assert.NotNull(capturedContentType);
        Assert.StartsWith("multipart/form-data", capturedContentType, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(capturedBody);
        Assert.Contains("name=file", capturedBody);
        Assert.Contains("filename=chunk.wav", capturedBody);
        Assert.Contains("audio/wav", capturedBody);
        Assert.Contains("cohere-transcribe-2-nano-q8_0.gguf", capturedBody);
        Assert.Contains("name=language", capturedBody);
        Assert.Contains("es", capturedBody);

        Assert.Equal("Hola desde CrispASR", result.Text);
        Assert.Equal("es", result.Language);
        Assert.Equal(4.25, result.DurationSec);
    }

    [Fact]
    public async Task LlmClient_StreamCompleteAsync_ParsesSseChunksAndStopsAtDone()
    {
        string? capturedPayload = null;
        string? capturedAuth = null;

        var sseBody = string.Join('\n', new[]
        {
            ": keep-alive comment",
            """data: {"choices":[{"delta":{"role":"assistant"}}]}""",
            "",
            """data: {"choices":[{"delta":{"content":"Punto 1: "}}]}""",
            "",
            "data: {malformed-json-ignored}",
            "",
            """data: {"choices":[{"delta":{"content":"revisa ADR-0004."}}]}""",
            "",
            "data: [DONE]",
            "",
            """data: {"choices":[{"delta":{"content":"should-not-appear"}}]}""",
        });

        using var handler = new MockHttpHandler(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.example.test/v1/chat/completions", req.RequestUri?.ToString());
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedPayload = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream"),
            };
        });

        using var llm = new LlmClient("https://api.example.test/v1", "sk-test-123", "mistral-small-latest", handler: handler);
        Assert.True(llm.IsConfigured());

        var tokens = new List<string>();
        await foreach (var tok in llm.StreamCompleteAsync([new ChatMessage("user", "Hola")]))
        {
            tokens.Add(tok);
        }

        Assert.Equal("Bearer sk-test-123", capturedAuth);
        Assert.NotNull(capturedPayload);
        using (var doc = JsonDocument.Parse(capturedPayload))
        {
            Assert.True(doc.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("mistral-small-latest", doc.RootElement.GetProperty("model").GetString());
        }

        Assert.Equal(["Punto 1: ", "revisa ADR-0004."], tokens);
    }

    [Fact]
    public async Task LlmClient_CompleteAndStream_ThrowDetailedHttpRequestExceptionOnErrors()
    {
        using var errHandler = new MockHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error":"rate limit exceeded"}""", Encoding.UTF8, "application/json"),
            }));

        using var llm = new LlmClient("https://api.example.test/v1", "sk-live", "model-x", handler: errHandler);

        var ex1 = await Assert.ThrowsAsync<HttpRequestException>(() =>
            llm.CompleteAsync([new ChatMessage("user", "test")]));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex1.StatusCode);
        Assert.Contains("429", ex1.Message);
        Assert.Contains("rate limit exceeded", ex1.Message);

        var ex2 = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in llm.StreamCompleteAsync([new ChatMessage("user", "test")]))
            {
            }
        });
        Assert.Equal(HttpStatusCode.TooManyRequests, ex2.StatusCode);
        Assert.Contains("rate limit exceeded", ex2.Message);
    }

    [Fact]
    public void LlmClient_IsConfigured_DistinguishesLocalVsRemoteKeys()
    {
        using var remoteUnconfigured = new LlmClient("https://api.mistral.ai/v1", "your_api_key_here", "mistral-small-latest");
        Assert.False(remoteUnconfigured.IsConfigured());

        using var localOllama = new LlmClient("http://127.0.0.1:11434/v1", "", "qwen2.5:7b");
        Assert.True(localOllama.IsConfigured());
    }

    [Fact]
    public void LocalModelInstaller_ResolvesCohereQ5kDefaultAndParakeetV3Models()
    {
        var defaultSpec = LocalModelInstaller.ResolveModelSpec(null);
        Assert.Equal("cohere-q5_k", defaultSpec.Id);
        Assert.Equal("cohere-transcribe-2-nano-q5_k.gguf", defaultSpec.FileName);
        Assert.True(defaultSpec.IsDefault);

        var parakeetQ8 = LocalModelInstaller.ResolveModelSpec("parakeet-v3-q8_0");
        Assert.Equal("parakeet", parakeetQ8.Family);
        Assert.Equal("parakeet-tdt-0.6b-v3-q8_0.gguf", parakeetQ8.FileName);
        Assert.Contains("cstr/parakeet-tdt-0.6b-v3-GGUF", parakeetQ8.DownloadUrl);

        var parakeetQ5 = LocalModelInstaller.ResolveModelSpec("parakeet-v3-q5_0");
        Assert.Equal("parakeet-tdt-0.6b-v3-q5_0.gguf", parakeetQ5.FileName);

        var cohereQ8 = LocalModelInstaller.ResolveModelSpec("q8_0");
        Assert.Equal("cohere-q8_0", cohereQ8.Id);
    }

    [Fact]
    public async Task LlmClient_AutoRetriesWithoutTemperature_OnReasoningModel400Error()
    {
        var seenBodies = new List<string>();
        using var handler = new MockHttpHandler(async (req, ct) =>
        {
            var body = await req.Content!.ReadAsStringAsync(ct);
            seenBodies.Add(body);
            if (body.Contains("\"temperature\"", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        """{"object":"error","message":"temperature is controlled by reasoning_effort for this model; omit it or use 1.0.","code":"3051"}""",
                        Encoding.UTF8,
                        "application/json"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"Respuesta OK sin temperature"}}]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });

        using var llm = new LlmClient("https://api.example.test/v1", "sk-test", "custom-reasoning-xyz", temperature: 0.25, handler: handler);
        var reply = await llm.CompleteAsync([new ChatMessage("user", "hola")]);

        Assert.Equal("Respuesta OK sin temperature", reply);
        Assert.Equal(2, seenBodies.Count);
        Assert.Contains("\"temperature\"", seenBodies[0]);
        Assert.DoesNotContain("\"temperature\"", seenBodies[1]);

        // Second call uses cached model capability and omits temperature immediately on first attempt.
        var reply2 = await llm.CompleteAsync([new ChatMessage("user", "otra")]);
        Assert.Equal("Respuesta OK sin temperature", reply2);
        Assert.Equal(3, seenBodies.Count);
        Assert.DoesNotContain("\"temperature\"", seenBodies[2]);
    }
}
