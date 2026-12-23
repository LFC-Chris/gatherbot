using System.Text.Json;

namespace GatherBot.Core;

/// <summary>A nearby entity the bridge reported (only names the app asked it to watch).</summary>
public sealed class Ent
{
    public int Index;
    public string Name;
    public double X, Y, Z;
    public double Distance;
}

/// <summary>Latest snapshot of one character, sent by the bridge ~10 times a second.</summary>
public sealed class GameState
{
    public int Zone;
    public bool Zoning;
    public int Status = -1;      // 0 idle, 1 engaged, 2/3 dead, 4 event, 5 chocobo, 44 synth
    public int Index;
    public double X, Y, Z;
    public int FreeSlots = 99;
    public Dictionary<string, int> Items = new(StringComparer.OrdinalIgnoreCase);
    public List<Ent> Ents = new();
    public double ReceivedAt;

    public int ItemCount(string name) => name != null && Items.TryGetValue(name, out var n) ? n : 0;
    public bool ItemKnown(string name) => name != null && (!Items.TryGetValue(name, out var n) || n >= 0);

    public static GameState Parse(JsonElement m, double now)
    {
        var s = new GameState { ReceivedAt = now };
        if (m.TryGetProperty("zone", out var v)) s.Zone = v.GetInt32();
        if (m.TryGetProperty("zoning", out v)) s.Zoning = v.ValueKind == JsonValueKind.True;
        if (m.TryGetProperty("status", out v)) s.Status = v.GetInt32();
        if (m.TryGetProperty("idx", out v)) s.Index = v.GetInt32();
        if (m.TryGetProperty("free", out v)) s.FreeSlots = v.GetInt32();
        if (m.TryGetProperty("pos", out v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3)
        {
            s.X = v[0].GetDouble(); s.Y = v[1].GetDouble(); s.Z = v[2].GetDouble();
        }
        // An empty Lua table encodes as [], so only read items when it's an object.
        if (m.TryGetProperty("items", out v) && v.ValueKind == JsonValueKind.Object)
            foreach (var p in v.EnumerateObject()) s.Items[p.Name] = p.Value.GetInt32();
        if (m.TryGetProperty("ents", out v) && v.ValueKind == JsonValueKind.Array)
            foreach (var e in v.EnumerateArray())
            {
                var p = e.GetProperty("p");
                s.Ents.Add(new Ent
                {
                    Index = e.GetProperty("i").GetInt32(),
                    Name = e.GetProperty("n").GetString(),
                    X = p[0].GetDouble(), Y = p[1].GetDouble(), Z = p[2].GetDouble(),
                    Distance = e.GetProperty("d").GetDouble(),
                });
            }
        return s;
    }
}

/// <summary>What a job can see and do. Implemented by <see cref="Session"/> (and by fakes in tests).</summary>
public interface IGame
{
    GameState State { get; }
    double Now { get; }
    void Send(object message);
    void Log(string message);
}

/// <summary>Convenience wrappers so jobs read like the game actions they perform.</summary>
public static class GameActions
{
    public static void RunTowards(this IGame g, double x, double y, double z) => g.Send(new { t = "run", to = new[] { x, y, z } });
    public static void StopRunning(this IGame g) => g.Send(new { t = "stop_run" });
    public static void Command(this IGame g, string cmd) => g.Send(new { t = "cmd", c = cmd });
    public static void Trade(this IGame g, int npcIndex, string item) => g.Send(new { t = "trade", i = npcIndex, item, n = 1 });
    public static void Synth(this IGame g, string crystal, IEnumerable<string> ings) => g.Send(new { t = "synth", crystal, ings = ings.ToArray() });
    public static void FishEnd(this IGame g, long special) => g.Send(new { t = "fish_end", special });
    public static void Echo(this IGame g, string text) => g.Send(new { t = "echo", m = text });
    public static double DistanceTo(this IGame g, double x, double y, double z) => Util.Dist(g.State.X, g.State.Y, g.State.Z, x, y, z);
}

public static class Util
{
    private static readonly Random rng = new();
    public static double Rand(double a, double b)
    {
        if (b < a) (a, b) = (b, a);
        lock (rng) return a + rng.NextDouble() * (b - a);
    }
    public static double Dist(double ax, double ay, double az, double bx, double by, double bz)
    {
        double dx = ax - bx, dy = ay - by, dz = az - bz;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
