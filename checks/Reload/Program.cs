// A link that ran when the world was saved comes back running: no start sound, no ignition flash, also when the game stands still
// after loading (seen in the logs: 9 to 10 s between the first two server ticks). Audio and light both decide by LaserBeam.ActiveAge.
//   dotnet run --project checks/Reload -p:Game2Dir=<Game2> -- <Game2> <SE2LaserPowerTransmission.dll>
using System.Reflection;
using System.Runtime.Loader;
using Keen.VRage.Library.Mathematics;

string game = Path.GetFullPath(args[0]), plugin = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    foreach (var folder in new[] { Path.GetDirectoryName(plugin)!, game })
        if (Path.Combine(folder, name.Name + ".dll") is var file && File.Exists(file)) return context.LoadFromAssemblyPath(file);
    return null;
};
return Check.Run(plugin);

internal static class Check
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static int Run(string plugin)
    {
        var beam = Assembly.LoadFrom(plugin).GetType("SE2LaserPowerTransmission.Game.LaserBeam", true)!;
        var noteTick = beam.GetMethod("NoteTick", Any);
        void Tick() { if (noteTick is null) beam.GetMethod("NoteRunning", Any)!.Invoke(null, [Guid.Empty]); else noteTick.Invoke(null, null); }   // builds before the fix
        var publish = beam.GetMethods(Any).Single(m => m.Name == "Publish" && m.GetParameters().Length == 8);
        var begin = beam.GetMethod("BeginStartup", Any)!;
        double Connect(bool startup)
        {
            var id = Guid.NewGuid();
            if (startup) begin.Invoke(null, [id, null, default(Vector3D), default(Vector3D)]);
            publish.Invoke(null, [id, null, default(Vector3D), default(Vector3D), 1m, 1m, false, default(Vector3)]);
            return (double)beam.GetMethod("ActiveAge", Any)!.Invoke(null, [id])!;
        }
        int bad = 0;
        void Expect(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); }

        Tick();
        Thread.Sleep(10500);
        Tick();
        Expect("after a load with 10 s of standstill the link is already running", Connect(false) > 60);
        Expect("a start by the player right after loading is a start", Connect(true) < 1);
        for (int i = 0; i < 600; i++) Tick();
        Expect("after 10 s of play a new connection is a start", Connect(false) < 1);
        beam.GetMethod("Hide", Any, [])!.Invoke(null, null);
        Tick();
        Expect("the next world load counts as a load again", Connect(false) > 60);
        return bad;
    }
}
