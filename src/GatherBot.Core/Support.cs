namespace GatherBot.Core;

/// <summary>
/// Dancer job abilities for farming (DNC main or support job). Numbers come from LandSandBoat
/// (data/abilities.yaml, data/status_effects.yaml, scripts/actions/abilities):
///   Sambas share recast 216 and give buffs 368 (Drain), 369 (Aspir), 370 (Haste).
///   Curing Waltz I-V: levels 15/30/45/70/87, TP 200/350/500/650/800, recasts 217/186/187/188/189.
///   Healing Waltz: level 35, 200 TP, recast 215; removes one "waltzable" debuff.
/// </summary>
public sealed class DancerSupport
{
    public const int DNC = 19;

    private sealed record Ability(string Name, int Level, int Tp, int Recast);

    private static readonly Dictionary<string, Ability[]> Sambas = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Drain Samba"] = new[] { new Ability("Drain Samba III", 65, 400, 216), new Ability("Drain Samba II", 35, 250, 216), new Ability("Drain Samba", 5, 100, 216) },
        ["Aspir Samba"] = new[] { new Ability("Aspir Samba II", 60, 250, 216), new Ability("Aspir Samba", 25, 100, 216) },
        ["Haste Samba"] = new[] { new Ability("Haste Samba", 45, 350, 216) },
    };
    private static readonly int[] SambaBuffs = { 368, 369, 370 };

    private static readonly Ability[] CuringWaltzes =
    {
        new("Curing Waltz V", 87, 800, 189), new("Curing Waltz IV", 70, 650, 188), new("Curing Waltz III", 45, 500, 187),
        new("Curing Waltz II", 30, 350, 186), new("Curing Waltz", 15, 200, 217),
    };
    private static readonly Ability HealingWaltz = new("Healing Waltz", 35, 200, 215);

    /// <summary>Debuffs Healing Waltz can remove (flag "waltzable" in status_effects.yaml), with names for the log.</summary>
    public static readonly Dictionary<int, string> Waltzable = new()
    {
        [3] = "Poison", [4] = "Paralysis", [5] = "Blindness", [6] = "Silence", [8] = "Disease", [9] = "Curse",
        [11] = "Bind", [12] = "Weight", [13] = "Slow", [21] = "Addle", [30] = "Bane", [31] = "Plague",
        [128] = "Burn", [129] = "Frost", [130] = "Choke", [131] = "Rasp", [132] = "Shock", [133] = "Drown",
        [134] = "Dia", [135] = "Bio", [136] = "STR Down", [137] = "DEX Down", [138] = "VIT Down", [139] = "AGI Down",
        [140] = "INT Down", [141] = "MND Down", [142] = "CHR Down", [144] = "Max HP Down", [145] = "Max MP Down",
        [146] = "Accuracy Down", [147] = "Attack Down", [148] = "Evasion Down", [149] = "Defense Down", [156] = "Flash",
        [167] = "Magic Def. Down", [174] = "Magic Acc. Down", [175] = "Magic Atk. Down", [189] = "Max TP Down",
        [291] = "Enmity Down", [298] = "Crit. Evasion Down", [404] = "Magic Evasion Down",
    };

    private readonly IGame G;
    private readonly BotSettings cfg;
    private readonly Dictionary<int, double> debuffSince = new();
    private double busyUntil;

    public int SambasUsed, WaltzesUsed, CuresUsed;

    public DancerSupport(IGame game, BotSettings cfg) { G = game; this.cfg = cfg; }

    public bool Enabled => cfg.FarmUseSamba || cfg.FarmUseCuringWaltz || cfg.FarmUseHealingWaltz;

    private bool Usable(Ability a, GameState s) => s.JobLevel(DNC) >= a.Level && s.Tp >= a.Tp && s.RecastReady(a.Recast);

    private void Use(Ability a, double now, string why)
    {
        G.Command($"/ja \"{a.Name}\" <me>");
        G.Log($"{a.Name} ({why}).");
        busyUntil = now + 2.5;   // let the ability go off and the TP/recast update before deciding again
    }

    /// <summary>
    /// Uses at most one dancer ability if something calls for it. Returns true if it did (the caller
    /// should hold off on weapon skills this tick). inCombat enables sambas.
    /// </summary>
    public bool Tick(double now, bool inCombat)
    {
        var s = G.State;

        // Track how long each curable debuff has been on.
        foreach (var id in debuffSince.Keys.Where(id => !s.Buffs.Contains(id)).ToList()) debuffSince.Remove(id);
        foreach (var id in s.Buffs.Where(Waltzable.ContainsKey)) debuffSince.TryAdd(id, now);

        if (now < busyUntil || s.JobLevel(DNC) == 0) return false;

        // 1) Heal when HP is low (the strongest Curing Waltz you can afford right now).
        if (cfg.FarmUseCuringWaltz && s.Hpp < cfg.FarmWaltzBelow)
        {
            var w = CuringWaltzes.FirstOrDefault(a => Usable(a, s));
            if (w != null) { Use(w, now, $"{s.Hpp}% HP"); CuresUsed++; return true; }
        }

        // 2) Remove a debuff that has stuck around.
        if (cfg.FarmUseHealingWaltz && Usable(HealingWaltz, s))
        {
            var lasting = debuffSince.Where(kv => now - kv.Value >= cfg.FarmDebuffSeconds).Select(kv => kv.Key).ToList();
            if (lasting.Count > 0)
            {
                Use(HealingWaltz, now, string.Join(", ", lasting.Select(id => Waltzable[id])));
                WaltzesUsed++;
                return true;
            }
        }

        // 3) Keep a samba up while fighting.
        if (inCombat && cfg.FarmUseSamba && !SambaBuffs.Any(s.Buffs.Contains) && Sambas.TryGetValue(cfg.FarmSamba ?? "", out var tiers))
        {
            // Highest tier your level allows; if you can't afford it yet, wait for TP rather than using a weaker one.
            var best = tiers.FirstOrDefault(a => s.JobLevel(DNC) >= a.Level);
            if (best != null && Usable(best, s)) { Use(best, now, "samba wore off"); SambasUsed++; return true; }
        }
        return false;
    }
}

/// <summary>
/// Calls trusts (alter egos) from a list until they're all in the party. Only between fights, one at a
/// time, and only after the character has come to a complete stop (moving interrupts the cast, which
/// matters on routes). A trust that never shows up after 3 clean casts is skipped for the session.
/// </summary>
public sealed class TrustCaller
{
    private const double StillFor = 1.0;      // seconds without moving before casting
    private const double CastTimeout = 12.0;  // trust casts take ~5 s; allow for lag

    private readonly IGame G;
    private readonly List<string> trusts;
    private readonly Dictionary<string, int> failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> retryAt = new(StringComparer.OrdinalIgnoreCase);
    private string calling;
    private bool cast;                 // false = stopping / settling, true = /ma sent
    private double callStart, stillSince;
    private (double X, double Y, double Z) lastPos;
    private int interruptions;
    private bool disabled;

    public int Called;
    public bool Busy => calling != null;

    public TrustCaller(IGame game, string list)
    {
        G = game;
        trusts = (list ?? "").Split(',').Select(t => t.Trim()).Where(t => t != "").ToList();
    }

    public bool HasTrusts => trusts.Count > 0 && !disabled;

    /// <summary>
    /// Party names drop suffixes such as " II" or " (UC)", so "Shantotto II" shows up as "Shantotto".
    /// A trust counts as present if a party member's name starts its spell name.
    /// </summary>
    private static bool InParty(string spell, List<string> party) =>
        party.Any(p => !string.IsNullOrWhiteSpace(p) && spell.StartsWith(p.Trim(), StringComparison.OrdinalIgnoreCase));

    public string Missing(GameState s, double now)
    {
        if (!HasTrusts || s.Party.Count >= 5) return null;
        return trusts.FirstOrDefault(t => !InParty(t, s.Party)
                                          && (!failures.TryGetValue(t, out var f) || f < 3)
                                          && (!retryAt.TryGetValue(t, out var at) || now >= at));
    }

    /// <summary>Drives a call in progress. Returns status text while busy, null when there's nothing to do.</summary>
    public string Tick(double now)
    {
        var s = G.State;
        if (calling == null)
        {
            var next = Missing(s, now);
            if (next == null || s.Status != 0) return null;   // not while fighting, resting, mounted...
            calling = next; cast = false;
            stillSince = now; lastPos = (s.X, s.Y, s.Z);
            G.StopRunning();
            return $"Stopping to call {next}...";
        }

        if (InParty(calling, s.Party))
        {
            G.Log($"{calling} joined the party.");
            Called++;
            failures.Remove(calling);
            retryAt[calling] = now + 5;
            calling = null; interruptions = 0;
            return null;
        }

        if (!cast)
        {
            // Wait until we've actually stopped: a cast started while still sliding gets interrupted.
            G.StopRunning();
            if (Util.Dist(s.X, s.Y, s.Z, lastPos.X, lastPos.Y, lastPos.Z) > 0.05) { stillSince = now; lastPos = (s.X, s.Y, s.Z); }
            if (s.Status != 0) { calling = null; return null; }
            if (now - stillSince < StillFor) return $"Stopping to call {calling}...";
            G.Command($"/ma \"{calling}\" <me>");
            cast = true; callStart = now;
            lastPos = (s.X, s.Y, s.Z);
            return $"Calling {calling}...";
        }

        // Casting: stay put. If we moved anyway (knocked back, etc.) the cast is gone; try again.
        G.StopRunning();
        if (Util.Dist(s.X, s.Y, s.Z, lastPos.X, lastPos.Y, lastPos.Z) > 0.5) { Interrupted(now); return null; }
        if (now - callStart > CastTimeout)
        {
            int f = failures[calling] = (failures.TryGetValue(calling, out var n) ? n : 0) + 1;
            G.Log(f >= 3 ? $"{calling} didn't come after 3 tries; skipping it." : $"{calling} didn't come; will try again in a minute.");
            retryAt[calling] = now + 60;
            calling = null;
            return null;
        }
        return $"Calling {calling}...";
    }

    /// <summary>The cast was interrupted: retry soon, without counting it as a failed trust.</summary>
    private void Interrupted(double now)
    {
        if (calling == null) return;
        interruptions++;
        // After several interruptions in a row, back off for a while instead of hammering.
        retryAt[calling] = now + (interruptions >= 5 ? 60 : 3);
        if (interruptions >= 5) { G.Log($"Calling {calling} keeps getting interrupted; trying again in a minute."); interruptions = 0; }
        calling = null;
    }

    /// <summary>Stops a call in progress (a fight started).</summary>
    public void Cancel() => calling = null;

    public void OnText(string msg)
    {
        // e.g. "You cannot use Trust magic in this area." / "...cannot call alter egos..."
        if ((msg.Contains("trust") || msg.Contains("alter ego")) && (msg.Contains("cannot") || msg.Contains("unable") || msg.Contains("not able")))
        {
            if (!disabled) G.Log("Trusts can't be called here; not calling any more this run.");
            disabled = true;
            calling = null;
            return;
        }
        if (calling != null && cast && (msg.Contains("interrupted") || msg.Contains("unable to cast") || msg.Contains("cannot cast")))
            Interrupted(G.Now);
    }
}

/// <summary>
/// Uses the job abilities you ticked on the Farming tab during fights, whenever their recast is ready
/// and you have the TP. One ability at a time. An ability the game keeps refusing (no recast starts
/// after using it) is dropped for the rest of the run.
/// </summary>
public sealed class AbilityUser
{
    private readonly IGame G;
    private readonly BotSettings cfg;
    private readonly Dictionary<string, double> retryAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> refused = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> dropped = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(AbilityInfo A, double At)> pending = new();   // uses not yet confirmed
    private double busyUntil;

    public int Used;

    public AbilityUser(IGame game, BotSettings cfg) { G = game; this.cfg = cfg; }

    /// <summary>Checks whether the last ability went off. Safe to call every tick, in or out of a fight.</summary>
    public void Observe(double now)
    {
        var s = G.State;
        // Did they go off? Using an ability starts its recast; if none started, the game refused it.
        foreach (var p in pending.Where(p => now - p.At > 3).ToList())
        {
            pending.Remove(p);
            if (s.Recasts.ContainsKey(p.A.RecastId)) { refused.Remove(p.A.Name); continue; }
            int n = refused[p.A.Name] = refused.GetValueOrDefault(p.A.Name) + 1;
            if (n >= 3 && dropped.Add(p.A.Name))
                G.Log($"{p.A.Name} keeps getting refused by the game; not using it again this run.");
        }
    }

    public bool Tick(double now)
    {
        var s = G.State;
        Observe(now);
        var ticked = cfg.FarmAbilities;   // the window swaps in a new list when you tick something
        if (now < busyUntil || ticked.Count == 0) return false;
        foreach (var a in G.Abilities)
        {
            if (!ticked.Contains(a.Name, StringComparer.OrdinalIgnoreCase) || dropped.Contains(a.Name)) continue;
            if (!s.RecastReady(a.RecastId) || s.Tp < a.TpCost) continue;
            if (retryAt.TryGetValue(a.Name, out var at) && now < at) continue;
            G.Command($"/ja \"{a.Name}\" {(a.OnEnemy ? "<t>" : "<me>")}");
            G.Log($"{a.Name}.");
            Used++;
            retryAt[a.Name] = now + 10;   // don't fire it again before its recast has had time to show up
            pending.Add((a, now));
            busyUntil = now + 2.5;
            return true;
        }
        return false;
    }
}
