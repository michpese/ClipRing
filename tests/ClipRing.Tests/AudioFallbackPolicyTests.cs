using ClipRing.Audio;
using ClipRing.Services;
using Xunit;

namespace ClipRing.Tests;

public class AudioFallbackPolicyTests
{
    [Fact]
    public void NormalRunningWithAudioKeepsActive()
    {
        var policy = new AudioFallbackPolicy();

        Assert.False(policy.OnRunning(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);
        Assert.False(policy.IsConfirmedWithoutAudio);
    }

    [Fact]
    public void SingleTimeoutWithAudioStaysActive()
    {
        var policy = new AudioFallbackPolicy();

        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);
    }

    [Fact]
    public void TwoTimeoutsWithAudioEnterProbe()
    {
        var policy = new AudioFallbackPolicy();

        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.ProbingWithoutAudio, policy.State);
        Assert.True(policy.SkipAudio);
        Assert.False(policy.IsConfirmedWithoutAudio);
    }

    [Fact]
    public void StaticScreenExoneratesAudioUntilVideoRunsWithAudioAgain()
    {
        var policy = new AudioFallbackPolicy();

        // Two timeouts with audio trigger a single video-only probe.
        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(pipelineHadAudio: true));

        // Video-only probe also times out -> screen/video capture is stalled, not audio.
        Assert.Equal(AudioFallbackDecision.ExoneratedAudio, policy.OnNoDataTimeout(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);

        // Subsequent timeouts while the screen stays off/static keep audio enabled.
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: true));
            Assert.Equal(AudioFallbackState.Active, policy.State);
            Assert.False(policy.SkipAudio);
        }

        // Once the screen wakes up and produces fragments with audio, future stalls can probe again.
        Assert.False(policy.OnRunning(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(pipelineHadAudio: true));
    }

    [Fact]
    public void ScreenWakingDuringProbeTriggersImmediateAudioVerificationAndRecovers()
    {
        var policy = new AudioFallbackPolicy();

        policy.OnNoDataTimeout(pipelineHadAudio: true);
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(pipelineHadAudio: true));

        // Screen happened to wake up during the no-audio probe: verify immediately with audio.
        Assert.True(policy.OnRunning(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.VerifyingWithAudio, policy.State);
        Assert.False(policy.SkipAudio);

        // Verification with audio succeeds -> back to normal.
        Assert.False(policy.OnRunning(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);
    }

    [Fact]
    public void GenuineAudioStallConfirmsFallbackWithoutAudio()
    {
        var policy = new AudioFallbackPolicy();

        policy.OnNoDataTimeout(pipelineHadAudio: true);
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.True(policy.OnRunning(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.VerifyingWithAudio, policy.State);

        // Verification with audio stalls even though video-only just worked -> confirm without audio.
        Assert.Equal(AudioFallbackDecision.ConfirmWithoutAudio, policy.OnNoDataTimeout(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.ConfirmedWithoutAudio, policy.State);
        Assert.True(policy.SkipAudio);
        Assert.True(policy.IsConfirmedWithoutAudio);

        // Running without audio stays in confirmed fallback.
        Assert.False(policy.OnRunning(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.ConfirmedWithoutAudio, policy.State);
        Assert.True(policy.SkipAudio);
        Assert.True(policy.IsConfirmedWithoutAudio);
    }

    [Fact]
    public void TimeoutWithoutAudioInConfirmedFallbackExoneratesAudio()
    {
        var policy = new AudioFallbackPolicy();

        policy.OnNoDataTimeout(pipelineHadAudio: true);
        policy.OnNoDataTimeout(pipelineHadAudio: true);
        policy.OnRunning(pipelineHadAudio: false);
        Assert.Equal(AudioFallbackDecision.ConfirmWithoutAudio, policy.OnNoDataTimeout(pipelineHadAudio: true));

        // Later, even the audio-less pipeline times out (e.g. screen went static again).
        Assert.Equal(AudioFallbackDecision.ExoneratedAudio, policy.OnNoDataTimeout(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);
        Assert.False(policy.IsConfirmedWithoutAudio);
    }

    [Fact]
    public void EarlyFaultDuringProbeOrVerificationResetsToActive()
    {
        var policy = new AudioFallbackPolicy();

        policy.OnNoDataTimeout(pipelineHadAudio: true);
        policy.OnNoDataTimeout(pipelineHadAudio: true);
        Assert.True(policy.OnEarlyFault(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);

        policy.OnNoDataTimeout(pipelineHadAudio: true);
        policy.OnNoDataTimeout(pipelineHadAudio: true);
        Assert.True(policy.OnRunning(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.VerifyingWithAudio, policy.State);
        Assert.False(policy.OnEarlyFault(pipelineHadAudio: true));
        Assert.Equal(AudioFallbackState.Active, policy.State);
    }

    [Fact]
    public void ResetClearsEveryStateAndReportsWhetherAudioWasSkipped()
    {
        var policy = new AudioFallbackPolicy();

        // From ConfirmedWithoutAudio
        policy.OnNoDataTimeout(true);
        policy.OnNoDataTimeout(true);
        policy.OnRunning(false);
        policy.OnNoDataTimeout(true);
        Assert.True(policy.Reset());
        Assert.Equal(AudioFallbackState.Active, policy.State);

        // From ProbingWithoutAudio
        policy.OnNoDataTimeout(true);
        policy.OnNoDataTimeout(true);
        Assert.True(policy.Reset());
        Assert.Equal(AudioFallbackState.Active, policy.State);

        // From VerifyingWithAudio
        policy.OnNoDataTimeout(true);
        policy.OnNoDataTimeout(true);
        policy.OnRunning(false);
        Assert.False(policy.Reset());
        Assert.Equal(AudioFallbackState.Active, policy.State);

        // From exonerated Active
        policy.OnNoDataTimeout(true);
        policy.OnNoDataTimeout(true);
        policy.OnNoDataTimeout(false);
        Assert.False(policy.Reset());
        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(true));
        Assert.Equal(AudioFallbackDecision.EnterAudioProbe, policy.OnNoDataTimeout(true));
    }

    [Fact]
    public void UserDisabledAudioNeverTriggersFallbackOrRetry()
    {
        var policy = new AudioFallbackPolicy();

        Assert.Equal(AudioFallbackDecision.None, policy.OnNoDataTimeout(pipelineHadAudio: false));
        Assert.False(policy.OnRunning(pipelineHadAudio: false));
        Assert.Equal(AudioFallbackState.Active, policy.State);
        Assert.False(policy.SkipAudio);
    }
}

public class AudioDeviceWatchTests
{
    [Fact]
    public void DisabledSourceDoesNotQueryEnumerator()
    {
        bool queried = false;
        bool rebuild = AudioEngine.NeedsSourceRebuild(
            enabled: false,
            wantedId: "",
            currentDeviceId: null,
            currentStopped: true,
            defaultSeen: "",
            getDefaultId: () => { queried = true; return "dev1"; },
            isActive: _ => { queried = true; return true; });

        Assert.False(rebuild);
        Assert.False(queried);
    }

    [Fact]
    public void MissingOrStoppedSourceNeedsRebuild()
    {
        Assert.True(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "dev1", currentDeviceId: null, currentStopped: true,
            defaultSeen: "", getDefaultId: () => "", isActive: _ => false));

        Assert.True(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "dev1", currentDeviceId: "dev1", currentStopped: true,
            defaultSeen: "", getDefaultId: () => "", isActive: _ => true));
    }

    [Fact]
    public void DefaultDeviceTriggersRebuildOnlyWhenDefaultChanges()
    {
        Assert.False(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "", currentDeviceId: "dev1", currentStopped: false,
            defaultSeen: "dev1", getDefaultId: () => "dev1", isActive: _ => false));

        Assert.True(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "", currentDeviceId: "dev1", currentStopped: false,
            defaultSeen: "dev1", getDefaultId: () => "dev2", isActive: _ => false));
    }

    [Fact]
    public void SpecificDeviceMatchingCurrentDoesNotRebuild()
    {
        bool checkedActive = false;
        bool rebuild = AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "headset", currentDeviceId: "headset", currentStopped: false,
            defaultSeen: "", getDefaultId: () => "speakers", isActive: _ => { checkedActive = true; return true; });

        Assert.False(rebuild);
        Assert.False(checkedActive);
    }

    [Fact]
    public void SpecificDeviceOnFallbackRebuildsOnlyWhenPreferredReturnsActive()
    {
        Assert.False(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "headset", currentDeviceId: "speakers", currentStopped: false,
            defaultSeen: "", getDefaultId: () => "speakers", isActive: _ => false));

        Assert.True(AudioEngine.NeedsSourceRebuild(
            enabled: true, wantedId: "headset", currentDeviceId: "speakers", currentStopped: false,
            defaultSeen: "", getDefaultId: () => "speakers", isActive: id => id == "headset"));
    }
}
