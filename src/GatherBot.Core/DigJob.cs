namespace GatherBot.Core;

/// <summary>
/// Chocobo digging. LSB: mounted + Gysahl Greens, 15 s cooldown at rank 0, must be 5+ yalms from the
/// last dig, daily limit DIG_FATIGUE (default 100). Loop: dig, ride to a fresh spot, wait, dig.
/// </summary>
public sealed class DigJob : Job
{
    private const string Greens = "Gysahl Greens";
    public int Digs, Found, Nothing;
    private string state = "dig";
    private double lastDig, moveStart;
    private (double X, double Y, double Z) anchor, lastSpot, waypoint;

    public DigJob(IGame game, BotSettings cfg) : base(game, cfg) { }

    public override string Name => "dig";
    public override string Describe() => "chocobo digging";
    public override IEnumerable<string> WatchItems => new[] { Greens };
    public override string StatsText() => $"Digs {Digs} | Found {Found} | Nothing {Nothing}";

    public override string Start()
    {
        if (G.State.Status != 5) return "Mount your chocobo first.";
        if (G.State.ItemCount(Greens) <= 0) return "You have no Gysahl Greens.";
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
                WaitUntil = now + Util.Rand(2.0, 2.0 + Cfg.Jitter);
                StatusText = $"Digging... ({greens} greens left)";
                break;

            case "settle":
                waypoint = NewWaypoint();
                moveStart = now;
                state = "move";
                break;

            case "move":
                double moved = Util.Dist(s.X, s.Y, s.Z, lastSpot.X, lastSpot.Y, lastSpot.Z);
                if (moved >= Cfg.DigStep) { G.StopRunning(); state = "cooldown"; break; }
                if (G.DistanceTo(waypoint.X, waypoint.Y, waypoint.Z) < 1.5 || now - moveStart > 4.0)
                {
                    waypoint = NewWaypoint();
                    moveStart = now;
                }
                G.RunTowards(waypoint.X, waypoint.Y, waypoint.Z);
                StatusText = $"Moving to a fresh spot ({moved:0.0} / {Cfg.DigStep:0.0} yalms)";
                break;

            case "cooldown":
                double ready = lastDig + Cfg.DigCooldown;
                if (now < ready)
                {
                    StatusText = $"Cooldown {ready - now:0}s";
                    WaitUntil = Math.Min(ready + Util.Rand(0.2, Math.Max(0.2, Cfg.Jitter)), now + 0.5);
                    break;
                }
                state = "dig";
                break;
        }
        return TickResult.None;
    }

    public override void OnText(string msg)
    {
        if (Has(msg, "obtained", "you dig up", "you find")) Found++;
        else if (msg.Contains("nothing")) Nothing++;
        if (msg.Contains("wait longer")) lastDig = G.Now;
        if (Has(msg, "cannot carry", "inventory is full")) RequestStop = "Inventory is full.";
    }
}
