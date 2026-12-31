using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coteams.Contracts;

[JsonConverter(typeof(RoleNameJsonConverter))]
public enum RoleName
{
    Transcriber,
    Participant,
}

[JsonConverter(typeof(ActionNameJsonConverter))]
public enum ActionName
{
    RollingSummary,
    Rebut,
    Opinion,
    AdrCheck,
    DraftMessage,
    FinalMinutes,
    ExplainContext,
    Custom,
}

public static class EnumApiExtensions
{
    public static string ToApiString(this RoleName role) => role switch
    {
        RoleName.Transcriber => "transcriber",
        RoleName.Participant => "participant",
        _ => "participant",
    };

    public static bool TryParseRole(string? value, out RoleName role)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "transcriber":
                role = RoleName.Transcriber;
                return true;
            case "participant":
                role = RoleName.Participant;
                return true;
            default:
                role = RoleName.Participant;
                return false;
        }
    }

    public static RoleName ParseRole(string? value, RoleName fallback = RoleName.Participant) =>
        TryParseRole(value, out var parsed) ? parsed : fallback;

    public static string ToApiString(this ActionName action) => action switch
    {
        ActionName.RollingSummary => "rolling_summary",
        ActionName.Rebut => "rebut",
        ActionName.Opinion => "opinion",
        ActionName.AdrCheck => "adr_check",
        ActionName.DraftMessage => "draft_message",
        ActionName.FinalMinutes => "final_minutes",
        ActionName.ExplainContext => "explain_context",
        ActionName.Custom => "custom",
        _ => "opinion",
    };

    public static bool TryParseAction(string? value, out ActionName action)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "rolling_summary":
            case "rollingsummary":
                action = ActionName.RollingSummary;
                return true;
            case "rebut":
                action = ActionName.Rebut;
                return true;
            case "opinion":
                action = ActionName.Opinion;
                return true;
            case "adr_check":
            case "adrcheck":
                action = ActionName.AdrCheck;
                return true;
            case "draft_message":
            case "draftmessage":
                action = ActionName.DraftMessage;
                return true;
            case "final_minutes":
            case "finalminutes":
                action = ActionName.FinalMinutes;
                return true;
            case "explain_context":
            case "explaincontext":
                action = ActionName.ExplainContext;
                return true;
            case "custom":
                action = ActionName.Custom;
                return true;
            default:
                action = ActionName.Opinion;
                return false;
        }
    }

    public static ActionName ParseAction(string? value, ActionName fallback = ActionName.Opinion) =>
        TryParseAction(value, out var parsed) ? parsed : fallback;
}

public sealed class RoleNameJsonConverter : JsonConverter<RoleName>
{
    public override RoleName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var str = reader.GetString();
        if (EnumApiExtensions.TryParseRole(str, out var role))
        {
            return role;
        }

        throw new JsonException($"Invalid role '{str}'. Expected 'transcriber' or 'participant'.");
    }

    public override void Write(Utf8JsonWriter writer, RoleName value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToApiString());
}

public sealed class ActionNameJsonConverter : JsonConverter<ActionName>
{
    public override ActionName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var str = reader.GetString();
        if (EnumApiExtensions.TryParseAction(str, out var action))
        {
            return action;
        }

        throw new JsonException($"Invalid copilot action '{str}'.");
    }

    public override void Write(Utf8JsonWriter writer, ActionName value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToApiString());
}

public sealed record MeetingRecord(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("adr_dir")] string AdrDir,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("created_at")] double CreatedAt,
    [property: JsonPropertyName("ended_at")] double? EndedAt = null,
    [property: JsonPropertyName("rolling_summary")] string RollingSummary = "",
    [property: JsonPropertyName("final_minutes")] string FinalMinutes = "",
    [property: JsonPropertyName("user_notes")] string UserNotes = "",
    [property: JsonPropertyName("heatmap_json")] string HeatmapJson = "");

public sealed record TranscriptSegment(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("meeting_id")] string MeetingId,
    [property: JsonPropertyName("timestamp")] double Timestamp,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("speaker")] string Speaker,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("duration_sec")] double DurationSec = 0.0,
    [property: JsonPropertyName("language")] string Language = "",
    [property: JsonPropertyName("is_important")] bool IsImportant = false);

public sealed record HeatmapTopic(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("intensity")] int Intensity,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("speakers")] IReadOnlyList<string> Speakers,
    [property: JsonPropertyName("adr_ids")] IReadOnlyList<string> AdrIds,
    [property: JsonPropertyName("important_quotes")] int ImportantQuotes,
    [property: JsonPropertyName("time_slot")] string TimeSlot);

public sealed record HeatmapTimelinePoint(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("intensity")] int Intensity,
    [property: JsonPropertyName("topic")] string Topic);

public sealed record MeetingHeatmap(
    [property: JsonPropertyName("generated_at")] long GeneratedAt,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("topics")] IReadOnlyList<HeatmapTopic> Topics,
    [property: JsonPropertyName("timeline")] IReadOnlyList<HeatmapTimelinePoint> Timeline);

public sealed record InsightRecord(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("meeting_id")] string MeetingId,
    [property: JsonPropertyName("created_at")] double CreatedAt,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("prompt_note")] string PromptNote,
    [property: JsonPropertyName("content")] string Content);

public sealed record ChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);
