--[[
  Fake FFXI + Ashita for testing gbbridge.lua without the game.
  Runs the real addon file against a small simulated world and real LuaSocket.
  Usage: luajit sim_game.lua <path-to-gbbridge.lua> <ashita-libs-dir> <port>
--]]

io.stdout:setvbuf('line');
local bridge_path, libs, port = arg[1], arg[2], tonumber(arg[3] or '50999');
package.path = libs .. '/?.lua;' .. package.path;
bit = require('bit');
local socket = require('socket');

-- Ashita "sugar" the addon relies on.
T = function (t) return t; end
string.fmt = string.format;
function string:args() local t = {}; for w in self:gmatch('%S+') do t[#t + 1] = w; end return t; end
package.preload['common'] = function () end
package.preload['chat'] = function ()
    return { header = function (h) return { append = function (_, m) return '[' .. h .. '] ' .. m; end }; end, message = function (m) return m; end };
end
package.preload['settings'] = function ()
    return { load = function (d) d.port = port; return d; end, register = function () end, save = function () end };
end

local t0 = socket.gettime();
local function now() return socket.gettime() - t0; end
ashita = { time = { clock = function () return { ms = now() * 1000 }; end }, events = {} };
-- Timestamp everything the sim prints (seconds since start), so tests can read the gaps between actions.
local raw_print = print;
print = function (text) raw_print(('[%7.1f] %s'):format(now(), tostring(text))); end
local handlers = {};
function ashita.events.register(name, _, fn) handlers[name] = fn; end

----------------------------------------------------------------------------------------------------
-- World
----------------------------------------------------------------------------------------------------

local ents = {
    [1]  = { name = 'Testchar',         x = 0,  y = 0,  z = 0, st = 0, sid = 0x1001 },
    [50] = { name = 'Mining Point',     x = 30, y = 6,  z = 0, st = 0, sid = 0x01000050, gathers = 0 },
    [60] = { name = 'Logging Point',    x = 45, y = -4, z = 0, st = 0, sid = 0x01000060, gathers = 0 },
    [70] = { name = 'Excavation Point', x = 200, y = 200, z = 0, st = 0, sid = 0x01000070, gathers = 0 },
    [51] = { name = 'Mining Point',     x = 520, y = 6,  z = 0, st = 0, sid = 0x01000051, gathers = 0 },
    -- Monsters (spawn flag 0x10). claim = server id of the claimer, tgt = index it's attacking.
    [80] = { name = 'Forest Hare', x = 20,  y = -8, z = 0, st = 0, sid = 0x01000080, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 10 },
    [81] = { name = 'Forest Hare', x = 515, y = -5, z = 0, st = 0, sid = 0x01000081, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 10 },
    [82] = { name = 'Bumblebee',   x = 35,  y = 4,  z = 0, st = 0, sid = 0x01000082, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 10 },
    [83] = { name = 'Goblin Thug', x = 45,  y = 8,  z = 0, st = 0, sid = 0x01000083, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 5, aggro = 9, hits = 8 },
    [85] = { name = 'Forest Hare', x = 5,   y = -35, z = 0, st = 0, sid = 0x01000085, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 10 },
    [84] = { name = 'Forest Hare', x = 10,  y = 6,  z = 0, st = 1, sid = 0x01000084, mob = true, hp = 70, claim = 0x9999, tgt = 0, dmg = 10 },
};
for _, e in pairs(ents) do e.home = { e.x, e.y }; end
local me_hp, me_tp, locked = 100, 0, 0
-- Jobs: WAR70 / DNC35. Buffs: id -> expiry time. Recasts: recast id -> ready time. Trusts in the party.
local buffs, recasts, trusts = {}, {}, {}
local last_move_t = -100   -- last time the character moved (casting needs you to stand still)
-- Job abilities this WAR/DNC has (ids 0x200+ like the real game data). Targets: 0x01 self, 0x20 enemy.
local abilities = {
    [0x210] = { Name = { 'Berserk' },        RecastTimerId = 1,   Targets = 0x01, TPCost = 0 },
    [0x211] = { Name = { 'Warcry' },         RecastTimerId = 2,   Targets = 0x01, TPCost = 0 },
    [0x212] = { Name = { 'Provoke' },        RecastTimerId = 5,   Targets = 0x20, TPCost = 0 },
    [0x213] = { Name = { 'Drain Samba II' }, RecastTimerId = 216, Targets = 0x01, TPCost = 250 },
    [0x214] = { Name = { 'Broken Thing' },   RecastTimerId = 99,  Targets = 0x01, TPCost = 0 },
    -- Job traits show up through HasAbility() too, but have no targets: these must not be listed.
    [0x260] = { Name = { 'Double Attack' },  RecastTimerId = 0,   Targets = 0x00, TPCost = 0 },
    [0x261] = { Name = { 'Resist Virus' },   RecastTimerId = 0,   Targets = 0x00, TPCost = 0 },
};
local function buff_list()
    local out = {};
    for id, exp in pairs(buffs) do if (exp > now()) then table.insert(out, id); end end
    while (#out < 32) do table.insert(out, 255); end
    return out;
end
local function recast_slots()
    local out = {};
    for id, at in pairs(recasts) do if (at > now()) then table.insert(out, { id, (at - now()) * 60 }); end end
    return out;
end
local fight = nil   -- index of the monster we're meleeing
local next_swing = 0


local item_ids = { ['pickaxe'] = 605, ['hatchet'] = 1021, ['sickle'] = 1020, ['wind crystal'] = 4097, ['arrowwood log'] = 688, ['gysahl greens'] = 4545 };
local inv = {
    [3] = { Id = 605, Count = 5, Flags = 0 },
    [4] = { Id = 1021, Count = 2, Flags = 0 },
    [5] = { Id = 4097, Count = 3, Flags = 0 },
    [6] = { Id = 688, Count = 3, Flags = 0 },
    [7] = { Id = 4545, Count = 20, Flags = 0 },   -- Gysahl Greens
};
local last_dig = nil;
local dig_count = 0;
local run = { on = false, dx = 0, dy = 0, dz = 0 };
local timers = {};   -- { at, fn }
local function after(secs, fn) table.insert(timers, { at = now() + secs, fn = fn }); end

-- Two "maps" in the same zone joined by zone lines (map 1 is around x 0-60, map 2 around x 500-530):
--   walking east past x = 62 on map 1 loads map 2 at (500, 0); walking west past x = 497 on map 2
--   loads map 1 at (57, 0). While loading, the client reports zoning and position (0,0,0), and for
--   the first 2 seconds it doesn't render at all (so the bridge sends nothing).
local zone = { loading_until = 0, quiet_until = 0, dest = nil };
local function check_zone_lines(t)
    local me = ents[1];
    if (zone.dest ~= nil) then return; end
    local function go(dx, dy, label)
        print('  [game] zone line: ' .. label);
        zone.dest = { dx, dy };
        zone.loading_until, zone.quiet_until = t + 3.5, t + 2.0;
        run.on = false;
    end
    if (me.x > 62 and me.x < 100 and math.abs(me.y) < 3) then go(500, 0, 'map 1 -> map 2'); end
    if (me.x < 497 and me.x > 450 and math.abs(me.y) < 3) then go(57, 0, 'map 2 -> map 1'); end
end
local function zoning() return zone.dest ~= nil; end
local function say(text) print('  [game chat] ' .. text); handlers.text_in({ message = text, message_modified = text, mode = 0 }); end
local function packet_in(id, bytes)
    local s = string.char(unpack(bytes));
    handlers.packet_in({ id = id, data = s, data_modified = s });
end
local function dist(a, b) return math.sqrt((a.x - b.x) ^ 2 + (a.y - b.y) ^ 2 + (a.z - b.z) ^ 2); end
local function take(id, n)
    for _, it in pairs(inv) do if (it.Id == id and it.Count >= n) then it.Count = it.Count - n; return true; end end
    return false;
end
local fishing_key = 0;

AshitaCore = {
    GetMemoryManager = function () return {
        GetParty = function () return {
            GetMemberTargetIndex = function () return 1; end,
            GetMemberServerId = function (_, k) return (k == nil or k == 0) and ents[1].sid or 0; end,
            GetMemberZone = function () return 196; end,
            GetMemberName = function (_, k) if (k == nil or k == 0) then return 'Testchar'; end return trusts[k] or ''; end,
            GetMemberIsActive = function (_, k) return (k == 0 or trusts[k] ~= nil) and 1 or 0; end,
            GetMemberHPPercent = function () return math.floor(me_hp); end,
            GetMemberMPPercent = function () return 100; end,
            GetMemberTP = function () return me_tp; end,
        }; end,
        GetPlayer = function () return {
            GetIsZoning = function () return zoning() and 1 or 0; end,
            GetMainJob = function () return 1; end, GetMainJobLevel = function () return 70; end,
            GetSubJob = function () return 19; end, GetSubJobLevel = function () return 35; end,
            GetBuffs = function () return buff_list(); end,
            HasAbilityData = function () return true; end,
            HasAbility = function (_, id) return abilities[id] ~= nil; end,
        }; end,
        GetRecast = function () return {
            GetAbilityTimer = function (_, x) local r = recast_slots()[x]; return r and r[2] or 0; end,
            GetAbilityTimerId = function (_, x) local r = recast_slots()[x]; return r and r[1] or 0; end,
        }; end,
        GetEntity = function () return {
            GetStatus = function (_, i) return ents[i] and ents[i].st or 0; end,
            GetRenderFlags0 = function (_, i) return ents[i] and 0x200 or 0; end,
            GetName = function (_, i) return ents[i] and ents[i].name; end,
            GetDistance = function (_, i) local d = dist(ents[1], ents[i]); return d * d; end,
            GetLocalPositionX = function (_, i) return zoning() and 0 or ents[i].x; end,
            GetLocalPositionY = function (_, i) return zoning() and 0 or ents[i].y; end,
            GetLocalPositionZ = function (_, i) return zoning() and 0 or ents[i].z; end,
            GetServerId = function (_, i) return ents[i].sid; end,
            GetSpawnFlags = function (_, i) local e = ents[i]; return (i == 1) and 0x01 or (e.mob and 0x10 or 0x02); end,
            GetClaimStatus = function (_, i) return ents[i].claim or 0; end,
            GetHPPercent = function (_, i) return ents[i].hp or 100; end,
            GetTargetedIndex = function (_, i) return ents[i].tgt or 0; end,
        }; end,
        GetTarget = function () return {
            SetTarget = function (_, i) print(('  [game] target -> %s (#%d)'):fmt(ents[i] and ents[i].name or '?', i)); end,
            GetTargetIndex = function () return fight or 0; end,
            GetLockedOnFlags = function () return locked; end,
        }; end,
        GetAutoFollow = function () return {
            SetFollowDeltaX = function (_, v) run.dx = v; end,
            SetFollowDeltaY = function (_, v) run.dy = v; end,
            SetFollowDeltaZ = function (_, v) run.dz = v; end,
            SetIsAutoRunning = function (_, v) run.on = (v == 1); end,
        }; end,
        GetInventory = function () return {
            GetContainerCountMax = function () return 80; end,
            GetContainerCount = function () return 20; end,
            GetContainerItem = function (_, c, s) return inv[s]; end,
        }; end,
    }; end,
    GetResourceManager = function () return {
        GetItemByName = function (_, n) local id = item_ids[n:lower()]; return id and { Id = id } or nil; end,
        GetAbilityById = function (_, id) return abilities[id]; end,
    }; end,
    GetChatManager = function () return {
        QueueCommand = function (_, _, c)
            print('  [game] command ' .. c);
            local ja, jt = c:match('^/ja "([^"]+)" (<%a+>)');
            if (ja == 'Berserk' or ja == 'Warcry' or ja == 'Provoke' or ja == 'Broken Thing') then
                local rec = { Berserk = { 1, 300, '<me>' }, Warcry = { 2, 300, '<me>' }, Provoke = { 5, 30, '<t>' } };
                local r = rec[ja];
                if (r == nil) then print('  [game] REFUSED ' .. ja); say('You cannot use that job ability.'); return; end
                if (jt ~= r[3]) then print(('  [game] REFUSED %s %s (wrong target)'):fmt(ja, jt)); say('That action requires a different target.'); return; end
                if ((recasts[r[1]] or 0) > now()) then say('You must wait longer to perform that action.'); return; end
                recasts[r[1]] = now() + r[2];
                print(('  [game] JA %s %s'):fmt(ja, jt));
                return;
            end
            local ma = c:match('^/ma "([^"]+)" <me>');
            local costs = { ['Drain Samba II'] = { 250, 216, 60 }, ['Curing Waltz II'] = { 350, 186, 8 }, ['Curing Waltz'] = { 200, 217, 6 }, ['Healing Waltz'] = { 200, 215, 8 } };
            if (ja ~= nil) then
                local cst = costs[ja];
                if (cst == nil) then say('You cannot use that job ability.'); return; end
                if (me_tp < cst[1]) then say('Not enough TP.'); return; end
                if ((recasts[cst[2]] or 0) > now()) then say('You must wait longer to perform that action.'); return; end
                me_tp = me_tp - cst[1]; recasts[cst[2]] = now() + cst[3];
                if (ja == 'Drain Samba II') then buffs[368] = now() + 20; end
                if (ja == 'Curing Waltz II') then me_hp = math.min(100, me_hp + 30); end
                if (ja == 'Curing Waltz') then me_hp = math.min(100, me_hp + 15); end
                if (ja == 'Healing Waltz') then
                    for id, _ in pairs(buffs) do if (id ~= 368) then buffs[id] = nil; break; end end
                end
                print(('  [game] JA %s (TP now %d, HP %d%%)'):fmt(ja, me_tp, me_hp));
                return;
            end
            if (ma ~= nil) then
                if (ents[1].st ~= 0) then say('You cannot cast while doing that.'); return; end
                if (now() - last_move_t < 0.3) then
                    print(('  [game] cast of %s INTERRUPTED (still moving)'):fmt(ma));
                    say('Your casting is interrupted.');
                    return;
                end
                print(('  [game] casting %s...'):fmt(ma));
                local known = { ['Kupipi'] = 'Kupipi', ['Shantotto II'] = 'Shantotto' };
                local started = now();
                after(5, function ()
                    if (last_move_t > started) then
                        print(('  [game] cast of %s INTERRUPTED (moved while casting)'):fmt(ma));
                        say('Your casting is interrupted.');
                        return;
                    end
                    local member = known[ma];
                    if (member == nil) then print('  [game] (no such trust: nothing happens)'); return; end
                    for k = 1, 5 do if (trusts[k] == nil) then trusts[k] = member; break; end end
                    print(('  [game] %s JOINS the party'):fmt(member));
                end);
                return;
            end
            if (c == '/spawnnm') then
                ents[86] = { name = 'Leaping Lizzy', x = 6, y = -14, z = 0, st = 0, sid = 0x01000086, mob = true, hp = 100, claim = 0, tgt = 0, dmg = 5 };
                ents[86].home = { 6, -14 };
                print('  [game] Leaping Lizzy SPAWNS at (6, -14)');
                return;
            end
            local dismiss = c:match('^/dismiss (.+)$');
            if (dismiss ~= nil) then
                for k = 1, 5 do if (trusts[k] == dismiss) then trusts[k] = nil; print('  [game] ' .. dismiss .. ' LEAVES the party'); end end
                local packed = {}; for k = 1, 5 do if (trusts[k]) then table.insert(packed, trusts[k]); end end
                trusts = packed;
                return;
            end
            if (c == '/lockon') then
                locked = 1;
            elseif (c == '/heal') then
                ents[1].st = (ents[1].st == 33) and 0 or 33;
                print('  [game] ' .. (ents[1].st == 33 and 'resting' or 'stood up') .. (' at %d%% HP'):fmt(me_hp));
            elseif (c:match('^/ws')) then
                if (fight and me_tp >= 1000) then
                    ents[fight].hp = math.max(0, ents[fight].hp - 30); me_tp = 0;
                    print(('  [game] WEAPON SKILL on %s -> %d%%'):fmt(ents[fight].name, ents[fight].hp));
                end
            elseif (c == '/mount chocobo') then
                ents[1].st = 5;
            elseif (c == '/dig') then
                local me = ents[1];
                local d = last_dig and math.sqrt((me.x - last_dig.x) ^ 2 + (me.y - last_dig.y) ^ 2) or -1;
                dig_count = dig_count + 1;
                print(('  [game] DIG #%d at (%.1f, %.1f), %.1f yalms from the last dig%s'):fmt(dig_count, me.x, me.y, d,
                    (me.st ~= 5) and ' [NOT MOUNTED]' or ''));
                last_dig = { x = me.x, y = me.y };
                after(1.0, function ()
                    if (dig_count % 2 == 0) then say('Obtained: Bird Feather.'); else say('You dig and you dig, but find nothing.'); end
                end);
            elseif (c == '/fish') then
                ents[1].st = 56;
                after(2.5, function ()
                    fishing_key = 0xBEEF1234;
                    local b = { 0x15, 0x0C, 0, 0 };
                    for k = 5, 24 do b[k] = 0; end
                    b[0x10 + 1], b[0x11 + 1] = 30, 0;                      -- 30 s time limit
                    b[0x14 + 1], b[0x15 + 1], b[0x16 + 1], b[0x17 + 1] = 0x34, 0x12, 0xEF, 0xBE;
                    packet_in(0x115, b);
                end);
            end
        end,
    }; end,
    GetPacketManager = function () return {
        AddOutgoingPacket = function (_, id, p)
            local function r16(o) return p[o + 1] + p[o + 2] * 256; end
            local function r32(o) return r16(o) + r16(o + 2) * 65536; end
            if (id == 0x036) then
                local npc = ents[r16(0x3A)];
                local slot = p[0x30 + 1];
                print(('  [game] trade slot %d (item %d) to %s, distance %.1f'):fmt(slot, inv[slot] and inv[slot].Id or -1, npc.name, dist(ents[1], npc)));
                if (r32(0x04) ~= npc.sid or dist(ents[1], npc) > 6) then say('You cannot reach that.'); return; end
                ents[1].st = 4;
                after(2.0, function ()
                    ents[1].st = 0;
                    npc.gathers = npc.gathers + 1;
                    say(npc.name == 'Mining Point' and 'You successfully dig up a chunk of copper ore!' or 'You successfully cut off an arrowwood log!');
                    if (npc.gathers == 2) then
                        -- Point relocates after two gathers.
                        npc.x, npc.y = npc.x + 120, npc.y + 120;
                        print('  [game] ' .. npc.name .. ' relocated');
                    end
                end);
            elseif (id == 0x096) then
                print(('  [game] synth: crystal %d, %d ingredient(s), first %d in slot %d'):fmt(r16(0x06), p[0x09 + 1], r16(0x0A), p[0x1A + 1]));
                take(r16(0x06), 1); take(r16(0x0A), 1);
                ents[1].st = 44;
                after(3.0, function ()
                    local a = { 0x30, 0x08 }; for k = 3, 16 do a[k] = 0; end
                    a[0x08 + 1] = 1; a[0x0C + 1] = 2;   -- HQ animation
                    packet_in(0x030, a);
                    local r = { 0x6F, 0x10 }; for k = 3, 32 do r[k] = 0; end
                    packet_in(0x06F, r);
                    ents[1].st = 0;
                    say('Your woodworking skill rises 0.1 points.');
                end);
            elseif (id == 0x01A) then
                local idx, action = r16(0x08), r16(0x0A);
                local mob = ents[idx];
                if (action == 2) then
                    if (mob == nil or not mob.mob) then return; end
                    if (r32(0x04) ~= mob.sid) then print('  [game] attack: wrong server id'); return; end
                    if (dist(ents[1], mob) > 4.5) then say('Target out of range.'); return; end
                    print(('  [game] ENGAGE %s at %.1f yalms'):fmt(mob.name, dist(ents[1], mob)));
                    ents[1].st = 1; fight = idx; locked = 0;
                    mob.st, mob.claim, mob.tgt = 1, ents[1].sid, 1;
                elseif (action == 4) then
                    print('  [game] disengage');
                    ents[1].st = 0; fight = nil;
                end
            elseif (id == 0x110) then
                print(('  [game] fishing action mode %d, stamina %d, key %X'):fmt(p[0x0E + 1], r32(0x08), r32(0x10)));
                if (r32(0x10) == fishing_key and p[0x0E + 1] == 3) then
                    after(0.5, function () ents[1].st = 0; say('Testchar caught a moat carp!'); end);
                end
            end
        end,
    }; end,
};

----------------------------------------------------------------------------------------------------
-- Run the addon
----------------------------------------------------------------------------------------------------

addon = { path = arg[4] };
dofile(bridge_path);
handlers.load();

local last = now();
while (now() < 1200) do
    local t = now();
    local dt = t - last; last = t;
    if (run.on) then
        last_move_t = t;
        local speed = 5.0 * dt;
        ents[1].x = ents[1].x + run.dx * speed;
        ents[1].y = ents[1].y + run.dy * speed;
        ents[1].z = ents[1].z + run.dz * speed;
    end
    for i = #timers, 1, -1 do
        if (timers[i].at <= t) then local f = timers[i].fn; table.remove(timers, i); f(); end
    end
    check_zone_lines(t);
    -- Aggressive monsters attack when you come close.
    for i, e in pairs(ents) do
        if (e.mob and e.aggro and e.st == 0 and e.hp > 0 and dist(ents[1], e) < e.aggro) then
            e.st, e.tgt, e.claim = 1, 1, ents[1].sid;
            print(('  [game] %s AGGROES you (and poisons you)'):fmt(e.name));
            buffs[3] = now() + 60;
        end
    end
    -- Monsters fighting you chase you (4 yalms/s) and give up if you get 30+ yalms away (or zone).
    for i, e in pairs(ents) do
        if (e.mob and e.tgt == 1 and e.st == 1 and e.hp > 0 and i ~= fight) then
            local d = dist(ents[1], e);
            if (d > 30 or zone.dest ~= nil) then
                print(('  [game] %s loses interest and goes home'):fmt(e.name));
                e.x, e.y, e.st, e.tgt, e.claim, e.hp = e.home[1], e.home[2], 0, 0, 0, 100;
            elseif (d > 2.5) then
                e.x = e.x + (ents[1].x - e.x) / d * 4 * dt;
                e.y = e.y + (ents[1].y - e.y) / d * 4 * dt;
            end
        end
    end
    -- Monsters fighting you hit you once a second (when close).
    for i, e in pairs(ents) do
        if (e.mob and e.tgt == 1 and e.st == 1 and e.hp > 0 and t >= (e.next_hit or 0) and dist(ents[1], e) < 5) then
            e.next_hit = t + 1.0;
            me_hp = math.max(1, me_hp - (e.hits or 2));
            if (ents[1].st == 33) then ents[1].st = 0; print('  [game] resting interrupted'); end
        end
    end
    -- Your auto-attack: a swing every 0.5 s while engaged and in range.
    if (fight and ents[1].st == 1 and t >= next_swing) then
        next_swing = t + 0.5;
        local m = ents[fight];
        if (m and dist(ents[1], m) <= 4.5 and m.hp > 0) then
            m.hp = math.max(0, m.hp - m.dmg); me_tp = math.min(3000, me_tp + 150);
        end
    end
    if (fight and ents[fight] and ents[fight].hp <= 0 and ents[fight].st ~= 3) then
        local m, mi = ents[fight], fight;
        m.st, m.tgt = 3, 0;
        print(('  [game] %s DEFEATED (you: %d%% HP)'):fmt(m.name, me_hp));
        ents[1].st = 0; fight = nil; locked = 0;
        after(3, function () ents[mi] = nil; end);
        after(25, function () m.x, m.y, m.hp, m.st, m.claim, m.tgt, m.next_hit = m.home[1], m.home[2], 100, 0, 0, 0, nil; ents[mi] = m; end);
    end
    if (ents[1].st == 33) then me_hp = math.min(100, me_hp + 10 * dt); end
    if (zone.dest ~= nil and t >= zone.loading_until) then
        ents[1].x, ents[1].y = zone.dest[1], zone.dest[2];
        zone.dest = nil;
        print(('  [game] arrived at (%.0f, %.0f)'):fmt(ents[1].x, ents[1].y));
    end
    if (not (zone.dest ~= nil and t < zone.quiet_until)) then
        handlers.d3d_present();
    end
    socket.sleep(0.02);
end
