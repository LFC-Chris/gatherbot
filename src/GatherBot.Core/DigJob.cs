namespace GatherBot.Core;

/// <summary>
/// Chocobo digging. LSB: mounted + Gysahl Greens, 15 s cooldown at rank 0, must be 5+ yalms from the
/// last dig, daily limit DIG_FATIGUE (default 100). Loop: dig, ride to a fresh spot, wait, dig.
/// The fresh spot is either a random point near where you started, or the next stretch of a saved
/// route (DigUseRoute), which keeps you on paths you know are clear and can cross zone lines.
/// </summary>
public sealed class DigJob : Job
{
    private const string Greens = "Gysahl Greens";
    public int Digs, Found, Nothing;
    private string state = "dig";
    private double lastDig, moveStart, digReadyAt;
    private (double X, double Y, double Z) anchor, lastSpot, waypoint;
    private readonly bool useRoute;
    private readonly string routeName;
    private RouteFollower follow;

    public DigJob(IGame game, BotSettings cfg) : base(game, cfg)
    {
        useRoute = cfg.DigUseRoute;
        routeName = cfg.DigRouteName;
    }

    public override string Name => "dig";
    public override bool HandlesZoning => useRoute;
    public override string Describe() => useRoute ? $"chocobo digging along route \"{routeName}\"" : "chocobo digging";
    public override IEnumerable<string> WatchItems => new[] { Greens };
    public override string StatsText()
    {
        var s = $"Digs {Digs} | Found {Found} | Nothing {Nothing}";
        if (follow != null) s += $" | Laps {follow.Laps} | Zone lines {follow.Crossings}";
        return s;
    }

    public override string Start()
    {
        if (G.State.Status != 5) return "Mount your chocobo first.";
        if (G.State.ItemCount(Greens) <= 0) return "You have no Gysahl Greens.";
        if (useRoute)
        {
            if (string.IsNullOrWhiteSpace(routeName)) return "Pick a route on the Chocobo Dig tab.";
            var route = RouteStore.Load(routeName, out var err);
            if (route == null) return err;
            follow = new RouteFollower(G, Cfg, route, maxLaps: 0);   // digging stops on its own limits
            var why = follow.Start(Cfg.RouteBackAndForth);
            if (why != null) return why;
        }
        anchor = (G.State.X, G.State.Y, G.State.Z);
        state = "dig";
        return null;
    }

    private (double, double, double) NewWaypoint()
    {
        double r = Cfg.DigRadius;
        // Offset all three axes: independent of which one the client uses for height.
        return (anchor.X + Util.Rand(-r, r), anchor.Y + Util.Rand(-r, r), anchor.Z + Util.Rand(-r, r));
    }

    public override TickResult Tick(double now)
    {
        // On a route, zone-line crossings come first (status is unreliable while the next map loads).
        if (follow != null)
        {
            var guard = follow.Guard(now);
            if (guard != null) { StatusText = follow.StatusText; return guard.Value; }
        }
        if (now < WaitUntil) return TickResult.None;
        var s = G.State;
        if (s.Status != 5) { G.StopRunning(); return TickResult.Stop("You are no longer on a chocobo."); }

        switch (state)
        {
            case "dig":
                if (Cfg.DigMax > 0 && Digs >= Cfg.DigMax) return TickResult.Stop($"Reached {Cfg.DigMax} digs (daily fatigue limit).");
                int greens = s.ItemCount(Greens);
                if (greens <= 0) return TickResult.Stop("Out of Gysahl Greens.");
                G.StopRunning();
                G.Command("/dig");
                Digs++;
                lastDig = now;
                lastSpot = (s.X, s.Y, s.Z);
                state = "settle";
                WaitUntil = now + 2.0 + Cfg.RandomDelay();
                StatusText = $"Digging... ({greens} greens left)";
                break;

            case "settle":
                waypoint = NewWaypoint();
                moveStart = now;
                follow?.ResetProgress(now);   // we stood still to dig; don't count that as stuck
                state = "move";
                break;

            case "move":
                double moved = Util.Dist(s.X, s.Y, s.Z, lastSpot.X, lastSpot.Y, lastSpot.Z);
                if (moved >= Cfg.DigStep) { G.StopRunning(); EnterCooldown(); break; }
                if (follow != null)
                {
                    var res = follow.Step(now);
                    StatusText = $"Riding the route to a fresh spot ({moved:0.0} / {Cfg.DigStep:0.0} yalms) - {follow.StatusText}";
                    if (res.Action != TickAction.None) return res;
                    break;
                }
                if (G.DistanceTo(waypoint.X, waypoint.Y, waypoint.Z) < 1.5 || now - moveStart > 4.0)
                {
                    waypoint = NewWaypoint();
                    moveStart = now;
                }
                G.RunTowards(waypoint.X, waypoint.Y, waypoint.Z);
                StatusText = $"Moving to a fresh spot ({moved:0.0} / {Cfg.DigStep:0.0} yalms)";
                break;

            case "cooldown":
                // The random extra delay is picked once per dig (EnterCooldown), so it really applies.
                if (now < digReadyAt)
                {
                    StatusText = $"Cooldown {digReadyAt - now:0}s";
                    WaitUntil = Math.Min(digReadyAt, now + 0.5);
                    break;
                }
                state = "dig";
                break;
        }
        return TickResult.None;
    }

    private void EnterCooldown()
    {
        digReadyAt = lastDig + Cfg.DigCooldown + Cfg.RandomDelay();
        state = "cooldown";
    }

    public override bool AtSafePoint => state == "cooldown" || state == "dig";
    public override void OnResume(double now) { follow?.ResetProgress(now); moveStart = now; }

    public override void OnText(string msg)
    {
        if (Has(msg, "obtained", "you dig up", "you find")) Found++;
        else if (msg.Contains("nothing")) Nothing++;
        if (msg.Contains("wait longer")) { lastDig = G.Now; if (state == "cooldown") EnterCooldown(); }
        if (Has(msg, "cannot carry", "inventory is full")) RequestStop = "Inventory is full.";
    }
}
