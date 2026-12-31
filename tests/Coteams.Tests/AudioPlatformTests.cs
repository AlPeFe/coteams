using System.Text;
using Coteams.Audio;
using Coteams.Contracts;

namespace Coteams.Tests;

public sealed class AudioPlatformTests
{
    private static float[] GenerateSine(double durationSec, int sampleRate, int channels, float amplitude = 0.25f)
    {
        var frames = (int)Math.Round(durationSec * sampleRate);
        var buf = new float[frames * channels];
        for (var f = 0; f < frames; f++)
        {
            var val = amplitude * MathF.Sin((float)(2.0 * Math.PI * 330.0 * f / sampleRate));
            for (var c = 0; c < channels; c++)
            {
                buf[f * channels + c] = val;
            }
        }
        return buf;
    }

    [Fact]
    public void SelectRootTargetPid_PrefersWindowsMsTeamsRootParentOverChildRenderers()
    {
        var snapshots = new List<ProcessSnapshot>
        {
            new(Pid: 400, ParentPid: 1, Name: "explorer.exe"),
            // Child WebView2 / renderer processes listed BEFORE root parent with different PIDs:
            new(Pid: 2150, ParentPid: 2100, Name: "ms-teams.exe", Cmdline: "ms-teams.exe --type=renderer"),
            new(Pid: 2190, ParentPid: 2150, Name: "ms-teams.exe", Cmdline: "ms-teams.exe --type=utility --audio"),
            new(Pid: 2100, ParentPid: 400, Name: "ms-teams.exe", Cmdline: "ms-teams.exe"),
        };

        var rootPid = ProcessDiscovery.SelectRootTargetPid(snapshots, "ms-teams.exe", selfPid: 9999);
        Assert.Equal(2100, rootPid);

        // Also matches when requested without .exe suffix.
        var rootPidNoExt = ProcessDiscovery.SelectRootTargetPid(snapshots, "ms-teams", selfPid: 9999);
        Assert.Equal(2100, rootPidNoExt);
    }

    [Fact]
    public void ProcessDiscovery_ExcludesSelfPidAndCoteamsProcesses()
    {
        const int selfPid = 5555;
        var snapshots = new List<ProcessSnapshot>
        {
            new(Pid: selfPid, ParentPid: 1, Name: "ms-teams.exe", Cmdline: "self-process"),
            new(Pid: 6001, ParentPid: 1, Name: "Coteams.exe", Cmdline: "Coteams.exe serve"),
            new(Pid: 6002, ParentPid: 1, Name: "coteams", Cmdline: "./coteams serve"),
            new(Pid: 6003, ParentPid: 1, Name: "dotnet", Cmdline: "dotnet Coteams.dll serve"),
            new(Pid: 7001, ParentPid: 1, Name: "ms-teams.exe", Cmdline: "ms-teams.exe"),
            new(Pid: 7002, ParentPid: 7001, Name: "ms-teams.exe", Cmdline: "ms-teams.exe --type=renderer"),
            new(Pid: 8001, ParentPid: 1, Name: "msedge.exe", Cmdline: "msedge.exe"),
            new(Pid: 8002, ParentPid: 8001, Name: "msedge.exe", Cmdline: "msedge.exe --type=renderer"),
        };

        Assert.True(ProcessDiscovery.IsSelfProcess(snapshots[0], selfPid));
        Assert.True(ProcessDiscovery.IsSelfProcess(snapshots[1], selfPid));
        Assert.True(ProcessDiscovery.IsSelfProcess(snapshots[2], selfPid));
        Assert.True(ProcessDiscovery.IsSelfProcess(snapshots[3], selfPid));
        Assert.False(ProcessDiscovery.IsSelfProcess(snapshots[4], selfPid));

        // Root PID must skip selfPid (5555) and choose real ms-teams.exe root (7001).
        var targetPid = ProcessDiscovery.SelectRootTargetPid(snapshots, "ms-teams.exe", selfPid);
        Assert.Equal(7001, targetPid);

        // Candidate listing must exclude selfPid and all Coteams processes,
        // mark root ms-teams.exe as recommended, and collapse non-root browser renderers.
        var candidates = ProcessDiscovery.SelectCandidates(snapshots, selfPid, preferredName: "ms-teams.exe");
        Assert.DoesNotContain(candidates, c => c.Pid is selfPid or 6001 or 6002 or 6003);
        Assert.DoesNotContain(candidates, c => c.Pid == 8002); // non-root browser child filtered out

        var recommended = Assert.Single(candidates, c => c.IsRecommended);
        Assert.Equal(7001, recommended.Pid);
        Assert.Equal("teams", recommended.Category);
    }

    [Fact]
    public void ProcessDiscovery_DetectsTeamsPwaOnLinuxAndWindows()
    {
        const int selfPid = 9999;

        // Linux browser PWA launched via --app=https://teams.microsoft.com or Edge/Chrome PWA app-id
        var linuxSnapshots = new List<ProcessSnapshot>
        {
            new(Pid: 100, ParentPid: 1, Name: "systemd"),
            new(Pid: 3100, ParentPid: 100, Name: "chromium", Cmdline: "chromium --app=https://teams.microsoft.com/v2/"),
            new(Pid: 3105, ParentPid: 3100, Name: "chromium", Cmdline: "chromium --type=renderer"),
            new(Pid: 4200, ParentPid: 100, Name: "firefox", Cmdline: "firefox"),
        };

        Assert.True(ProcessDiscovery.IsTeamsPwaProcess(linuxSnapshots[1]));
        Assert.Equal(3100, ProcessDiscovery.SelectRootTargetPid(linuxSnapshots, "auto", selfPid));
        var linuxCandidates = ProcessDiscovery.SelectCandidates(linuxSnapshots, selfPid, preferredName: "auto");
        var linuxPwa = Assert.Single(linuxCandidates, c => c.Pid == 3100);
        Assert.Equal("teams_pwa", linuxPwa.Category);
        Assert.True(linuxPwa.IsRecommended);

        // Windows Edge PWA detected by WindowTitle ("Sprint | Microsoft Teams") or official PWA app ID
        var windowsSnapshots = new List<ProcessSnapshot>
        {
            new(Pid: 500, ParentPid: 1, Name: "explorer.exe"),
            new(Pid: 6100, ParentPid: 500, Name: "msedge.exe", Cmdline: "msedge.exe --profile-directory=Default --app-id=cifhbcnohmdccbgoicgdjpfamggdegmo", WindowTitle: "Daily Standup | Microsoft Teams"),
            new(Pid: 6110, ParentPid: 6100, Name: "msedge.exe", Cmdline: "msedge.exe --type=renderer"),
        };

        Assert.True(ProcessDiscovery.IsTeamsPwaProcess(windowsSnapshots[1]));
        // Even if configured as "ms-teams.exe", falls back cleanly to Teams PWA when desktop app isn't running.
        Assert.Equal(6100, ProcessDiscovery.SelectRootTargetPid(windowsSnapshots, "ms-teams.exe", selfPid));
        Assert.Equal(6100, ProcessDiscovery.SelectRootTargetPid(windowsSnapshots, "auto", selfPid));

        // Linux Chromium Teams v2 PWA (teams.cloud.microsoft app-id ompifgpmddkgmclendfeacglnodjjndh) + self UI exclusion
        var linuxV2Snapshots = new List<ProcessSnapshot>
        {
            new(Pid: 9100, ParentPid: 1, Name: "chromium", Cmdline: "chromium --user-data-dir=/home/user/.cache/coteams-ui --app=http://127.0.0.1:8765"),
            new(Pid: 9200, ParentPid: 1, Name: "chromium", Cmdline: "chromium --profile-directory=Default --app-id=ompifgpmddkgmclendfeacglnodjjndh"),
        };
        Assert.True(ProcessDiscovery.IsSelfProcess(linuxV2Snapshots[0], selfPid));
        Assert.True(ProcessDiscovery.IsTeamsPwaProcess(linuxV2Snapshots[1]));
        Assert.Equal(9200, ProcessDiscovery.SelectRootTargetPid(linuxV2Snapshots, "teams-for-linux", selfPid));
        Assert.Equal(9200, ProcessDiscovery.SelectRootTargetPid(linuxV2Snapshots, "auto", selfPid));
    }

    [Fact]
    public async Task AudioCaptureManager_MockDualChannel_QueuesOtrosAndYoChunksIndependently()
    {
        using var manager = new AudioCaptureManager();

        var status = manager.Start(new AudioCaptureOptions(
            RemoteMode: "mock",
            EnableMic: true,
            MinSpeechSec: 4.0,
            MaxChunkSec: 12.0,
            SilenceSplitSec: 0.65,
            SileroOnnxPath: ""));

        Assert.True(manager.IsRunning);
        Assert.Equal("mock-ready", status.Status);
        Assert.Equal("rms", status.VadBackend);

        // Inject 1.5s of 48kHz stereo audio into remote ("Otros") and 1.2s of 16kHz mono into local ("Yo").
        manager.InjectPcm(GenerateSine(1.5, sampleRate: 48000, channels: 2), sampleRate: 48000, channels: 2, channel: "remote");
        manager.InjectPcm(GenerateSine(1.2, sampleRate: 16000, channels: 1), sampleRate: 16000, channels: 1, channel: "local");

        // Flush both independent VAD chunkers into the shared Channel<AudioChunk>.
        manager.FlushAll();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var chunk1 = await manager.Chunks.ReadAsync(cts.Token);
        var chunk2 = await manager.Chunks.ReadAsync(cts.Token);
        var chunks = new[] { chunk1, chunk2 };

        var remoteChunk = Assert.Single(chunks, c => c.Channel == "remote");
        Assert.Equal("Otros", remoteChunk.SpeakerLabel);
        Assert.InRange(remoteChunk.SpeechSec, 1.3, 1.7);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(remoteChunk.WavBytes, 0, 4));

        var localChunk = Assert.Single(chunks, c => c.Channel == "local");
        Assert.Equal("Yo", localChunk.SpeakerLabel);
        Assert.InRange(localChunk.SpeechSec, 1.0, 1.4);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(localChunk.WavBytes, 0, 4));

        manager.Stop();
        Assert.False(manager.IsRunning);
    }
}
