using System.Text;
using TeamsCopilot.Services;

namespace TeamsCopilot.Tests;

public sealed class AdrStoreTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tc-adr-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static string FindRepoAdrDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "adr");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "README.md")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repo docs/adr directory.");
    }

    [Fact]
    public void LoadsRepoAdrs_SkipsReadme_AndExtractsMetadata()
    {
        var adrDir = FindRepoAdrDir();
        var store = new AdrStore(adrDir);

        Assert.True(store.Docs.Count >= 4, $"Expected at least 4 ADRs in {adrDir}, got {store.Docs.Count}");
        Assert.DoesNotContain(store.Docs, d => d.RelPath.EndsWith("README.md", StringComparison.OrdinalIgnoreCase));

        var ids = store.Docs.Select(d => d.AdrId).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("ADR-0001", ids);
        Assert.Contains("ADR-0002", ids);
        Assert.Contains("ADR-0003", ids);
        Assert.Contains("ADR-0004", ids);

        var adr4 = Assert.Single(store.Docs, d => d.AdrId == "ADR-0004");
        Assert.Contains("Aceptada", adr4.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("architecture", adr4.Category, ignoreCase: true);
        Assert.Contains(".NET", adr4.DecisionSummary, StringComparison.OrdinalIgnoreCase);

        var meta = store.MetadataList();
        Assert.Equal(store.Docs.Count, meta.Count);
        Assert.Contains(meta, m => m.AdrId == "ADR-0004" && m.RelPath.Contains("0004-dotnet-csharp"));
    }

    [Fact]
    public void SkipsReadmeIndexAndTemplateFiles_AndExtractsDecisionSection()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "security"));

        File.WriteAllText(Path.Combine(dir, "README.md"), "# Índice de ADRs\nNo cargar este archivo.", Encoding.UTF8);
        File.WriteAllText(Path.Combine(dir, "INDEX.md"), "# Index\nIgnorar.", Encoding.UTF8);
        File.WriteAllText(Path.Combine(dir, "TEMPLATE.md"), "# ADR-9999: Plantilla\nIgnorar.", Encoding.UTF8);

        File.WriteAllText(
            Path.Combine(dir, "security", "0012-zero-trust-mfa.md"),
            """
            # ADR-0012: Autenticación Zero Trust con MFA obligatorio

            - **Estado:** Aprobada
            - **Tipología:** security

            ## Contexto
            Todos los paneles administrativos requieren hardening.

            ## Decisión
            Exigir OIDC con WebAuthn y sesiones cortas de 30 minutos para cualquier acceso de administración.

            ## Consecuencias
            Reduce el riesgo de robo de credenciales.
            """,
            Encoding.UTF8);

        var store = new AdrStore(dir);

        var doc = Assert.Single(store.Docs);
        Assert.Equal("ADR-0012", doc.AdrId);
        Assert.Equal("Aprobada", doc.Status);
        Assert.Equal("security", doc.Category);
        Assert.Contains("OIDC con WebAuthn", doc.DecisionSummary);
        Assert.Equal("security/0012-zero-trust-mfa.md", doc.RelPath);
    }

    [Fact]
    public void BuildContextBlock_FullInject_WhenBelowMaxChars()
    {
        var dir = CreateTempDir();
        File.WriteAllText(
            Path.Combine(dir, "0001-postgres.md"),
            "# ADR-0001: Usar PostgreSQL\nEstado: Aceptada\n\n## Decisión\nUsar PostgreSQL 16 para persistencia transaccional.\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(dir, "0002-kafka.md"),
            "# ADR-0002: Usar Kafka\nEstado: Aceptada\n\n## Decisión\nUsar Apache Kafka para eventos asíncronos entre microservicios.\n",
            Encoding.UTF8);

        var store = new AdrStore(dir, fullInjectMaxChars: 50_000, topK: 1);
        var block = store.BuildContextBlock("postgres");

        Assert.Contains("documentos completos", block);
        Assert.Contains("ADR-0001", block);
        Assert.Contains("ADR-0002", block);
        Assert.Contains("Apache Kafka para eventos asíncronos", block);
        Assert.DoesNotContain("Índice compacto", block);
    }

    [Fact]
    public void BuildContextBlock_UsesCompactIndexAndBm25Ranking_WhenAboveMaxChars()
    {
        var dir = CreateTempDir();
        var filler = new string('x', 900);

        File.WriteAllText(
            Path.Combine(dir, "0001-storage-sqlite.md"),
            $"# ADR-0001: Persistencia SQLite WAL\nEstado: Aceptada\n\n## Decisión\nUsar SQLite en modo WAL para almacenamiento local sin servidor.\n\n{filler}\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(dir, "0002-wasapi-audio.md"),
            $"# ADR-0002: Captura WASAPI Process Loopback\nEstado: Aceptada\n\n## Decisión\nCapturar exclusivamente el árbol de procesos ms-teams con WASAPI Process Loopback en Windows.\n\n{filler}\n",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(dir, "0003-llm-streaming.md"),
            $"# ADR-0003: Streaming SSE OpenAI\nEstado: Aceptada\n\n## Decisión\nUsar Server-Sent Events para emitir tokens en vivo al frontend.\n\n{filler}\n",
            Encoding.UTF8);

        // Force compact index + BM25 top-1 mode.
        var store = new AdrStore(dir, fullInjectMaxChars: 1200, topK: 1);

        var ranked = store.Search("captura audio WASAPI process loopback ms-teams", topK: 3);
        Assert.Equal(3, ranked.Count);
        Assert.Equal("ADR-0002", ranked[0].Doc.AdrId);
        Assert.True(ranked[0].Score > ranked[1].Score);

        var block = store.BuildContextBlock("WASAPI process loopback ms-teams");
        Assert.Contains("Índice compacto de todos los ADRs (3 totales)", block);
        Assert.Contains("ADRs más relevantes en detalle (top 1)", block);
        // All 3 appear in compact index, but only ADR-0002 full detail block appears after the detail header.
        var detailSplit = block.Split("ADRs más relevantes en detalle");
        Assert.Equal(2, detailSplit.Length);
        Assert.Contains("[ADR-0002]", detailSplit[1]);
        Assert.DoesNotContain("[ADR-0001]", detailSplit[1]);
        Assert.DoesNotContain("[ADR-0003]", detailSplit[1]);
    }

    [Fact]
    public void Reload_MissingDirectory_ReturnsZeroAndGuidanceMessage()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"tc-missing-{Guid.NewGuid():N}");
        var store = new AdrStore(missing);

        Assert.Empty(store.Docs);
        Assert.Equal(0, store.TotalChars);
        Assert.Contains("No hay ADRs cargados", store.BuildContextBlock("consulta"));
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
