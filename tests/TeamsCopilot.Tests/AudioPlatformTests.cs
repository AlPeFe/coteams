using System.Text;
using TeamsCopilot.Audio;
using TeamsCopilot.Contracts;

namespace TeamsCopilot.Tests;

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
    public void ProcessDiscovery_ExcludesSelfPidAndTeamsCopilotProcesses()
    {
        const int selfPid = 5555;
        var snapshots = new List<ProcessSnapshot>
        {
            new(Pid: selfPid, ParentPid: 1, Name: "ms-teams.exe", Cmdline: "self-process"),
            new(Pid: 6001, ParentPid: 1, Name: "TeamsCopilot.exe", Cmdline: "TeamsCopilot.exe serve"),
            new(Pid: 6002, ParentPid: 1, Name: "teams-copilot", Cmdline: "./teams-copilot serve"),
            new(Pid: 6003, ParentPid: 1, Name: "dotnet", Cmdline: "dotnet TeamsCopilot.dll serve"),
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

        // Candidate listing must exclude selfPid and all TeamsCopilot processes,
        // mark root ms-teams.exe as recommended, and collapse non-root browser renderers.
        var candidates = ProcessDiscovery.SelectCandidates(snapshots, selfPid, preferredName: "ms-teams.exe");
        Assert.DoesNotContain(candidates, c => c.Pid is selfPid or 6001 or 6002 or 6003);
        Assert.DoesNotContain(candidates, c => c.Pid == 8002); // non-root browser child filtered out

        var recommended = Assert.Single(candidates, c => c.IsRecommended);
        Assert.Equal(7001, recommended.Pid);
        Assert.Equal("teams", recommended.Category);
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
