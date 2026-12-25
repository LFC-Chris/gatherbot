using System.Text.Json;

namespace GatherBot.Core;

/// <summary>
/// Fishing on LandSandBoat: /fish, the server sends 0x115 on a bite, and we answer with 0x110 mode 3
/// (fish landed) using the key from 0x115. The server still rolls the catch against your skill.
/// </summary>
public sealed class FishJob : Job
{
    public int Casts, Bites, Caught, Lost;
    private string state = "cast";
    private double castAt, catchAt, reelAt;
    private bool sawFishing;
    private long special;

    public FishJob(IGame game, BotSettings cfg) : base(game, cfg) { }

    public override string Name => "fishing";
    public override string Describe() => "fishing";
    public override string StatsText() => $"Casts {Casts} | Bites {Bites} | Caught {Caught} | Lost {Lost}";
    public override bool AtSafePoint => state == "cast";

    public override TickResult Tick(double now)
    {
        if (now < WaitUntil) return TickResult.None;
        int st = G.State.Status;

        switch (state)
        {
            case "cast":
                if (Cfg.FishMaxCasts > 0 && Casts >= Cfg.FishMaxCasts) return TickResult.Stop($"Reached {Cfg.FishMaxCasts} casts.");
                if (st != 0)
                {
                    StatusText = "Waiting to be idle before casting...";
                    WaitUntil = now + 1.0;
                    return TickResult.None;
                }
                G.Command("/fish");
                Casts++;
                castAt = now; sawFishing = false;
                state = "casting";
                StatusText = "Line is in the water...";
                break;

            case "casting":
                if (st != 0) sawFishing = true;
                double e = now - castAt;
                if ((sawFishing && st == 0 && e > 2.0) || (!sawFishing && e > 6.0) || e > 60.0)
                {
                    state = "cast";
                    WaitUntil = now + Cfg.FishRecast + Cfg.RandomDelay();
                }
                break;

            case "hooked":
                if (now >= catchAt)
                {
                    G.FishEnd(special);
                    state = "reeling"; reelAt = now;
                    StatusText = "Reeling in...";
                }
                break;

            case "reeling":
                double r = now - reelAt;
                if ((st == 0 && r > 1.5) || r > 12.0)
                {
                    state = "cast";
                    WaitUntil = now + Cfg.FishRecast + Cfg.RandomDelay();
                }
                break;
        }
        return TickResult.None;
    }

    public override void OnEvent(string type, JsonElement m)
    {
        if (type != "fish_bite" || (state != "casting" && state != "cast")) return;
        int limit = m.GetProperty("time").GetInt32();
        special = m.GetProperty("special").GetInt64();
        Bites++;
        double delay = Util.Rand(Cfg.FishCatchMin, Cfg.FishCatchMax);
        if (limit > 0 && delay > limit - 2) delay = Math.Max(1.0, limit - 2);
        catchAt = G.Now + delay;
        state = "hooked";
        StatusText = $"Something bit! Landing it in {delay:0.0}s";
    }

    public override void OnText(string msg)
    {
        if (Has(msg, "without bait", "can't fish", "cannot fish", "need bait"))
        {
            RequestStop = "Cannot fish (check rod, bait, and that you are facing water).";
            return;
        }
        if (msg.Contains("caught") && !Has(msg, "didn't catch", "did not catch")) Caught++;
        else if (Has(msg, "got away", "line breaks", "rod breaks", "lost your catch", "lack of skill")) Lost++;
        if (Has(msg, "cannot carry", "inventory is full")) RequestStop = "Inventory is full.";
    }
}
