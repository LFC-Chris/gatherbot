using System.Text.Json;
using System.Text.Json.Serialization;

namespace GatherBot.Core;

/// <summary>
/// A recorded path. Routes can cross map changes and zone lines: <see cref="Transitions"/> lists the
/// waypoints you arrive at after passing through one, and <see cref="Zones"/> gives each waypoint's
/// zone. Files written before transitions existed (one zone, no transitions) still load.
/// </summary>
public sealed class Route
{
    public string Name { get; set; }
    /// <summary>Zone of the first waypoint (kept for older files).</summary>
    public int Zone { get; set; }
    /// <summary>Waypoints as [x, y, z] in the client's coordinate order.</summary>
    public List<double[]> Points { get; set; } = new();
    /// <summary>Zone id of each waypoint (same length as Points), or null for single-zone routes.</summary>
    public List<int> Zones { get; set; }
    /// <summary>Indexes of waypoints reached by going through a zone line / map change from the previous one.</summary>
    public List<int> Transitions { get; set; } = new();

    public int ZoneOf(int i) => Zones != null && Zones.Count == Points.Count ? Zones[i] : Zone;
    public bool IsTransition(int i) => Transitions != null && Transitions.Contains(i);

    /// <summary>Segment number: waypoints between two transitions share a segment (same map stretch).</summary>
    public int SegmentOf(int i) => Transitions == null ? 0 : Transitions.Count(t => t <= i);

    [JsonIgnore] public int TransitionCount => Transitions?.Count ?? 0;
}

public static class RouteStore
{
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "routes");
    private static readonly JsonSerializerOptions opts = new() { WriteIndented = true };

    public static string SafeName(string name)
    {
        var chars = (name ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ').ToArray();
        return new string(chars).Trim();
    }

    public static IReadOnlyList<string> List()
    {
        if (!Directory.Exists(Folder)) return Array.Empty<string>();
        return Directory.GetFiles(Folder, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList();
    }

    public static void Save(Route r)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, r.Name + ".json"), JsonSerializer.Serialize(r, opts));
    }

    public static Route Load(string name, out string error)
    {
        error = null;
        var path = Path.Combine(Folder, SafeName(name) + ".json");
        if (!File.Exists(path)) { error = $"No route named \"{name}\"."; return null; }
        try
        {
            var r = JsonSerializer.Deserialize<Route>(File.ReadAllText(path));
            if (r?.Points == null || r.Points.Any(p => p == null || p.Length != 3)) { error = "Route file is damaged."; return null; }
            r.Name ??= SafeName(name);
            return r;
        }
        catch (Exception e) { error = "Route file is damaged: " + e.Message; return null; }
    }

    public static void Delete(string name)
    {
        var path = Path.Combine(Folder, SafeName(name) + ".json");
        if (File.Exists(path)) File.Delete(path);
    }
}


/// <summary>
/// Drops a waypoint every N yalms while you walk. When you pass through a zone line or a map change
/// (zoning flag, zone id change, or the position jumping), it records the last spot before it as the
/// "exit" and the first steady spot after it as a transition waypoint, then keeps recording.
/// </summary>
public sealed class RouteRecorder
{
    private const double JumpDistance = 20.0;   // yalms between two 10 Hz samples = teleport/zone line
    private const double SettleSeconds = 1.5;

    public Route Route { get; }
    public bool InTransition { get; private set; }

    private GameState lastSample;
    private double settleUntil;

    public RouteRecorder(string name, GameState s)
    {
        Route = new Route { Name = RouteStore.SafeName(name), Zone = s.Zone, Zones = new List<int>() };
        Add(s, false);
        lastSample = s;
    }

    private void Add(GameState s, bool transition)
    {
        Route.Points.Add(new[] { s.X, s.Y, s.Z });
        Route.Zones.Add(s.Zone);
        if (transition) Route.Transitions.Add(Route.Points.Count - 1);
    }

    private double DistFromLast(GameState s)
    {
        var last = Route.Points[^1];
        return Util.Dist(s.X, s.Y, s.Z, last[0], last[1], last[2]);
    }

    public void Mark(GameState s)
    {
        if (InTransition || s.Zoning) return;
        Add(s, false);
    }

    public void Tick(GameState s, double spacing, double now)
    {
        bool jumped = lastSample != null && !s.Zoning &&
                      (s.Zone != lastSample.Zone || Util.Dist(s.X, s.Y, s.Z, lastSample.X, lastSample.Y, lastSample.Z) > JumpDistance);

        if (!InTransition && (s.Zoning || jumped))
        {
            // Entering a zone line: the last steady sample is the exit spot on this side.
            InTransition = true;
            settleUntil = 0;
            if (lastSample != null && Util.Dist(lastSample.X, lastSample.Y, lastSample.Z, Route.Points[^1][0], Route.Points[^1][1], Route.Points[^1][2]) > 0.5)
                Add(lastSample, false);
        }

        if (InTransition)
        {
            if (s.Zoning) { settleUntil = 0; return; }
            if (settleUntil == 0) { settleUntil = now + SettleSeconds; return; }
            if (now < settleUntil) return;
            // Arrived and settled on the far side.
            Add(s, true);
            InTransition = false;
            lastSample = s;
            return;
        }

        if (DistFromLast(s) >= spacing) Add(s, false);
        lastSample = s;
    }
}

/// <summary>
/// Runs a recorded route on a loop. When a HELM point of an enabled type (and you have its tool)
/// comes within the detect radius, it works that point with a single-point HelmJob, then rejoins the
/// route at the nearest waypoint on the same stretch of map. Zone lines / map changes recorded in the
/// route are crossed by running into them from the side they were recorded on.
/// </summary>
public sealed class RouteJob : Job
{
    private const double JumpDistance = 20.0;
    private readonly string routeName;
    private Route route;
    private int wp, dir = 1, laps, stuckCount, crossFrom, advancedThisLap;
    private bool backAndForth;
    private double? lastDist;
    private double progressAt, crossStart, settleUntil;
    private double[] pushDir;
    private string state = "follow";   // follow | cross | zoning
    private GameState lastState;
    private HelmJob sub;
    private readonly List<(int Index, double X, double Y, double Z, double Until)> done = new();
    private readonly HashSet<string> warnedTool = new();
    public int Points, Attempts, Success, Fail, Broke, Crossings;

    public RouteJob(IGame game, BotSettings cfg, string routeName) : base(game, cfg) { this.routeName = routeName; }

    public override string Name => "route";
    public override bool HandlesZoning => true;
    public override string Describe()
    {
        if (route == null) return $"route \"{routeName}\"";
        var t = route.TransitionCount > 0 ? $", {route.TransitionCount} zone line{(route.TransitionCount == 1 ? "" : "s")}" : "";
        return $"route \"{routeName}\" ({route.Points.Count} waypoints{t})";
    }
    public override IEnumerable<string> WatchEntities => HelmJob.Types.Values.Select(t => t.Point).Distinct();
    public override IEnumerable<string> WatchItems => HelmJob.Types.Values.Select(t => t.Tool).Distinct();

    public override string StatsText()
    {
        int a = Attempts, s = Success, f = Fail, b = Broke;
        if (sub != null) { a += sub.Attempts; s += sub.Success; f += sub.Fail; b += sub.Broke; }
        return $"Laps {laps} | Points {Points} | Attempts {a} | Success {s} | Fail {f} | Tools broken {b} | Zone lines {Crossings}";
    }

    /// <summary>Nearest waypoint in the current zone, optionally limited to one map segment.</summary>
    private int NearestWaypoint(out double dist, int? segment = null)
    {
        var st = G.State;
        int best = -1; dist = double.MaxValue;
        for (int i = 0; i < route.Points.Count; i++)
        {
            if (route.ZoneOf(i) != st.Zone) continue;
            if (segment != null && route.SegmentOf(i) != segment) continue;
            var p = route.Points[i];
            double d = Util.Dist(st.X, st.Y, st.Z, p[0], p[1], p[2]);
            if (d < dist) { dist = d; best = i; }
        }
        return best;
    }

    public override string Start()
    {
        route = RouteStore.Load(routeName, out var err);
        if (route == null) return err;
        if (route.Points.Count < 2) return "Route needs at least 2 waypoints.";
        int i = NearestWaypoint(out var d);
        if (i < 0) return $"Route \"{routeName}\" doesn't pass through this zone (zone {G.State.Zone}).";
        if (d > Cfg.RouteMaxStart) return $"You are {d:0} yalms from the route; walk closer first.";

        backAndForth = Cfg.RouteBackAndForth;
        int last = route.Points.Count - 1;
        if (!backAndForth && (route.SegmentOf(last) != route.SegmentOf(0) || route.ZoneOf(last) != route.ZoneOf(0)))
        {
            backAndForth = true;
            G.Log("This route ends on a different map than it starts, so it can't loop straight back. Running it back and forth instead.");
        }
        wp = i; dir = 1; state = "follow";
        lastDist = null; progressAt = G.Now; lastState = G.State;
        return null;
    }

    public override void Stop()
    {
        sub?.Stop();
        base.Stop();
    }

    private bool RecentlyDone(Ent e, double now)
    {
        done.RemoveAll(x => x.Until < now);
        // A relocated point keeps its index but moves, so match on index AND position.
        return done.Any(x => x.Index == e.Index && Util.Dist(e.X, e.Y, e.Z, x.X, x.Y, x.Z) < 3.0);
    }

    private (Ent, string) Scan(double now)
    {
        Ent best = null; string bestKind = null;
        foreach (var e in G.State.Ents)
        {
            var kind = HelmJob.Types.FirstOrDefault(t => string.Equals(t.Value.Point, e.Name, StringComparison.OrdinalIgnoreCase)).Key;
            if (kind == null || !Cfg.RouteGathers(kind)) continue;
            if (e.Distance <= 0 || e.Distance > Cfg.RouteDetect || RecentlyDone(e, now)) continue;
            var tool = HelmJob.Types[kind].Tool;
            if (G.State.ItemCount(tool) <= 0)
            {
                if (warnedTool.Add(kind)) G.Log($"Passing {HelmJob.Types[kind].Point}s: no {tool} in inventory.");
                continue;
            }
            if (best == null || e.Distance < best.Distance) { best = e; bestKind = kind; }
        }
        return (best, bestKind);
    }

    /// <summary>True if going from waypoint a to the adjacent waypoint b means passing a zone line.</summary>
    private bool Crosses(int a, int b) => b == a + 1 ? route.IsTransition(b) : b == a - 1 ? route.IsTransition(a) : false;

    private bool Advance(double now)
    {
        int n = route.Points.Count, from = wp, next = wp + dir;
        advancedThisLap++;
        if (next >= n || next < 0)
        {
            // Only count a lap once we've covered at least half the route (starting right at the end
            // of a route shouldn't count as a finished lap).
            if (advancedThisLap >= Math.Max(2, n / 2))
            {
                laps++;
                advancedThisLap = 0;
                if (Cfg.RouteMaxLaps > 0 && laps >= Cfg.RouteMaxLaps) return false;
            }
            if (backAndForth) { dir = -dir; next = wp + dir; }
            else next = next >= n ? 0 : n - 1;
        }
        wp = next; lastDist = null; progressAt = now;

        if (Crosses(from, next))
        {
            // Run on through the zone line in the direction we were travelling when we reached it:
            // from the waypoint before `from` (in travel direction) toward `from`.
            int before = from - (next - from);
            var p = route.Points[from];
            double[] dv;
            if (before >= 0 && before < n && route.SegmentOf(before) == route.SegmentOf(from))
            {
                var q = route.Points[before];
                dv = new[] { p[0] - q[0], p[1] - q[1], p[2] - q[2] };
            }
            else
            {
                dv = new[] { p[0] - G.State.X, p[1] - G.State.Y, p[2] - G.State.Z };
            }
            double len = Math.Sqrt(dv[0] * dv[0] + dv[1] * dv[1] + dv[2] * dv[2]);
            pushDir = len > 0.01 ? new[] { dv[0] / len, dv[1] / len, dv[2] / len } : new double[] { 1, 0, 0 };
            crossFrom = from;
            crossStart = now;
            state = "cross";
        }
        return true;
    }

    private bool Jumped(GameState s) =>
        lastState != null && (s.Zone != lastState.Zone || Util.Dist(s.X, s.Y, s.Z, lastState.X, lastState.Y, lastState.Z) > JumpDistance);

    public override TickResult Tick(double now)
    {
        var s = G.State;
        // The game may stop sending updates while it loads the next map.
        bool stale = now - s.ReceivedAt > 1.0;
        bool loading = s.Zoning || stale;
        bool jumped = !loading && Jumped(s);
        if (!loading) lastState = s;

        // ---- Crossing a zone line / map change ----
        if (state == "cross")
        {
            if (loading || jumped)
            {
                G.StopRunning();
                state = "zoning";
                settleUntil = loading ? 0 : now + 1.5;
                StatusText = "Changing maps...";
                return TickResult.None;
            }
            if (now - crossStart > 10)
            {
                G.StopRunning();
                return TickResult.Stop($"Couldn't get through the zone line at waypoint {crossFrom + 1}.");
            }
            var me = G.State;
            G.RunTowards(me.X + pushDir[0] * 10, me.Y + pushDir[1] * 10, me.Z + pushDir[2] * 10);
            StatusText = $"Heading through the zone line at waypoint {crossFrom + 1}...";
            return TickResult.None;
        }

        if (state == "zoning")
        {
            if (loading) { settleUntil = 0; StatusText = "Changing maps..."; return TickResult.None; }
            if (settleUntil == 0) { settleUntil = now + 1.5; return TickResult.None; }
            if (now < settleUntil) return TickResult.None;
            Crossings++;
            if (route.ZoneOf(wp) != s.Zone)
                return TickResult.Stop($"Ended up in zone {s.Zone}, but the route expected zone {route.ZoneOf(wp)}.");
            double d = G.DistanceTo(route.Points[wp][0], route.Points[wp][1], route.Points[wp][2]);
            if (d > 30)
            {
                // Arrived somewhere else on the map: rejoin at the nearest waypoint on this map.
                int i = NearestWaypoint(out var nd);
                if (i < 0 || nd > Cfg.RouteMaxStart) return TickResult.Stop("Went through the zone line but ended up away from the route.");
                wp = i;
            }
            state = "follow";
            lastDist = null; progressAt = now;
            return TickResult.None;
        }

        // ---- Following ----
        if (stale && !s.Zoning) return TickResult.None;   // brief hiccup; the session pauses if it lasts
        if (s.Zoning || jumped)
        {
            G.StopRunning();
            return TickResult.Stop("Zoned or warped unexpectedly.");
        }

        if (now < WaitUntil) return TickResult.None;

        if (sub != null)
        {
            var r = sub.Tick(now);
            StatusText = $"[{sub.Kind}] {sub.StatusText}";
            if (sub.RequestStop != null) { RequestStop = sub.RequestStop; return TickResult.None; }
            if (r.Action == TickAction.Done || r.Action == TickAction.Stop)
            {
                Attempts += sub.Attempts; Success += sub.Success; Fail += sub.Fail; Broke += sub.Broke;
                // Remember the spot so we don't loop back onto it at once; a point that moved or
                // despawned isn't remembered, its new location is fair game.
                if (r.Reason != "point moved" && r.Reason != "point despawned" && sub.Target is int idx)
                {
                    var e = G.State.Ents.FirstOrDefault(x => x.Index == idx);
                    if (e != null) done.Add((idx, e.X, e.Y, e.Z, now + (r.Reason == "stuck" ? 300 : Cfg.RouteRevisit)));
                }
                G.Log($"Done with {sub.PointName} ({r.Reason ?? "finished"}). Back to the route.");
                sub = null;
                // Rejoin on the same stretch of map so we don't pick a waypoint on a floor above/below.
                int i = NearestWaypoint(out _, route.SegmentOf(wp));
                if (i >= 0) wp = i;
                lastDist = null; progressAt = now;
            }
            return TickResult.None;
        }

        var (point, kind) = Scan(now);
        if (point != null)
        {
            G.StopRunning();
            sub = new HelmJob(G, Cfg, kind, point, Cfg.RouteAttempts);
            Points++;
            WaitUntil = now + Util.Rand(0.2, 0.6);
            return TickResult.None;
        }

        var p = route.Points[wp];
        double dist = G.DistanceTo(p[0], p[1], p[2]);
        if (dist <= Cfg.RouteReach)
        {
            stuckCount = 0;
            if (!Advance(now)) { G.StopRunning(); return TickResult.Stop($"Finished {laps} laps."); }
            return TickResult.None;
        }

        if (lastDist == null || dist < lastDist - 1.0) { lastDist = dist; progressAt = now; }
        else if (now - progressAt > 4.0)
        {
            if (++stuckCount >= 3) { G.StopRunning(); return TickResult.Stop($"Stuck near waypoint {wp + 1}."); }
            G.Log($"Stuck going to waypoint {wp + 1}; trying the next one.");
            if (!Advance(now)) { G.StopRunning(); return TickResult.Stop($"Finished {laps} laps."); }
            return TickResult.None;
        }

        G.RunTowards(p[0], p[1], p[2]);
        StatusText = $"Waypoint {wp + 1}/{route.Points.Count} (lap {laps + 1})";
        return TickResult.None;
    }

    public override void OnText(string msg) => sub?.OnText(msg);
    public override void OnEvent(string type, JsonElement m) => sub?.OnEvent(type, m);
}
