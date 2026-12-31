using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Coteams.Contracts;

namespace Coteams.Services;

/// <summary>
/// OpenAI-compatible Chat Completions HTTP client supporting both non-streaming
/// responses and real Server-Sent Events (SSE) token streaming, with automatic
/// compatibility fallback for reasoning models that reject custom temperature or max_tokens.
/// </summary>
public sealed class LlmClient : ILlmClient
{
    private static readonly ConcurrentDictionary<string, byte> OmitTemperatureModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> UseMaxCompletionTokensModels = new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public string BaseUrl { get; set; }
    public string ApiKey { get; set; }
    public string Model { get; set; }
    public double Temperature { get; set; }
    public int MaxTokens { get; set; }

    public LlmClient(
        string baseUrl,
        string apiKey,
        string model,
        double temperature = 0.25,
        int maxTokens = 1200,
        double timeoutSec = 120.0,
        HttpMessageHandler? handler = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        ApiKey = apiKey;
        Model = model;
        Temperature = temperature;
        MaxTokens = maxTokens;
        _http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(timeoutSec);
        _ownsClient = true;
    }

    public LlmClient(
        HttpClient httpClient,
        string baseUrl,
        string apiKey,
        string model,
        double temperature = 0.25,
        int maxTokens = 1200)
    {
        _http = httpClient;
        BaseUrl = baseUrl.TrimEnd('/');
        ApiKey = apiKey;
        Model = model;
        Temperature = temperature;
        MaxTokens = maxTokens;
        _ownsClient = false;
    }

    public bool IsConfigured()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(Model))
        {
            return false;
        }

        var isLocal = BaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                      BaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                      BaseUrl.Contains("0.0.0.0", StringComparison.OrdinalIgnoreCase);

        if (isLocal)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(ApiKey) &&
               !string.Equals(ApiKey.Trim(), "your_api_key_here", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        string? model = null,
        double? temperature = null,
        int? maxTokens = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveModel = string.IsNullOrWhiteSpace(model) ? Model : model;
        using var resp = await SendWithCompatRetryAsync(messages, effectiveModel, temperature, maxTokens, stream: false, cancellationToken);

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return "";
        }

        var first = choices[0];
        if (first.TryGetProperty("message", out var msg) &&
            msg.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.String)
        {
            return (content.GetString() ?? "").Trim();
        }

        return "";
    }

    public async IAsyncEnumerable<string> StreamCompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        string? model = null,
        double? temperature = null,
        int? maxTokens = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var effectiveModel = string.IsNullOrWhiteSpace(model) ? Model : model;
        using var resp = await SendWithCompatRetryAsync(messages, effectiveModel, temperature, maxTokens, stream: true, cancellationToken);

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var chunkStr = line[5..].Trim();
            if (chunkStr == "[DONE]")
            {
                yield break;
            }

            string? token = null;
            try
            {
                using var doc = JsonDocument.Parse(chunkStr);
                if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                    choices.ValueKind == JsonValueKind.Array &&
                    choices.GetArrayLength() > 0)
                {
                    var first = choices[0];
                    if (first.TryGetProperty("delta", out var delta) &&
                        delta.TryGetProperty("content", out var contentProp) &&
                        contentProp.ValueKind == JsonValueKind.String)
                    {
                        token = contentProp.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(token))
            {
                yield return token;
            }
        }
    }

    private string GetEndpoint()
    {
        var trimmed = BaseUrl.TrimEnd('/');
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"{trimmed}/chat/completions";
    }

    private async Task<HttpResponseMessage> SendWithCompatRetryAsync(
        IReadOnlyList<ChatMessage> messages,
        string effectiveModel,
        double? temperature,
        int? maxTokens,
        bool stream,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{BaseUrl}|{effectiveModel}";
        var omitTemp = OmitTemperatureModels.ContainsKey(cacheKey) || IsLikelyReasoningModel(effectiveModel);
        var useMaxCompletion = UseMaxCompletionTokensModels.ContainsKey(cacheKey);
        var completionOpt = stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var req = BuildRequest(messages, effectiveModel, temperature, maxTokens, stream, omitTemp, useMaxCompletion);
            var resp = await _http.SendAsync(req, completionOpt, cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                return resp;
            }

            var errBody = await ReadTruncatedAsync(resp.Content, cancellationToken);
            var statusCode = resp.StatusCode;
            resp.Dispose();

            if (statusCode == HttpStatusCode.BadRequest && attempt < 2)
            {
                var changed = false;
                if (!omitTemp &&
                    (errBody.Contains("temperature", StringComparison.OrdinalIgnoreCase) ||
                     errBody.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase)))
                {
                    omitTemp = true;
                    OmitTemperatureModels.TryAdd(cacheKey, 1);
                    changed = true;
                }

                if (!useMaxCompletion &&
                    errBody.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase))
                {
                    useMaxCompletion = true;
                    UseMaxCompletionTokensModels.TryAdd(cacheKey, 1);
                    changed = true;
                }

                if (changed)
                {
                    continue;
                }
            }

            throw new HttpRequestException(
                $"LLM HTTP {(int)statusCode}: {errBody}",
                inner: null,
                statusCode: statusCode);
        }

        throw new InvalidOperationException("Unreachable LLM retry state.");
    }

    private static bool IsLikelyReasoningModel(string model)
    {
        var m = (model ?? "").Trim().ToLowerInvariant();
        return m.Contains("magistral", StringComparison.Ordinal) ||
               m.Contains("mistral-5", StringComparison.Ordinal) ||
               m.Contains("deepseek-reasoner", StringComparison.Ordinal) ||
               m.Contains("thinking", StringComparison.Ordinal) ||
               m.StartsWith("o1", StringComparison.Ordinal) ||
               m.StartsWith("o3", StringComparison.Ordinal) ||
               m.StartsWith("o4", StringComparison.Ordinal) ||
               m.StartsWith("gpt-5", StringComparison.Ordinal);
    }

    private HttpRequestMessage BuildRequest(
        IReadOnlyList<ChatMessage> messages,
        string effectiveModel,
        double? temperature,
        int? maxTokens,
        bool stream,
        bool omitTemperature,
        bool useMaxCompletionTokens)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = effectiveModel,
            ["messages"] = messages,
            ["stream"] = stream,
        };

        if (!omitTemperature)
        {
            payload["temperature"] = temperature ?? Temperature;
        }

        var tokenLimit = maxTokens ?? MaxTokens;
        if (useMaxCompletionTokens)
        {
            payload["max_completion_tokens"] = tokenLimit;
        }
        else
        {
            payload["max_tokens"] = tokenLimit;
        }

        var json = JsonSerializer.Serialize(payload);
        var req = new HttpRequestMessage(HttpMethod.Post, GetEndpoint())
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        }

        return req;
    }

    private static async Task<string> ReadTruncatedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var raw = await content.ReadAsStringAsync(cancellationToken);
        return raw.Length <= 400 ? raw : raw[..400];
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}
