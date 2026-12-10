namespace ClipRing.Services;

internal enum AudioFallbackState
{
    Active,
    ProbingWithoutAudio,
    VerifyingWithAudio,
    ConfirmedWithoutAudio,
}

internal enum AudioFallbackDecision
{
    None,
    EnterAudioProbe,
    ExoneratedAudio,
    ConfirmWithoutAudio,
}

/// <summary>
/// Distinguishes a stuck audio pipeline from a stalled video source (for example a static or sleeping
/// display under Graphics Capture) so ClipRing never stays stuck without sound after a transient video stall.
/// </summary>
internal sealed class AudioFallbackPolicy
{
    private readonly object _gate = new();
    private AudioFallbackState _state = AudioFallbackState.Active;
    private int _noDataWithAudio;
    private bool _audioExonerated;

    public AudioFallbackState State
    {
        get { lock (_gate) return _state; }
    }

    public bool SkipAudio
    {
        get
        {
            lock (_gate)
                return _state is AudioFallbackState.ProbingWithoutAudio or AudioFallbackState.ConfirmedWithoutAudio;
        }
    }

    public bool IsConfirmedWithoutAudio
    {
        get { lock (_gate) return _state == AudioFallbackState.ConfirmedWithoutAudio; }
    }

    public AudioFallbackDecision OnNoDataTimeout(bool pipelineHadAudio)
    {
        lock (_gate)
        {
            switch (_state)
            {
                case AudioFallbackState.Active:
                    if (!pipelineHadAudio || _audioExonerated) return AudioFallbackDecision.None;
                    if (++_noDataWithAudio >= 2)
                    {
                        _state = AudioFallbackState.ProbingWithoutAudio;
                        _noDataWithAudio = 0;
                        return AudioFallbackDecision.EnterAudioProbe;
                    }
                    return AudioFallbackDecision.None;

                case AudioFallbackState.ProbingWithoutAudio:
                    if (!pipelineHadAudio)
                    {
                        _state = AudioFallbackState.Active;
                        _noDataWithAudio = 0;
                        _audioExonerated = true;
                        return AudioFallbackDecision.ExoneratedAudio;
                    }
                    return AudioFallbackDecision.None;

                case AudioFallbackState.VerifyingWithAudio:
                    if (pipelineHadAudio)
                    {
                        _state = AudioFallbackState.ConfirmedWithoutAudio;
                        _noDataWithAudio = 0;
                        return AudioFallbackDecision.ConfirmWithoutAudio;
                    }
                    return AudioFallbackDecision.None;

                case AudioFallbackState.ConfirmedWithoutAudio:
                    if (!pipelineHadAudio)
                    {
                        _state = AudioFallbackState.Active;
                        _noDataWithAudio = 0;
                        _audioExonerated = true;
                        return AudioFallbackDecision.ExoneratedAudio;
                    }
                    return AudioFallbackDecision.None;

                default:
                    return AudioFallbackDecision.None;
            }
        }
    }

    /// <summary>
    /// Updates state once FFmpeg delivers its first fragment. Returns true when a no-audio diagnostic probe
    /// succeeded and the caller should immediately restart with audio to verify whether audio caused the stall.
    /// </summary>
    public bool OnRunning(bool pipelineHadAudio)
    {
        lock (_gate)
        {
            if (pipelineHadAudio)
            {
                _state = AudioFallbackState.Active;
                _noDataWithAudio = 0;
                _audioExonerated = false;
                return false;
            }

            switch (_state)
            {
                case AudioFallbackState.ProbingWithoutAudio:
                    _state = AudioFallbackState.VerifyingWithAudio;
                    _noDataWithAudio = 0;
                    _audioExonerated = false;
                    return true;

                case AudioFallbackState.Active:
                case AudioFallbackState.ConfirmedWithoutAudio:
                    _audioExonerated = false;
                    return false;

                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Handles a non-watchdog failure before any fragment arrives (such as a closed capture target or early exit).
    /// Returns true if a no-audio probe was aborted and audio will be tried again.
    /// </summary>
    public bool OnEarlyFault(bool pipelineHadAudio)
    {
        lock (_gate)
        {
            if (_state == AudioFallbackState.ProbingWithoutAudio && !pipelineHadAudio)
            {
                _state = AudioFallbackState.Active;
                _noDataWithAudio = 0;
                return true;
            }
            if (_state == AudioFallbackState.VerifyingWithAudio && pipelineHadAudio)
            {
                _state = AudioFallbackState.Active;
                _noDataWithAudio = 0;
                return false;
            }
            return false;
        }
    }

    /// <summary>Resets back to normal audio operation. Returns true if audio had been disabled by fallback.</summary>
    public bool Reset()
    {
        lock (_gate)
        {
            bool wasSkipping = _state is AudioFallbackState.ProbingWithoutAudio or AudioFallbackState.ConfirmedWithoutAudio;
            _state = AudioFallbackState.Active;
            _noDataWithAudio = 0;
            _audioExonerated = false;
            return wasSkipping;
        }
    }
}
