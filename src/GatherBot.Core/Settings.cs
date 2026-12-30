using System.Text.Json;

namespace GatherBot.Core;

/// <summary>All tunables. Saved as settings.json next to the app.</summary>
public sealed class BotSettings
{
    // General
    public int MinFreeSlots { get; set; } = 1;
    public bool PauseWhenEngaged { get; set; } = true;
    public int MaxMinutes { get; set; } = 0;
    /// <summary>Random extra delay range (seconds) added to the waits between actions.</summary>
    public double JitterMin { get; set; } = 0.2;
    public double Jitter { get; set; } = 1.5;

    // Breaks: now and then, stop at a safe point for a while.
    public bool BreaksEnabled { get; set; } = false;
    public double BreakEveryMin { get; set; } = 20;   // minutes
    public double BreakEveryMax { get; set; } = 40;
    public double BreakLengthMin { get; set; } = 30;  // seconds
    public double BreakLengthMax { get; set; } = 180;

    /// <summary>A random extra delay from the "Random extra delay" range.</summary>
    public double RandomDelay() => Util.Rand(Math.Min(JitterMin, Jitter), Math.Max(JitterMin, Jitter));
    public int Port { get; set; } = 50777;

    // Updates
    public bool CheckForUpdates { get; set; } = true;
    public bool UpdateBridges { get; set; } = true;
    /// <summary>"owner/repo" to update from; blank = the repo this build came from.</summary>
    public string UpdateRepo { get; set; } = "";

    // Gathering (HELM)
    public string HelmKind { get; set; } = "mining";
    public double HelmRadius { get; set; } = 40;
    public bool HelmAutoMove { get; set; } = true;
    public double HelmDelay { get; set; } = 3.2;
    public string HelmPointOverride { get; set; } = "";
    public string HelmToolOverride { get; set; } = "";

    // Fishing
    public double FishCatchMin { get; set; } = 4.0;
    public double FishCatchMax { get; set; } = 9.0;
    public double FishRecast { get; set; } = 3.0;
    public int FishMaxCasts { get; set; } = 0;

    // Chocobo digging
    public double DigCooldown { get; set; } = 16.0;
    public double DigStep { get; set; } = 6.0;
    public double DigRadius { get; set; } = 25.0;
    public int DigMax { get; set; } = 100;
    /// <summary>Ride a saved route between digs instead of roaming randomly around the start spot.</summary>
    public bool DigUseRoute { get; set; } = false;
    public string DigRouteName { get; set; } = "";

    // Farming
    public string FarmTargets { get; set; } = "";
    public bool FarmUseRoute { get; set; } = false;
    public string FarmRouteName { get; set; } = "";
    public double FarmDetect { get; set; } = 15.0;
    public double FarmMeleeRange { get; set; } = 3.0;
    public bool FarmFightBack { get; set; } = true;
    public string FarmWeaponskill { get; set; } = "";
    public int FarmWsTp { get; set; } = 1000;
    public int FarmRestBelow { get; set; } = 40;
    public int FarmRestUntil { get; set; } = 95;
    public int FarmMaxKills { get; set; } = 0;

    // Farming on a route: between laps, go back to the start and wait.
    public bool FarmWaitAtStart { get; set; } = false;
    public double FarmWaitMin { get; set; } = 60;    // seconds
    public double FarmWaitMax { get; set; } = 120;
    /// <summary>Monster names (comma separated) that end the wait early when they appear; the bot goes after them.</summary>
    public string FarmWaitForMobs { get; set; } = "";

    // Farming: dancer support (main or support job DNC)
    public bool FarmUseSamba { get; set; } = false;
    /// <summary>"Drain Samba", "Aspir Samba" or "Haste Samba"; the highest tier your level allows is used.</summary>
    public string FarmSamba { get; set; } = "Drain Samba";
    public bool FarmUseCuringWaltz { get; set; } = false;
    public int FarmWaltzBelow { get; set; } = 60;
    public bool FarmUseHealingWaltz { get; set; } = false;
    /// <summary>Only cure a debuff once it has lasted this many seconds (short ones wear off by themselves).</summary>
    public int FarmDebuffSeconds { get; set; } = 5;

    // Farming: job abilities to use in fights (by name, from the list the game reports for your jobs)
    public List<string> FarmAbilities { get; set; } = new();

    // Farming: trusts
    public bool FarmCallTrusts { get; set; } = false;
    /// <summary>Trust spell names, comma separated, in the order to call them.</summary>
    public string FarmTrusts { get; set; } = "";

    // Crafting
    public string CraftCrystal { get; set; } = "Wind Crystal";
    public string CraftIngredients { get; set; } = "Arrowwood Log";
    public int CraftCount { get; set; } = 0;

    // Routes
    public string RouteName { get; set; } = "";
    public double RouteSpacing { get; set; } = 5.0;
    public double RouteReach { get; set; } = 2.0;
    public double RouteDetect { get; set; } = 15.0;
    public int RouteAttempts { get; set; } = 0;
    public int RouteRevisit { get; set; } = 120;
    public bool RouteBackAndForth { get; set; } = false;
    public int RouteMaxLaps { get; set; } = 0;
    public double RouteMaxStart { get; set; } = 50.0;
    public bool RouteMining { get; set; } = true;
    public bool RouteLogging { get; set; } = true;
    public bool RouteExcavation { get; set; } = true;
    public bool RouteHarvesting { get; set; } = true;

    public bool RouteGathers(string kind) => kind switch
    {
        "mining" => RouteMining,
        "logging" => RouteLogging,
        "excavation" => RouteExcavation,
        "harvesting" => RouteHarvesting,
        _ => false,
    };

    private static readonly JsonSerializerOptions opts = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static BotSettings Load(string path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<BotSettings>(File.ReadAllText(path)) ?? new BotSettings();
        }
        catch { /* fall back to defaults */ }
        return new BotSettings();
    }

    public void Save(string path = null)
    {
        File.WriteAllText(path ?? DefaultPath, JsonSerializer.Serialize(this, opts));
    }
}
