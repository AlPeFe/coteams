using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Coteams.Contracts;

namespace Coteams.Audio;

/// <summary>
/// Lightweight OS process snapshot used for root-parent PID selection, Teams Desktop + PWA
/// detection, and deterministic cross-platform unit testing.
/// </summary>
public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    string Cmdline = "",
    string WindowTitle = "");

/// <summary>
/// Cross-platform discovery of Microsoft Teams (Desktop app AND Browser PWA on Windows &amp; Linux)
/// and audio input/monitor devices. Always excludes the current Coteams process and resolves the
/// root parent PID for process-tree audio loopback.
/// </summary>
public sealed partial class ProcessDiscovery : IAudioSourceDiscovery
{
    private static readonly HashSet<string> SelfNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "coteams",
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
        "msedge_proxy",
        "chrome",
        "chrome_proxy",
        "chromium",
        "chromium-browser",
        "google-chrome",
        "firefox",
        "firefox-esr",
        "zen",
        "zen-bin",
        "brave",
        "brave-browser",
        "vivaldi",
        "vivaldi-bin",
        "opera",
    };

    private static readonly string[] BuiltinTeamsPwaCmdlineMarkers =
    [
        "teams.microsoft.com",
        "teams.cloud.microsoft",
        "teams.live.com",
        "cifhbcnohmdccbgoicgdjpfamggdegmo", // Official Microsoft Teams (teams.microsoft.com) Edge/Chrome PWA App ID
        "ompifgpmddkgmclendfeacglnodjjndh", // Official Microsoft Teams v2 (teams.cloud.microsoft) Chromium/Edge PWA App ID
    ];

    private static readonly Lazy<(IReadOnlyList<string> AppIds, IReadOnlySet<string> BrowserNames)> DynamicLinuxTeamsPwaInfo =
        new(DiscoverInstalledLinuxTeamsPwaInfo);

    private static readonly string[] EntertainmentStreamMarkers =
    [
        "youtube",
        "spotify",
        "twitch",
        "netflix",
        "soundcloud",
        "vimeo",
        "disney+",
        "prime video",
        "music",
    ];

    [GeneratedRegex(@"--app-id=([a-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DesktopAppIdRegex();

    [GeneratedRegex(@"^Exec\s*=\s*""?([^""\s]+)""?", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DesktopExecRegex();

    [GeneratedRegex(@"(?<ch>\d+)ch\s+(?<rate>\d+)Hz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PulseSampleSpecRegex();

    public IReadOnlyList<ProcessCandidate> ListTeamsProcesses(string preferredName = "")
    {
        var snapshots = EnumerateProcesses();
        var activeStreams = OperatingSystem.IsLinux()
            ? ParsePulseSinkInputs(RunCommandOutput("pactl", "list sink-inputs") ?? string.Empty)
            : Array.Empty<PulseSinkInput>();
        return SelectCandidates(snapshots, Environment.ProcessId, preferredName, activeStreams);
    }

    public int? FindTargetPid(string processName)
    {
        var snapshots = EnumerateProcesses();
        var activeStreams = OperatingSystem.IsLinux()
            ? ParsePulseSinkInputs(RunCommandOutput("pactl", "list sink-inputs") ?? string.Empty)
            : Array.Empty<PulseSinkInput>();
        return SelectRootTargetPid(snapshots, processName, Environment.ProcessId, activeStreams);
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
    /// Returns true if a process snapshot corresponds to Microsoft Teams running as a Browser PWA
    /// (Edge / Chrome / Chromium / Brave / Firefox) on Windows or Linux.
    /// </summary>
    public static bool IsTeamsPwaProcess(ProcessSnapshot proc)
    {
        var norm = NormalizeProcName(proc.Name);
        if (!BrowserProcessNames.Contains(norm) && !norm.Equals("electron", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(proc.Cmdline))
        {
            foreach (var marker in BuiltinTeamsPwaCmdlineMarkers)
            {
                if (proc.Cmdline.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (OperatingSystem.IsLinux())
            {
                foreach (var appId in DynamicLinuxTeamsPwaInfo.Value.AppIds)
                {
                    if (proc.Cmdline.Contains(appId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            if ((proc.Cmdline.Contains("--app=", StringComparison.OrdinalIgnoreCase) ||
                 proc.Cmdline.Contains("--app-id=", StringComparison.OrdinalIgnoreCase)) &&
                proc.Cmdline.Contains("teams", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(proc.WindowTitle))
        {
            if (proc.WindowTitle.Contains("Microsoft Teams", StringComparison.OrdinalIgnoreCase) ||
                proc.WindowTitle.EndsWith("| Teams", StringComparison.OrdinalIgnoreCase) ||
                proc.WindowTitle.Equals("Teams", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Pure selection logic for candidate Teams Desktop, Teams PWA, and browser processes (testable on any OS).
    /// Always excludes <paramref name="selfPid"/> and any process named Coteams.
    /// </summary>
    public static IReadOnlyList<ProcessCandidate> SelectCandidates(
        IEnumerable<ProcessSnapshot> snapshots,
        int selfPid,
        string preferredName = "",
        IReadOnlyList<PulseSinkInput>? activeStreams = null)
    {
        var list = snapshots.Where(p => p.Pid > 0 && !IsSelfProcess(p, selfPid)).ToList();
        var byPid = list.ToDictionary(p => p.Pid);
        var normPreferred = NormalizeProcName(preferredName);
        if (normPreferred.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            normPreferred = string.Empty;
        }

        // Identify root browser PIDs that host a Teams PWA window/cmdline or an active Teams audio stream.
        var pwaRootPids = new Dictionary<int, string>();
        foreach (var proc in list)
        {
            if (!IsTeamsPwaProcess(proc))
            {
                continue;
            }

            var rootPid = ResolveBrowserFamilyRootPid(proc, byPid);
            var hint = !string.IsNullOrWhiteSpace(proc.WindowTitle)
                ? $"Teams PWA · {proc.WindowTitle}"
                : $"Teams PWA · {BuildCmdlineHint(proc.Cmdline)}";
            pwaRootPids.TryAdd(rootPid, hint);
        }

        // On Linux, also detect active PipeWire/PulseAudio streams mentioning Teams (even in a normal tab).
        var audioStreamRootPids = new Dictionary<int, string>();
        var entertainmentOnlyRootPids = new HashSet<int>();
        var nonEntertainmentAudioRootPids = new HashSet<int>();
        if (activeStreams is not null)
        {
            foreach (var stream in activeStreams)
            {
                if (stream.Pid <= 0 || stream.Pid == selfPid)
                {
                    continue;
                }

                var isTeamsAudio = IsTeamsStream(stream);
                var isEntertainment = IsEntertainmentStream(stream);
                var targetPid = byPid.TryGetValue(stream.Pid, out var p)
                    ? ResolveBrowserFamilyRootPid(p, byPid)
                    : stream.Pid;

                if (isTeamsAudio)
                {
                    pwaRootPids.TryAdd(targetPid, $"Teams PWA audio · {stream.MediaName}");
                    nonEntertainmentAudioRootPids.Add(targetPid);
                }
                else
                {
                    if (isEntertainment)
                    {
                        entertainmentOnlyRootPids.Add(targetPid);
                    }
                    else
                    {
                        nonEntertainmentAudioRootPids.Add(targetPid);
                    }

                    audioStreamRootPids.TryAdd(targetPid, $"Audio activo · {stream.AppName}");
                }
            }

            entertainmentOnlyRootPids.ExceptWith(nonEntertainmentAudioRootPids);
        }

        // Group by normalized name to identify root parent processes for each executable family.
        var matchingByName = list
            .GroupBy(p => NormalizeProcName(p.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Pid).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        var installedPwaBrowsers = OperatingSystem.IsLinux()
            ? DynamicLinuxTeamsPwaInfo.Value.BrowserNames
            : (IReadOnlySet<string>)new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var candidates = new List<(ProcessCandidate Candidate, int Priority, bool IsRoot, bool IsInstalledPwaBrowser, bool IsEntertainmentOnly)>();
        var emittedPids = new HashSet<int>();

        foreach (var proc in list)
        {
            var normName = NormalizeProcName(proc.Name);
            var isPreferred = !string.IsNullOrEmpty(normPreferred) &&
                              (normName.Equals(normPreferred, StringComparison.OrdinalIgnoreCase) ||
                               proc.Cmdline.Contains(normPreferred, StringComparison.OrdinalIgnoreCase));

            var isNativeTeams = TeamsProcessNames.Contains(normName) ||
                                (normName.Equals("electron", StringComparison.OrdinalIgnoreCase) &&
                                 proc.Cmdline.Contains("teams", StringComparison.OrdinalIgnoreCase));
            var isTeamsPwa = pwaRootPids.ContainsKey(proc.Pid);
            var isBrowser = BrowserProcessNames.Contains(normName);

            if (!isPreferred && !isNativeTeams && !isTeamsPwa && !isBrowser)
            {
                continue;
            }

            // Skip Chromium/Electron internal helper processes (--type=zygote, renderer, gpu-process, utility)
            // unless they directly own an active audio stream or Teams PWA marker.
            var hasActiveAudio = audioStreamRootPids.ContainsKey(proc.Pid);
            if (isBrowser && IsBrowserSubprocessCmdline(proc.Cmdline) && !isTeamsPwa && !hasActiveAudio)
            {
                continue;
            }

            var sameNamePids = matchingByName.TryGetValue(normName, out var pids) ? pids : null;
            var isRoot = sameNamePids is null || !sameNamePids.Contains(proc.ParentPid);

            // Skip browser child/renderer spam unless this exact PID was identified as a Teams PWA root, active audio owner, or preferred.
            if (isBrowser && !isRoot && !isTeamsPwa && !hasActiveAudio && !isPreferred)
            {
                continue;
            }

            if (!emittedPids.Add(proc.Pid))
            {
                continue;
            }

            var isInstalledPwaBrowser = isBrowser && installedPwaBrowsers.Contains(normName);
            var isEntertainmentOnly = entertainmentOnlyRootPids.Contains(proc.Pid);

            string category;
            string displayName = proc.Name;
            string hint;

            if (isNativeTeams)
            {
                category = "teams";
                hint = BuildCmdlineHint(proc.Cmdline);
            }
            else if (isTeamsPwa)
            {
                category = "teams_pwa";
                displayName = $"Teams PWA ({proc.Name})";
                hint = pwaRootPids[proc.Pid];
            }
            else if (isPreferred && !isBrowser)
            {
                category = "teams";
                hint = BuildCmdlineHint(proc.Cmdline);
            }
            else
            {
                category = "browser";
                hint = audioStreamRootPids.TryGetValue(proc.Pid, out var audioHint)
                    ? audioHint
                    : BuildCmdlineHint(proc.Cmdline);
            }

            var priority = 0;
            if (isPreferred) priority += 120;
            if (category == "teams") priority += 70;
            if (category == "teams_pwa") priority += 65;
            if (isInstalledPwaBrowser) priority += 35;
            if (hasActiveAudio && !isEntertainmentOnly) priority += 25;
            else if (hasActiveAudio) priority += 5;
            if (isRoot) priority += 20;

            candidates.Add((
                new ProcessCandidate(
                    Pid: proc.Pid,
                    Name: displayName,
                    Category: category,
                    CmdlineHint: hint,
                    IsRecommended: false),
                priority,
                isRoot,
                isInstalledPwaBrowser,
                isEntertainmentOnly));
        }

        var ordered = candidates
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Candidate.Pid)
            .ToList();

        var recommendedMarked = false;
        var results = new List<ProcessCandidate>(ordered.Count);
        foreach (var item in ordered)
        {
            var isTeamsLike = item.Candidate.Category is "teams" or "teams_pwa";
            var markRecommended = !recommendedMarked && isTeamsLike && (item.IsRoot || item.Candidate.Category == "teams_pwa");
            if (markRecommended)
            {
                recommendedMarked = true;
            }

            results.Add(markRecommended
                ? item.Candidate with { IsRecommended = true }
                : item.Candidate);
        }

        // If no dedicated native Teams or explicit Teams PWA cmdline was detected (e.g. Chromium reused
        // a shared browser process for the Teams PWA window on Linux), recommend the browser that hosts
        // an installed Teams PWA or has non-entertainment active audio.
        if (!recommendedMarked)
        {
            var idx = ordered.FindIndex(x =>
                x.Candidate.Category == "browser" &&
                x.IsInstalledPwaBrowser &&
                !x.IsEntertainmentOnly);

            if (idx < 0)
            {
                idx = ordered.FindIndex(x =>
                    x.Candidate.Category == "browser" &&
                    x.Candidate.CmdlineHint.StartsWith("Audio activo", StringComparison.Ordinal) &&
                    !x.IsEntertainmentOnly);
            }

            if (idx >= 0)
            {
                results[idx] = results[idx] with
                {
                    Category = "teams_pwa",
                    Name = $"Teams PWA ({results[idx].Name})",
                    IsRecommended = true,
                };
            }
        }

        return results;
    }

    /// <summary>
    /// Selects the root parent PID for <paramref name="processName"/> from a process snapshot.
    /// Supports <c>"auto"</c> / empty to automatically find native Teams Desktop OR Teams PWA
    /// (Edge/Chrome/Chromium/Brave/Firefox) on both Windows and Linux.
    /// </summary>
    public static int? SelectRootTargetPid(
        IEnumerable<ProcessSnapshot> snapshots,
        string? processName,
        int selfPid,
        IReadOnlyList<PulseSinkInput>? activeStreams = null)
    {
        var list = snapshots.Where(p => p.Pid > 0 && !IsSelfProcess(p, selfPid)).ToList();
        var normTarget = NormalizeProcName(processName);

        // Auto mode: prefer native Teams -> Teams PWA -> active Teams/browser audio stream -> root browser.
        if (string.IsNullOrEmpty(normTarget) ||
            normTarget.Equals("auto", StringComparison.OrdinalIgnoreCase) ||
            normTarget.Equals("teams-pwa", StringComparison.OrdinalIgnoreCase))
        {
            var candidates = SelectCandidates(list, selfPid, preferredName: string.Empty, activeStreams);
            var recommended = candidates.FirstOrDefault(c => c.IsRecommended);
            if (recommended is not null)
            {
                return recommended.Pid;
            }

            // If user explicitly asked for teams-pwa or auto and only a browser is open, prefer one with active audio.
            var browserWithAudio = candidates.FirstOrDefault(c =>
                c.Category == "browser" && c.CmdlineHint.StartsWith("Audio activo", StringComparison.Ordinal));
            if (browserWithAudio is not null)
            {
                return browserWithAudio.Pid;
            }

            return candidates.FirstOrDefault()?.Pid;
        }

        var matches = new List<ProcessSnapshot>();
        foreach (var proc in list)
        {
            var normName = NormalizeProcName(proc.Name);
            if (normName.Equals(normTarget, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(proc);
                continue;
            }

            if ((normName.Equals("electron", StringComparison.OrdinalIgnoreCase) || BrowserProcessNames.Contains(normName)) &&
                proc.Cmdline.Contains(normTarget, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(proc);
            }
        }

        if (matches.Count == 0)
        {
            // Graceful fallback: if configured default like "ms-teams.exe" or "teams-for-linux" isn't running,
            // fall back cleanly to Teams PWA or a browser with active call audio.
            if (TeamsProcessNames.Contains(normTarget))
            {
                var fallbackCandidates = SelectCandidates(list, selfPid, preferredName: string.Empty, activeStreams);
                var pwaFallback = fallbackCandidates.FirstOrDefault(c => c.Category == "teams_pwa")
                                  ?? fallbackCandidates.FirstOrDefault(c => c.IsRecommended);
                if (pwaFallback is not null)
                {
                    return pwaFallback.Pid;
                }
            }

            return null;
        }

        var matchingPids = matches.Select(m => m.Pid).ToHashSet();
        var roots = matches
            .Where(m => !matchingPids.Contains(m.ParentPid))
            .OrderBy(m => m.Pid)
            .ToList();

        if (roots.Count > 0)
        {
            return roots[0].Pid;
        }

        return matches.Min(m => m.Pid);
    }

    /// <summary>
    /// Returns true if the snapshot is the current process or any Coteams executable.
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

        if (!string.IsNullOrWhiteSpace(proc.Cmdline))
        {
            if (proc.Cmdline.Contains("coteams", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBrowserSubprocessCmdline(string? cmdline)
    {
        if (string.IsNullOrWhiteSpace(cmdline))
        {
            return false;
        }

        return cmdline.Contains("--type=zygote", StringComparison.OrdinalIgnoreCase) ||
               cmdline.Contains("--type=renderer", StringComparison.OrdinalIgnoreCase) ||
               cmdline.Contains("--type=gpu-process", StringComparison.OrdinalIgnoreCase) ||
               cmdline.Contains("--type=utility", StringComparison.OrdinalIgnoreCase) ||
               cmdline.Contains("--type=crashpad-handler", StringComparison.OrdinalIgnoreCase) ||
               cmdline.Contains("--type=broker", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEntertainmentStream(PulseSinkInput stream)
    {
        foreach (var marker in EntertainmentStreamMarkers)
        {
            if (stream.MediaName.Contains(marker, StringComparison.OrdinalIgnoreCase) ||
                stream.AppName.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static (IReadOnlyList<string> AppIds, IReadOnlySet<string> BrowserNames) DiscoverInstalledLinuxTeamsPwaInfo()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsLinux())
        {
            return ([], browsers);
        }

        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var appsDir = Path.Combine(home, ".local", "share", "applications");
            if (!Directory.Exists(appsDir))
            {
                return ([], browsers);
            }

            foreach (var file in Directory.EnumerateFiles(appsDir, "*.desktop"))
            {
                string content;
                try { content = File.ReadAllText(file); } catch { continue; }
                if (!content.Contains("Teams", StringComparison.OrdinalIgnoreCase) &&
                    !content.Contains("msteams", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Skip Coteams' own .desktop file
                if (content.Contains("coteams", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var hasAppId = false;
                foreach (Match m in DesktopAppIdRegex().Matches(content))
                {
                    var id = m.Groups[1].Value;
                    if (id.Length >= 16)
                    {
                        ids.Add(id);
                        hasAppId = true;
                    }
                }

                if (hasAppId)
                {
                    var execMatch = DesktopExecRegex().Match(content);
                    if (execMatch.Success)
                    {
                        var normBrowser = NormalizeProcName(execMatch.Groups[1].Value);
                        if (BrowserProcessNames.Contains(normBrowser))
                        {
                            browsers.Add(normBrowser);
                        }
                    }
                }
            }
        }
        catch
        {
            // Non-fatal.
        }

        return ([.. ids], browsers);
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

    internal static bool IsTeamsStream(PulseSinkInput stream) =>
        stream.MediaName.Contains("teams", StringComparison.OrdinalIgnoreCase) ||
        stream.AppName.Contains("teams", StringComparison.OrdinalIgnoreCase) ||
        stream.BinaryName.Contains("teams", StringComparison.OrdinalIgnoreCase);

    private static int ResolveBrowserFamilyRootPid(ProcessSnapshot proc, Dictionary<int, ProcessSnapshot> byPid)
    {
        var current = proc;
        var normBase = BaseBrowserFamily(NormalizeProcName(proc.Name));
        var visited = new HashSet<int> { current.Pid };

        while (current.ParentPid > 0 &&
               visited.Add(current.ParentPid) &&
               byPid.TryGetValue(current.ParentPid, out var parent))
        {
            var parentFamily = BaseBrowserFamily(NormalizeProcName(parent.Name));
            if (!parentFamily.Equals(normBase, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        // If proc is a Windows proxy (e.g. msedge_proxy / chrome_proxy) whose parent exited,
        // map to the running root browser process (msedge / chrome) that actually owns the audio tree.
        if (NormalizeProcName(current.Name).EndsWith("_proxy", StringComparison.OrdinalIgnoreCase))
        {
            var browserRoot = byPid.Values
                .Where(p => BaseBrowserFamily(NormalizeProcName(p.Name)).Equals(normBase, StringComparison.OrdinalIgnoreCase) &&
                            !NormalizeProcName(p.Name).EndsWith("_proxy", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Pid)
                .FirstOrDefault();
            if (browserRoot is not null)
            {
                return ResolveBrowserFamilyRootPid(browserRoot, byPid);
            }
        }

        return current.Pid;
    }

    private static string BaseBrowserFamily(string normName)
    {
        if (normName.StartsWith("msedge", StringComparison.OrdinalIgnoreCase)) return "msedge";
        if (normName.StartsWith("chrome", StringComparison.OrdinalIgnoreCase) ||
            normName.StartsWith("google-chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
        if (normName.StartsWith("chromium", StringComparison.OrdinalIgnoreCase)) return "chromium";
        if (normName.StartsWith("brave", StringComparison.OrdinalIgnoreCase)) return "brave";
        if (normName.StartsWith("firefox", StringComparison.OrdinalIgnoreCase)) return "firefox";
        if (normName.StartsWith("vivaldi", StringComparison.OrdinalIgnoreCase)) return "vivaldi";
        return normName;
    }

    /// <summary>
    /// Returns all descendant PIDs of <paramref name="rootPid"/> (including <paramref name="rootPid"/> itself).
    /// Used on Linux to match PipeWire/PulseAudio audio streams created by Teams/Browser child renderer processes.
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
        var windowTitlesByPid = EnumerateWindowsTitlesByPid();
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
                    var pid = unchecked((int)entry.th32ProcessID);
                    var title = windowTitlesByPid.TryGetValue(pid, out var t) ? t : string.Empty;
                    list.Add(new ProcessSnapshot(
                        Pid: pid,
                        ParentPid: unchecked((int)entry.th32ParentProcessID),
                        Name: entry.szExeFile ?? string.Empty,
                        WindowTitle: title));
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

    [SupportedOSPlatform("windows")]
    private static Dictionary<int, string> EnumerateWindowsTitlesByPid()
    {
        var titles = new Dictionary<int, string>();
        try
        {
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd))
                {
                    return true;
                }

                var len = GetWindowTextLengthW(hWnd);
                if (len <= 0)
                {
                    return true;
                }

                var sb = new StringBuilder(len + 1);
                if (GetWindowTextW(hWnd, sb, sb.Capacity) <= 0)
                {
                    return true;
                }

                var title = sb.ToString().Trim();
                if (string.IsNullOrEmpty(title))
                {
                    return true;
                }

                GetWindowThreadProcessId(hWnd, out var pid);
                var intPid = unchecked((int)pid);
                if (intPid <= 0)
                {
                    return true;
                }

                // Prefer any window title mentioning Teams if a browser has multiple windows open.
                if (!titles.TryGetValue(intPid, out var existing) ||
                    title.Contains("Teams", StringComparison.OrdinalIgnoreCase))
                {
                    titles[intPid] = title;
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Non-fatal: fall back to process names only.
        }

        return titles;
    }

    private static IReadOnlyList<ProcessSnapshot> EnumerateFallbackManaged()
    {
        var list = new List<ProcessSnapshot>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var title = string.Empty;
                try { title = p.MainWindowTitle ?? string.Empty; } catch { }
                list.Add(new ProcessSnapshot(p.Id, 0, p.ProcessName, WindowTitle: title));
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

        // Also inspect active PulseAudio/PipeWire sink-inputs so Teams PWA / browser audio streams are selectable.
        var sinkInputsOutput = RunCommandOutput("pactl", "list sink-inputs");
        if (!string.IsNullOrWhiteSpace(sinkInputsOutput))
        {
            foreach (var stream in ParsePulseSinkInputs(sinkInputsOutput))
            {
                if (stream.Pid == Environment.ProcessId)
                {
                    continue;
                }

                var label = !string.IsNullOrWhiteSpace(stream.MediaName) &&
                            !stream.MediaName.Equals(stream.AppName, StringComparison.OrdinalIgnoreCase)
                    ? $"{stream.AppName} — {stream.MediaName}"
                    : stream.AppName;

                devices.Add(new AudioDeviceInfo(
                    Id: $"sink-input:{stream.Index}",
                    Name: $"Stream #{stream.Index}: {label} (PID {stream.Pid})",
                    Kind: "monitor",
                    Channels: stream.Channels,
                    SampleRate: stream.SampleRate,
                    IsDefault: IsTeamsStream(stream)));
            }
        }

        return devices;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<AudioDeviceInfo> ListWindowsAudioDevices()
    {
        var devices = new List<AudioDeviceInfo>();
        devices.AddRange(WindowsWaveInCapture.EnumerateInputDevices());
        devices.Add(new AudioDeviceInfo(
            Id: "wasapi:process-loopback",
            Name: "Windows WASAPI Process Loopback (Teams Desktop / PWA)",
            Kind: "monitor",
            Channels: 2,
            SampleRate: 48000,
            IsDefault: true));
        return devices;
    }

    public sealed record PulseSinkInput(
        int Index,
        int Pid,
        string AppName,
        string BinaryName,
        string PipeWireNodeSerial,
        int Channels,
        int SampleRate,
        string MediaName = "");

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
        string mediaName = string.Empty;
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
                    SampleRate: sampleRate,
                    MediaName: mediaName));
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
                mediaName = string.Empty;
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
            else if (line.StartsWith("media.name =", StringComparison.OrdinalIgnoreCase))
            {
                mediaName = Unquote(line[(line.IndexOf('=') + 1)..]);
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

    #region Windows Toolhelp32 & EnumWindows P/Invoke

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

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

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

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    #endregion
}
