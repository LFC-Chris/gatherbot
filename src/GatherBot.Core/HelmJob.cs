namespace GatherBot.Core;

/// <summary>
/// Mining / logging / excavation / harvesting. LandSandBoat gathers by TRADING the tool to the point
/// (xi.helm.onTrade): within 6 yalms, 3 s server gap between attempts, points relocate after use.
/// In "single point" mode (used by routes) it works one point and returns Done when it's used up.
/// </summary>
public sealed class HelmJob : Job
{
    public static readonly Dictionary<string, (string Point, string Tool)> Types = new()
    {
        ["mining"] = ("Mining Point", "Pickaxe"),
        ["logging"] = ("Logging Point", "Hatchet"),
        ["excavation"] = ("Excavation Point", "Pickaxe"),
        ["harvesting"] = ("Harvesting Point", "Sickle"),
    };

    public int Attempts, Success, Fail, Broke;
    public int? Target { get; private set; }

    private readonly string kind;
    private readonly int? onlyIndex;
    private readonly int maxAttempts;
    private readonly (double X, double Y, double Z) origin;
    private readonly Dictionary<int, double> blacklist = new();
    private string state = "find";
    private double lastDist, progressAt, tradeAt;
    private bool sawEvent;

    public HelmJob(IGame game, BotSettings cfg, string kind, Ent onlyPoint = null, int maxAttempts = 0) : base(game, cfg)
    {
        this.kind = kind;
        this.maxAttempts = maxAttempts;
        if (onlyPoint != null)
        {
            onlyIndex = onlyPoint.Index;
            origin = (onlyPoint.X, onlyPoint.Y, onlyPoint.Z);
        }
    }

    public string Kind => kind;
    public string PointName => onlyIndex == null && Cfg.HelmPointOverride != "" ? Cfg.HelmPointOverride : Types[kind].Point;
    public string ToolName => onlyIndex == null && Cfg.HelmToolOverride != "" ? Cfg.HelmToolOverride : Types[kind].Tool;

    public override string Name => kind;
    public override string Describe() => $"{kind} ({ToolName} -> {PointName})";
    public override IEnumerable<string> WatchEntities => new[] { PointName };
    public override IEnumerable<string> WatchItems => new[] { ToolName };
    public override string StatsText() => $"Attempts {Attempts} | Success {Success} | Fail {Fail} | Tools broken {Broke}";
    public override bool AtSafePoint => state == "find" || state == "move";
    public override void OnResume(double now) { progressAt = now; }

    public override string Start()
    {
        if (!G.State.ItemKnown(ToolName)) return $"Unknown tool item \"{ToolName}\".";
        if (G.State.ItemCount(ToolName) == 0) return $"You have no {ToolName}.";
        state = "find";
        return null;
    }

    private Ent FindTarget(int index) => G.State.Ents.FirstOrDefault(e => e.Index == index);

    private Ent FindNearest(double now)
    {
        Ent best = null;
        foreach (var e in G.State.Ents)
        {
            if (!string.Equals(e.Name, PointName, StringComparison.OrdinalIgnoreCase)) continue;
            if (blacklist.TryGetValue(e.Index, out var until) && until > now) continue;
            if (e.Distance > 0 && e.Distance <= Cfg.HelmRadius && (best == null || e.Distance < best.Distance)) best = e;
        }
        return best;
    }

    public override TickResult Tick(double now)
    {
        if (now < WaitUntil) return TickResult.None;
        bool single = onlyIndex != null;

        if (state == "find")
        {
            Ent t;
            if (single)
            {
                t = FindTarget(onlyIndex.Value);
                if (t == null) return TickResult.Done("point despawned");
                if (Util.Dist(t.X, t.Y, t.Z, origin.X, origin.Y, origin.Z) > 3.0) return TickResult.Done("point moved");
                if (maxAttempts > 0 && Attempts >= maxAttempts) return TickResult.Done("attempt limit");
            }
            else
            {
                t = FindNearest(now);
                if (t == null)
                {
                    G.StopRunning();
                    StatusText = $"No {PointName} within {Cfg.HelmRadius:0} yalms; searching...";
                    WaitUntil = now + 2.0;
                    return TickResult.None;
                }
            }
            Target = t.Index;
            lastDist = t.Distance; progressAt = now;
            state = t.Distance <= 5.0 ? "trade" : "move";
            return TickResult.None;
        }

        var target = Target == null ? null : FindTarget(Target.Value);
        if (target == null)
        {
            G.StopRunning();
            if (single) return TickResult.Done("point despawned");
            state = "find";
            return TickResult.None;
        }
        double d = target.Distance;

        switch (state)
        {
            case "move":
                if (!single && !Cfg.HelmAutoMove)
                {
                    if (d <= 5.0) state = "trade";
                    else
                    {
                        StatusText = $"Nearest point is {d:0.0} yalms away (auto-move off).";
                        WaitUntil = now + 1.0;
                        state = "find";
                    }
                    return TickResult.None;
                }
                if (d <= 4.0)
                {
                    G.StopRunning();
                    state = "trade";
                    WaitUntil = now + Util.Rand(0.4, 0.9);
                    return TickResult.None;
                }
                if (d < lastDist - 1.0) { lastDist = d; progressAt = now; }
                else if (now - progressAt > 4.0)
                {
                    G.StopRunning();
                    if (single) return TickResult.Done("stuck");
                    G.Log($"Stuck walking to point #{target.Index}; skipping it for 2 minutes.");
                    blacklist[target.Index] = now + 120;
                    state = "find";
                    return TickResult.None;
                }
                G.RunTowards(target.X, target.Y, target.Z);
                StatusText = $"Walking to {PointName} ({d:0.0} yalms)";
                return TickResult.None;

            case "trade":
                if (d > 5.5)
                {
                    state = "move"; lastDist = d; progressAt = now;
                    return TickResult.None;
                }
                int tools = G.State.ItemCount(ToolName);
                if (tools <= 0)
                    return single ? TickResult.Done("no tool") : TickResult.Stop($"Out of {ToolName}s.");
                G.Trade(target.Index, ToolName);
                Attempts++;
                tradeAt = now; sawEvent = false;
                state = "wait";
                StatusText = $"Gathering... ({tools - 1} tools left)";
                return TickResult.None;

            case "wait":
                if (G.State.Status == 4) { sawEvent = true; return TickResult.None; }
                double elapsed = now - tradeAt;
                if ((sawEvent && elapsed > 1.0) || elapsed > 8.0)
                {
                    state = "find";
                    WaitUntil = now + Cfg.HelmDelay + Cfg.RandomDelay();
                }
                return TickResult.None;
        }
        return TickResult.None;
    }

    public override void OnText(string msg)
    {
        if (state != "wait" && state != "find") return;
        if (Has(msg, "obtained", "you successfully", "you dig up", "you obtain")) Success++;
        else if (Has(msg, "unable to", "nothing", "fail")) Fail++;
        if (msg.Contains("break") && Has(msg, "pickaxe", "hatchet", "sickle", "your")) Broke++;
        if (Has(msg, "cannot carry", "inventory is full")) RequestStop = "Inventory is full.";
        if (msg.Contains("is possible here") && Target != null) blacklist[Target.Value] = G.Now + 30;
    }

    public override void OnEvent(string type, System.Text.Json.JsonElement m)
    {
        if (type == "err" && m.TryGetProperty("what", out var w) && w.GetString() == "trade")
        {
            // Bridge couldn't find the tool (count was stale); the next tick re-checks.
            state = "find";
        }
    }
}
