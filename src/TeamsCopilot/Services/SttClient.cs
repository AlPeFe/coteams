using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Services;

/// <summary>
/// HTTP client for CrispASR OpenAI-compatible /health and /v1/audio/transcriptions endpoints.
/// </summary>
public sealed class SttClient : ISttClient
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public string BaseUrl { get; }
    public string ApiKey { get; }
    public string Model { get; }

    public SttClient(
        string baseUrl = "http://127.0.0.1:8081",
        string apiKey = "",
        string model = "cohere-transcribe-2-nano-q8_0.gguf",
        double timeoutSec = 60.0,
        HttpMessageHandler? handler = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        ApiKey = apiKey;
        Model = model;
        _http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(timeoutSec);
        _ownsClient = true;
    }

    public SttClient(
        HttpClient httpClient,
        string baseUrl = "http://127.0.0.1:8081",
        string apiKey = "",
        string model = "cohere-transcribe-2-nano-q8_0.gguf")
    {
        _http = httpClient;
        BaseUrl = baseUrl.TrimEnd('/');
        ApiKey = apiKey;
        Model = model;
        _ownsClient = false;
    }

    public async Task<SttHealthResult> HealthAsync(CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/health");
            AddAuth(req);
            using var resp = await _http.SendAsync(req, cts.Token);
            if ((int)resp.StatusCode == 200)
            {
                string? backend = null;
                var body = await resp.Content.ReadAsStringAsync(cts.Token);
                if (!string.IsNullOrWhiteSpace(body))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                            doc.RootElement.TryGetProperty("backend", out var bProp))
                        {
                            backend = bProp.GetString();
                        }
                    }
                    catch (JsonException)
                    {
                        // Non-JSON 200 health body is still healthy.
                    }
                }

                return new SttHealthResult(Ok: true, Url: BaseUrl, Backend: backend);
            }

            return new SttHealthResult(Ok: false, Url: BaseUrl, StatusCode: (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            return new SttHealthResult(Ok: false, Url: BaseUrl, Error: ex.Message);
        }
    }

    public async Task<TranscriptionResult> TranscribeAsync(
        byte[] wavBytes,
        string language = "auto",
        string responseFormat = "verbose_json",
        CancellationToken cancellationToken = default)
    {
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "chunk.wav");
        content.Add(new StringContent(Model), "model");
        content.Add(new StringContent(responseFormat), "response_format");
        content.Add(new StringContent("0.0"), "temperature");

        var lang = language.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(lang) && lang != "auto")
        {
            content.Add(new StringContent(lang), "language");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v1/audio/transcriptions")
        {
            Content = content,
        };
        AddAuth(req);

        using var resp = await _http.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (string.Equals(responseFormat, "text", StringComparison.OrdinalIgnoreCase))
        {
            return new TranscriptionResult(Text: body.Trim());
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement.Clone();

        var text = root.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String
            ? (textProp.GetString() ?? "").Trim()
            : "";

        var detectedLang = lang != "auto" ? lang : "";
        if (root.TryGetProperty("language", out var langProp) && langProp.ValueKind == JsonValueKind.String)
        {
            detectedLang = langProp.GetString() ?? detectedLang;
        }

        var duration = 0.0;
        if (root.TryGetProperty("duration", out var durProp))
        {
            if (durProp.ValueKind == JsonValueKind.Number && durProp.TryGetDouble(out var d))
            {
                duration = d;
            }
            else if (durProp.ValueKind == JsonValueKind.String &&
                     double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d2))
            {
                duration = d2;
            }
        }

        return new TranscriptionResult(
            Text: text,
            Language: detectedLang,
            DurationSec: duration,
            Raw: root);
    }

    private void AddAuth(HttpRequestMessage req)
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}

/// <summary>
/// Optionally spawns and stops a local CrispASR HTTP server process on Windows or Linux.
/// </summary>
public sealed class CrispAsrProcessManager : IDisposable
{
    private readonly string _binaryPath;
    private readonly string _modelPath;
    private readonly string _sttUrl;
    private readonly int _threads;
    private readonly string _transcriptMode;
    private Process? _proc;

    public CrispAsrProcessManager(
        string binaryPath,
        string modelPath,
        string sttUrl = "http://127.0.0.1:8081",
        int threads = 4,
        string transcriptMode = "clean")
    {
        _binaryPath = binaryPath;
        _modelPath = modelPath;
        _sttUrl = sttUrl;
        _threads = threads;
        _transcriptMode = transcriptMode;
    }

    public (bool Ok, string Message) Start()
    {
        if (!File.Exists(_binaryPath))
        {
            return (false, $"Binario CrispASR no encontrado: {_binaryPath}");
        }

        if (!File.Exists(_modelPath))
        {
            return (false, $"Modelo GGUF no encontrado: {_modelPath}");
        }

        var host = "127.0.0.1";
        var port = 8081;
        if (Uri.TryCreate(_sttUrl, UriKind.Absolute, out var uri))
        {
            if (!string.IsNullOrWhiteSpace(uri.Host))
            {
                host = uri.Host;
            }
            if (!uri.IsDefaultPort && uri.Port > 0)
            {
                port = uri.Port;
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = _binaryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--server");
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add(_modelPath);
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add(host);
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(_threads.ToString(CultureInfo.InvariantCulture));

        if (string.Equals(_transcriptMode, "clean", StringComparison.OrdinalIgnoreCase) &&
            !psi.Environment.ContainsKey("CRISPASR_COHERE_V2_CLEAN"))
        {
            psi.Environment["CRISPASR_COHERE_V2_CLEAN"] = "1";
        }

        try
        {
            var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "No se pudo arrancar CrispASR.");
            }

            // Drain stdout/stderr asynchronously so buffers never stall the child process.
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            _proc = proc;
            return (true, $"CrispASR iniciado (PID {proc.Id})");
        }
        catch (Exception ex)
        {
            return (false, $"No se pudo arrancar CrispASR: {ex.Message}");
        }
    }

    public void Stop()
    {
        var proc = _proc;
        _proc = null;
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch
        {
            // Ignore shutdown races.
        }
        finally
        {
            proc.Dispose();
        }
    }

    public void Dispose() => Stop();
}
