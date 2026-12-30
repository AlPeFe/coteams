using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Coteams.Configuration;

namespace Coteams.Services;

public sealed record LocalModelOptionDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("family")] string Family,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("size_mb")] int SizeMb,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("is_default")] bool IsDefault,
    [property: JsonPropertyName("installed")] bool Installed);

public sealed record LocalModelStatusDto(
    [property: JsonPropertyName("binary_installed")] bool BinaryInstalled,
    [property: JsonPropertyName("model_installed")] bool ModelInstalled,
    [property: JsonPropertyName("silero_installed")] bool SileroInstalled,
    [property: JsonPropertyName("all_installed")] bool AllInstalled,
    [property: JsonPropertyName("binary_path")] string BinaryPath,
    [property: JsonPropertyName("model_path")] string ModelPath,
    [property: JsonPropertyName("active_model_id")] string ActiveModelId,
    [property: JsonPropertyName("default_model_file")] string DefaultModelFile,
    [property: JsonPropertyName("default_model_size_mb")] int DefaultModelSizeMb,
    [property: JsonPropertyName("install_in_progress")] bool InstallInProgress,
    [property: JsonPropertyName("catalog")] IReadOnlyList<LocalModelOptionDto> Catalog);

public sealed record InstallProgressEvent(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("percent")] int Percent,
    [property: JsonPropertyName("done")] bool Done = false,
    [property: JsonPropertyName("error")] string? Error = null);

public sealed record LocalModelSpec(
    string Id,
    string Label,
    string Family,
    string FileName,
    string DownloadUrl,
    int SizeMb,
    string Description,
    bool IsDefault = false);

/// <summary>
/// Downloads and manages local CrispASR speech-to-text models (Cohere Transcribe 2 Nano &amp; NVIDIA Parakeet v3 GGUF)
/// plus Silero VAD directly from inside Coteams with live streaming progress.
/// </summary>
public sealed class LocalModelInstaller
{
    public const string CrispAsrVersion = "v0.8.61";
    public const string DefaultModelId = "cohere-q5_k";
    private const string SileroUrl = "https://github.com/snakers4/silero-vad/raw/master/src/silero_vad/data/silero_vad.onnx";

    public static readonly IReadOnlyList<LocalModelSpec> Catalog =
    [
        new(
            Id: "cohere-q5_k",
            Label: "Cohere Nano Q5_K · Recomendado (~339 MB)",
            Family: "cohere",
            FileName: "cohere-transcribe-2-nano-q5_k.gguf",
            DownloadUrl: "https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q5_k.gguf",
            SizeMb: 339,
            Description: "Mejor precisión en Dev (5.0%), reuniones (8.9%), llamadas (6.1%) y español (2.3%). 14 idiomas.",
            IsDefault: true),
        new(
            Id: "cohere-q8_0",
            Label: "Cohere Nano Q8_0 · Máxima precisión (~504 MB)",
            Family: "cohere",
            FileName: "cohere-transcribe-2-nano-q8_0.gguf",
            DownloadUrl: "https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q8_0.gguf",
            SizeMb: 504,
            Description: "Cuantización Q8_0 de máxima fidelidad para Cohere Transcribe 2 Nano. 14 idiomas."),
        new(
            Id: "cohere-q4_k",
            Label: "Cohere Nano Q4_K · Mínimo (~283 MB)",
            Family: "cohere",
            FileName: "cohere-transcribe-2-nano-q4_k.gguf",
            DownloadUrl: "https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/cohere-transcribe-2-nano-q4_k.gguf",
            SizeMb: 283,
            Description: "Peso mínimo en disco y RAM para portátiles muy ajustados. 14 idiomas."),
        new(
            Id: "parakeet-v3-q8_0",
            Label: "Parakeet v3 Q8_0 · 4× más rápido · 25 idiomas UE (~674 MB)",
            Family: "parakeet",
            FileName: "parakeet-tdt-0.6b-v3-q8_0.gguf",
            DownloadUrl: "https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/parakeet-tdt-0.6b-v3-q8_0.gguf",
            SizeMb: 674,
            Description: "NVIDIA Parakeet TDT 0.6B v3: ultra-rápido en CPU (25x RT) y 25 idiomas europeos (incl. RU/UK)."),
        new(
            Id: "parakeet-v3-q5_0",
            Label: "Parakeet v3 Q5_0 · Rápido y ligero · 25 idiomas UE (~470 MB)",
            Family: "parakeet",
            FileName: "parakeet-tdt-0.6b-v3-q5_0.gguf",
            DownloadUrl: "https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/parakeet-tdt-0.6b-v3-q5_0.gguf",
            SizeMb: 470,
            Description: "NVIDIA Parakeet TDT 0.6B v3 compacto con menor uso de disco y RAM. 25 idiomas europeos."),
    ];

    private readonly SemaphoreSlim _installGate = new(1, 1);
    private volatile bool _inProgress;

    public bool IsInstallInProgress => _inProgress;

    public static LocalModelSpec ResolveModelSpec(string? modelIdOrQuant)
    {
        var key = (modelIdOrQuant ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key))
        {
            return Catalog[0];
        }

        // Exact ID or filename match
        foreach (var item in Catalog)
        {
            if (item.Id.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                item.FileName.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        // Legacy quant aliases & short family names
        return key switch
        {
            "q8_0" => Catalog[1],
            "q4_k" => Catalog[2],
            "q5_k" or "cohere" => Catalog[0],
            "parakeet" or "parakeet-v3" => Catalog[3],
            "parakeet-q5" or "parakeet-q5_0" => Catalog[4],
            _ => Catalog[0],
        };
    }

    public static LocalModelSpec? FindSpecByPath(string? modelPath)
    {
        var fileName = Path.GetFileName(modelPath ?? "");
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        return Catalog.FirstOrDefault(m => m.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    public LocalModelStatusDto GetStatus(AppSettings settings)
    {
        var binPath = settings.ResolveCrispAsrBin();
        var binaryInstalled = !string.IsNullOrWhiteSpace(binPath) && File.Exists(binPath);

        var modelPath = settings.CrispAsrModelPath;
        var modelsDir = Path.GetDirectoryName(Path.GetFullPath(string.IsNullOrWhiteSpace(modelPath)
            ? "./models/cohere-transcribe-2-nano-q5_k.gguf"
            : modelPath));
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            modelsDir = Path.GetFullPath("./models");
        }

        var modelInstalled = !string.IsNullOrWhiteSpace(modelPath) &&
                             File.Exists(modelPath) &&
                             new FileInfo(modelPath).Length > 10 * 1024 * 1024;

        var sileroInstalled = !string.IsNullOrWhiteSpace(settings.SileroVadOnnx) &&
                              File.Exists(settings.SileroVadOnnx) &&
                              new FileInfo(settings.SileroVadOnnx).Length > 100 * 1024;

        var activeSpec = FindSpecByPath(modelPath) ?? Catalog[0];
        var defaultFile = string.IsNullOrWhiteSpace(Path.GetFileName(modelPath))
            ? activeSpec.FileName
            : Path.GetFileName(modelPath);

        var catalogDtos = Catalog.Select(spec =>
        {
            var candidatePath = Path.Combine(modelsDir, spec.FileName);
            var isInstalled = File.Exists(candidatePath) && new FileInfo(candidatePath).Length > 10 * 1024 * 1024;
            return new LocalModelOptionDto(
                Id: spec.Id,
                Label: spec.Label,
                Family: spec.Family,
                FileName: spec.FileName,
                SizeMb: spec.SizeMb,
                Description: spec.Description,
                IsDefault: spec.IsDefault,
                Installed: isInstalled);
        }).ToList();

        return new LocalModelStatusDto(
            BinaryInstalled: binaryInstalled,
            ModelInstalled: modelInstalled,
            SileroInstalled: sileroInstalled,
            AllInstalled: binaryInstalled && modelInstalled,
            BinaryPath: binPath ?? Path.Combine(".", "bin", OperatingSystem.IsWindows() ? "crispasr.exe" : "crispasr"),
            ModelPath: modelPath,
            ActiveModelId: activeSpec.Id,
            DefaultModelFile: defaultFile,
            DefaultModelSizeMb: activeSpec.SizeMb,
            InstallInProgress: _inProgress,
            Catalog: catalogDtos);
    }

    public async Task<(bool Ok, string ModelPath, string ModelFile, string? Error)> InstallDefaultAsync(
        AppSettings settings,
        string? modelIdOrQuant,
        Func<InstallProgressEvent, Task> onProgress,
        CancellationToken ct = default)
    {
        if (!await _installGate.WaitAsync(0, ct))
        {
            var err = "Ya hay una descarga de modelo local en curso.";
            await onProgress(new InstallProgressEvent("busy", err, 0, Done: true, Error: err));
            return (false, settings.CrispAsrModelPath, Path.GetFileName(settings.CrispAsrModelPath), err);
        }

        _inProgress = true;
        try
        {
            var spec = ResolveModelSpec(modelIdOrQuant);
            var modelsDir = Path.GetDirectoryName(Path.GetFullPath(settings.CrispAsrModelPath));
            if (string.IsNullOrWhiteSpace(modelsDir))
            {
                modelsDir = Path.GetFullPath("./models");
            }
            Directory.CreateDirectory(modelsDir);

            var binDir = Path.GetFullPath("./bin");
            Directory.CreateDirectory(binDir);

            var targetModelPath = Path.Combine(modelsDir, spec.FileName);
            var relModelPath = $"./models/{spec.FileName}";

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Coteams/1.0");

            // 1. CrispASR binary (0% -> 20%)
            var existingBin = settings.ResolveCrispAsrBin();
            if (string.IsNullOrWhiteSpace(existingBin))
            {
                var (binUrl, isZip, archLabel) = ResolveCrispAsrAsset();
                await onProgress(new InstallProgressEvent("binary", $"Descargando motor local CrispASR ({archLabel})...", 4));

                var archiveTmp = Path.Combine(binDir, isZip ? "crispasr.zip.part" : "crispasr.tar.gz.part");
                try
                {
                    await DownloadFileAsync(http, binUrl, archiveTmp, async frac =>
                    {
                        var pct = 4 + (int)Math.Round(frac * 14);
                        await onProgress(new InstallProgressEvent("binary", $"Descargando CrispASR ({archLabel})... {Math.Round(frac * 100)}%", pct));
                    }, ct);

                    await onProgress(new InstallProgressEvent("binary", "Extrayendo motor CrispASR...", 19));
                    if (isZip)
                    {
                        ExtractCrispAsrZip(archiveTmp, binDir);
                    }
                    else
                    {
                        ExtractCrispAsrTarGz(archiveTmp, binDir);
                    }
                }
                finally
                {
                    TryDelete(archiveTmp);
                }
            }
            else
            {
                await onProgress(new InstallProgressEvent("binary", "Motor local CrispASR ya instalado.", 20));
            }

            // 2. Selected GGUF model (20% -> 92%)
            if (!File.Exists(targetModelPath) || new FileInfo(targetModelPath).Length < 10 * 1024 * 1024)
            {
                var friendlyName = spec.Family == "parakeet" ? "Parakeet v3" : "Cohere Transcribe 2 Nano";
                await onProgress(new InstallProgressEvent("model", $"Descargando {friendlyName} (~{spec.SizeMb} MB)...", 21));

                var lastReportedPct = 21;
                await DownloadFileAsync(http, spec.DownloadUrl, targetModelPath, async frac =>
                {
                    var pct = 21 + (int)Math.Round(frac * 71);
                    if (pct > lastReportedPct)
                    {
                        lastReportedPct = pct;
                        var mbDone = Math.Round(frac * spec.SizeMb);
                        await onProgress(new InstallProgressEvent("model", $"Descargando {friendlyName} ({mbDone} / {spec.SizeMb} MB)...", pct));
                    }
                }, ct);
            }
            else
            {
                await onProgress(new InstallProgressEvent("model", $"Modelo {spec.FileName} ya disponible.", 92));
            }

            // 3. Silero VAD ONNX (92% -> 96%)
            var sileroPath = Path.GetFullPath(settings.SileroVadOnnx);
            var sileroDir = Path.GetDirectoryName(sileroPath);
            if (!string.IsNullOrWhiteSpace(sileroDir))
            {
                Directory.CreateDirectory(sileroDir);
            }
            if (!File.Exists(sileroPath) || new FileInfo(sileroPath).Length < 100 * 1024)
            {
                await onProgress(new InstallProgressEvent("vad", "Descargando detector de voz Silero VAD (~2 MB)...", 93));
                try
                {
                    await DownloadFileAsync(http, SileroUrl, sileroPath, _ => Task.CompletedTask, ct);
                }
                catch
                {
                    // Silero VAD is optional; RMS fallback works cleanly without it.
                }
            }

            await onProgress(new InstallProgressEvent("starting", "Iniciando servidor local de transcripción...", 97));
            return (true, relModelPath, spec.FileName, null);
        }
        catch (OperationCanceledException)
        {
            const string msg = "Descarga cancelada.";
            await onProgress(new InstallProgressEvent("error", msg, 0, Done: true, Error: msg));
            return (false, settings.CrispAsrModelPath, Path.GetFileName(settings.CrispAsrModelPath), msg);
        }
        catch (Exception ex)
        {
            var msg = $"Error descargando modelo local: {ex.Message}";
            await onProgress(new InstallProgressEvent("error", msg, 0, Done: true, Error: msg));
            return (false, settings.CrispAsrModelPath, Path.GetFileName(settings.CrispAsrModelPath), msg);
        }
        finally
        {
            _inProgress = false;
            _installGate.Release();
        }
    }

    private static (string Url, bool IsZip, string Label) ResolveCrispAsrAsset()
    {
        if (OperatingSystem.IsWindows())
        {
            return (
                $"https://github.com/CrispStrobe/CrispASR/releases/download/{CrispAsrVersion}/crispasr-windows-x86_64-cpu.zip",
                true,
                "Windows x64 CPU");
        }

        if (OperatingSystem.IsLinux())
        {
            if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
            {
                return (
                    $"https://github.com/CrispStrobe/CrispASR/releases/download/{CrispAsrVersion}/crispasr-linux-arm64.tar.gz",
                    false,
                    "Linux arm64");
            }

            var hasAvx512 = false;
            try
            {
                if (File.Exists("/proc/cpuinfo"))
                {
                    hasAvx512 = File.ReadAllText("/proc/cpuinfo").Contains("avx512f", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // Ignore /proc/cpuinfo read errors.
            }

            return hasAvx512
                ? ($"https://github.com/CrispStrobe/CrispASR/releases/download/{CrispAsrVersion}/crispasr-linux-x86_64-avx512.tar.gz", false, "Linux x64 AVX-512")
                : ($"https://github.com/CrispStrobe/CrispASR/releases/download/{CrispAsrVersion}/crispasr-linux-x86_64.tar.gz", false, "Linux x64");
        }

        throw new PlatformNotSupportedException("Descarga automática de CrispASR soportada en Windows y Linux. En macOS usa una API STT externa o compila CrispASR.");
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destPath,
        Func<double, Task> onFraction,
        CancellationToken ct)
    {
        var partPath = $"{destPath}.part.{Guid.NewGuid():N}";
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    if (totalBytes > 0)
                    {
                        await onFraction(Math.Clamp((double)downloaded / totalBytes, 0.0, 1.0));
                    }
                }
            }

            File.Move(partPath, destPath, overwrite: true);
        }
        finally
        {
            TryDelete(partPath);
        }
    }

    private static void ExtractCrispAsrZip(string zipPath, string binDir)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var name = entry.Name;
            if (name.Equals("crispasr.exe", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var outPath = Path.Combine(binDir, name);
                entry.ExtractToFile(outPath, overwrite: true);
            }
        }
    }

    private static void ExtractCrispAsrTarGz(string tarGzPath, string binDir)
    {
        using var fs = File.OpenRead(tarGzPath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);

        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) is not null)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                continue;
            }

            var name = Path.GetFileName(entry.Name);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var isBinary = name.Equals("crispasr", StringComparison.OrdinalIgnoreCase);
            var isLib = name.Contains(".so", StringComparison.OrdinalIgnoreCase);
            if (!isBinary && !isLib)
            {
                continue;
            }

            var outPath = Path.Combine(binDir, name);
            entry.ExtractToFile(outPath, overwrite: true);

            if (isBinary && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    outPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
