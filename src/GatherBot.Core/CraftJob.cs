using System.Text.Json;
using System.Text.RegularExpressions;

namespace GatherBot.Core;

/// <summary>
/// Synthesis via the 0x096 combine packet (no menu or /lastsynth needed). LSB requires 15 s between
/// synth starts. Recipe: crystal + comma-separated ingredients, "x2" for repeats.
/// </summary>
public sealed class CraftJob : Job
{
    public int Synths, Successes, HQ, Breaks, SkillUps;
    private string state = "synth";
    private double lastStart = -100;
    private bool sawSynth;
    private List<string> ingredients = new();

    public CraftJob(IGame game, BotSettings cfg) : base(game, cfg)
    {
        ingredients = ParseIngredients(cfg.CraftIngredients);
    }

    public static List<string> ParseIngredients(string text)
    {
        var list = new List<string>();
        foreach (var raw in (text ?? "").Split(','))
        {
            var part = raw.Trim();
            if (part == "") continue;
            var m = Regex.Match(part, @"^(.*?)\s*[xX*]\s*(\d+)$");
            string name = m.Success ? m.Groups[1].Value.Trim() : part;
            int n = m.Success ? int.Parse(m.Groups[2].Value) : 1;
            for (int i = 0; i < n; i++) list.Add(name);
        }
        return list;
    }

    public override string Name => "craft";
    public override string Describe() => $"crafting ({Cfg.CraftCrystal} + {Cfg.CraftIngredients})";
    public override IEnumerable<string> WatchItems => ingredients.Distinct(StringComparer.OrdinalIgnoreCase).Append(Cfg.CraftCrystal);
    public override bool AtSafePoint => state == "synth";
    public override string StatsText() => $"Synths {Synths} | Success {Successes} (HQ {HQ}) | Broke {Breaks} | Skill-ups {SkillUps}";

    public override string Start()
    {
        if (ingredients.Count == 0 || ingredients.Count > 8) return "Recipe needs 1 to 8 ingredients.";
        if (!G.State.ItemKnown(Cfg.CraftCrystal)) return $"Unknown crystal \"{Cfg.CraftCrystal}\".";
        foreach (var n in ingredients)
            if (!G.State.ItemKnown(n)) return $"Unknown ingredient \"{n}\".";
        state = "synth";
        return null;
    }

    private string Missing()
    {
        if (G.State.ItemCount(Cfg.CraftCrystal) <= 0) return Cfg.CraftCrystal;
        foreach (var g in ingredients.GroupBy(x => x, StringComparer.OrdinalIgnoreCase))
            if (G.State.ItemCount(g.Key) < g.Count()) return g.Key;
        return null;
    }

    public override TickResult Tick(double now)
    {
        if (now < WaitUntil) return TickResult.None;
        int st = G.State.Status;

        if (state == "synth")
        {
            if (Cfg.CraftCount > 0 && Synths >= Cfg.CraftCount) return TickResult.Stop($"Finished {Cfg.CraftCount} synths.");
            if (st != 0) { StatusText = "Waiting to be idle..."; WaitUntil = now + 1.0; return TickResult.None; }
            double gap = 15.5 + Cfg.RandomDelay();   // the server needs 15 s between synths
            if (now - lastStart < gap)
            {
                WaitUntil = lastStart + gap;
                StatusText = "Waiting for the synth cooldown...";
                return TickResult.None;
            }
            var missing = Missing();
            if (missing != null) return TickResult.Stop($"Out of {missing}.");
            G.Synth(Cfg.CraftCrystal, ingredients);
            Synths++;
            lastStart = now; sawSynth = false;
            state = "wait";
            StatusText = $"Synthesizing #{Synths}...";
        }
        else if (state == "wait")
        {
            if (st != 0) sawSynth = true;
            if ((sawSynth && st == 0) || now - lastStart > 25.0)
            {
                state = "synth";
                WaitUntil = now + 0.5 + Cfg.RandomDelay();
            }
        }
        return TickResult.None;
    }

    public override void OnEvent(string type, JsonElement m)
    {
        switch (type)
        {
            case "synth_anim":
                int a = m.GetProperty("a").GetInt32();
                if (a >= 2 && a <= 4) HQ++;
                break;
            case "synth_result":
                // SynthesisResult enum in LandSandBoat (src/map/enums/synthesis_result.h).
                switch (m.GetProperty("r").GetInt32())
                {
                    case 0x00: case 0x0C: Successes++; break;
                    case 0x01: case 0x02: case 0x0E: Breaks++; break;
                    case 0x03: RequestStop = "That combination of materials cannot be synthesized. Check the recipe."; break;
                    case 0x06: RequestStop = "That recipe is beyond your current craft skill."; break;
                    case 0x07: RequestStop = "You cannot hold more than one of that (Rare) item."; break;
                    case 0x0D: lastStart = G.Now; state = "synth"; break;
                }
                break;
            case "err":
                if (m.TryGetProperty("what", out var w) && w.GetString() == "synth")
                    RequestStop = "Synth failed: " + m.GetProperty("m").GetString();
                break;
        }
    }

    public override void OnText(string msg)
    {
        if (Has(msg, "skill rises", "skill reaches")) SkillUps++;
        if (msg.Contains("wait longer")) { lastStart = G.Now; state = "synth"; }
        if (Has(msg, "cannot carry", "inventory is full")) RequestStop = "Inventory is full.";
    }
}
