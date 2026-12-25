using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace GatherBot.Core;

/// <summary>One attached game (one character running the gbbridge addon).</summary>
public sealed class Session : IGame, IDisposable
{
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static int nextId;

    private readonly TcpClient client;
    private readonly StreamWriter writer;
    private readonly object writeLock = new();
    private readonly ConcurrentQueue<(string Type, JsonElement Msg)> events = new();
    private readonly object logLock = new();
    private readonly List<string> log = new();
    private readonly Thread readerThread, runnerThread;
    private readonly BotSettings cfg;
    private volatile bool alive = true;

    private Job pendingJob;
    private double pendingSince;
    private volatile Job job;

    public int Id { get; } = Interlocked.Increment(ref nextId);
    public string Name { get; private set; } = "(connecting)";
    public bool Connected => alive;
    public GameState State { get; private set; } = new();
    public double Now => clock.Elapsed.TotalSeconds;

    public Job Job => job;

    /// <summary>Current job abilities; AbilitiesVersion changes whenever a new list arrives.</summary>
    public IReadOnlyList<AbilityInfo> Abilities { get; private set; } = Array.Empty<AbilityInfo>();
    public int AbilitiesVersion { get; private set; }
    private string abilitiesForJob = "";
    private double abilitiesAskedAt = -100;

    /// <summary>Asks the bridge for the character's job abilities.</summary>
    public void RequestAbilities() { abilitiesAskedAt = Now; Send(new { t = "abilities" }); }
    public bool IsStarting => pendingJob != null;
    public double StartedAt { get; private set; }
    public bool Paused { get; private set; }
    public Job LastJob { get; private set; }
    public RouteRecorder Recorder { get; private set; }

    public event Action<Session> Disconnected;
    /// <summary>Raised (on a background thread) when the bridge introduces itself.</summary>
    public event Action<Session> Hello;

    /// <summary>gbbridge addon version and its folder on disk, as reported by the bridge.</summary>
    public string BridgeVersion { get; private set; } = "";
    public string BridgePath { get; private set; } = "";

    public Session(TcpClient client, BotSettings cfg)
    {
        this.client = client;
        this.cfg = cfg;
        client.NoDelay = true;
        var stream = client.GetStream();
        writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        readerThread = new Thread(ReadLoop) { IsBackground = true, Name = "gb-read" };
        runnerThread = new Thread(RunLoop) { IsBackground = true, Name = "gb-run" };
        readerThread.Start();
        runnerThread.Start();
    }

    public override string ToString() => Name;

    // ------------------------------------------------------------------------------------------------
    // IGame
    // ------------------------------------------------------------------------------------------------

    public void Send(object message)
    {
        if (!alive) return;
        try
        {
            var line = JsonSerializer.Serialize(message);
            lock (writeLock) writer.WriteLine(line);
        }
        catch { Close(); }
    }

    public void Log(string message)
    {
        lock (logLock)
        {
            log.Add($"{DateTime.Now:HH:mm:ss} {message}");
            if (log.Count > 200) log.RemoveRange(0, log.Count - 200);
        }
    }

    public string[] LogLines() { lock (logLock) return log.ToArray(); }

    // ------------------------------------------------------------------------------------------------
    // Jobs
    // ------------------------------------------------------------------------------------------------

    /// <summary>Starts a job. The bridge is told what to watch first; Start() runs once that data arrives.</summary>
    public void StartJob(Job newJob)
    {
        if (Recorder != null) { Log("Stop recording before starting a job."); return; }
        StopJob("(switching)", quiet: job == null);
        Send(new { t = "watch", ents = newJob.WatchEntities.ToArray(), items = newJob.WatchItems.ToArray(),
                   mobs = newJob.WatchMobs.ToArray(), attackers = newJob.WatchAttackers });
        pendingSince = Now;
        pendingJob = newJob;
    }

    public void StopJob(string reason = null, bool quiet = false)
    {
        pendingJob = null;
        var j = job;
        if (j == null) return;
        job = null;
        try { j.Stop(); } catch { }
        this.StopRunning();
        LastJob = j;
        if (!quiet)
        {
            var text = $"Stopped {j.Name}.{(reason != null ? " " + reason : "")}";
            Log(text);
            Log(j.StatsText());
            this.Echo(text);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Route recording
    // ------------------------------------------------------------------------------------------------

    public string StartRecording(string name)
    {
        if (job != null || pendingJob != null) return "Stop the current job first.";
        if (RouteStore.SafeName(name) == "") return "Give the route a name.";
        if (State.Status < 0) return "No position from the game yet.";
        Recorder = new RouteRecorder(name, State);
        Log($"Recording route \"{Recorder.Route.Name}\". Walk your path.");
        this.Echo($"Recording route \"{Recorder.Route.Name}\".");
        return null;
    }

    public void MarkWaypoint() { Recorder?.Mark(State); }

    public string StopRecording(out Route saved)
    {
        saved = null;
        var rec = Recorder;
        Recorder = null;
        if (rec == null) return "Not recording.";
        if (rec.Route.Points.Count < 2) return "Route has fewer than 2 waypoints; nothing saved.";
        RouteStore.Save(rec.Route);
        saved = rec.Route;
        var zl = saved.TransitionCount > 0 ? $", {saved.TransitionCount} zone line(s)" : "";
        Log($"Saved route \"{saved.Name}\" ({saved.Points.Count} waypoints{zl}).");
        this.Echo($"Saved route \"{saved.Name}\" ({saved.Points.Count} waypoints).");
        return null;
    }

    public void CancelRecording() { Recorder = null; Log("Recording discarded."); }

    // ------------------------------------------------------------------------------------------------
    // Threads
    // ------------------------------------------------------------------------------------------------

    private void ReadLoop()
    {
        try
        {
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            string line;
            while (alive && (line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;
                JsonElement m;
                try { using var doc = JsonDocument.Parse(line); m = doc.RootElement.Clone(); }
                catch { continue; }
                if (!m.TryGetProperty("t", out var tp)) continue;
                string t = tp.GetString();
                try
                {
                switch (t)
                {
                    case "hello":
                        Name = m.TryGetProperty("name", out var n) ? n.GetString() : "?";
                        BridgeVersion = m.TryGetProperty("addon_ver", out var av) ? av.GetString() ?? "" : "";
                        BridgePath = m.TryGetProperty("path", out var ap) ? ap.GetString() ?? "" : "";
                        Log($"Attached to {Name} (bridge {(BridgeVersion == "" ? "unknown version" : BridgeVersion)}).");
                        try { Hello?.Invoke(this); } catch (Exception e) { Log("Error: " + e.Message); }
                        break;
                    case "state":
                        State = GameState.Parse(m, Now);
                        break;
                    case "bye":
                        Close();
                        break;
                    case "abilities":
                        var list = new List<AbilityInfo>();
                        if (m.TryGetProperty("list", out var al) && al.ValueKind == JsonValueKind.Array)
                            foreach (var a in al.EnumerateArray())
                                list.Add(new AbilityInfo
                                {
                                    Id = a.GetProperty("id").GetInt32(),
                                    Name = a.GetProperty("name").GetString(),
                                    RecastId = a.GetProperty("recast").GetInt32(),
                                    TpCost = a.TryGetProperty("tp", out var atp) ? atp.GetInt32() : 0,
                                    OnEnemy = a.TryGetProperty("enemy", out var en) && en.ValueKind == JsonValueKind.True,
                                });
                        Abilities = list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                        AbilitiesVersion++;
                        // The game may not have sent ability data yet right after login; ask again shortly.
                        if (list.Count == 0) abilitiesForJob = "";
                        break;
                    default:
                        events.Enqueue((t, m));
                        break;
                }
                }
                catch (Exception e)
                {
                    // A message we couldn't understand: note it and keep the connection.
                    if (Now - lastReadErrorLogged > 30) { lastReadErrorLogged = Now; Log($"Couldn't read a '{t}' message from the game: {Describe(e)}"); }
                }
            }
        }
        catch { }
        Close();
    }

    private void RunLoop()
    {
        while (alive)
        {
            try { Step(); }
            catch (Exception e)
            {
                Log("Error: " + Describe(e));
                StopJob("(error)");
            }
            Thread.Sleep(100);
        }
    }

    private void Step()
    {
        double now = Now;
        var j = job;

        while (events.TryDequeue(out var ev))
        {
            if (ev.Type == "err")
                Log("Game: " + (ev.Msg.TryGetProperty("m", out var em) ? em.GetString() : "error"));
            if (j == null) continue;
            if (ev.Type == "text") j.OnText(ev.Msg.GetProperty("m").GetString());
            else j.OnEvent(ev.Type, ev.Msg);
        }

        var s = State;

        // Keep the ability list in step with the current job / support job (and fetch it at first).
        if (s.MainJob > 0)
        {
            var jobKey = $"{s.MainJob}/{s.MainLevel}/{s.SubJob}/{s.SubLevel}";
            if (jobKey != abilitiesForJob && now - abilitiesAskedAt > 5)
            {
                abilitiesForJob = jobKey;
                RequestAbilities();
            }
        }

        if (Recorder != null)
        {
            int before = Recorder.Route.TransitionCount;
            Recorder.Tick(s, cfg.RouteSpacing, now);
            if (Recorder.Route.TransitionCount > before)
                Log($"Recorded a zone line / map change (waypoint {Recorder.Route.Points.Count}). Still recording.");
        }

        // Pending start: wait until a snapshot taken after the watch request has arrived.
        var pj = pendingJob;
        if (pj != null)
        {
            if (s.ReceivedAt > pendingSince + 0.35)
            {
                pendingJob = null;
                var why = pj.Start();
                if (why != null) { Log($"Cannot start {pj.Name}: {why}"); this.Echo($"Cannot start {pj.Name}: {why}"); }
                else
                {
                    job = pj; StartedAt = now; Paused = false;
                    OnBreakUntil = 0; nextBreakAt = 0;
                    Log($"Started {pj.Describe()}.");
                    this.Echo($"Started {pj.Describe()}.");
                }
            }
            else if (now - pendingSince > 5)
            {
                pendingJob = null;
                Log("Cannot start: no data from the game.");
            }
            return;
        }

        j = job;
        if (j == null) return;

        // Global safety checks.
        if (now - s.ReceivedAt > 3 && !(j.HandlesZoning && now - s.ReceivedAt < 90))
        {
            if (!Paused) Log("No data from the game; paused.");
            Paused = true;
            return;
        }
        if (s.Zoning)
        {
            if (!j.HandlesZoning) { StopJob("(zoning)"); return; }
            // Routes cross zone lines themselves; skip the other checks while the game is loading.
            var zr = j.Tick(now);
            if (zr.Action == TickAction.Stop || zr.Action == TickAction.Done) StopJob(zr.Reason);
            return;
        }
        if (s.Status == 2 || s.Status == 3) { StopJob("(you died)"); return; }
        if (cfg.PauseWhenEngaged && s.Status == 1 && !j.HandlesCombat)
        {
            if (!Paused) { this.StopRunning(); Log("Paused: engaged in combat. Will resume when you disengage."); }
            Paused = true;
            return;
        }
        if (Paused) { Paused = false; Log("Resuming."); }
        if (cfg.MaxMinutes > 0 && now - StartedAt > cfg.MaxMinutes * 60) { StopJob($"(ran for {cfg.MaxMinutes} minutes)"); return; }
        if (j is not CraftJob && s.FreeSlots < cfg.MinFreeSlots) { StopJob("(inventory full)"); return; }
        if (j.RequestStop != null) { StopJob(j.RequestStop); return; }

        // Breaks: now and then, stop at a safe point for a random while.
        if (OnBreakUntil > 0)
        {
            bool attacked = s.Status == 1 || s.Ents.Any(e => e.IsMob && e.TargetsMe && e.Status == 1);
            if (now < OnBreakUntil && !attacked) return;
            Log(attacked ? "Break cut short: something is attacking you." : "Break over; carrying on.");
            OnBreakUntil = 0;
            ScheduleBreak(now);
            j.OnResume(now);
        }
        else if (cfg.BreaksEnabled)
        {
            if (nextBreakAt == 0) ScheduleBreak(now);
            if (now >= nextBreakAt && j.AtSafePoint && (s.Status == 0 || s.Status == 5))
            {
                double len = Util.Rand(Math.Min(cfg.BreakLengthMin, cfg.BreakLengthMax), Math.Max(cfg.BreakLengthMin, cfg.BreakLengthMax));
                OnBreakUntil = now + len;
                this.StopRunning();
                Log($"Taking a {len:0} s break.");
                return;
            }
        }
        else nextBreakAt = 0;

        var r = j.Tick(now);
        if (r.Action == TickAction.Stop || r.Action == TickAction.Done) StopJob(r.Reason);
    }

    private double nextBreakAt;
    /// <summary>Session time a break ends (0 = not on a break).</summary>
    public double OnBreakUntil { get; private set; }

    private void ScheduleBreak(double now)
    {
        double mins = Util.Rand(Math.Min(cfg.BreakEveryMin, cfg.BreakEveryMax), Math.Max(cfg.BreakEveryMin, cfg.BreakEveryMax));
        nextBreakAt = now + Math.Max(0.1, mins) * 60;
    }

    private void Close()
    {
        if (!alive) return;
        alive = false;
        try { client.Close(); } catch { }
        Log("Disconnected.");
        Disconnected?.Invoke(this);
    }

    public void Dispose() => Close();

    private double lastReadErrorLogged = -100;

    /// <summary>Exception type, message and the first GatherBot frame, so a log line says where it broke.</summary>
    private static string Describe(Exception e)
    {
        var frame = (e.StackTrace ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("GatherBot")) ?? "";
        return $"{e.GetType().Name}: {e.Message}{(frame != "" ? " [" + frame + "]" : "")}";
    }
}

/// <summary>Listens on 127.0.0.1 for gbbridge connections.</summary>
public sealed class BridgeServer : IDisposable
{
    private readonly TcpListener listener;
    private readonly BotSettings cfg;
    private readonly object sync = new();
    private readonly List<Session> sessions = new();
    private readonly Dictionary<string, DateTime> bridgeUpdatedAt = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool running = true;

    public int Port { get; }
    public event Action SessionsChanged;
    /// <summary>This app's version; bridges older than this are updated when they connect.</summary>
    public Version AppVersion { get; set; }

    public BridgeServer(BotSettings cfg)
    {
        this.cfg = cfg;
        Port = cfg.Port;
        listener = new TcpListener(IPAddress.Loopback, Port);
        listener.Start();
        new Thread(AcceptLoop) { IsBackground = true, Name = "gb-accept" }.Start();
    }

    public Session[] Sessions { get { lock (sync) return sessions.ToArray(); } }

    private void AcceptLoop()
    {
        while (running)
        {
            try
            {
                var c = listener.AcceptTcpClient();
                var s = new Session(c, cfg);
                s.Hello += x =>
                {
                    var why = BridgeUpdater.ShouldUpdate(x, AppVersion, cfg);
                    // Never retry the same folder within 10 minutes, so a file that didn't take
                    // can't put the game into a reload loop.
                    if (why == null)
                    {
                        bool recent;
                        lock (sync)
                        {
                            recent = bridgeUpdatedAt.TryGetValue(x.BridgePath, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(10);
                            if (!recent) bridgeUpdatedAt[x.BridgePath] = DateTime.UtcNow;
                        }
                        if (recent) x.Log($"The bridge is still {x.BridgeVersion} after an update; not retrying for now. Reinstall gbbridge from the release zip if this keeps happening.");
                        else BridgeUpdater.Update(x, AppVersion);
                    }
                    SessionsChanged?.Invoke();
                };
                s.Disconnected += x =>
                {
                    lock (sync) sessions.Remove(x);
                    SessionsChanged?.Invoke();
                };
                lock (sync) sessions.Add(s);
                SessionsChanged?.Invoke();
            }
            catch { if (!running) break; }
        }
    }

    public void Dispose()
    {
        running = false;
        try { listener.Stop(); } catch { }
        foreach (var s in Sessions) { s.StopJob("(app closed)"); s.Dispose(); }
    }
}
