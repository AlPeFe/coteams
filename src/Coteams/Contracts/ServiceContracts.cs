using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coteams.Contracts;

public sealed record TranscriptionResult(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("language")] string Language = "",
    [property: JsonPropertyName("duration_sec")] double DurationSec = 0.0,
    [property: JsonIgnore] JsonElement? Raw = null);

public sealed record SttHealthResult(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("backend")] string? Backend = null,
    [property: JsonPropertyName("status_code")] int? StatusCode = null,
    [property: JsonPropertyName("error")] string? Error = null);

public sealed record AdrDocument(
    string AdrId,
    string Title,
    string Status,
    string Category,
    string DecisionSummary,
    string RelPath,
    string Content,
    IReadOnlyList<string> Tokens);

public sealed record AdrMetadata(
    [property: JsonPropertyName("adr_id")] string AdrId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("rel_path")] string RelPath,
    [property: JsonPropertyName("decision_summary")] string DecisionSummary);

public interface ISttClient : IDisposable
{
    string BaseUrl { get; set; }
    string ApiKey { get; set; }
    string Model { get; set; }

    Task<SttHealthResult> HealthAsync(CancellationToken cancellationToken = default);

    Task<TranscriptionResult> TranscribeAsync(
        byte[] wavBytes,
        string language = "auto",
        string responseFormat = "verbose_json",
        CancellationToken cancellationToken = default);
}

public interface ILlmClient : IDisposable
{
    string BaseUrl { get; set; }
    string ApiKey { get; set; }
    string Model { get; set; }
    double Temperature { get; set; }
    int MaxTokens { get; set; }

    bool IsConfigured();

    Task<string> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        string? model = null,
        double? temperature = null,
        int? maxTokens = null,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<string> StreamCompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        string? model = null,
        double? temperature = null,
        int? maxTokens = null,
        CancellationToken cancellationToken = default);
}
