// End-to-end test: real BridgeServer + real gbbridge.lua running inside a simulated game (sim_game.lua).
using System.Diagnostics;
using GatherBot.Core;

var cfg = new BotSettings { Port = 50999, Jitter = 0.2, RouteMaxLaps = 1, RouteDetect = 15, CraftCount = 2, FishMaxCasts = 2,
                            CraftCrystal = "Wind Crystal", CraftIngredients = "Arrowwood Log", FishCatchMin = 1, FishCatchMax = 2 };
using var server = new BridgeServer(cfg);
string scenarioArg = args.Length > 3 ? args[3] : "all";
string addonDir = Path.Combine(Path.GetTempPath(), "gb-addon", "gbbridge");
if (scenarioArg == "bridge")
{
    // An old bridge install: version 1.0 in its own addon folder.
    Directory.CreateDirectory(addonDir);
    var old = File.ReadAllText(args[1]).Replace("addon.version = '1.2.0';", "addon.version = '1.0';");
    File.WriteAllText(Path.Combine(addonDir, "gbbridge.lua"), old);
    args[1] = Path.Combine(addonDir, "gbbridge.lua");
    server.AppVersion = new Version(1, 2, 0);
}
var sim = Process.Start(new ProcessStartInfo("luajit", $"{args[0]} {args[1]} {args[2]} 50999 {addonDir}{Path.DirectorySeparatorChar}") { RedirectStandardOutput = true, UseShellExecute = false });
sim.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
sim.BeginOutputReadLine();

Session s = null;
var sw = Stopwatch.StartNew();
while ((s = server.Sessions.FirstOrDefault()) == null || s.State.Status < 0) { if (sw.Elapsed.TotalSeconds > 15) throw new Exception("bridge never connected"); Thread.Sleep(100); }
Console.WriteLine($"== Attached: {s.Name}");
int printed = 0;
void Flush() { var l = s.LogLines(); for (; printed < l.Length; printed++) Console.WriteLine("  [app log] " + l[printed]); }

void WalkTo(double x, double y)
{
    var t = Stopwatch.StartNew();
    while (s.DistanceTo(x, y, 0) > 1.0) { s.RunTowards(x, y, 0); Thread.Sleep(100); if (t.Elapsed.TotalSeconds > 30) throw new Exception("walk timeout"); }
    s.StopRunning();
}
void RunJob(Job j, int timeout)
{
    s.StartJob(j);
    var t = Stopwatch.StartNew();
    Thread.Sleep(1000);
    while (s.Job != null || s.IsStarting) { Thread.Sleep(200); Flush(); if (t.Elapsed.TotalSeconds > timeout) { s.StopJob("(test timeout)"); break; } }
    Flush();
    Console.WriteLine("== Result: " + (s.LastJob?.StatsText() ?? "(never started)"));
}

string scenario = scenarioArg;
if (scenario == "bridge")
{
    Thread.Sleep(3000);
    Flush();
    var line = File.ReadAllLines(Path.Combine(addonDir, "gbbridge.lua")).First(l => l.StartsWith("addon.version"));
    Console.WriteLine("   bridge file on disk now: " + line);
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

// Pushes east/west until the game loads the other map, then waits for the load to finish.
void WalkThroughZoneLine(double dirX)
{
    var t = Stopwatch.StartNew();
    double startX = s.State.X;
    while (!s.State.Zoning && Math.Abs(s.State.X - startX) < 100 && s.Now - s.State.ReceivedAt < 0.5)
    {
        s.RunTowards(s.State.X + dirX * 10, s.State.Y, 0);
        Thread.Sleep(100);
        if (t.Elapsed.TotalSeconds > 15) throw new Exception("never hit the zone line");
    }
    Thread.Sleep(500);
    while (s.State.Zoning || s.Now - s.State.ReceivedAt > 0.5) Thread.Sleep(100);
    Thread.Sleep(2000);
}

if (scenario == "waitstart")
{
    Console.WriteLine("== W1. Record a short route (0,0) -> (30,0)");
    Console.WriteLine("   start recording: " + (s.StartRecording("short") ?? "ok"));
    WalkTo(30, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out _) ?? "ok"));
    WalkTo(1, 0);
    Console.WriteLine("== W2. Farm hares (detect 10) back and forth; wait 12-15 s at the start, or until Leaping Lizzy appears");
    cfg.FarmTargets = "Forest Hare"; cfg.FarmDetect = 10; cfg.FarmFightBack = false; cfg.FarmUseRoute = true; cfg.FarmRouteName = "short";
    cfg.RouteBackAndForth = true; cfg.FarmMaxKills = 0; cfg.FarmRestBelow = 0; cfg.FarmCallTrusts = false;
    cfg.FarmWaitAtStart = true; cfg.FarmWaitMin = 12; cfg.FarmWaitMax = 15; cfg.FarmWaitForMobs = "Leaping Lizzy";
    s.StartJob(new FarmJob(s, cfg));
    int WaitsLogged() => s.LogLines().Count(l => l.Contains("Back at the start"));
    var t = Stopwatch.StartNew();
    while (WaitsLogged() < 2 && t.Elapsed.TotalSeconds < 150) Thread.Sleep(300);
    Thread.Sleep(4000);
    Console.WriteLine($"   second wait in progress ('{s.Job?.StatusText}'); spawning the NM");
    s.Command("/spawnnm");
    var t2 = Stopwatch.StartNew();
    while (!s.LogLines().Any(l => l.Contains("Defeated Leaping Lizzy")) && t2.Elapsed.TotalSeconds < 60) Thread.Sleep(300);
    Flush();
    Console.WriteLine("== Result: " + s.Job?.StatsText());
    s.StopJob("(test done)");
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "breaks")
{
    Console.WriteLine("== B1. Fishing: 8 casts, recast 1 s + random 2-5 s, breaks every 0.3-0.4 min for 6-10 s");
    cfg.JitterMin = 2; cfg.Jitter = 5; cfg.FishRecast = 1; cfg.FishMaxCasts = 8; cfg.FishCatchMin = 1; cfg.FishCatchMax = 2;
    cfg.BreaksEnabled = true; cfg.BreakEveryMin = 0.3; cfg.BreakEveryMax = 0.4; cfg.BreakLengthMin = 6; cfg.BreakLengthMax = 10;
    RunJob(new FishJob(s, cfg), 240);

    Console.WriteLine("== B2. Chocobo digging (random roaming): 5 digs, cooldown 4 s + random 2-5 s, no breaks");
    cfg.BreaksEnabled = false; cfg.DigUseRoute = false; cfg.DigCooldown = 4; cfg.DigStep = 6; cfg.DigMax = 5;
    s.Command("/mount chocobo"); Thread.Sleep(500);
    RunJob(new DigJob(s, cfg), 120);
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "long")
{
    Console.WriteLine("== L1. Record the short route, then farm on it for 8 minutes with everything on");
    Console.WriteLine("   start recording: " + (s.StartRecording("short") ?? "ok"));
    WalkTo(30, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out _) ?? "ok"));
    WalkTo(1, 0);
    Thread.Sleep(1500);
    cfg.FarmTargets = "Forest Hare"; cfg.FarmFightBack = true; cfg.FarmUseRoute = true; cfg.FarmRouteName = "short";
    cfg.RouteBackAndForth = true; cfg.FarmDetect = 40; cfg.FarmMaxKills = 0; cfg.FarmRestBelow = 40; cfg.FarmRestUntil = 90;
    cfg.FarmWeaponskill = "Fast Blade"; cfg.FarmWsTp = 1500;
    cfg.FarmUseSamba = true; cfg.FarmUseCuringWaltz = true; cfg.FarmWaltzBelow = 60; cfg.FarmUseHealingWaltz = true; cfg.FarmDebuffSeconds = 3;
    cfg.FarmCallTrusts = true; cfg.FarmTrusts = "Kupipi, Shantotto II";
    cfg.FarmAbilities = new List<string> { "Berserk", "Warcry", "Provoke" };
    s.StartJob(new FarmJob(s, cfg));
    var t = Stopwatch.StartNew();
    while (t.Elapsed.TotalSeconds < 480)
    {
        Thread.Sleep(5000);
        if (s.Job == null && !s.IsStarting) { Console.WriteLine($"   !! job stopped after {t.Elapsed.TotalSeconds:0} s"); break; }
        if ((int)t.Elapsed.TotalSeconds % 60 < 5) Console.WriteLine($"   {t.Elapsed.TotalSeconds:0} s: {s.Job?.StatsText()}");
    }
    Flush();
    Console.WriteLine("== Result: " + (s.Job != null ? "STILL RUNNING after 8 min: " + s.Job.StatsText() : "stopped: " + s.LastJob?.StatsText()));
    s.StopJob("(test done)");
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "farfight")
{
    Console.WriteLine("== X1. Record a short route on map 1 (0,0) -> (30,0)");
    Console.WriteLine("   start recording: " + (s.StartRecording("short") ?? "ok"));
    WalkTo(30, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out var xr) ?? $"saved {xr.Points.Count} waypoints"));
    WalkTo(1, 0);

    Console.WriteLine("== X2. Farm Forest Hares with a 40-yalm detection distance (one hare is 35 yalms off the route), stop at 2 kills");
    cfg.FarmTargets = "Forest Hare"; cfg.FarmFightBack = false; cfg.FarmUseRoute = true; cfg.FarmRouteName = "short";
    cfg.RouteBackAndForth = true; cfg.FarmDetect = 40; cfg.FarmMaxKills = 2; cfg.FarmCallTrusts = false; cfg.FarmRestBelow = 0;
    RunJob(new FarmJob(s, cfg), 180);
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "trustroute")
{
    Console.WriteLine("== T1. Record a short route on map 1 (0,0) -> (30,0)");
    Console.WriteLine("   start recording: " + (s.StartRecording("short") ?? "ok"));
    WalkTo(30, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out var tr) ?? $"saved {tr.Points.Count} waypoints"));
    WalkTo(1, 0);

    Console.WriteLine("== T2. Farm along it (no targets around) with trust Kupipi; dismiss Kupipi mid-route twice");
    cfg.FarmTargets = "Nothing Here"; cfg.FarmFightBack = false; cfg.FarmUseRoute = true; cfg.FarmRouteName = "short";
    cfg.RouteBackAndForth = true; cfg.FarmCallTrusts = true; cfg.FarmTrusts = "Kupipi"; cfg.FarmMaxKills = 0;
    s.StartJob(new FarmJob(s, cfg));
    for (int round = 1; round <= 2; round++)
    {
        // Wait until Kupipi is in and we're running the route again, then dismiss it while moving.
        var t = Stopwatch.StartNew();
        while (!(s.State.Party.Contains("Kupipi") && (s.Job?.StatusText ?? "").StartsWith("Looking")) && t.Elapsed.TotalSeconds < 40) Thread.Sleep(200);
        Thread.Sleep(2500);
        Console.WriteLine($"   round {round}: dismissing Kupipi at ({s.State.X:0.0}, {s.State.Y:0.0}) while '{s.Job?.StatusText}'");
        s.Command("/dismiss Kupipi");
        Thread.Sleep(15000);
        Flush();
    }
    Console.WriteLine($"   Kupipi in party at the end: {s.State.Party.Contains("Kupipi")}");
    s.StopJob("(test done)");
    Flush();
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "farm" || scenario == "dancer" || scenario == "abil")
{
    Console.WriteLine("== F1. Record a patrol route across the zone line (map 1 -> map 2)");
    Console.WriteLine("   start recording: " + (s.StartRecording("patrol") ?? "ok"));
    WalkTo(30, 0);   // (skirting the goblin for now: it aggroes within 9 yalms of (45,8))
    s.StopRunning();
    Console.WriteLine("   stop recording: " + (s.StopRecording(out _) ?? "ok"));
    // The real patrol goes past the goblin and through the zone line.
    Console.WriteLine("   start recording: " + (s.StartRecording("patrol") ?? "ok"));
    WalkTo(58, 0);
    WalkThroughZoneLine(+1);
    WalkTo(530, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out var fr) ?? $"saved {fr.Points.Count} waypoints, transitions at [{string.Join(",", fr.Transitions)}]"));
    Flush();

    Console.WriteLine("== F2. Back to map 1; farm Forest Hares along the route (fight back on, Fast Blade at 1000 TP, rest below 40%, stop at 3 kills)");
    WalkTo(500, 0);
    WalkThroughZoneLine(-1);
    WalkTo(2, 0);
    cfg.FarmTargets = "Forest Hare"; cfg.FarmUseRoute = true; cfg.FarmRouteName = "patrol"; cfg.FarmDetect = 15;
    cfg.FarmFightBack = true; cfg.FarmWeaponskill = "Fast Blade"; cfg.FarmWsTp = 1000;
    cfg.FarmRestBelow = 40; cfg.FarmRestUntil = 90; cfg.FarmMaxKills = 3; cfg.PauseWhenEngaged = true;
    if (scenario == "abil")
    {
        Thread.Sleep(1500);
        Console.WriteLine("   abilities the game reports: " + string.Join(", ", s.Abilities.Select(x => $"{x.Name}{(x.OnEnemy ? " (enemy)" : "")} r{x.RecastId}")));
        cfg.FarmAbilities = new List<string> { "Berserk", "Warcry", "Provoke", "Broken Thing" };
        Console.WriteLine("   + ticked: " + string.Join(", ", cfg.FarmAbilities));
        cfg.FarmMaxKills = 4;
    }
    if (scenario == "dancer")
    {
        Console.WriteLine("   + dancer: Drain Samba, Curing Waltz below 60%, Healing Waltz after 3 s; trusts: Kupipi, Shantotto II, Nobody Real");
        cfg.FarmUseSamba = true; cfg.FarmSamba = "Drain Samba"; cfg.FarmUseCuringWaltz = true; cfg.FarmWaltzBelow = 60;
        cfg.FarmUseHealingWaltz = true; cfg.FarmDebuffSeconds = 3;
        cfg.FarmCallTrusts = true; cfg.FarmTrusts = "Kupipi, Shantotto II, Nobody Real";
        cfg.FarmWsTp = 1500;
    }
    RunJob(new FarmJob(s, cfg), 300);
    Console.WriteLine($"   ended at ({s.State.X:0}, {s.State.Y:0}), HP {s.State.Hpp}%");
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "digroute")
{
    Console.WriteLine("== D1. Mount up and record a route across the zone line (map 1 -> map 2)");
    s.Command("/mount chocobo");
    Thread.Sleep(500);
    Console.WriteLine("   start recording: " + (s.StartRecording("digpath") ?? "ok"));
    WalkTo(58, 0);
    WalkThroughZoneLine(+1);
    WalkTo(530, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out var dr) ?? $"saved {dr.Points.Count} waypoints, transitions at [{string.Join(",", dr.Transitions)}]"));
    Flush();

    Console.WriteLine("== D2. Back to map 1, then dig along the route (cooldown 4 s for the test, 6 yalms apart, 10 digs)");
    WalkTo(500, 0);
    WalkThroughZoneLine(-1);
    WalkTo(5, 0);
    cfg.DigUseRoute = true; cfg.DigRouteName = "digpath"; cfg.DigCooldown = 4; cfg.DigStep = 6; cfg.DigMax = 10;
    RunJob(new DigJob(s, cfg), 240);
    Console.WriteLine($"   ended at ({s.State.X:0}, {s.State.Y:0})");

    Console.WriteLine("== D3. Random roaming still works (3 digs)");
    cfg.DigUseRoute = false; cfg.DigMax = 3;
    RunJob(new DigJob(s, cfg), 60);
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

if (scenario == "zone")
{
    Console.WriteLine("== Z1. Record a route across a zone line (map 1 -> map 2)");
    Console.WriteLine("   start recording: " + (s.StartRecording("tworoom") ?? "ok"));
    WalkTo(58, 0);
    WalkThroughZoneLine(+1);
    WalkTo(530, 0);
    Console.WriteLine("   stop recording: " + (s.StopRecording(out var zr) ?? $"saved {zr.Points.Count} waypoints, transitions at [{string.Join(",", zr.Transitions)}]"));
    Flush();
    Console.WriteLine("   file: " + File.ReadAllText(Path.Combine(RouteStore.Folder, "tworoom.json")).Replace("\n", " ").Substring(0, 200) + "...");

    Console.WriteLine("== Z2. Walk back to map 1 by hand, then run the route for 2 laps (there and back)");
    WalkTo(500, 0);
    WalkThroughZoneLine(-1);
    WalkTo(5, 0);
    cfg.RouteMaxLaps = 2;
    RunJob(new RouteJob(s, cfg, "tworoom"), 240);
    Console.WriteLine($"   ended at ({s.State.X:0}, {s.State.Y:0})");
    sim.Kill();
    Console.WriteLine("== DONE");
    return;
}

Console.WriteLine("== 1. Record a route (user walks a rectangle)");
Console.WriteLine("   start recording: " + (s.StartRecording("testroute") ?? "ok"));
WalkTo(60, 0); WalkTo(60, 12); WalkTo(0, 12); WalkTo(0, 1);
Console.WriteLine("   stop recording: " + (s.StopRecording(out var route) ?? $"saved {route.Points.Count} waypoints, zone {route.Zone}"));
Flush();

Console.WriteLine("== 2. Run the route (1 lap) and gather points near it");
RunJob(new RouteJob(s, cfg, "testroute"), 120);

Console.WriteLine("== 3. Craft 2 synths");
RunJob(new CraftJob(s, cfg), 60);

Console.WriteLine("== 4. Fish 2 casts");
RunJob(new FishJob(s, cfg), 60);

Console.WriteLine("== 5. Error path: dig while not mounted");
RunJob(new DigJob(s, cfg), 10);

sim.Kill();
Console.WriteLine("== DONE");
