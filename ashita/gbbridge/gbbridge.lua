--[[
* gbbridge - links this game session to the GatherBot desktop app.
*
* Load it in every character you want the app to control:   /addon load gbbridge
* It connects to the app on 127.0.0.1 (default port 50777) and reconnects on its own if the app
* is started later or restarted. The addon itself makes no decisions: it reports what the character
* sees and carries out the app's requests (move, trade, synth, fish, chat commands).
*
* Commands:  /gbb            show connection status
*            /gbb port <n>   change the port (must match the app)
--]]

addon.name    = 'gbbridge';
addon.author  = 'you';
addon.version = '1.2.0';
addon.desc    = 'Connects this character to the GatherBot desktop app.';
addon.link    = '';

require('common');
local chat     = require('chat');
local json     = require('json');
local socket   = require('socket');
local settings = require('settings');

local PROTOCOL = 1;

local cfg = settings.load(T{ host = '127.0.0.1', port = 50777, rate = 10 });
settings.register('settings', 'gbbridge_settings_update', function (s) if (s ~= nil) then cfg = s; end end);

local link = {
    sock       = nil,
    inbuf      = '',
    outbuf     = '',
    next_try   = 0,
    last_state = 0,
    watch_ents  = {},   -- lowercase name -> true
    watch_mobs  = {},   -- lowercase monster name -> true
    attackers   = false, -- also report any monster that's fighting us or claimed by our party
    watch_items = {},   -- list of item names
    connected_once = false,
};

local function msg(text) print(chat.header('gbbridge'):append(chat.message(text))); end
local function now() return ashita.time.clock().ms / 1000.0; end
local function mm() return AshitaCore:GetMemoryManager(); end

----------------------------------------------------------------------------------------------------
-- Game helpers
----------------------------------------------------------------------------------------------------

local function player_index() return mm():GetParty():GetMemberTargetIndex(0); end
local function player_server_id() return mm():GetParty():GetMemberServerId(0); end

local function is_zoning()
    local z = false;
    pcall(function () z = mm():GetPlayer():GetIsZoning() ~= 0; end);
    return z;
end

local function is_valid(i) return bit.band(mm():GetEntity():GetRenderFlags0(i), 0x200) == 0x200; end

local function pos(i)
    local e = mm():GetEntity();
    return e:GetLocalPositionX(i), e:GetLocalPositionY(i), e:GetLocalPositionZ(i);
end

local id_cache = {};
local function item_id(name)
    if (name == nil or name == '') then return nil; end
    local key = name:lower();
    if (id_cache[key] ~= nil) then return id_cache[key] or nil; end
    local res = AshitaCore:GetResourceManager():GetItemByName(name, 0);
    id_cache[key] = res and res.Id or false;
    return res and res.Id or nil;
end

local function item_slots(id)
    local inv, out = mm():GetInventory(), {};
    for slot = 1, inv:GetContainerCountMax(0) do
        local it = inv:GetContainerItem(0, slot);
        if (it ~= nil and it.Id == id and it.Count > 0 and it.Flags == 0) then
            table.insert(out, { slot = slot, count = it.Count });
        end
    end
    return out;
end

local function item_count(id)
    local n = 0;
    for _, s in ipairs(item_slots(id)) do n = n + s.count; end
    return n;
end

local function clean_text(s)
    if (s == nil) then return ''; end
    s = s:gsub('\x1E.', ''):gsub('\x1F.', ''):gsub('\xEF.', '');
    s = s:gsub('[%z\1-\31\127-\255]', '');
    return s:lower();
end

-- Packets (LandSandBoat c2s layouts; offsets 0-based) -----------------------------------------------

local function new_packet(id, size)
    local p = {};
    for i = 1, size do p[i] = 0; end
    local word = bit.bor(bit.band(id, 0x1FF), bit.lshift(size / 4, 9));
    p[1], p[2] = bit.band(word, 0xFF), bit.band(bit.rshift(word, 8), 0xFF);
    return p;
end
local function u8(p, o, v) p[o + 1] = bit.band(v, 0xFF); end
local function u16(p, o, v) u8(p, o, v); u8(p, o + 1, bit.rshift(v, 8)); end
local function u32(p, o, v) for k = 0, 3 do u8(p, o + k, bit.rshift(v, 8 * k)); end end
local function rd8(s, o) return s:byte(o + 1); end
local function rd16(s, o) return s:byte(o + 1) + s:byte(o + 2) * 0x100; end
local function rd32(s, o) return rd16(s, o) + rd16(s, o + 2) * 0x10000; end
local function send_packet(id, p) AshitaCore:GetPacketManager():AddOutgoingPacket(id, p); end

----------------------------------------------------------------------------------------------------
-- Link (newline-delimited JSON over TCP)
----------------------------------------------------------------------------------------------------

local function disconnect(why)
    if (link.sock ~= nil) then
        pcall(function () link.sock:close(); end);
        msg('Disconnected from GatherBot' .. (why and (' (' .. why .. ')') or '') .. '. Will keep retrying.');
    end
    link.sock, link.inbuf, link.outbuf = nil, '', '';
    link.next_try = now() + 3;
    pcall(function () mm():GetAutoFollow():SetIsAutoRunning(0); end);
end

local function send(t)
    if (link.sock == nil) then return; end
    link.outbuf = link.outbuf .. json.encode(t) .. '\n';
end

local function flush()
    if (link.sock == nil or #link.outbuf == 0) then return; end
    local sent, err, partial = link.sock:send(link.outbuf);
    local n = sent or partial or 0;
    if (n > 0) then link.outbuf = link.outbuf:sub(n + 1); end
    if (err == 'closed') then disconnect('app closed'); end
end

local function try_connect()
    if (now() < link.next_try) then return; end
    link.next_try = now() + 3;
    local s = socket.tcp();
    s:settimeout(0.05);
    local ok = s:connect(cfg.host, cfg.port);
    if (not ok) then
        s:close();
        return;
    end
    s:settimeout(0);
    s:setoption('tcp-nodelay', true);
    link.sock = s;
    local name = mm():GetParty():GetMemberName(0);
    send({ t = 'hello', ver = PROTOCOL, name = name, server_id = player_server_id(),
           addon_ver = addon.version, path = addon.path });
    msg(('Connected to GatherBot as %s.'):fmt(name));
end

----------------------------------------------------------------------------------------------------
-- State snapshot
----------------------------------------------------------------------------------------------------

local function snapshot()
    local idx = player_index();
    local ent = mm():GetEntity();
    local inv = mm():GetInventory();
    local x, y, z = pos(idx);

    local zoning = is_zoning();

    local items = {};
    for _, name in ipairs(link.watch_items) do
        local id = item_id(name);
        items[name:lower()] = id and item_count(id) or -1;   -- -1 = unknown item name
    end

    local party = mm():GetParty();
    local player = mm():GetPlayer();
    local my_id = player_server_id();

    -- Active status effects (255 = empty slot).
    local buffs = {};
    for _, b in ipairs(player:GetBuffs() or {}) do
        if (b ~= nil and b >= 0 and b ~= 255) then table.insert(buffs, b); end
    end

    -- Ability recasts still running: { recast id, seconds left } (timers are in 1/60 s; slot 0 is the 1-hour).
    local recasts = {};
    local rc = mm():GetRecast();
    for x = 0, 31 do
        local t = rc:GetAbilityTimer(x);   -- slot 0 is the 1-hour ability (timer id 0)
        if (t ~= nil and t > 0) then table.insert(recasts, { rc:GetAbilityTimerId(x), t / 60 }); end
    end

    -- Other party members' names (trusts show up here too).
    local members = {};
    for k = 1, 5 do
        if (party:GetMemberIsActive(k) ~= 0) then
            local n = party:GetMemberName(k);
            if (n ~= nil and n ~= '') then table.insert(members, n); end
        end
    end
    local party_ids = {};
    for k = 0, 5 do
        local sid = party:GetMemberServerId(k);
        if (sid ~= nil and sid ~= 0) then party_ids[sid] = true; end
    end

    local ents = {};
    local want_mobs = next(link.watch_mobs) ~= nil or link.attackers;
    if (next(link.watch_ents) ~= nil or want_mobs) then
        for i = 1, 0x3FF do
            if (is_valid(i)) then
                local n = ent:GetName(i);
                local key = n and n:lower();
                if (key ~= nil and link.watch_ents[key]) then
                    local ex, ey, ez = pos(i);
                    table.insert(ents, { i = i, n = n, p = { ex, ey, ez }, d = math.sqrt(ent:GetDistance(i)) });
                elseif (key ~= nil and want_mobs) then
                    -- Monsters: neither a player (0x01) nor an NPC (0x02).
                    local flags = ent:GetSpawnFlags(i);
                    if (bit.band(flags, 0x03) == 0) then
                        local claim = ent:GetClaimStatus(i);
                        local claim_kind = (claim == 0) and 0 or (party_ids[claim] and 1 or 2);   -- 0 none, 1 us/party, 2 someone else
                        local targets_me = ent:GetTargetedIndex(i) == idx;
                        local st = ent:GetStatus(i);
                        local fighting_us = (claim_kind == 1) or (targets_me and st == 1);
                        local d = math.sqrt(ent:GetDistance(i));
                        if (d <= 50 and (link.watch_mobs[key] or (link.attackers and fighting_us))) then
                            local ex, ey, ez = pos(i);
                            table.insert(ents, {
                                i = i, n = n, p = { ex, ey, ez }, d = d, mob = true,
                                hpp = ent:GetHPPercent(i), st = st, claim = claim_kind, me = targets_me,
                            });
                        end
                    end
                end
            end
        end
    end

    send({
        t      = 'state',
        zone   = mm():GetParty():GetMemberZone(0),
        zoning = zoning,
        status = ent:GetStatus(idx),
        idx    = idx,
        pos    = { x, y, z },
        free   = inv:GetContainerCountMax(0) - inv:GetContainerCount(0),
        hpp    = party:GetMemberHPPercent(0),
        mpp    = party:GetMemberMPPercent(0),
        tp     = party:GetMemberTP(0),
        target = mm():GetTarget():GetTargetIndex(0),
        job    = { player:GetMainJob(), player:GetMainJobLevel(), player:GetSubJob(), player:GetSubJobLevel() },
        buffs  = buffs,
        recast = recasts,
        party  = members,
        items  = items,
        ents   = ents,
    });
end

----------------------------------------------------------------------------------------------------
-- Requests from the app
----------------------------------------------------------------------------------------------------

local handlers = {};

function handlers.watch(m)
    link.watch_ents = {};
    for _, n in ipairs(m.ents or {}) do link.watch_ents[n:lower()] = true; end
    link.watch_mobs = {};
    for _, n in ipairs(m.mobs or {}) do link.watch_mobs[n:lower()] = true; end
    link.attackers = m.attackers == true;
    link.watch_items = m.items or {};
end

-- Abilities ---------------------------------------------------------------------------------------

-- The job abilities this character has right now (main + support job), with what the app needs to
-- use them: exact name, recast timer, TP cost and whether they target an enemy.
-- Job abilities live at ids 0x200+ in the game's ability data (below that are weapon skills).
-- HasAbility() is also true for job traits (passive, e.g. Double Attack); those have no valid targets,
-- so only entries that can be used on something (self, party, enemy...) are kept.
function handlers.abilities()
    local player = mm():GetPlayer();
    local res = AshitaCore:GetResourceManager();
    local list = {};
    if (player:HasAbilityData()) then
        for id = 0x200, 0x7FF do
            local a = res:GetAbilityById(id);
            if (a ~= nil and player:HasAbility(id) and (a.Targets or 0) ~= 0) then
                local name = a.Name and a.Name[1] or '';
                if (name ~= '') then
                    table.insert(list, {
                        id = id, name = name, recast = a.RecastTimerId, tp = a.TPCost or 0,
                        enemy = bit.band(a.Targets or 0, 0x20) ~= 0,
                    });
                end
            end
        end
    end
    send({ t = 'abilities', ready = player:HasAbilityData(), list = list });
end

-- Combat ----------------------------------------------------------------------------------------

local function send_action(index, action_id)
    local e = mm():GetEntity();
    local p = new_packet(0x01A, 0x1C);
    u32(p, 0x04, e:GetServerId(index));
    u16(p, 0x08, index);
    u16(p, 0x0A, action_id);
    send_packet(0x01A, p);
end

-- Select a target (so <t> commands and the target window point at it).
function handlers.target(m)
    mm():GetTarget():SetTarget(m.i, true);
end

-- Engage (0x01A action 2), the same request the client sends for /attack.
function handlers.attack(m)
    mm():GetTarget():SetTarget(m.i, true);
    send_action(m.i, 0x02);
end

-- Disengage (0x01A action 4).
function handlers.attack_off(m)
    send_action(m.i or player_index(), 0x04);
end

-- Turn on the game's own lock-on (keeps the character facing the target) if it isn't on.
function handlers.lockon()
    local ok, flags = pcall(function () return mm():GetTarget():GetLockedOnFlags(); end);
    if (ok and flags == 0) then
        AshitaCore:GetChatManager():QueueCommand(1, '/lockon');
    end
end

function handlers.run(m)
    -- Requests that were in flight when a zone line kicked in must not steer from the loading-screen
    -- position (it's garbage until the new map is in).
    if (is_zoning()) then
        mm():GetAutoFollow():SetIsAutoRunning(0);
        return;
    end
    local px, py, pz = pos(player_index());
    local dx, dy, dz = m.to[1] - px, m.to[2] - py, m.to[3] - pz;
    local len = math.sqrt(dx * dx + dy * dy + dz * dz);
    local af = mm():GetAutoFollow();
    if (len < 0.01) then af:SetIsAutoRunning(0); return; end
    af:SetFollowDeltaX(dx / len);
    af:SetFollowDeltaY(dy / len);
    af:SetFollowDeltaZ(dz / len);
    af:SetIsAutoRunning(1);
end

function handlers.stop_run()
    mm():GetAutoFollow():SetIsAutoRunning(0);
end

function handlers.cmd(m)
    if (type(m.c) == 'string' and m.c:sub(1, 1) == '/') then
        AshitaCore:GetChatManager():QueueCommand(1, m.c);
    end
end

function handlers.echo(m)
    msg(tostring(m.m));
end

-- Trade an item to an NPC (HELM points): 0x036.
function handlers.trade(m)
    local id = item_id(m.item);
    local slots = id and item_slots(id) or {};
    if (#slots == 0) then
        send({ t = 'err', what = 'trade', m = ('no %s in inventory'):fmt(m.item) });
        return;
    end
    local e = mm():GetEntity();
    local p = new_packet(0x036, 0x40);
    u32(p, 0x04, e:GetServerId(m.i));
    u32(p, 0x08, m.n or 1);
    u8(p, 0x30, slots[1].slot);
    u16(p, 0x3A, m.i);
    u8(p, 0x3C, 1);
    send_packet(0x036, p);
end

-- Start a synthesis: 0x096. Ingredient slots are picked here so the app only deals in names.
function handlers.synth(m)
    local cid = item_id(m.crystal);
    local cslots = cid and item_slots(cid) or {};
    if (#cslots == 0) then
        send({ t = 'err', what = 'synth', m = ('no %s in inventory'):fmt(m.crystal) });
        return;
    end
    local used, list = {}, {};
    for _, name in ipairs(m.ings or {}) do
        local id = item_id(name);
        local picked = nil;
        for _, s in ipairs(id and item_slots(id) or {}) do
            if ((used[s.slot] or 0) < s.count) then
                used[s.slot] = (used[s.slot] or 0) + 1;
                picked = s.slot;
                break;
            end
        end
        if (picked == nil) then
            send({ t = 'err', what = 'synth', m = ('out of %s'):fmt(name) });
            return;
        end
        table.insert(list, { id = id, slot = picked });
    end
    if (#list == 0 or #list > 8) then
        send({ t = 'err', what = 'synth', m = 'recipe needs 1 to 8 ingredients' });
        return;
    end
    local p = new_packet(0x096, 0x24);
    u16(p, 0x06, cid);
    u8(p, 0x08, cslots[1].slot);
    u8(p, 0x09, #list);
    for k, ing in ipairs(list) do
        u16(p, 0x0A + (k - 1) * 2, ing.id);
        u8(p, 0x1A + (k - 1), ing.slot);
    end
    send_packet(0x096, p);
end

-- End the fishing mini-game with the fish landed: 0x110 mode 3, para 0, para2 = key from 0x115.
function handlers.fish_end(m)
    local p = new_packet(0x110, 0x14);
    u32(p, 0x04, player_server_id());
    u32(p, 0x08, 0);
    u16(p, 0x0C, player_index());
    u8(p, 0x0E, 3);
    u32(p, 0x10, m.special or 0);
    send_packet(0x110, p);
end

local function pump_incoming()
    if (link.sock == nil) then return; end
    local data, err, partial = link.sock:receive(65536);
    local chunk = data or partial;
    if (chunk ~= nil and #chunk > 0) then link.inbuf = link.inbuf .. chunk; end
    if (err == 'closed') then
        disconnect('app closed');
        return;
    end
    while (true) do
        local line, rest = link.inbuf:match('^([^\n]*)\n(.*)$');
        if (line == nil) then break; end
        link.inbuf = rest;
        if (#line > 0) then
            local ok, m = pcall(json.decode, line);
            if (ok and type(m) == 'table' and handlers[m.t] ~= nil) then
                local ok2, e = pcall(handlers[m.t], m);
                if (not ok2) then send({ t = 'err', what = m.t, m = tostring(e) }); end
            end
        end
    end
end

----------------------------------------------------------------------------------------------------
-- Events
----------------------------------------------------------------------------------------------------

ashita.events.register('load', 'gbbridge_load', function ()
    msg(('Loaded. Looking for the GatherBot app on %s:%d...'):fmt(cfg.host, cfg.port));
end);

ashita.events.register('unload', 'gbbridge_unload', function ()
    if (link.sock ~= nil) then
        send({ t = 'bye' });
        flush();
        disconnect();
    end
end);

ashita.events.register('d3d_present', 'gbbridge_present', function ()
    if (link.sock == nil) then
        try_connect();
        return;
    end
    pump_incoming();
    if (link.sock ~= nil and now() - link.last_state >= 1.0 / cfg.rate) then
        link.last_state = now();
        local ok, e = pcall(snapshot);
        if (not ok) then send({ t = 'err', what = 'state', m = tostring(e) }); end
    end
    flush();
end);

ashita.events.register('text_in', 'gbbridge_text_in', function (e)
    if (link.sock == nil) then return; end
    local m = clean_text(e.message_modified or e.message);
    if (m ~= '') then send({ t = 'text', m = m }); end
end);

ashita.events.register('packet_in', 'gbbridge_packet_in', function (e)
    if (link.sock == nil) then return; end
    local d = e.data_modified;
    if (e.id == 0x115) then
        -- Fish on the line: time limit at 0x10, mini-game key at 0x14.
        send({ t = 'fish_bite', time = rd16(d, 0x10), special = rd32(d, 0x14) });
    elseif (e.id == 0x06F) then
        send({ t = 'synth_result', r = rd8(d, 0x04) });
    elseif (e.id == 0x030 and rd16(d, 0x08) == player_index()) then
        send({ t = 'synth_anim', a = rd8(d, 0x0C) });
    end
end);

ashita.events.register('command', 'gbbridge_command', function (e)
    local args = e.command:args();
    if (#args == 0 or args[1] ~= '/gbb') then return; end
    e.blocked = true;
    if (args[2] == 'port' and tonumber(args[3])) then
        cfg.port = tonumber(args[3]);
        settings.save();
        disconnect('port changed');
        link.next_try = 0;
        msg(('Port set to %d.'):fmt(cfg.port));
    else
        msg(link.sock and ('Connected to GatherBot on %s:%d.'):fmt(cfg.host, cfg.port)
            or ('Not connected. Start the GatherBot app (port %d).'):fmt(cfg.port));
    end
end);
