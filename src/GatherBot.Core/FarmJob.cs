namespace GatherBot.Core;

/// <summary>
/// Farming: hunts monsters by name. It either follows a saved route or camps where you started, and
/// whenever one of the named monsters is within the detection distance (alive, not claimed by someone
/// else) it runs up, engages (the same 0x01A request /attack sends), keeps in melee range with the
/// game's lock-on, uses a weapon skill at the TP you set, and goes back to the route or camp after
/// the kill. Optionally fights back against anything that attacks you, and rests (/heal) when HP is low.
/// Dancers can keep a samba up and heal / cure debuffs with waltzes, and trusts can be called between fights.
/// </summary>
public sealed class FarmJob : Job
{
    public int Kills, Pulls, Gaveup, WeaponSkills, Waits;

    private readonly HashSet<string> targets;
    private readonly bool useRoute;
    private readonly string routeName;
    private RouteFollower follow;
    private (double X, double Y, double Z) camp;
    private string state = "travel";   // travel | approach | engage | fight | after | rest
    private int mob = -1;
    private string mobName;
    private double stateAt, lastDist, progressAt, nextWs, lockOnAt;
    private int engageTries, lockOnTries;
    private readonly List<double> restInterruptions = new();
    private readonly DancerSupport dancer;
    private readonly TrustCaller trusts;
    private readonly AbilityUser abilities;
    private readonly HashSet<string> spawnWatch;
    private double waitUntil;          // > 0 while waiting at the start of the route
    private bool waitedThisLap;
    private readonly Dictionary<int, double> blacklist = new();

    public FarmJob(IGame game, BotSettings cfg) : base(game, cfg)
    {
        targets = new HashSet<string>(
            (cfg.FarmTargets ?? "").Split(',').Select(t => t.Trim()).Where(t => t != ""),
            StringComparer.OrdinalIgnoreCase);
        useRoute = cfg.FarmUseRoute;
        routeName = cfg.FarmRouteName;
        dancer = new DancerSupport(game, cfg);
        trusts = cfg.FarmCallTrusts ? new TrustCaller(game, cfg.FarmTrusts) : null;
        abilities = new AbilityUser(game, cfg);
        spawnWatch = new HashSet<string>(
            (cfg.FarmWaitForMobs ?? "").Split(',').Select(t => t.Trim()).Where(t => t != ""),
            StringComparer.OrdinalIgnoreCase);
    }

    public override string Name => "farm";
    public override bool HandlesZoning => useRoute;
    public override bool HandlesCombat => true;
    public override bool AtSafePoint => state == "travel" && follow?.Crossing != true && trusts?.Busy != true;
    public override void OnResume(double now) { follow?.ResetProgress(now); }
    public override IEnumerable<string> WatchMobs => targets.Concat(spawnWatch);
    public override bool WatchAttackers => Cfg.FarmFightBack;
    public override string Describe() =>
        $"farming {string.Join(", ", targets)}" + (useRoute ? $" along route \"{routeName}\"" : " around this spot");

    public override string StatsText()
    {
        var s = $"Kills {Kills} | Pulls {Pulls} | Gave up {Gaveup} | Weapon skills {WeaponSkills}";
        if (Waits > 0) s += $" | Waits at start {Waits}";
        if (dancer.SambasUsed + dancer.CuresUsed + dancer.WaltzesUsed > 0)
            s += $" | Sambas {dancer.SambasUsed} | Curing Waltzes {dancer.CuresUsed} | Healing Waltzes {dancer.WaltzesUsed}";
        if (trusts != null) s += $" | Trusts called {trusts.Called}";
        if (abilities.Used > 0) s += $" | Abilities {abilities.Used}";
        if (follow != null) s += $" | Laps {follow.Laps}";
        return s;
    }

    public override string Start()
    {
        if (targets.Count == 0) return "List at least one monster name on the Farming tab.";
        if (dancer.Enabled && G.State.JobLevel(DancerSupport.DNC) == 0)
            G.Log("Samba/waltz options are on, but Dancer isn't your main or support job; they'll be skipped.");
        if (trusts != null && !trusts.HasTrusts) G.Log("Trust calling is on, but no trust names are listed.");
        if (useRoute)
        {
            if (string.IsNullOrWhiteSpace(routeName)) return "Pick a route on the Farming tab.";
            var route = RouteStore.Load(routeName, out var err);
            if (route == null) return err;
            follow = new RouteFollower(G, Cfg, route, maxLaps: 0);
            var why = follow.Start(Cfg.RouteBackAndForth);
            if (why != null) return why;
        }
        camp = (G.State.X, G.State.Y, G.State.Z);
        state = "travel";
        return null;
    }

    public override void Stop()
    {
        if (G.State.Status == 1 && mob >= 0) G.AttackOff(mob);
        if (G.State.Status == 33) G.Command("/heal");
        base.Stop();
    }

    private Ent Mob() => mob < 0 ? null : G.State.Ents.FirstOrDefault(e => e.Index == mob && e.IsMob);

    private void Set(string s, double now) { state = s; stateAt = now; }

    private void GiveUp(string why, double now, double blacklistSecs = 60)
    {
        G.Log($"Leaving {mobName}: {why}.");
        G.StopRunning();
        if (G.State.Status == 1) G.AttackOff(mob);
        if (mob >= 0) blacklist[mob] = now + blacklistSecs;
        Gaveup++;
        mob = -1;
        follow?.Rejoin(now);
        Set("travel", now);
    }

    /// <summary>The next monster to fight: anything attacking us first, then the nearest named target.</summary>
    private Ent Pick(double now, bool defend = false)
    {
        Ent best = null; bool bestAttacking = false;
        foreach (var e in G.State.Ents)
        {
            if (!e.IsMob || !e.Alive) continue;
            if (blacklist.TryGetValue(e.Index, out var until) && until > now) continue;
            // Anything fighting us (the bridge reports up to 50 yalms; ranged/caster monsters can be far).
            bool attacking = (Cfg.FarmFightBack || defend) && (e.TargetsMe && e.Status == 1 || e.Claim == 1);
            // Named targets within the detection distance; monsters on the wait list are chased from
            // as far as the bridge reports them (50 yalms), e.g. a notorious monster popping.
            bool wanted = e.Claim != 2 && ((targets.Contains(e.Name) && e.Distance <= Cfg.FarmDetect) || spawnWatch.Contains(e.Name));
            if (!attacking && !wanted) continue;
            // Attackers outrank targets; otherwise the nearest wins.
            if (best == null || (attacking && !bestAttacking) || (attacking == bestAttacking && e.Distance < best.Distance))
            {
                best = e; bestAttacking = attacking;
            }
        }
        return best;
    }

    public override TickResult Tick(double now)
    {
        // Zone lines on the route come first (but never walk off mid-fight).
        if (follow != null && (state == "travel" || follow.Crossing))
        {
            var guard = follow.Guard(now);
            if (guard != null) { StatusText = follow.StatusText; return guard.Value; }
        }
        else follow?.Track();   // chasing/fighting moves us around; keep the warp check's position current
        if (now < WaitUntil) return TickResult.None;
        var s = G.State;
        abilities.Observe(now);

        if (Cfg.FarmMaxKills > 0 && Kills >= Cfg.FarmMaxKills && state == "travel")
            return TickResult.Stop($"Reached {Cfg.FarmMaxKills} kills.");

        switch (state)
        {
            case "travel":
            {
                var next = Pick(now);
                if (next != null)
                {
                    trusts?.Cancel();
                    if (waitUntil > 0 && spawnWatch.Contains(next.Name))
                    {
                        G.Log($"{next.Name} appeared ({next.Distance:0} yalms); ending the wait.");
                        waitUntil = 0; waitedThisLap = true;
                        if (follow != null) follow.HoldAtStart = false;
                    }
                    if (s.Status == 33) G.Command("/heal");   // stand up
                    G.StopRunning();
                    mob = next.Index; mobName = next.Name;
                    lastDist = next.Distance; progressAt = now; engageTries = 0;
                    Pulls++;
                    Set("approach", now);
                    StatusText = $"Going after {mobName} ({next.Distance:0.0} yalms)";
                    return TickResult.None;
                }
                // Between fights: finish a trust call in progress (no abilities while casting), then let a
                // dancer heal/cure (quicker than resting), then rest if still low, then call trusts.
                if (trusts != null && trusts.Busy)
                {
                    var calling = trusts.Tick(now);
                    if (calling != null) { StatusText = calling; return TickResult.None; }
                }
                if (dancer.Tick(now, inCombat: false)) return TickResult.None;
                bool needRest = Cfg.FarmRestBelow > 0 && s.Hpp < Cfg.FarmRestBelow;
                if (trusts != null && !needRest)
                {
                    var calling = trusts.Tick(now);
                    if (calling != null) { StatusText = calling; return TickResult.None; }
                }
                if (needRest && s.Status == 0)
                {
                    G.StopRunning();
                    G.Command("/heal");
                    Set("rest", now);
                    StatusText = $"Resting ({s.Hpp}% HP)";
                    WaitUntil = now + 2;
                    return TickResult.None;
                }
                if (follow != null)
                {
                    // Between laps: back to the start and wait (a spawn on the wait list ends it via Pick above).
                    bool waitOn = Cfg.FarmWaitAtStart;
                    if (!waitOn) { follow.HoldAtStart = false; waitUntil = 0; }
                    else
                    {
                        if (follow.Waypoint != 0) waitedThisLap = false;   // we've left the start: next arrival waits again
                        follow.HoldAtStart = !waitedThisLap;
                        if (waitUntil > 0)
                        {
                            if (now >= waitUntil)
                            {
                                G.Log("Done waiting; starting the next lap.");
                                waitUntil = 0; waitedThisLap = true; follow.HoldAtStart = false;
                                follow.ResetProgress(now);
                            }
                            else
                            {
                                // A fight may have pulled us away: walk back to the start and keep waiting.
                                if (follow.DistanceToStart() > Cfg.RouteReach) { var p0 = follow.Route.Points[0]; G.RunTowards(p0[0], p0[1], p0[2]); }
                                else G.StopRunning();
                                var also = spawnWatch.Count > 0 ? $" or until {string.Join(", ", spawnWatch)} appears" : "";
                                StatusText = $"Waiting at the start: {waitUntil - now:0}s left{also}";
                                return TickResult.None;
                            }
                        }
                    }
                    var r = follow.Step(now);
                    if (waitOn && follow.HeldAtStart && waitUntil == 0)
                    {
                        double secs = Util.Rand(Math.Min(Cfg.FarmWaitMin, Cfg.FarmWaitMax), Math.Max(Cfg.FarmWaitMin, Cfg.FarmWaitMax));
                        waitUntil = now + secs;
                        Waits++;
                        G.Log($"Back at the start; waiting {secs:0} s{(spawnWatch.Count > 0 ? $" (or until {string.Join(", ", spawnWatch)} appears)" : "")}.");
                    }
                    StatusText = $"Looking for {string.Join(", ", targets)} - {follow.StatusText}";
                    return r;
                }
                // Camping: drift back to where we started.
                if (G.DistanceTo(camp.X, camp.Y, camp.Z) > 3) G.RunTowards(camp.X, camp.Y, camp.Z);
                else G.StopRunning();
                StatusText = $"Waiting for {string.Join(", ", targets)} within {Cfg.FarmDetect:0} yalms";
                return TickResult.None;
            }

            case "rest":
            {
                // Something attacking us while we rest: always defend (even with "fight back" off).
                var threat = Pick(now, defend: true);
                if (threat != null && (threat.TargetsMe || threat.Claim == 1))
                {
                    if (s.Status == 33) G.Command("/heal");
                    mob = threat.Index; mobName = threat.Name;
                    lastDist = threat.Distance; progressAt = now; engageTries = 0;
                    Pulls++;
                    Set("approach", now);
                    StatusText = $"Attacked while resting; fighting {mobName}";
                    return TickResult.None;
                }
                if (s.Hpp >= Cfg.FarmRestUntil)
                {
                    if (s.Status == 33) G.Command("/heal");
                    Set("travel", now);
                    WaitUntil = now + 1.5;
                    follow?.ResetProgress(now);
                    return TickResult.None;
                }
                // If something knocked us out of resting, sit back down, but not forever: something we
                // can't see or reach (out of range, not reported) may keep hitting us.
                if (s.Status == 0 && now - stateAt > 3)
                {
                    restInterruptions.RemoveAll(t => now - t > 60);
                    restInterruptions.Add(now);
                    if (restInterruptions.Count >= 4)
                        return TickResult.Stop($"Resting keeps getting interrupted ({s.Hpp}% HP); something may be attacking you that the bot can't fight.");
                    G.Command("/heal");
                    stateAt = now;
                }
                StatusText = $"Resting ({s.Hpp}% HP, until {Cfg.FarmRestUntil}%)";
                return TickResult.None;
            }

            case "approach":
            {
                var m = Mob();
                if (m == null || !m.Alive) { mob = -1; Set("travel", now); follow?.Rejoin(now); return TickResult.None; }
                if (m.Claim == 2) { GiveUp("someone else claimed it", now, 120); return TickResult.None; }
                if (m.Distance <= Cfg.FarmMeleeRange)
                {
                    G.StopRunning();
                    Set("engage", now);
                    return TickResult.None;
                }
                if (m.Distance < lastDist - 1.0) { lastDist = m.Distance; progressAt = now; }
                else if (now - progressAt > 5.0) { GiveUp("couldn't reach it", now); return TickResult.None; }
                if (now - stateAt > 45) { GiveUp("took too long to reach", now); return TickResult.None; }
                G.RunTowards(m.X, m.Y, m.Z);
                StatusText = $"Running to {mobName} ({m.Distance:0.0} yalms)";
                return TickResult.None;
            }

            case "engage":
            {
                var m = Mob();
                if (m == null || !m.Alive) { mob = -1; Set("travel", now); follow?.Rejoin(now); return TickResult.None; }
                if (s.Status == 1)
                {
                    lockOnTries = 0; lockOnAt = now + 0.5;
                    Set("fight", now);
                    return TickResult.None;
                }
                if (now - stateAt > 3 || engageTries == 0)
                {
                    if (++engageTries > 3) { GiveUp("couldn't engage it", now); return TickResult.None; }
                    G.Attack(mob);
                    stateAt = now;
                    StatusText = $"Engaging {mobName}";
                }
                if (m.Distance > Cfg.FarmMeleeRange + 1.0) { lastDist = m.Distance; progressAt = now; Set("approach", now); }
                return TickResult.None;
            }

            case "fight":
            {
                var m = Mob();
                if (m == null || !m.Alive)
                {
                    Kills++;
                    G.StopRunning();
                    G.Log($"Defeated {mobName}. ({Kills} kills)");
                    Set("after", now);
                    return TickResult.None;
                }
                if (m.Claim == 2) { GiveUp("someone else has it", now, 120); return TickResult.None; }
                if (s.Status != 1)
                {
                    // Knocked out of combat (target lost, etc.) with the monster still up: engage again.
                    engageTries = 0;
                    Set("engage", now);
                    return TickResult.None;
                }
                if (now - stateAt > 240) { GiveUp("fight went on too long", now, 300); return TickResult.None; }

                // Keep facing it with the game's lock-on (a couple of tries, never a toggle loop).
                if (lockOnTries < 2 && now >= lockOnAt) { G.LockOn(); lockOnTries++; lockOnAt = now + 3; }

                // Stay in melee range.
                if (m.Distance > Cfg.FarmMeleeRange + 0.5) G.RunTowards(m.X, m.Y, m.Z);
                else G.StopRunning();

                // Dancer abilities (heal, cure, samba) go before weapon skills.
                if (dancer.Tick(now, inCombat: true)) { nextWs = Math.Max(nextWs, now + 2.5); }
                else if (abilities.Tick(now)) { nextWs = Math.Max(nextWs, now + 2.5); }
                else if (!string.IsNullOrWhiteSpace(Cfg.FarmWeaponskill) && s.Tp >= Cfg.FarmWsTp && now >= nextWs)
                {
                    G.Command($"/ws \"{Cfg.FarmWeaponskill.Trim()}\" <t>");
                    WeaponSkills++;
                    nextWs = now + 3.5;
                }
                StatusText = $"Fighting {mobName} ({m.Hpp}% HP) - you: {s.Hpp}% HP, {s.Tp} TP";
                return TickResult.None;
            }

            case "after":
            {
                // Give the game a moment to drop out of combat and hand out the loot.
                if (s.Status == 1 && now - stateAt < 4) return TickResult.None;
                mob = -1;
                follow?.Rejoin(now);
                Set("travel", now);
                WaitUntil = now + 1.0 + Cfg.RandomDelay();
                return TickResult.None;
            }
        }
        return TickResult.None;
    }

    public override void OnText(string msg)
    {
        trusts?.OnText(msg);
        // No chat-text "inventory is full" check here: loot messages can be about other party members.
        // The session stops on your real free slots ("Stop when free slots below" on the Options tab).
        // Can't see / reach the target: give up on it.
        if (mob >= 0 && Has(msg, "unable to see", "cannot see") && (state == "engage" || state == "fight"))
            GiveUp("can't see or reach it", G.Now);
    }
}
