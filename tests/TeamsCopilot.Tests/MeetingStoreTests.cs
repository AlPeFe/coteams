using Microsoft.Data.Sqlite;
using TeamsCopilot.Services;

namespace TeamsCopilot.Tests;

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

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
