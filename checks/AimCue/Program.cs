// Drive sound timing: every swing gives one start and one stop, and the brake impact falls on the arrival of the head.
using SE2LaserPowerTransmission.Game;

int count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
// left(t): seconds until arrival at time t, as OpticalTracking publishes it.
List<(float T, AimCue.Cue Cue)> Run(float seconds, float stop, float dt, Func<float, float> left)
{
    var cue = new AimCue(); var log = new List<(float, AimCue.Cue)>();
    for (int i = 0; i * dt < seconds; i++)
        if (cue.Update(left(i * dt), dt, stop) is var c && c != AimCue.Cue.None) log.Add((i * dt, c));
    Check(cue.AtRest, "must end at rest");
    return log;
}
string Text(List<(float T, AimCue.Cue Cue)> log) => string.Join(",", log.Select(x => x.Cue));
foreach (float stop in new[] { .51f, .65f })
foreach (float dt in new[] { 1 / 144f, 1 / 60f, 1 / 30f })
{
    foreach (float swing in new[] { .6f, .8f, 1f, 3f, 6f })
    {
        var log = Run(swing + 2, stop, dt, t => MathF.Max(0, swing - t));
        Check(Text(log) == "Begin,End", $"swing {swing}: {Text(log)}");
        if (swing > stop) Check(MathF.Abs(log[1].T + stop - swing) <= dt + 1e-4f, $"brake at {log[1].T + stop}, arrival {swing}");
    }
    foreach (float swing in new[] { .08f, .2f, .4f })
        Check(Text(Run(2, stop, dt, t => MathF.Max(0, swing - t))) == "Begin,End", $"short swing {swing}");
    Check(Text(Run(5, stop, dt, t => t < 2 ? 3 - t : 0)) == "Begin,End", "blocked half way: stops after the standstill time");
    Check(Text(Run(6, stop, dt, t => t is > 1 and < 1.05f ? 0 : MathF.Max(0, 3 - t))) == "Begin,End", "a 50 ms stall must not stop the drive");
    Check(Text(Run(9, stop, dt, t => t < 2 ? 2 - t : t < 4 ? 0 : MathF.Max(0, 7 - t))) == "Begin,End,Begin,End", "second swing after a rest");
    Check(Text(Run(9, stop, dt, t => t < 1.7f ? 2 - t : MathF.Max(0, 5 - t))) == "Begin,End,Begin,End", "new target while the brake closes");
}
var drift = new AimCue();
for (int i = 0; i < 600; i++) Check(drift.Update(i % 7 == 0 ? .02f : 0, 1 / 60f, .5f) == AimCue.Cue.None, "following a drifting partner stays silent");
Console.WriteLine($"{count} aiming cue checks passed.");
