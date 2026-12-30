using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Audio;

/// <summary>
/// Lightweight OS process snapshot used for root-parent PID selection and deterministic testing.
/// </summary>
public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    string Cmdline = "");

/// <summary>
/// Cross-platform discovery of candidate Teams/browser processes and audio input/monitor devices.
/// Always excludes the current TeamsCopilot process and selects the root parent PID for tree loopback.
/// </summary>
public sealed partial class ProcessDiscovery : IAudioSourceDiscovery
{
    private static readonly HashSet<string> SelfNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "teamscopilot",
        "teams-copilot",
        "teams_copilot",
    };

    private static readonly HashSet<string> TeamsProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-teams",
        "teams",
        "msteams",
        "teams-for-linux",
        "teams_for_linux",
    };

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge",
        "chrome",
        "chromium",
        "chromium-browser",
        "google-chrome",
        "firefox",
        "brave",
        "brave-browser",
        "vivaldi",
        "opera",
    };

    [GeneratedRegex(@"(?<ch>\d+)ch\s+(?<rate>\d+)Hz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PulseSampleSpecRegex();

    public IReadOnlyList<ProcessCandidate> ListTeamsProcesses(string preferredName = "")
    {
        var snapshots = EnumerateProcesses();
        return SelectCandidates(snapshots, Environment.ProcessId, preferredName);
    }

    public int? FindTargetPid(string processName)
    {
        var snapshots = EnumerateProcesses();
        var target = string.IsNullOrWhiteSpace(processName)
            ? (OperatingSystem.IsWindows() ? "ms-teams.exe" : "teams-for-linux")
            : processName;
        return SelectRootTargetPid(snapshots, target, Environment.ProcessId);
    }

    public IReadOnlyList<AudioDeviceInfo> ListAudioDevices()
    {
        if (OperatingSystem.IsLinux())
        {
            return ListLinuxAudioDevices();
        }

        if (OperatingSystem.IsWindows())
        {
            return ListWindowsAudioDevices();
        }

        return Array.Empty<AudioDeviceInfo>();
    }

    /// <summary>
    /// Pure selection logic for candidate Teams &amp; browser processes (testable on any OS).
    /// Always excludes <paramref name="selfPid"/> and any process named TeamsCopilot / teams-copilot.
    /// </summary>
    public static IReadOnlyList<ProcessCandidate> SelectCandidates(
        IEnumerable<ProcessSnapshot> snapshots,
        int selfPid,
        string preferredName = "")
    {
        var list = snapshots.Where(p => p.Pid > 0 && !IsSelfProcess(p, selfPid)).ToList();
        var normPreferred = NormalizeProcName(preferredName);

        // Group by normalized name to identify root parent processes for each executable family.
        var matchingByName = list
            .GroupBy(p => NormalizeProcName(p.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Pid).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        var candidates = new List<(ProcessCandidate Candidate, int Priority, bool IsRoot)>();

        foreach (var proc in list)
        {
            var normName = NormalizeProcName(proc.Name);
            var isPreferred = !string.IsNullOrEmpty(normPreferred) &&
                              (normName.Equals(normPreferred, StringComparison.OrdinalIgnoreCase) ||
                               proc.Cmdline.Contains(normPreferred, StringComparison.OrdinalIgnoreCase));

            var isTeams = TeamsProcessNames.Contains(normName) ||
                          (normName.Equals("electron", StringComparison.OrdinalIgnoreCase) &&
                           proc.Cmdline.Contains("teams", StringComparison.OrdinalIgnoreCase));
            var isBrowser = BrowserProcessNames.Contains(normName);

            if (!isPreferred && !isTeams && !isBrowser)
            {
                continue;
            }

            var category = isTeams || (isPreferred && !isBrowser) ? "teams" : "browser";
            var sameNamePids = matchingByName.TryGetValue(normName, out var pids) ? pids : null;
            var isRoot = sameNamePids is null || !sameNamePids.Contains(proc.ParentPid);

            // Only emit root processes for browsers to avoid flooding the UI with 40 renderer tabs.
            if (category == "browser" && !isRoot && !isPreferred)
            {
                continue;
            }

            var priority = 0;
            if (isPreferred) priority += 100;
            if (category == "teams") priority += 50;
            if (isRoot) priority += 20;

            var hint = BuildCmdlineHint(proc.Cmdline);
            candidates.Add((
                new ProcessCandidate(
                    Pid: proc.Pid,
                    Name: proc.Name,
                    Category: category,
                    CmdlineHint: hint,
                    IsRecommended: false),
                priority,
                isRoot));
        }

        var ordered = candidates
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Candidate.Pid)
            .ToList();

        var recommendedMarked = false;
        var results = new List<ProcessCandidate>(ordered.Count);
        foreach (var item in ordered)
        {
            var markRecommended = !recommendedMarked && item.Candidate.Category == "teams" && item.IsRoot;
            if (markRecommended)
            {
                recommendedMarked = true;
            }

            results.Add(markRecommended
                ? item.Candidate with { IsRecommended = true }
                : item.Candidate);
        }

        return results;
    }

    /// <summary>
    /// Selects the root parent PID for <paramref name="processName"/> from a process snapshot.
    /// Crucial for Windows WASAPI PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE, where targeting
    /// the root parent captures the entire child process tree (including WebView2 audio renderers).
    /// Always excludes <paramref name="selfPid"/> and any TeamsCopilot process.
    /// </summary>
    public static int? SelectRootTargetPid(
        IEnumerable<ProcessSnapshot> snapshots,
        string processName,
        int selfPid)
    {
        var normTarget = NormalizeProcName(processName);
        if (string.IsNullOrEmpty(normTarget))
        {
            return null;
        }

        var matches = new List<ProcessSnapshot>();
        foreach (var proc in snapshots)
        {
            if (proc.Pid <= 0 || IsSelfProcess(proc, selfPid))
            {
                continue;
            }

            var normName = NormalizeProcName(proc.Name);
            if (normName.Equals(normTarget, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(proc);
                continue;
            }

            // Handle Linux wrapper processes (e.g., electron running teams-for-linux).
            if (normName.Equals("electron", StringComparison.OrdinalIgnoreCase) &&
                proc.Cmdline.Contains(normTarget, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(proc);
            }
        }

        if (matches.Count == 0)
        {
            return null;
        }

        var matchingPids = matches.Select(m => m.Pid).ToHashSet();

        // Root parent: a matching process whose ParentPid is NOT itself one of the matching PIDs.
        var roots = matches
            .Where(m => !matchingPids.Contains(m.ParentPid))
            .OrderBy(m => m.Pid)
            .ToList();

        if (roots.Count > 0)
        {
            return roots[0].Pid;
        }

        // Fallback if parent graph is cyclic or incomplete: lowest PID.
        return matches.Min(m => m.Pid);
    }

    /// <summary>
    /// Returns true if the snapshot is the current process or any TeamsCopilot executable.
    /// </summary>
    public static bool IsSelfProcess(ProcessSnapshot proc, int selfPid)
    {
        if (proc.Pid == selfPid)
        {
            return true;
        }

        var norm = NormalizeProcName(proc.Name);
        if (SelfNames.Contains(norm))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(proc.Cmdline) &&
            (proc.Cmdline.Contains("TeamsCopilot", StringComparison.OrdinalIgnoreCase) ||
             proc.Cmdline.Contains("teams-copilot", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static string NormalizeProcName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = Path.GetFileName(name.Trim());
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }
        return trimmed.Trim();
    }

    /// <summary>
    /// Returns all descendant PIDs of <paramref name="rootPid"/> (including <paramref name="rootPid"/> itself).
    /// Used on Linux to match PipeWire/PulseAudio audio streams created by Teams child renderer processes.
    /// </summary>
    internal static HashSet<int> GetProcessTreePids(int rootPid)
    {
        var result = new HashSet<int> { rootPid };
        var snapshots = EnumerateProcesses();
        var byParent = snapshots
            .GroupBy(s => s.ParentPid)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Pid).ToList());

        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!byParent.TryGetValue(current, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (result.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return result;
    }

    private static string BuildCmdlineHint(string cmdline)
    {
        if (string.IsNullOrWhiteSpace(cmdline))
        {
            return string.Empty;
        }

        var compact = cmdline.Replace('\0', ' ').Trim();
        return compact.Length <= 120 ? compact : compact[..120] + "...";
    }

    internal static IReadOnlyList<ProcessSnapshot> EnumerateProcesses()
    {
        if (OperatingSystem.IsLinux())
        {
            return EnumerateLinuxProcFs();
        }

        if (OperatingSystem.IsWindows())
        {
            return EnumerateWindowsToolhelp();
        }

        return EnumerateFallbackManaged();
    }

    private static IReadOnlyList<ProcessSnapshot> EnumerateLinuxProcFs()
    {
        var list = new List<ProcessSnapshot>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var leaf = Path.GetFileName(dir);
                if (!int.TryParse(leaf, out var pid) || pid <= 0)
                {
                    continue;
                }

                try
                {
                    var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                    var openParen = stat.IndexOf('(');
                    var closeParen = stat.LastIndexOf(')');
                    if (openParen < 0 || closeParen <= openParen)
                    {
                        continue;
                    }

                    var comm = stat.Substring(openParen + 1, closeParen - openParen - 1);
                    var rest = stat.Substring(closeParen + 1).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var ppid = rest.Length >= 2 && int.TryParse(rest[1], out var parsedPpid) ? parsedPpid : 0;

                    var cmdline = string.Empty;
                    var cmdPath = Path.Combine(dir, "cmdline");
                    if (File.Exists(cmdPath))
                    {
                        cmdline = File.ReadAllText(cmdPath).Replace('\0', ' ').Trim();
                    }

                    list.Add(new ProcessSnapshot(pid, ppid, comm, cmdline));
                }
                catch
                {
                    // Process may have exited between listing and reading.
                }
            }
        }
        catch
        {
            return EnumerateFallbackManaged();
        }

        return list;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<ProcessSnapshot> EnumerateWindowsToolhelp()
    {
        var list = new List<ProcessSnapshot>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return EnumerateFallbackManaged();
        }

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    list.Add(new ProcessSnapshot(
                        Pid: unchecked((int)entry.th32ProcessID),
                        ParentPid: unchecked((int)entry.th32ParentProcessID),
                        Name: entry.szExeFile ?? string.Empty));
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return list;
    }

    private static IReadOnlyList<ProcessSnapshot> EnumerateFallbackManaged()
    {
        var list = new List<ProcessSnapshot>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                list.Add(new ProcessSnapshot(p.Id, 0, p.ProcessName));
            }
            catch
            {
                // Ignore inaccessible processes.
            }
            finally
            {
                p.Dispose();
            }
        }
        return list;
    }

    private static IReadOnlyList<AudioDeviceInfo> ListLinuxAudioDevices()
    {
        var devices = new List<AudioDeviceInfo>();
        var defaultSource = RunCommandOutput("pactl", "get-default-source")?.Trim() ?? string.Empty;

        var sourcesOutput = RunCommandOutput("pactl", "list short sources");
        if (!string.IsNullOrWhiteSpace(sourcesOutput))
        {
            foreach (var rawLine in sourcesOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var cols = rawLine.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length < 2)
                {
                    continue;
                }

                var name = cols[1].Trim();
                var sampleSpec = cols.Length >= 4 ? cols[3] : string.Empty;
                var (channels, rate) = ParsePulseSampleSpec(sampleSpec);
                var isMonitor = name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase);

                devices.Add(new AudioDeviceInfo(
                    Id: name,
                    Name: isMonitor ? $"{name} (monitor)" : name,
                    Kind: isMonitor ? "monitor" : "input",
                    Channels: channels,
                    SampleRate: rate,
                    IsDefault: !string.IsNullOrEmpty(defaultSource) &&
                               name.Equals(defaultSource, StringComparison.OrdinalIgnoreCase)));
            }
        }

        // Also inspect active PulseAudio/PipeWire sink-inputs so per-app streams are visible.
        var sinkInputsOutput = RunCommandOutput("pactl", "list sink-inputs");
        if (!string.IsNullOrWhiteSpace(sinkInputsOutput))
        {
            foreach (var stream in ParsePulseSinkInputs(sinkInputsOutput))
            {
                if (stream.Pid == Environment.ProcessId)
                {
                    continue;
                }

                devices.Add(new AudioDeviceInfo(
                    Id: $"sink-input:{stream.Index}",
                    Name: $"Stream #{stream.Index}: {stream.AppName} (PID {stream.Pid})",
                    Kind: "monitor",
                    Channels: stream.Channels,
                    SampleRate: stream.SampleRate,
                    IsDefault: false));
            }
        }

        return devices;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<AudioDeviceInfo> ListWindowsAudioDevices()
    {
        var devices = new List<AudioDeviceInfo>();

        // Enumerate standard WinMM microphone/input devices.
        devices.AddRange(WindowsWaveInCapture.EnumerateInputDevices());

        // Expose virtual process loopback capability entry as monitor option.
        devices.Add(new AudioDeviceInfo(
            Id: "wasapi:process-loopback",
            Name: "Windows WASAPI Process Loopback (Teams)",
            Kind: "monitor",
            Channels: 2,
            SampleRate: 48000,
            IsDefault: true));

        return devices;
    }

    internal sealed record PulseSinkInput(
        int Index,
        int Pid,
        string AppName,
        string BinaryName,
        string PipeWireNodeSerial,
        int Channels,
        int SampleRate);

    internal static IReadOnlyList<PulseSinkInput> ParsePulseSinkInputs(string pactlOutput)
    {
        var results = new List<PulseSinkInput>();
        if (string.IsNullOrWhiteSpace(pactlOutput))
        {
            return results;
        }

        int currentIdx = -1;
        int pid = 0;
        string appName = string.Empty;
        string binary = string.Empty;
        string nodeSerial = string.Empty;
        int channels = 2;
        int sampleRate = 48000;

        void Commit()
        {
            if (currentIdx >= 0)
            {
                results.Add(new PulseSinkInput(
                    Index: currentIdx,
                    Pid: pid,
                    AppName: string.IsNullOrWhiteSpace(appName) ? binary : appName,
                    BinaryName: binary,
                    PipeWireNodeSerial: nodeSerial,
                    Channels: channels,
                    SampleRate: sampleRate));
            }
        }

        foreach (var raw in pactlOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Sink Input #", StringComparison.OrdinalIgnoreCase))
            {
                Commit();
                var idxStr = line["Sink Input #".Length..].Trim();
                currentIdx = int.TryParse(idxStr, out var parsed) ? parsed : -1;
                pid = 0;
                appName = string.Empty;
                binary = string.Empty;
                nodeSerial = string.Empty;
                channels = 2;
                sampleRate = 48000;
            }
            else if (line.StartsWith("Sample Specification:", StringComparison.OrdinalIgnoreCase))
            {
                (channels, sampleRate) = ParsePulseSampleSpec(line);
            }
            else if (line.StartsWith("application.process.id =", StringComparison.OrdinalIgnoreCase))
            {
                var val = Unquote(line[(line.IndexOf('=') + 1)..]);
                if (int.TryParse(val, out var parsedPid)) pid = parsedPid;
            }
            else if (line.StartsWith("application.name =", StringComparison.OrdinalIgnoreCase))
            {
                appName = Unquote(line[(line.IndexOf('=') + 1)..]);
            }
            else if (line.StartsWith("application.process.binary =", StringComparison.OrdinalIgnoreCase))
            {
                binary = Unquote(line[(line.IndexOf('=') + 1)..]);
            }
            else if (line.StartsWith("object.serial =", StringComparison.OrdinalIgnoreCase))
            {
                nodeSerial = Unquote(line[(line.IndexOf('=') + 1)..]);
            }
        }

        Commit();
        return results;
    }

    internal static string? RunCommandOutput(string fileName, string arguments, int timeoutMs = 2000)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            if (!proc.Start())
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private static (int Channels, int SampleRate) ParsePulseSampleSpec(string spec)
    {
        var match = PulseSampleSpecRegex().Match(spec);
        if (match.Success &&
            int.TryParse(match.Groups["ch"].Value, out var ch) &&
            int.TryParse(match.Groups["rate"].Value, out var rate))
        {
            return (Math.Max(1, ch), Math.Max(8000, rate));
        }

        return (2, 48000);
    }

    private static string Unquote(string value) => value.Trim().Trim('"');

    #region Windows Toolhelp32 P/Invoke

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion
}
