using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Coteams.Configuration;

namespace Coteams.Services;

public sealed record LocalModelStatusDto(
    [property: JsonPropertyName("binary_installed")] bool BinaryInstalled,
    [property: JsonPropertyName("model_installed")] bool ModelInstalled,
    [property: JsonPropertyName("silero_installed")] bool SileroInstalled,
    [property: JsonPropertyName("all_installed")] bool AllInstalled,
    [property: JsonPropertyName("binary_path")] string BinaryPath,
    [property: JsonPropertyName("model_path")] string ModelPath,
    [property: JsonPropertyName("default_model_file")] string DefaultModelFile,
    [property: JsonPropertyName("default_model_size_mb")] int DefaultModelSizeMb,
    [property: JsonPropertyName("install_in_progress")] bool InstallInProgress);

public sealed record InstallProgressEvent(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("percent")] int Percent,
    [property: JsonPropertyName("done")] bool Done = false,
    [property: JsonPropertyName("error")] string? Error = null);

/// <summary>
/// Downloads and installs the default local STT bundle (CrispASR binary + Cohere Transcribe 2 Nano GGUF + Silero VAD)
/// directly from inside Coteams with live streaming progress.
/// </summary>
public sealed class LocalModelInstaller
{
    public const string CrispAsrVersion = "v0.8.61";
    private const string SileroUrl = "https://github.com/snakers4/silero-vad/raw/master/src/silero_vad/data/silero_vad.onnx";

    private readonly SemaphoreSlim _installGate = new(1, 1);
    private volatile bool _inProgress;

    public bool IsInstallInProgress => _inProgress;

    public static (string Quant, string FileName, int SizeMb) ResolveQuant(string? quant)
    {
        var q = (quant ?? "q8_0").Trim().ToLowerInvariant();
        return q switch
        {
            "q4_k" => ("q4_k", "cohere-transcribe-2-nano-q4_k.gguf", 284),
            "q5_k" => ("q5_k", "cohere-transcribe-2-nano-q5_k.gguf", 339),
            _ => ("q8_0", "cohere-transcribe-2-nano-q8_0.gguf", 482),
        };
    }

    public LocalModelStatusDto GetStatus(AppSettings settings)
    {
        var binPath = settings.ResolveCrispAsrBin();
        var binaryInstalled = !string.IsNullOrWhiteSpace(binPath) && File.Exists(binPath);

        var modelPath = settings.CrispAsrModelPath;
        var modelInstalled = !string.IsNullOrWhiteSpace(modelPath) &&
                             File.Exists(modelPath) &&
                             new FileInfo(modelPath).Length > 10 * 1024 * 1024;

        var sileroInstalled = !string.IsNullOrWhiteSpace(settings.SileroVadOnnx) &&
                              File.Exists(settings.SileroVadOnnx) &&
                              new FileInfo(settings.SileroVadOnnx).Length > 100 * 1024;

        var defaultFile = Path.GetFileName(modelPath);
        if (string.IsNullOrWhiteSpace(defaultFile))
        {
            defaultFile = "cohere-transcribe-2-nano-q8_0.gguf";
        }

        var sizeMb = defaultFile.Contains("q4_k", StringComparison.OrdinalIgnoreCase) ? 284
            : defaultFile.Contains("q5_k", StringComparison.OrdinalIgnoreCase) ? 339
            : 482;

        return new LocalModelStatusDto(
            BinaryInstalled: binaryInstalled,
            ModelInstalled: modelInstalled,
            SileroInstalled: sileroInstalled,
            AllInstalled: binaryInstalled && modelInstalled,
            BinaryPath: binPath ?? Path.Combine(".", "bin", OperatingSystem.IsWindows() ? "crispasr.exe" : "crispasr"),
            ModelPath: modelPath,
            DefaultModelFile: defaultFile,
            DefaultModelSizeMb: sizeMb,
            InstallInProgress: _inProgress);
    }

    public async Task<(bool Ok, string ModelPath, string ModelFile, string? Error)> InstallDefaultAsync(
        AppSettings settings,
        string? quant,
        Func<InstallProgressEvent, Task> onProgress,
        CancellationToken ct = default)
    {
        if (!await _installGate.WaitAsync(0, ct))
        {
            var err = "Ya hay una descarga del modelo local en curso.";
            await onProgress(new InstallProgressEvent("busy", err, 0, Done: true, Error: err));
            return (false, settings.CrispAsrModelPath, Path.GetFileName(settings.CrispAsrModelPath), err);
        }

        _inProgress = true;
        try
        {
            var (resolvedQuant, modelFile, sizeMb) = ResolveQuant(quant);
            var modelsDir = Path.GetDirectoryName(Path.GetFullPath(settings.CrispAsrModelPath));
            if (string.IsNullOrWhiteSpace(modelsDir))
            {
                modelsDir = Path.GetFullPath("./models");
            }
            Directory.CreateDirectory(modelsDir);

            var binDir = Path.GetFullPath("./bin");
            Directory.CreateDirectory(binDir);

            var targetModelPath = Path.Combine(modelsDir, modelFile);
            var relModelPath = $"./models/{modelFile}";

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

            // 2. Cohere Transcribe 2 Nano GGUF (20% -> 92%)
            if (!File.Exists(targetModelPath) || new FileInfo(targetModelPath).Length < 10 * 1024 * 1024)
            {
                var modelUrl = $"https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/{modelFile}";
                await onProgress(new InstallProgressEvent("model", $"Descargando Cohere Transcribe 2 Nano ({resolvedQuant}, ~{sizeMb} MB)...", 21));

                var lastReportedPct = 21;
                await DownloadFileAsync(http, modelUrl, targetModelPath, async frac =>
                {
                    var pct = 21 + (int)Math.Round(frac * 71);
                    if (pct > lastReportedPct)
                    {
                        lastReportedPct = pct;
                        var mbDone = Math.Round(frac * sizeMb);
                        await onProgress(new InstallProgressEvent("model", $"Descargando Cohere Transcribe 2 Nano ({mbDone} / {sizeMb} MB)...", pct));
                    }
                }, ct);
            }
            else
            {
                await onProgress(new InstallProgressEvent("model", $"Modelo {modelFile} ya disponible.", 92));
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
            return (true, relModelPath, modelFile, null);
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
