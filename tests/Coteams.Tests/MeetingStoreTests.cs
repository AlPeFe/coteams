using Microsoft.Data.Sqlite;
using Coteams.Services;

namespace Coteams.Tests;

public sealed class MeetingStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public MeetingStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tc-store-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "meetings.db");
    }

    [Fact]
    public void SqliteDatabase_UsesWalJournalMode()
    {
        using var store = new MeetingStore(_dbPath);
        _ = store.CreateMeeting("WAL Check");

        using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var mode = Convert.ToString(cmd.ExecuteScalar());

        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public void MeetingAndSegmentCrud_WorksEndToEnd()
    {
        using var store = new MeetingStore(_dbPath);

        var m1 = store.CreateMeeting("Arquitectura Q1", role: "participant", language: "es", adrDir: "./docs/adr");
        var m2 = store.CreateMeeting("Daily Equipo", role: "transcriber", language: "auto");

        var loaded = store.GetMeeting(m1.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Arquitectura Q1", loaded.Title);
        Assert.Equal("participant", loaded.Role);
        Assert.Equal("es", loaded.Language);
        Assert.Equal("active", loaded.Status);

        var updated = store.UpdateMeeting(m1.Id, role: "transcriber", status: "completed", endedAt: 1700000100.0);
        Assert.NotNull(updated);
        Assert.Equal("transcriber", updated.Role);
        Assert.Equal("completed", updated.Status);
        Assert.Equal(1700000100.0, updated.EndedAt);

        var meetings = store.ListMeetings();
        Assert.Equal(2, meetings.Count);
        Assert.Contains(meetings, m => m.Id == m1.Id);
        Assert.Contains(meetings, m => m.Id == m2.Id);

        var s1 = store.AddSegment(m1.Id, "Otros", "Deberíamos mover los eventos a Redis PubSub.", channel: "remote", durationSec: 4.5, language: "es", timestamp: 1700000010.0);
        var s2 = store.AddSegment(m1.Id, "Yo", "Revisemos primero ADR-0001 antes de cambiar.", channel: "local", durationSec: 3.2, language: "es", timestamp: 1700000020.0);

        var segments = store.ListSegments(m1.Id);
        Assert.Equal(2, segments.Count);
        Assert.Equal(s1.Id, segments[0].Id);
        Assert.Equal("Otros", segments[0].Speaker);
        Assert.Equal(s2.Id, segments[1].Id);
        Assert.Equal("Yo", segments[1].Speaker);
    }

    [Fact]
    public void Insights_UpdateRollingSummaryAndFinalMinutes_AndExportMarkdown()
    {
        using var store = new MeetingStore(_dbPath);

        var meeting = store.CreateMeeting("Comité Técnico", role: "participant", language: "es", adrDir: "./docs/adr");
        store.AddSegment(meeting.Id, "Otros", "Propongo añadir un microservicio extra en otro runtime.", channel: "remote", timestamp: 1700000001.0);
        store.AddSegment(meeting.Id, "Yo", "ADR-0004 define runtime único .NET C#.", channel: "local", timestamp: 1700000005.0);

        store.AddInsight(meeting.Id, "rolling_summary", "participant", "- **Temas tratados**: Runtime único\n- **Decisiones provisionales**: Mantener .NET");
        var afterRolling = store.GetMeeting(meeting.Id);
        Assert.NotNull(afterRolling);
        Assert.Contains("Mantener .NET", afterRolling.RollingSummary);
        Assert.Equal("", afterRolling.FinalMinutes);

        // Export before final minutes -> uses Resumen rodante section.
        var mdBeforeFinal = store.ExportMeetingMarkdown(meeting.Id);
        Assert.Contains("## Resumen rodante", mdBeforeFinal);
        Assert.DoesNotContain("## Acta y análisis final", mdBeforeFinal);

        store.AddInsight(
            meeting.Id,
            "rebut",
            "participant",
            "1. Choca con ADR-0004.\n2. Duplica coste operativo.",
            promptNote: "¿Cómo rebatir el segundo runtime?");

        store.AddInsight(
            meeting.Id,
            "final_minutes",
            "participant",
            "1. **Resumen ejecutivo**: Se mantiene arquitectura única en .NET C# según ADR-0004.");

        var afterFinal = store.GetMeeting(meeting.Id);
        Assert.NotNull(afterFinal);
        Assert.Contains("Se mantiene arquitectura única", afterFinal.FinalMinutes);

        var insights = store.ListInsights(meeting.Id);
        Assert.Equal(3, insights.Count);

        var md = store.ExportMeetingMarkdown(meeting.Id);
        Assert.Contains("# Comité Técnico", md);
        Assert.Contains("- **Rol activo:** `participant`", md);
        Assert.Contains("- **Carpeta ADRs:** `./docs/adr`", md);
        Assert.Contains("## Acta y análisis final", md);
        Assert.Contains("Se mantiene arquitectura única", md);
        Assert.Contains("## Intervenciones y análisis ADR durante la reunión", md);
        Assert.Contains("> Consulta: ¿Cómo rebatir el segundo runtime?", md);
        Assert.Contains("Choca con ADR-0004.", md);
        Assert.Contains("## Transcripción completa", md);
        Assert.Contains("**Otros:** Propongo añadir un microservicio extra en otro runtime.", md);
        Assert.Contains("**Yo:** ADR-0004 define runtime único .NET C#.", md);

        Assert.Throws<KeyNotFoundException>(() => store.ExportMeetingMarkdown("nonexistent-id"));
    }

    [Fact]
    public void LegacySchemaMigration_UserNotes_ImportantSegments_RenameSpeaker_AndMarkdownExport()
    {
        // Create a pre-migration legacy database missing user_notes, heatmap_json, and is_important.
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE meetings (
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
                CREATE TABLE segments (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                    timestamp REAL NOT NULL,
                    channel TEXT NOT NULL,
                    speaker TEXT NOT NULL,
                    text TEXT NOT NULL,
                    duration_sec REAL NOT NULL DEFAULT 0.0,
                    language TEXT NOT NULL DEFAULT ''
                );
                INSERT INTO meetings (id, title, role, language, created_at)
                VALUES ('legacy000001', 'Reunión Legacy', 'participant', 'es', 1700000000.0);
                INSERT INTO segments (meeting_id, timestamp, channel, speaker, text)
                VALUES ('legacy000001', 1700000010.0, 'remote', 'Otros', 'Revisemos ADR-0001 hoy.');
                """;
            cmd.ExecuteNonQuery();
        }

        // Opening MeetingStore twice verifies safe ALTER TABLE migration + duplicate column idempotency.
        using (var firstOpen = new MeetingStore(_dbPath))
        {
            var migrated = firstOpen.GetMeeting("legacy000001");
            Assert.NotNull(migrated);
            Assert.Equal("", migrated.UserNotes);
            Assert.Equal("", migrated.HeatmapJson);
        }

        using var store = new MeetingStore(_dbPath);
        var existingSegs = store.ListSegments("legacy000001");
        Assert.Single(existingSegs);
        Assert.False(existingSegs[0].IsImportant);

        var updatedMeeting = store.UpdateMeeting(
            "legacy000001",
            userNotes: "- Confirmar ventana de despliegue con Carlos.\n- Vigilar ADR-0001.",
            finalMinutes: "## Acta editada\n- Aprobado.",
            heatmapJson: "{\"generated_at\":1735600000,\"summary\":\"ok\",\"topics\":[],\"timeline\":[]}");
        Assert.NotNull(updatedMeeting);
        Assert.Contains("ventana de despliegue", updatedMeeting.UserNotes);
        Assert.Contains("Acta editada", updatedMeeting.FinalMinutes);
        Assert.Contains("1735600000", updatedMeeting.HeatmapJson);

        var s2 = store.AddSegment("legacy000001", "Otros", "Gracias por la confirmación.", channel: "remote", timestamp: 1700000020.0);
        var patchedSeg = store.UpdateSegment(existingSegs[0].Id, isImportant: true, text: "Revisemos ADR-0001 hoy mismo.");
        Assert.NotNull(patchedSeg);
        Assert.True(patchedSeg.IsImportant);
        Assert.Equal("Revisemos ADR-0001 hoy mismo.", patchedSeg.Text);
        Assert.Null(store.UpdateSegment(999999, isImportant: true));

        var renamedCount = store.RenameSpeaker("legacy000001", "Otros", "Carlos");
        Assert.Equal(2, renamedCount);

        var afterRename = store.ListSegments("legacy000001");
        Assert.All(afterRename, seg => Assert.Equal("Carlos", seg.Speaker));
        Assert.Equal(s2.Id, afterRename[1].Id);

        var md = store.ExportMeetingMarkdown("legacy000001");
        Assert.Contains("## Mis notas", md);
        Assert.Contains("Confirmar ventana de despliegue con Carlos.", md);
        Assert.Contains("[★] **Carlos:** Revisemos ADR-0001 hoy mismo.", md);
        Assert.DoesNotContain("[★] **Carlos:** Gracias por la confirmación.", md);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
