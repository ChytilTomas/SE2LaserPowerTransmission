namespace SE2LaserPowerTransmission.Game;

/// <summary>Decides when a turning head starts and ends its drive sound. No game types: checks/AimCue runs it alone.</summary>
internal sealed class AimCue
{
    internal enum Cue { None, Begin, End }
    private const float MinimumSwingSeconds = 0.07f;   // about 2 degrees; following a drifting partner stays silent
    private const float StandstillSeconds = 0.1f;
    private const float NewTargetSeconds = 0.3f;
    private float _still = StandstillSeconds;
    private bool _armed = true;   // the head stood still since the last swing

    internal bool Moving { get; private set; }
    internal bool AtRest => !Moving && _armed;

    /// <param name="left">Seconds until the head arrives, 0 while it does not turn.</param>
    /// <param name="stopSeconds">Time from the start of the stop sound to its brake impact.</param>
    internal Cue Update(float left, float elapsed, float stopSeconds)
    {
        _still = left > 0f ? 0f : _still + elapsed;
        bool still = _still >= StandstillSeconds;
        _armed |= still && !Moving;
        if (!Moving)
        {
            if (left <= MinimumSwingSeconds || !_armed && left <= stopSeconds + NewTargetSeconds)
                return Cue.None;
            Moving = true;
            _armed = false;
            return Cue.Begin;
        }
        if (!still && (left <= 0f || left > stopSeconds))
            return Cue.None;
        Moving = false;
        return Cue.End;
    }
}
