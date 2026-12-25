using System.Text.Json;

namespace GatherBot.Core;

public enum TickAction { None, Stop, Done }

public readonly record struct TickResult(TickAction Action, string Reason = null)
{
    public static readonly TickResult None = new(TickAction.None);
    public static TickResult Stop(string why) => new(TickAction.Stop, why);
    public static TickResult Done(string why) => new(TickAction.Done, why);
}

/// <summary>One activity (mining, fishing, ...). Ticked ~10 times a second by the session's runner.</summary>
public abstract class Job
{
    protected readonly IGame G;
    protected readonly BotSettings Cfg;
    protected double WaitUntil;

    protected Job(IGame game, BotSettings cfg) { G = game; Cfg = cfg; }

    public string StatusText { get; protected set; } = "";
    /// <summary>Set by event handlers to ask the runner to stop with this reason.</summary>
    public string RequestStop { get; protected set; }

    public abstract string Name { get; }
    public abstract string Describe();
    public abstract string StatsText();

    /// <summary>Entity names / item names the bridge should report for this job.</summary>
    public virtual IEnumerable<string> WatchEntities => Array.Empty<string>();
    public virtual IEnumerable<string> WatchItems => Array.Empty<string>();

    /// <summary>True for jobs that expect to pass through zone lines (routes). Others stop on zoning.</summary>
    public virtual bool HandlesZoning => false;

    /// <summary>True for jobs that fight on purpose (farming); the "pause while engaged" safety skips them.</summary>
    public virtual bool HandlesCombat => false;

    /// <summary>True when it's safe to pause for a break (not mid-trade, mid-cast, mid-synth, mid-fight or crossing a zone line).</summary>
    public virtual bool AtSafePoint => true;
    /// <summary>Called after a break so stuck/progress timers don't count the time spent standing still.</summary>
    public virtual void OnResume(double now) { }

    /// <summary>Monster names the bridge should report, and whether to also report anything attacking us.</summary>
    public virtual IEnumerable<string> WatchMobs => Array.Empty<string>();
    public virtual bool WatchAttackers => false;

    /// <summary>Called once the bridge has sent a state that includes the watched items.</summary>
    public virtual string Start() => null;   // null = OK, otherwise the reason it can't start
    public virtual void Stop() { G.StopRunning(); }
    public abstract TickResult Tick(double now);

    public virtual void OnText(string msg) { }
    public virtual void OnEvent(string type, JsonElement m) { }

    protected static bool Has(string msg, params string[] parts) => parts.Any(p => msg.Contains(p));
}
