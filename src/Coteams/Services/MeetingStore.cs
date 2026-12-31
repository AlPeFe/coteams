using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Coteams.Contracts;

namespace Coteams.Services;

/// <summary>
/// Thread-safe SQLite WAL store for meetings, live transcript segments, LLM insights,
/// and Spanish Markdown export.
/// </summary>
public sealed class MeetingStore : IDisposable
{
    private readonly Lock _lock = new();
    private readonly SqliteConnection _conn;
    private bool _disposed;

    public string DbPath { get; }

    public MeetingStore(string dbPath)
    {
        DbPath = dbPath;
        var parent = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };

        _conn = new SqliteConnection(csb.ToString());
        _conn.Open();
        InitSchema();
    }

    private void InitSchema()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA foreign_keys=ON;

                CREATE TABLE IF NOT EXISTS meetings (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    role TEXT NOT NULL,
                    language TEXT NOT NULL,
                    adr_dir TEXT NOT NULL DEFAULT '',
                    status TEXT NOT NULL DEFAULT 'active',
                    created_at REAL NOT NULL,
                    ended_at REAL,
                    rolling_summary TEXT NOT NULL DEFAULT '',
                    final_minutes TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS segments (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                    timestamp REAL NOT NULL,
                    channel TEXT NOT NULL,
                    speaker TEXT NOT NULL,
                    text TEXT NOT NULL,
                    duration_sec REAL NOT NULL DEFAULT 0.0,
                    language TEXT NOT NULL DEFAULT ''
                );

                CREATE INDEX IF NOT EXISTS idx_segments_meeting_ts
                    ON segments(meeting_id, timestamp);

                CREATE TABLE IF NOT EXISTS insights (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                    created_at REAL NOT NULL,
                    kind TEXT NOT NULL,
                    role TEXT NOT NULL,
                    prompt_note TEXT NOT NULL DEFAULT '',
                    content TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_insights_meeting
                    ON insights(meeting_id, created_at);
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public MeetingRecord CreateMeeting(
        string title,
        string role = "participant",
        string language = "auto",
        string adrDir = "")
    {
        var meetingId = Guid.NewGuid().ToString("N")[..12];
        var now = UtcNowUnixSeconds();

        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO meetings (id, title, role, language, adr_dir, status, created_at)
                VALUES ($id, $title, $role, $language, $adrDir, 'active', $createdAt);
                """;
            cmd.Parameters.AddWithValue("$id", meetingId);
            cmd.Parameters.AddWithValue("$title", title);
            cmd.Parameters.AddWithValue("$role", role);
            cmd.Parameters.AddWithValue("$language", language);
            cmd.Parameters.AddWithValue("$adrDir", adrDir);
            cmd.Parameters.AddWithValue("$createdAt", now);
            cmd.ExecuteNonQuery();
        }

        return new MeetingRecord(
            Id: meetingId,
            Title: title,
            Role: role,
            Language: language,
            AdrDir: adrDir,
            Status: "active",
            CreatedAt: now);
    }

    public MeetingRecord? GetMeeting(string meetingId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, title, role, language, adr_dir, status, created_at, ended_at, rolling_summary, final_minutes FROM meetings WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", meetingId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadMeeting(reader) : null;
        }
    }

    public List<MeetingRecord> ListMeetings(int limit = 30)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, title, role, language, adr_dir, status, created_at, ended_at, rolling_summary, final_minutes
                FROM meetings
                ORDER BY created_at DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var list = new List<MeetingRecord>();
            while (reader.Read())
            {
                list.Add(ReadMeeting(reader));
            }

            return list;
        }
    }

    public bool DeleteMeeting(string meetingId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM meetings WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", meetingId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public MeetingRecord? UpdateMeeting(
        string meetingId,
        string? title = null,
        string? role = null,
        string? language = null,
        string? adrDir = null,
        string? status = null,
        double? endedAt = null,
        string? rollingSummary = null,
        string? finalMinutes = null)
    {
        var clauses = new List<string>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();

            if (title is not null)
            {
                clauses.Add("title = $title");
                cmd.Parameters.AddWithValue("$title", title);
            }
            if (role is not null)
            {
                clauses.Add("role = $role");
                cmd.Parameters.AddWithValue("$role", role);
            }
            if (language is not null)
            {
                clauses.Add("language = $language");
                cmd.Parameters.AddWithValue("$language", language);
            }
            if (adrDir is not null)
            {
                clauses.Add("adr_dir = $adrDir");
                cmd.Parameters.AddWithValue("$adrDir", adrDir);
            }
            if (status is not null)
            {
                clauses.Add("status = $status");
                cmd.Parameters.AddWithValue("$status", status);
            }
            if (endedAt.HasValue)
            {
                clauses.Add("ended_at = $endedAt");
                cmd.Parameters.AddWithValue("$endedAt", endedAt.Value);
            }
            if (rollingSummary is not null)
            {
                clauses.Add("rolling_summary = $rollingSummary");
                cmd.Parameters.AddWithValue("$rollingSummary", rollingSummary);
            }
            if (finalMinutes is not null)
            {
                clauses.Add("final_minutes = $finalMinutes");
                cmd.Parameters.AddWithValue("$finalMinutes", finalMinutes);
            }

            if (clauses.Count > 0)
            {
                cmd.CommandText = $"UPDATE meetings SET {string.Join(", ", clauses)} WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", meetingId);
                cmd.ExecuteNonQuery();
            }
        }

        return GetMeeting(meetingId);
    }

    public TranscriptSegment AddSegment(
        string meetingId,
        string speaker,
        string text,
        string channel = "remote",
        double durationSec = 0.0,
        string language = "",
        double? timestamp = null)
    {
        var ts = timestamp ?? UtcNowUnixSeconds();
        long segId;

        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO segments (meeting_id, timestamp, channel, speaker, text, duration_sec, language)
                VALUES ($meetingId, $ts, $channel, $speaker, $text, $durationSec, $language);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$meetingId", meetingId);
            cmd.Parameters.AddWithValue("$ts", ts);
            cmd.Parameters.AddWithValue("$channel", channel);
            cmd.Parameters.AddWithValue("$speaker", speaker);
            cmd.Parameters.AddWithValue("$text", text);
            cmd.Parameters.AddWithValue("$durationSec", durationSec);
            cmd.Parameters.AddWithValue("$language", language);
            segId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        return new TranscriptSegment(
            Id: segId,
            MeetingId: meetingId,
            Timestamp: ts,
            Channel: channel,
            Speaker: speaker,
            Text: text,
            DurationSec: durationSec,
            Language: language);
    }

    public List<TranscriptSegment> ListSegments(string meetingId, int limit = 2000)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, meeting_id, timestamp, channel, speaker, text, duration_sec, language
                FROM segments
                WHERE meeting_id = $meetingId
                ORDER BY timestamp ASC, id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$meetingId", meetingId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var list = new List<TranscriptSegment>();
            while (reader.Read())
            {
                list.Add(new TranscriptSegment(
                    Id: reader.GetInt64(0),
                    MeetingId: reader.GetString(1),
                    Timestamp: reader.GetDouble(2),
                    Channel: reader.GetString(3),
                    Speaker: reader.GetString(4),
                    Text: reader.GetString(5),
                    DurationSec: reader.GetDouble(6),
                    Language: reader.GetString(7)));
            }

            return list;
        }
    }

    public InsightRecord AddInsight(
        string meetingId,
        string kind,
        string role,
        string content,
        string promptNote = "")
    {
        var now = UtcNowUnixSeconds();
        long insightId;

        lock (_lock)
        {
            using var tx = _conn.BeginTransaction();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO insights (meeting_id, created_at, kind, role, prompt_note, content)
                    VALUES ($meetingId, $createdAt, $kind, $role, $promptNote, $content);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$meetingId", meetingId);
                cmd.Parameters.AddWithValue("$createdAt", now);
                cmd.Parameters.AddWithValue("$kind", kind);
                cmd.Parameters.AddWithValue("$role", role);
                cmd.Parameters.AddWithValue("$promptNote", promptNote);
                cmd.Parameters.AddWithValue("$content", content);
                insightId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            if (string.Equals(kind, "rolling_summary", StringComparison.OrdinalIgnoreCase))
            {
                using var upd = _conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE meetings SET rolling_summary = $content WHERE id = $id;";
                upd.Parameters.AddWithValue("$content", content);
                upd.Parameters.AddWithValue("$id", meetingId);
                upd.ExecuteNonQuery();
            }
            else if (string.Equals(kind, "final_minutes", StringComparison.OrdinalIgnoreCase))
            {
                using var upd = _conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE meetings SET final_minutes = $content WHERE id = $id;";
                upd.Parameters.AddWithValue("$content", content);
                upd.Parameters.AddWithValue("$id", meetingId);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        return new InsightRecord(
            Id: insightId,
            MeetingId: meetingId,
            CreatedAt: now,
            Kind: kind,
            Role: role,
            PromptNote: promptNote,
            Content: content);
    }

    public List<InsightRecord> ListInsights(string meetingId, int limit = 100)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, meeting_id, created_at, kind, role, prompt_note, content
                FROM insights
                WHERE meeting_id = $meetingId
                ORDER BY created_at DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$meetingId", meetingId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var list = new List<InsightRecord>();
            while (reader.Read())
            {
                list.Add(new InsightRecord(
                    Id: reader.GetInt64(0),
                    MeetingId: reader.GetString(1),
                    CreatedAt: reader.GetDouble(2),
                    Kind: reader.GetString(3),
                    Role: reader.GetString(4),
                    PromptNote: reader.GetString(5),
                    Content: reader.GetString(6)));
            }

            return list;
        }
    }

    public string ExportMeetingMarkdown(string meetingId)
    {
        var meeting = GetMeeting(meetingId)
            ?? throw new KeyNotFoundException($"Meeting not found: {meetingId}");
        var segments = ListSegments(meetingId);
        var insights = ListInsights(meetingId);

        var started = FormatLocalDateTime(meeting.CreatedAt, "yyyy-MM-dd HH:mm");
        var lines = new List<string>
        {
            $"# {meeting.Title}",
            "",
            $"- **Fecha:** {started}",
            $"- **Rol activo:** `{meeting.Role}`",
            $"- **Idioma STT:** `{meeting.Language}`",
            $"- **Estado:** `{meeting.Status}`",
        };

        if (!string.IsNullOrWhiteSpace(meeting.AdrDir))
        {
            lines.Add($"- **Carpeta ADRs:** `{meeting.AdrDir}`");
        }
        lines.Add("");

        if (!string.IsNullOrWhiteSpace(meeting.FinalMinutes))
        {
            lines.Add("## Acta y análisis final");
            lines.Add("");
            lines.Add(meeting.FinalMinutes.Trim());
            lines.Add("");
        }
        else if (!string.IsNullOrWhiteSpace(meeting.RollingSummary))
        {
            lines.Add("## Resumen rodante");
            lines.Add("");
            lines.Add(meeting.RollingSummary.Trim());
            lines.Add("");
        }

        var participantNotes = insights
            .AsEnumerable()
            .Reverse()
            .Where(i => i.Kind is "rebut" or "opinion" or "adr_check" or "adr_alert")
            .ToList();

        if (participantNotes.Count > 0)
        {
            lines.Add("## Intervenciones y análisis ADR durante la reunión");
            lines.Add("");
            foreach (var note in participantNotes)
            {
                var tsStr = FormatLocalDateTime(note.CreatedAt, "HH:mm:ss");
                lines.Add($"### [{tsStr}] {note.Kind}");
                if (!string.IsNullOrWhiteSpace(note.PromptNote))
                {
                    lines.Add($"> Consulta: {note.PromptNote}");
                }
                lines.Add("");
                lines.Add(note.Content.Trim());
                lines.Add("");
            }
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
                var tsStr = FormatLocalDateTime(seg.Timestamp, "HH:mm:ss");
                lines.Add($"- `[{tsStr}]` **{seg.Speaker}:** {seg.Text}");
            }
        }
        lines.Add("");

        return string.Join('\n', lines);
    }

    public void Close() => Dispose();

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _conn.Close();
            _conn.Dispose();
        }
    }

    private static MeetingRecord ReadMeeting(SqliteDataReader reader) =>
        new(
            Id: reader.GetString(0),
            Title: reader.GetString(1),
            Role: reader.GetString(2),
            Language: reader.GetString(3),
            AdrDir: reader.GetString(4),
            Status: reader.GetString(5),
            CreatedAt: reader.GetDouble(6),
            EndedAt: reader.IsDBNull(7) ? null : reader.GetDouble(7),
            RollingSummary: reader.GetString(8),
            FinalMinutes: reader.GetString(9));

    private static double UtcNowUnixSeconds() =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private static string FormatLocalDateTime(double epochSec, string format)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds((long)(epochSec * 1000.0)).ToLocalTime();
        return dto.ToString(format, CultureInfo.InvariantCulture);
    }
}
