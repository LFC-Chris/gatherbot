using System.Drawing;
using System.Windows.Forms;
using GatherBot.Core;

namespace GatherBot.App;

/// <summary>Main window: attached characters on the left, activities and log on the right.</summary>
public sealed class MainForm : Form
{
    private readonly BotSettings cfg;
    private readonly BridgeServer server;

    private readonly ListBox lstSessions = new() { Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 20 };
    private readonly Label lblRunning = new() { AutoSize = true, Font = new Font(SystemFonts.DefaultFont.FontFamily, 10f, FontStyle.Bold) };
    private readonly Label lblStatus = new() { AutoSize = true };
    private readonly Label lblStats = new() { AutoSize = true };
    private readonly Button btnStop = new() { Text = "Stop", Width = 90 };
    private readonly TextBox txtLog = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };

    // Routes tab controls that change at runtime.
    private readonly TextBox txtRouteName = new() { Width = 200 };
    private readonly Label lblRecording = new() { AutoSize = true, ForeColor = Color.Firebrick };
    private readonly ListBox lstRoutes = new() { Width = 260, Height = 110, IntegralHeight = false };
    private readonly Button btnRecord = new() { Text = "Record new route", Width = 130 };
    private readonly Button btnMark = new() { Text = "Add waypoint here", Width = 130 };
    private readonly Button btnSaveRec = new() { Text = "Stop and save", Width = 110 };
    private readonly Button btnCancelRec = new() { Text = "Cancel", Width = 70 };

    // Updates
    private readonly StatusStrip statusStrip = new();
    private readonly ToolStripStatusLabel lblVersion = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripButton btnInstall = new() { Text = "Install update", Visible = false, DisplayStyle = ToolStripItemDisplayStyle.Text };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    private readonly Version appVersion = Updater.AppVersion();
    private UpdateInfo pendingUpdate;
    private bool checking;

    // Farming: job ability checklist (rebuilt when the selected character or its ability list changes)
    private readonly CheckedListBox lstAbilities = new() { Width = 300, Height = 150, CheckOnClick = true, IntegralHeight = false };
    private readonly Label lblAbilities = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(560, 0) };
    private string shownAbilitiesKey;
    private bool fillingAbilities;

    private int shownLogCount = -1;
    private string shownLogLast;
    private int shownLogSession = -1;

    public MainForm(BotSettings cfg, BridgeServer server, bool justUpdated = false)
    {
        this.cfg = cfg;
        this.server = server;

        Text = $"GatherBot {VersionText(appVersion)}";
        Size = new Size(940, 680);
        MinimumSize = new Size(820, 560);
        StartPosition = FormStartPosition.CenterScreen;

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        Controls.Add(split);
        statusStrip.Items.Add(lblVersion);
        statusStrip.Items.Add(btnInstall);
        Controls.Add(statusStrip);
        btnInstall.Click += async (_, _) => await InstallUpdate();
        updateTimer.Tick += async (_, _) => await CheckForUpdates(userAsked: false);
        Shown += async (_, _) =>
        {
            if (justUpdated) lblVersion.Text = $"Updated to {VersionText(appVersion)}.";
            updateTimer.Start();
            await Task.Delay(3000);
            await CheckForUpdates(userAsked: false);
        };
        SetVersionLabel();
        // SplitterDistance can only be set once the control has its real size.
        Load += (_, _) => split.SplitterDistance = 230;

        // Owner-drawn so the list re-reads each character's status text whenever it repaints.
        lstSessions.DrawItem += (_, e) =>
        {
            e.DrawBackground();
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, lstSessions.Items[e.Index].ToString(), e.Font, e.Bounds, e.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        };

        // ---- Left: attached sessions ----
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.Controls.Add(new Label { Text = "Attached characters", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) }, 0, 0);
        left.Controls.Add(lstSessions, 0, 1);
        left.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(200, 0),
            ForeColor = SystemColors.GrayText,
            Text = $"Listening on port {server.Port}.\n\nIn each game:\n/addon load gbbridge\n\nThe character shows up here when it connects. Select it, then start an activity.",
        }, 0, 2);
        split.Panel1.Controls.Add(left);

        // ---- Right: status, tabs, log ----
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 330));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var status = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        status.Controls.Add(lblRunning);
        status.Controls.Add(lblStatus);
        status.Controls.Add(lblStats);
        status.Controls.Add(btnStop);
        right.Controls.Add(status, 0, 0);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildGatheringTab());
        tabs.TabPages.Add(BuildRoutesTab());
        tabs.TabPages.Add(BuildFarmTab());
        tabs.TabPages.Add(BuildFishingTab());
        tabs.TabPages.Add(BuildDigTab());
        tabs.TabPages.Add(BuildCraftTab());
        tabs.TabPages.Add(BuildOptionsTab());
        right.Controls.Add(tabs, 0, 1);

        var logBox = new GroupBox { Text = "Log", Dock = DockStyle.Fill };
        logBox.Controls.Add(txtLog);
        right.Controls.Add(logBox, 0, 2);
        split.Panel2.Controls.Add(right);

        btnStop.Click += (_, _) => Selected()?.StopJob("(stopped by you)");
        server.SessionsChanged += () => { if (IsHandleCreated) BeginInvoke(new Action(RefreshSessions)); };
        timer.Tick += (_, _) => RefreshAll();
        timer.Start();
        FormClosing += (_, _) => SaveSettings();

        RefreshSessions();
        RefreshRoutes();
    }

    // ------------------------------------------------------------------------------------------------
    // Layout helpers
    // ------------------------------------------------------------------------------------------------

    private static TableLayoutPanel Grid(TabPage page)
    {
        var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(8) };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(g);
        return g;
    }

    private static void Row(TableLayoutPanel g, string label, Control c)
    {
        int r = g.RowCount++;
        g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label != null)
            g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) }, 0, r);
        g.Controls.Add(c, label != null ? 1 : 0, r);
        if (label == null) g.SetColumnSpan(c, 2);
    }

    private static void Note(TableLayoutPanel g, string text) =>
        Row(g, null, new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(560, 0) });

    private NumericUpDown Num(double value, double min, double max, int decimals, Action<double> set)
    {
        var n = new NumericUpDown
        {
            Minimum = (decimal)min, Maximum = (decimal)max, DecimalPlaces = decimals,
            Increment = decimals > 0 ? 0.5m : 1m, Width = 90,
            Value = (decimal)Math.Clamp(value, min, max),
        };
        n.ValueChanged += (_, _) => set((double)n.Value);
        return n;
    }

    private static TextBox Text_(string value, int width, Action<string> set)
    {
        var t = new TextBox { Text = value, Width = width };
        t.TextChanged += (_, _) => set(t.Text);
        return t;
    }

    private static CheckBox Check(string text, bool value, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = value, AutoSize = true };
        c.CheckedChanged += (_, _) => set(c.Checked);
        return c;
    }

    private Button StartButton(string text, Func<Session, Job> make)
    {
        var b = new Button { Text = text, Width = 160, Height = 28, Margin = new Padding(3, 10, 3, 3) };
        b.Click += (_, _) =>
        {
            var s = RequireSession();
            if (s == null) return;
            SaveSettings();
            s.StartJob(make(s));
        };
        return b;
    }

    // ------------------------------------------------------------------------------------------------
    // Tabs
    // ------------------------------------------------------------------------------------------------

    private TabPage BuildGatheringTab()
    {
        var page = new TabPage("Gathering");
        var g = Grid(page);
        var kinds = HelmJob.Types.Keys.ToArray();
        var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        cmb.Items.AddRange(kinds);
        cmb.SelectedItem = kinds.Contains(cfg.HelmKind) ? cfg.HelmKind : kinds[0];
        var hint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText };
        void UpdateHint() { var t = HelmJob.Types[(string)cmb.SelectedItem]; hint.Text = $"Trades a {t.Tool} to the nearest {t.Point}."; }
        cmb.SelectedIndexChanged += (_, _) => { cfg.HelmKind = (string)cmb.SelectedItem; UpdateHint(); };
        UpdateHint();

        Row(g, "Activity", cmb);
        Row(g, null, hint);
        Row(g, "Search radius (yalms)", Num(cfg.HelmRadius, 5, 100, 0, v => cfg.HelmRadius = v));
        Row(g, null, Check("Walk to points automatically", cfg.HelmAutoMove, v => cfg.HelmAutoMove = v));
        Row(g, "Delay between attempts (s)", Num(cfg.HelmDelay, 3, 10, 1, v => cfg.HelmDelay = v));
        Row(g, "Point name override", Text_(cfg.HelmPointOverride, 200, v => cfg.HelmPointOverride = v));
        Row(g, "Tool name override", Text_(cfg.HelmToolOverride, 200, v => cfg.HelmToolOverride = v));
        Row(g, null, StartButton("Start gathering", s => new HelmJob(s, cfg, cfg.HelmKind)));
        return page;
    }

    /// <summary>A drop-down of saved routes that refreshes itself whenever it's opened.</summary>
    private static ComboBox RoutePicker(string current, Action<string> set)
    {
        var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        void Fill()
        {
            var keep = routes.SelectedItem as string ?? current;
            routes.Items.Clear();
            foreach (var n in RouteStore.List()) routes.Items.Add(n);
            if (!string.IsNullOrEmpty(keep) && routes.Items.Contains(keep)) routes.SelectedItem = keep;
        }
        Fill();
        routes.DropDown += (_, _) => Fill();
        routes.SelectedIndexChanged += (_, _) => { if (routes.SelectedItem is string n) set(n); };
        return routes;
    }

    private TabPage BuildFarmTab()
    {
        var page = new TabPage("Farming");
        var g = Grid(page);
        Row(g, "Monsters to hunt", Text_(cfg.FarmTargets, 360, v => cfg.FarmTargets = v));
        Note(g, "Exact names, comma separated, e.g. \"Forest Hare, Bumblebee\". Monsters claimed by someone else are left alone.");
        Row(g, "Detection distance (yalms)", Num(cfg.FarmDetect, 3, 50, 0, v => cfg.FarmDetect = v));

        var routes = RoutePicker(cfg.FarmRouteName, n => cfg.FarmRouteName = n);
        var useRoute = Check("Patrol a saved route (otherwise stay where you start)", cfg.FarmUseRoute, v => cfg.FarmUseRoute = v);
        void UpdateMode() => routes.Enabled = useRoute.Checked;
        useRoute.CheckedChanged += (_, _) => UpdateMode();
        UpdateMode();
        Row(g, null, useRoute);
        Row(g, "Route", routes);
        Row(g, null, Check("Between laps, go back to the start of the route and wait", cfg.FarmWaitAtStart, v => cfg.FarmWaitAtStart = v));
        Row(g, "Wait, from (s)", Num(cfg.FarmWaitMin, 0, 7200, 0, v => cfg.FarmWaitMin = v));
        Row(g, "Wait, to (s)", Num(cfg.FarmWaitMax, 0, 7200, 0, v => cfg.FarmWaitMax = v));
        Row(g, "Or until one of these appears", Text_(cfg.FarmWaitForMobs, 360, v => cfg.FarmWaitForMobs = v));
        Note(g, "Optional, comma separated (e.g. a notorious monster). When one appears within 50 yalms, the wait ends and the bot goes after it. These are hunted any time they show up, not only while waiting.");

        Row(g, null, Check("Fight back against anything that attacks me", cfg.FarmFightBack, v => cfg.FarmFightBack = v));
        Row(g, "Melee range (yalms)", Num(cfg.FarmMeleeRange, 1, 6, 1, v => cfg.FarmMeleeRange = v));
        Row(g, "Weapon skill (blank = none)", Text_(cfg.FarmWeaponskill, 200, v => cfg.FarmWeaponskill = v));
        Row(g, "Use weapon skill at TP", Num(cfg.FarmWsTp, 1000, 3000, 0, v => cfg.FarmWsTp = (int)v));
        Row(g, "Rest (/heal) when HP below % (0 = never)", Num(cfg.FarmRestBelow, 0, 99, 0, v => cfg.FarmRestBelow = (int)v));
        Row(g, "Rest until HP %", Num(cfg.FarmRestUntil, 10, 100, 0, v => cfg.FarmRestUntil = (int)v));
        Row(g, "Stop after kills (0 = never)", Num(cfg.FarmMaxKills, 0, 100000, 0, v => cfg.FarmMaxKills = (int)v));

        Row(g, null, new Label { Text = "Job abilities to use in fights", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) });
        var abilityRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var abilityButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var btnAbRefresh = new Button { Text = "Refresh list", Width = 100 };
        var btnAbNone = new Button { Text = "Untick all", Width = 100 };
        abilityButtons.Controls.AddRange(new Control[] { btnAbRefresh, btnAbNone });
        abilityRow.Controls.AddRange(new Control[] { lstAbilities, abilityButtons });
        Row(g, null, abilityRow);
        Row(g, null, lblAbilities);
        lstAbilities.ItemCheck += (_, e) =>
        {
            if (fillingAbilities) return;
            var name = lstAbilities.Items[e.Index].ToString();
            // Build a new list and swap it in: the bot reads this list on another thread mid-fight.
            var list = cfg.FarmAbilities.Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (e.NewValue == CheckState.Checked) list.Add(name);
            cfg.FarmAbilities = list;
        };
        btnAbRefresh.Click += (_, _) => { Selected()?.RequestAbilities(); shownAbilitiesKey = null; };
        btnAbNone.Click += (_, _) =>
        {
            var shown = lstAbilities.Items.Cast<object>().Select(i => i.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            cfg.FarmAbilities = cfg.FarmAbilities.Where(n => !shown.Contains(n)).ToList();
            shownAbilitiesKey = null;
        };

        Row(g, null, new Label { Text = "Dancer (main or support job)", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) });
        var samba = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        samba.Items.AddRange(new object[] { "Drain Samba", "Aspir Samba", "Haste Samba" });
        samba.SelectedItem = samba.Items.Contains(cfg.FarmSamba) ? cfg.FarmSamba : "Drain Samba";
        samba.SelectedIndexChanged += (_, _) => cfg.FarmSamba = (string)samba.SelectedItem;
        var sambaRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        sambaRow.Controls.Add(Check("Keep a samba up while fighting:", cfg.FarmUseSamba, v => cfg.FarmUseSamba = v));
        sambaRow.Controls.Add(samba);
        Row(g, null, sambaRow);
        Note(g, "Uses the highest tier your level allows (e.g. Drain Samba III at 65) whenever the samba effect is off and you have the TP; it goes before weapon skills.");
        Row(g, null, Check("Curing Waltz when HP is low", cfg.FarmUseCuringWaltz, v => cfg.FarmUseCuringWaltz = v));
        Row(g, "Curing Waltz below HP %", Num(cfg.FarmWaltzBelow, 5, 99, 0, v => cfg.FarmWaltzBelow = (int)v));
        Row(g, null, Check("Healing Waltz to remove debuffs (poison, paralysis, slow, blind, bio...)", cfg.FarmUseHealingWaltz, v => cfg.FarmUseHealingWaltz = v));
        Row(g, "Only once a debuff has lasted (s)", Num(cfg.FarmDebuffSeconds, 0, 60, 0, v => cfg.FarmDebuffSeconds = (int)v));

        Row(g, null, new Label { Text = "Trusts", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) });
        Row(g, null, Check("Call trusts between fights (and re-call any that drop)", cfg.FarmCallTrusts, v => cfg.FarmCallTrusts = v));
        Row(g, "Trusts to call", Text_(cfg.FarmTrusts, 360, v => cfg.FarmTrusts = v));
        Note(g, "Trust spell names in order, comma separated, e.g. \"Shantotto, Kupipi, Excenmille\".");

        Row(g, null, StartButton("Start farming", s => new FarmJob(s, cfg)));
        return page;
    }

    private TabPage BuildFishingTab()
    {
        var page = new TabPage("Fishing");
        var g = Grid(page);
        Note(g, "Equip a rod and bait, face the water, then start.");
        Row(g, "Land fish after, min (s)", Num(cfg.FishCatchMin, 1, 30, 1, v => cfg.FishCatchMin = v));
        Row(g, "Land fish after, max (s)", Num(cfg.FishCatchMax, 1, 30, 1, v => cfg.FishCatchMax = v));
        Row(g, "Delay before recasting (s)", Num(cfg.FishRecast, 1, 15, 1, v => cfg.FishRecast = v));
        Row(g, "Max casts (0 = no limit)", Num(cfg.FishMaxCasts, 0, 10000, 0, v => cfg.FishMaxCasts = (int)v));
        Row(g, null, StartButton("Start fishing", s => new FishJob(s, cfg)));
        return page;
    }

    private TabPage BuildDigTab()
    {
        var page = new TabPage("Chocobo Dig");
        var g = Grid(page);
        Note(g, "Ride a chocobo in a dig zone with Gysahl Greens in your inventory.");
        Row(g, "Dig cooldown (s)", Num(cfg.DigCooldown, 3, 30, 1, v => cfg.DigCooldown = v));
        Row(g, "Distance between digs (yalms)", Num(cfg.DigStep, 5, 20, 1, v => cfg.DigStep = v));

        // Where to ride between digs: randomly around the start spot, or along a saved route.
        var roam = Num(cfg.DigRadius, 8, 80, 0, v => cfg.DigRadius = v);
        var routes = RoutePicker(cfg.DigRouteName, n => cfg.DigRouteName = n);
        var useRoute = Check("Ride a saved route between digs (instead of roaming randomly)", cfg.DigUseRoute, v => cfg.DigUseRoute = v);
        void UpdateMode() { routes.Enabled = useRoute.Checked; roam.Enabled = !useRoute.Checked; }
        useRoute.CheckedChanged += (_, _) => UpdateMode();
        UpdateMode();

        Row(g, null, useRoute);
        Row(g, "Route", routes);
        Note(g, "Record routes on the Routes tab (riding your chocobo works too). Zone lines in the route are crossed; loop / back-and-forth comes from the Routes tab.");
        Row(g, "Roam radius from start (yalms)", roam);
        Row(g, "Max digs (0 = no limit)", Num(cfg.DigMax, 0, 1000, 0, v => cfg.DigMax = (int)v));
        Row(g, null, StartButton("Start digging", s => new DigJob(s, cfg)));
        return page;
    }

    private TabPage BuildCraftTab()
    {
        var page = new TabPage("Crafting");
        var g = Grid(page);
        Row(g, "Crystal", Text_(cfg.CraftCrystal, 200, v => cfg.CraftCrystal = v));
        Row(g, "Ingredients", Text_(cfg.CraftIngredients, 360, v => cfg.CraftIngredients = v));
        Note(g, "Comma separated, e.g. \"Bronze Ingot, Copper Ingot x2\". Names must match the in-game item names.");
        Row(g, "Synths (0 = until out)", Num(cfg.CraftCount, 0, 10000, 0, v => cfg.CraftCount = (int)v));
        Row(g, null, StartButton("Start crafting", s => new CraftJob(s, cfg)));
        return page;
    }

    private TabPage BuildRoutesTab()
    {
        var page = new TabPage("Routes");
        var g = Grid(page);

        txtRouteName.Text = cfg.RouteName;
        txtRouteName.TextChanged += (_, _) => cfg.RouteName = txtRouteName.Text;
        Row(g, "Route name", txtRouteName);

        var recButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        recButtons.Controls.AddRange(new Control[] { btnRecord, btnMark, btnSaveRec, btnCancelRec });
        Row(g, null, recButtons);
        Row(g, null, lblRecording);

        btnRecord.Click += (_, _) =>
        {
            var s = RequireSession();
            if (s == null) return;
            var err = s.StartRecording(txtRouteName.Text);
            if (err != null) MessageBox.Show(this, err, "GatherBot");
        };
        btnMark.Click += (_, _) => Selected()?.MarkWaypoint();
        btnSaveRec.Click += (_, _) =>
        {
            var s = Selected();
            if (s == null) return;
            var err = s.StopRecording(out var saved);
            if (err != null) MessageBox.Show(this, err, "GatherBot");
            else { txtRouteName.Text = saved.Name; RefreshRoutes(); }
        };
        btnCancelRec.Click += (_, _) => Selected()?.CancelRecording();

        var routeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var btnDelete = new Button { Text = "Delete", Width = 70 };
        var btnRefresh = new Button { Text = "Refresh", Width = 70 };
        routeRow.Controls.AddRange(new Control[] { lstRoutes, btnDelete, btnRefresh });
        Row(g, "Saved routes", routeRow);
        lstRoutes.SelectedIndexChanged += (_, _) => { if (lstRoutes.SelectedItem is string n) txtRouteName.Text = n; };
        btnRefresh.Click += (_, _) => RefreshRoutes();
        btnDelete.Click += (_, _) =>
        {
            if (lstRoutes.SelectedItem is not string n) return;
            if (MessageBox.Show(this, $"Delete route \"{n}\"?", "GatherBot", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                RouteStore.Delete(n);
                RefreshRoutes();
            }
        };

        var types = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        types.Controls.Add(Check("Mining", cfg.RouteMining, v => cfg.RouteMining = v));
        types.Controls.Add(Check("Logging", cfg.RouteLogging, v => cfg.RouteLogging = v));
        types.Controls.Add(Check("Excavation", cfg.RouteExcavation, v => cfg.RouteExcavation = v));
        types.Controls.Add(Check("Harvesting", cfg.RouteHarvesting, v => cfg.RouteHarvesting = v));
        Row(g, "Gather on the way", types);
        Row(g, "Leave route for points within (yalms)", Num(cfg.RouteDetect, 5, 40, 0, v => cfg.RouteDetect = v));
        Row(g, "Attempts per point (0 = until it moves)", Num(cfg.RouteAttempts, 0, 100, 0, v => cfg.RouteAttempts = (int)v));
        Row(g, "Revisit a worked point after (s)", Num(cfg.RouteRevisit, 0, 3600, 0, v => cfg.RouteRevisit = (int)v));

        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        mode.Items.AddRange(new object[] { "Loop back to the start", "Turn around (back and forth)" });
        mode.SelectedIndex = cfg.RouteBackAndForth ? 1 : 0;
        mode.SelectedIndexChanged += (_, _) => cfg.RouteBackAndForth = mode.SelectedIndex == 1;
        Row(g, "At the end of the route", mode);
        Row(g, "Laps (0 = forever)", Num(cfg.RouteMaxLaps, 0, 10000, 0, v => cfg.RouteMaxLaps = (int)v));
        Row(g, "Waypoint spacing when recording (yalms)", Num(cfg.RouteSpacing, 2, 15, 1, v => cfg.RouteSpacing = v));
        Row(g, "Waypoint reach distance (yalms)", Num(cfg.RouteReach, 1, 5, 1, v => cfg.RouteReach = v));
        Row(g, null, StartButton("Run route", s => new RouteJob(s, cfg, txtRouteName.Text)));
        return page;
    }

    private TabPage BuildOptionsTab()
    {
        var page = new TabPage("Options");
        var g = Grid(page);
        Row(g, "Stop when free slots below", Num(cfg.MinFreeSlots, 0, 80, 0, v => cfg.MinFreeSlots = (int)v));
        Row(g, null, Check("Pause while engaged in combat", cfg.PauseWhenEngaged, v => cfg.PauseWhenEngaged = v));
        Row(g, "Stop after N minutes (0 = never)", Num(cfg.MaxMinutes, 0, 10000, 0, v => cfg.MaxMinutes = (int)v));
        Row(g, "Random extra delay, from (s)", Num(cfg.JitterMin, 0, 60, 1, v => cfg.JitterMin = v));
        Row(g, "Random extra delay, to (s)", Num(cfg.Jitter, 0, 60, 1, v => cfg.Jitter = v));
        Note(g, "Added to every wait between actions (gathering attempts, digs, casts, synths, after kills), picked fresh each time.");
        Row(g, null, Check("Take breaks now and then (only at a safe moment)", cfg.BreaksEnabled, v => cfg.BreaksEnabled = v));
        Row(g, "Break every, from (minutes)", Num(cfg.BreakEveryMin, 0.5, 600, 1, v => cfg.BreakEveryMin = v));
        Row(g, "Break every, to (minutes)", Num(cfg.BreakEveryMax, 0.5, 600, 1, v => cfg.BreakEveryMax = v));
        Row(g, "Break length, from (s)", Num(cfg.BreakLengthMin, 5, 3600, 0, v => cfg.BreakLengthMin = v));
        Row(g, "Break length, to (s)", Num(cfg.BreakLengthMax, 5, 3600, 0, v => cfg.BreakLengthMax = v));
        Row(g, "Port (restart app; /gbb port <n> in game)", Num(cfg.Port, 1024, 65535, 0, v => cfg.Port = (int)v));
        var save = new Button { Text = "Save settings", Width = 130, Margin = new Padding(3, 10, 3, 3) };
        save.Click += (_, _) => SaveSettings();
        Row(g, null, save);

        Row(g, null, new Label { Text = "Updates", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold), Margin = new Padding(3, 14, 3, 3) });
        Row(g, null, Check("Check for app updates automatically", cfg.CheckForUpdates, v => cfg.CheckForUpdates = v));
        Row(g, null, Check("Update the gbbridge addon in each game automatically", cfg.UpdateBridges, v => cfg.UpdateBridges = v));
        var repo = Text_(cfg.UpdateRepo, 220, v => cfg.UpdateRepo = v.Trim());
        Row(g, "Update from GitHub repo (owner/name)", repo);
        Note(g, $"Leave blank to use the repo this build came from{(Updater.BuiltFromRepo() != "" ? $" ({Updater.BuiltFromRepo()})" : "")}.");
        var check = new Button { Text = "Check for updates now", Width = 170 };
        check.Click += async (_, _) => await CheckForUpdates(userAsked: true);
        Row(g, null, check);
        return page;
    }

    // ------------------------------------------------------------------------------------------------
    // Refresh
    // ------------------------------------------------------------------------------------------------

    private sealed class SessionItem
    {
        public Session S;
        public override string ToString()
        {
            var tag = S.Recorder != null ? "recording" : S.Job != null ? (S.Paused ? $"{S.Job.Name}, paused" : S.OnBreakUntil > 0 ? $"{S.Job.Name}, on break" : S.Job.Name) : "idle";
            var bv = Updater.ParseVersion(S.BridgeVersion);
            var app = Updater.AppVersion();
            var old = bv != null && app.Major + app.Minor + Math.Max(app.Build, 0) > 0 && bv < app ? "  [old bridge]" : "";
            return $"{S.Name}  ({tag}){old}";
        }
    }

    private Session Selected() => (lstSessions.SelectedItem as SessionItem)?.S;

    private Session RequireSession()
    {
        var s = Selected();
        if (s == null)
            MessageBox.Show(this, "Select a character on the left first.\n\nIf none are listed, load the bridge in game: /addon load gbbridge", "GatherBot");
        return s;
    }

    private void RefreshSessions()
    {
        var keep = Selected()?.Id;
        var list = server.Sessions;
        lstSessions.BeginUpdate();
        lstSessions.Items.Clear();
        foreach (var s in list) lstSessions.Items.Add(new SessionItem { S = s });
        for (int i = 0; i < lstSessions.Items.Count; i++)
            if (((SessionItem)lstSessions.Items[i]).S.Id == keep) lstSessions.SelectedIndex = i;
        if (lstSessions.SelectedIndex < 0 && lstSessions.Items.Count > 0) lstSessions.SelectedIndex = 0;
        lstSessions.EndUpdate();
    }

    private void RefreshRoutes()
    {
        var sel = lstRoutes.SelectedItem as string;
        lstRoutes.Items.Clear();
        foreach (var n in RouteStore.List()) lstRoutes.Items.Add(n);
        if (sel != null && lstRoutes.Items.Contains(sel)) lstRoutes.SelectedItem = sel;
    }

    private void RefreshAll()
    {
        lstSessions.Invalidate();   // owner-drawn: repaints names and status tags

        var s = Selected();
        if (s == null)
        {
            lblRunning.Text = "No character selected";
            lblStatus.Text = lblStats.Text = "";
            btnStop.Enabled = false;
            SetRecordingUi(null);
            UpdateAbilityList(null);
            ShowLog(null);
            return;
        }

        var job = s.Job;
        if (job != null)
        {
            var mins = (s.Now - s.StartedAt) / 60;
            lblRunning.ForeColor = Color.ForestGreen;
            var brk = s.OnBreakUntil > 0 ? $"  [ON BREAK {Math.Max(0, s.OnBreakUntil - s.Now):0}s]" : "";
            lblRunning.Text = $"{s.Name}: running {job.Describe()}  ({mins:0.0} min){(s.Paused ? "  [PAUSED]" : "")}{brk}";
            lblStatus.Text = job.StatusText;
            lblStats.Text = job.StatsText();
        }
        else
        {
            lblRunning.ForeColor = Color.DarkGoldenrod;
            lblRunning.Text = s.IsStarting ? $"{s.Name}: starting..." : $"{s.Name}: idle";
            lblStatus.Text = "";
            lblStats.Text = s.LastJob != null ? "Last run: " + s.LastJob.StatsText() : "";
        }
        btnStop.Enabled = job != null;
        SetRecordingUi(s);
        UpdateAbilityList(s);
        ShowLog(s);
    }

    /// <summary>Fills the Farming tab's ability checklist from the selected character's current jobs.</summary>
    private void UpdateAbilityList(Session s)
    {
        var key = s == null ? "none" : $"{s.Id}:{s.AbilitiesVersion}";
        if (key == shownAbilitiesKey) return;
        shownAbilitiesKey = key;

        fillingAbilities = true;
        lstAbilities.BeginUpdate();
        lstAbilities.Items.Clear();
        // Sambas and waltzes have their own smarter options in the Dancer section below.
        var list = s?.Abilities.Where(a => !a.Name.Contains("Samba") && !a.Name.Contains("Waltz")).ToList() ?? new List<AbilityInfo>();
        foreach (var a in list)
        {
            bool on = cfg.FarmAbilities.Contains(a.Name, StringComparer.OrdinalIgnoreCase);
            lstAbilities.Items.Add(a.Name, on);
        }
        lstAbilities.EndUpdate();
        fillingAbilities = false;

        if (s == null) lblAbilities.Text = "Select a character to see its job abilities.";
        else if (s.Abilities.Count == 0) lblAbilities.Text = "No abilities from the game yet (it sends them shortly after login). Click Refresh list.";
        else
        {
            lblAbilities.Text = $"{list.Count} abilities for your current jobs. Ticked ones are used in fights whenever their recast is ready " +
                                "(on yourself, or on the monster for ones like Provoke). The list follows job changes.";
        }
    }

    private void SetRecordingUi(Session s)
    {
        bool rec = s?.Recorder != null;
        btnRecord.Enabled = s != null && !rec && s.Job == null;
        btnMark.Enabled = btnSaveRec.Enabled = btnCancelRec.Enabled = rec;
        lblRecording.Text = !rec ? "" : s.Recorder.InTransition
            ? $"RECORDING \"{s.Recorder.Route.Name}\": changing maps..."
            : $"RECORDING \"{s.Recorder.Route.Name}\": {s.Recorder.Route.Points.Count} waypoints, {s.Recorder.Route.TransitionCount} zone line(s). Walk your path; zone lines and map changes are recorded too.";
    }

    private void ShowLog(Session s)
    {
        var lines = s?.LogLines() ?? Array.Empty<string>();
        var last = lines.Length > 0 ? lines[^1] : null;
        int id = s?.Id ?? -1;
        if (id == shownLogSession && lines.Length == shownLogCount && last == shownLogLast) return;
        shownLogSession = id; shownLogCount = lines.Length; shownLogLast = last;
        txtLog.Lines = lines;
        txtLog.SelectionStart = txtLog.TextLength;
        txtLog.ScrollToCaret();
    }

    // ------------------------------------------------------------------------------------------------
    // Updates
    // ------------------------------------------------------------------------------------------------

    private static string VersionText(Version v) => v.Major + v.Minor + Math.Max(v.Build, 0) == 0 ? "(local build)" : "v" + v.ToString(3);

    private string UpdateRepo() => !string.IsNullOrWhiteSpace(cfg.UpdateRepo) ? cfg.UpdateRepo.Trim() : Updater.BuiltFromRepo();

    private void SetVersionLabel(string extra = null)
    {
        lblVersion.Text = $"GatherBot {VersionText(appVersion)}" + (extra != null ? "  -  " + extra : "");
    }

    private async Task CheckForUpdates(bool userAsked)
    {
        if (checking || (!userAsked && !cfg.CheckForUpdates)) return;
        var repo = UpdateRepo();
        if (string.IsNullOrWhiteSpace(repo))
        {
            if (userAsked) MessageBox.Show(this, "Set the GitHub repo to update from on the Options tab (owner/name).", "GatherBot");
            return;
        }
        checking = true;
        try
        {
            var u = await new Updater(repo, appVersion).CheckAsync();
            pendingUpdate = u;
            btnInstall.Visible = u != null;
            if (u != null)
            {
                btnInstall.Text = $"Install {VersionText(u.Version)}";
                SetVersionLabel($"Update available: {VersionText(u.Version)}");
                if (userAsked) await InstallUpdate();
            }
            else
            {
                SetVersionLabel("up to date");
                if (userAsked) MessageBox.Show(this, $"You have the latest version ({VersionText(appVersion)}).", "GatherBot");
            }
        }
        catch (Exception e)
        {
            SetVersionLabel("couldn't check for updates");
            if (userAsked) MessageBox.Show(this, "Couldn't check for updates:\n" + e.Message, "GatherBot");
        }
        finally { checking = false; }
    }

    private async Task InstallUpdate()
    {
        var u = pendingUpdate;
        if (u == null) return;
        var running = server.Sessions.Count(s => s.Job != null);
        var notes = string.IsNullOrWhiteSpace(u.Notes) ? "" : "\n\nWhat's new:\n" + (u.Notes.Length > 1200 ? u.Notes[..1200] + "..." : u.Notes);
        var warn = running > 0 ? $"\n\n{running} character(s) are running a job; they'll stop while GatherBot restarts." : "";
        if (MessageBox.Show(this, $"Install GatherBot {VersionText(u.Version)} and restart?{warn}{notes}", "GatherBot update",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        btnInstall.Enabled = false;
        SetVersionLabel($"Downloading {VersionText(u.Version)}...");
        try
        {
            var dir = await new Updater(UpdateRepo(), appVersion).DownloadAsync(u);
            foreach (var s in server.Sessions) s.StopJob("(updating GatherBot)");
            SaveSettings();
            Updater.InstallApp(dir, AppContext.BaseDirectory);
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GatherBot.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
            Close();
        }
        catch (Exception e)
        {
            btnInstall.Enabled = true;
            SetVersionLabel("update failed");
            MessageBox.Show(this, "The update failed:\n" + e.Message + "\n\nYou can download it by hand from:\n" + u.PageUrl, "GatherBot");
        }
    }

    private void SaveSettings()
    {
        try { cfg.Save(); } catch { /* read-only folder; ignore */ }
    }
}
