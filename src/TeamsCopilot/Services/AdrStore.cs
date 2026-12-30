using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Services;

/// <summary>
/// Recursive Markdown ADR loader, compact indexer, and BM25 retriever.
/// </summary>
public sealed partial class AdrStore
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        // Spanish + English high-frequency stopwords
        "de", "la", "el", "en", "y", "a", "los", "las", "un", "una", "unos", "unas",
        "por", "para", "con", "sin", "que", "se", "su", "sus", "al", "del", "lo",
        "como", "mas", "pero", "si", "no", "o", "u", "es", "son", "ser", "esta",
        "este", "esto", "ese", "esa", "hay", "fue", "han", "the", "and", "for",
        "that", "this", "with", "from", "are", "was", "were", "have", "has", "not",
        "but", "you", "your", "our", "can", "will", "should", "into", "about",
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "readme.md",
        "index.md",
        "template.md",
    };

    private readonly Lock _lock = new();
    private List<AdrDocument> _docs = [];
    private Dictionary<string, int> _docFreqs = new(StringComparer.Ordinal);
    private double _avgLen = 1.0;

    public string AdrDir { get; private set; }
    public int FullInjectMaxChars { get; }
    public int TopK { get; }

    public AdrStore(string? adrDir, int fullInjectMaxChars = 48000, int topK = 5)
    {
        AdrDir = string.IsNullOrWhiteSpace(adrDir) ? "./docs/adr" : adrDir.Trim();
        FullInjectMaxChars = fullInjectMaxChars;
        TopK = topK;
        Reload();
    }

    public IReadOnlyList<AdrDocument> Docs
    {
        get
        {
            lock (_lock)
            {
                return _docs.ToList();
            }
        }
    }

    public int TotalChars
    {
        get
        {
            lock (_lock)
            {
                return _docs.Sum(d => d.Content.Length);
            }
        }
    }

    public int Reload(string? newDir = null)
    {
        lock (_lock)
        {
            if (newDir is not null)
            {
                AdrDir = string.IsNullOrWhiteSpace(newDir) ? "./docs/adr" : newDir.Trim();
            }

            _docs = [];
            _docFreqs = new Dictionary<string, int>(StringComparer.Ordinal);

            if (!Directory.Exists(AdrDir))
            {
                _avgLen = 1.0;
                return 0;
            }

            var rootFull = Path.GetFullPath(AdrDir);
            var files = Directory
                .EnumerateFiles(rootFull, "*.md", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();

            foreach (var filePath in files)
            {
                var fileName = Path.GetFileName(filePath);
                if (SkippedFileNames.Contains(fileName))
                {
                    continue;
                }

                string text;
                try
                {
                    text = File.ReadAllText(filePath, Encoding.UTF8);
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var doc = ExtractAdrFields(filePath, rootFull, text);
                _docs.Add(doc);
                foreach (var tok in doc.Tokens.Distinct(StringComparer.Ordinal))
                {
                    _docFreqs[tok] = _docFreqs.TryGetValue(tok, out var c) ? c + 1 : 1;
                }
            }

            _docs.Sort((a, b) => string.Compare(a.AdrId, b.AdrId, StringComparison.OrdinalIgnoreCase));

            _avgLen = _docs.Count > 0
                ? _docs.Sum(d => d.Tokens.Count) / (double)_docs.Count
                : 1.0;

            return _docs.Count;
        }
    }

    public IReadOnlyList<(AdrDocument Doc, double Score)> Search(string query, int? topK = null)
    {
        lock (_lock)
        {
            if (_docs.Count == 0)
            {
                return [];
            }

            var k = topK ?? TopK;
            var qTokens = Tokenize(query);
            if (qTokens.Count == 0)
            {
                return _docs.Take(k).Select(d => (d, 0.0)).ToList();
            }

            var nDocs = _docs.Count;
            const double k1 = 1.5;
            const double b = 0.75;
            var scored = new List<(AdrDocument Doc, double Score)>(_docs.Count);

            foreach (var doc in _docs)
            {
                var tfMap = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var tok in doc.Tokens)
                {
                    tfMap[tok] = tfMap.TryGetValue(tok, out var c) ? c + 1 : 1;
                }

                var dl = Math.Max(1, doc.Tokens.Count);
                var score = 0.0;
                foreach (var qt in qTokens)
                {
                    if (!tfMap.TryGetValue(qt, out var tf) || tf == 0)
                    {
                        continue;
                    }

                    var df = _docFreqs.TryGetValue(qt, out var dfVal) ? dfVal : 0;
                    var idf = Math.Log(1.0 + (nDocs - df + 0.5) / (df + 0.5));
                    var denom = tf + k1 * (1.0 - b + b * (dl / _avgLen));
                    score += idf * ((tf * (k1 + 1.0)) / denom);
                }

                scored.Add((doc, score));
            }

            return scored
                .OrderByDescending(item => item.Score)
                .Take(k)
                .ToList();
        }
    }

    public string BuildContextBlock(string queryText = "")
    {
        lock (_lock)
        {
            if (_docs.Count == 0)
            {
                return "No hay ADRs cargados en la carpeta configurada. " +
                       "Evalúa basándote en buenas prácticas de arquitectura e indica si falta un ADR.";
            }

            var totalChars = _docs.Sum(d => d.Content.Length);
            if (totalChars <= FullInjectMaxChars)
            {
                var parts = new List<string> { $"### ADRs vigentes ({_docs.Count} documentos completos)" };
                foreach (var doc in _docs)
                {
                    parts.Add(
                        $"\n---\n[{doc.AdrId}] ({doc.Category} · {doc.Status}) — {doc.RelPath}\n{doc.Content}");
                }

                return string.Join('\n', parts);
            }

            var lines = new List<string> { $"### Índice compacto de todos los ADRs ({_docs.Count} totales)" };
            foreach (var doc in _docs)
            {
                lines.Add($"- **{doc.AdrId}** ({doc.Status} · {doc.Category}): {doc.Title} — {doc.DecisionSummary}");
            }

            var hits = Search(queryText, TopK);
            lines.Add($"\n### ADRs más relevantes en detalle (top {hits.Count})");
            foreach (var (doc, _) in hits)
            {
                lines.Add(
                    $"\n---\n[{doc.AdrId}] ({doc.Category} · {doc.Status}) — {doc.RelPath}\n{doc.Content}");
            }

            return string.Join('\n', lines);
        }
    }

    public AdrDocument? GetById(string adrId)
    {
        lock (_lock)
        {
            return _docs.FirstOrDefault(d =>
                string.Equals(d.AdrId, adrId.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<AdrMetadata> MetadataList()
    {
        lock (_lock)
        {
            return _docs.Select(d => new AdrMetadata(
                AdrId: d.AdrId,
                Title: d.Title,
                Status: d.Status,
                Category: d.Category,
                RelPath: d.RelPath,
                DecisionSummary: d.DecisionSummary)).ToList();
        }
    }

    private static AdrDocument ExtractAdrFields(string filePath, string rootFull, string content)
    {
        var rel = Path.GetRelativePath(rootFull, filePath).Replace('\\', '/');
        var parentDir = Path.GetDirectoryName(filePath);
        var parentCat = !string.IsNullOrEmpty(parentDir) &&
                        !string.Equals(Path.GetFullPath(parentDir), rootFull, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(parentDir)
            : "general";

        var stem = Path.GetFileNameWithoutExtension(filePath);
        var h1Match = H1Regex().Match(content);
        var rawTitle = h1Match.Success
            ? h1Match.Groups[1].Value.Trim()
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(stem.Replace('-', ' '));

        string adrId;
        var idMatch = AdrIdRegex().Match(rawTitle);
        if (idMatch.Success)
        {
            adrId = $"ADR-{idMatch.Groups[1].Value.PadLeft(4, '0')}";
        }
        else
        {
            var numPrefix = PrefixNumberRegex().Match(stem);
            adrId = numPrefix.Success
                ? $"ADR-{numPrefix.Groups[1].Value.PadLeft(4, '0')}"
                : stem.ToUpperInvariant();
        }

        var stMatch = StatusRegex().Match(content);
        var status = stMatch.Success
            ? stMatch.Groups[1].Value.Trim(' ', '*', '`', '\r')
            : "Aceptada";

        var catMatch = CategoryRegex().Match(content);
        var category = catMatch.Success
            ? catMatch.Groups[1].Value.Trim(' ', '*', '`', '\r')
            : parentCat;

        string decisionSummary;
        var decMatch = DecisionSectionRegex().Match(content);
        if (decMatch.Success)
        {
            var clean = WhitespaceRegex().Replace(decMatch.Groups[1].Value, " ").Trim();
            decisionSummary = clean.Length <= 280 ? clean : clean[..280];
        }
        else
        {
            var clean = WhitespaceRegex().Replace(content, " ").Trim();
            decisionSummary = clean.Length <= 240 ? clean : clean[..240];
        }

        var trimmed = content.Trim();
        var tokens = Tokenize($"{adrId} {rawTitle} {category} {trimmed}");

        return new AdrDocument(
            AdrId: adrId,
            Title: rawTitle,
            Status: status,
            Category: category,
            DecisionSummary: decisionSummary,
            RelPath: rel,
            Content: trimmed,
            Tokens: tokens);
    }

    public static List<string> Tokenize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var normalized = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        var asciiIsh = sb.ToString();
        var tokens = new List<string>();
        foreach (Match m in TokenRegex().Matches(asciiIsh))
        {
            var tok = m.Value;
            if (!Stopwords.Contains(tok))
            {
                tokens.Add(tok);
            }
        }

        return tokens;
    }

    [GeneratedRegex(@"^#\s+(.+)$", RegexOptions.Multiline)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"\bADR[-_\s]?(\d{1,5})\b", RegexOptions.IgnoreCase)]
    private static partial Regex AdrIdRegex();

    [GeneratedRegex(@"^(\d{1,5})[-_]")]
    private static partial Regex PrefixNumberRegex();

    [GeneratedRegex(@"(?:Estado|Status)\s*:?\*{0,2}\s*([^\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex StatusRegex();

    [GeneratedRegex(@"(?:Tipolog[ií]a|Category|Type)\s*:?\*{0,2}\s*([^\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CategoryRegex();

    [GeneratedRegex(@"^##\s+(?:Decisi[oó]n|Decision)\s*\r?\n+(.+?)(?=\r?\n##\s|\z)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex DecisionSectionRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[a-z0-9][a-z0-9_-]{1,}")]
    private static partial Regex TokenRegex();
}
