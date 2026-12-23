using System.Reflection;

namespace GatherBot.Core;

/// <summary>
/// Keeps the gbbridge addon in each game in step with the app. The exe carries its own copy of
/// gbbridge.lua; when a bridge older than the app connects, the file in that game's addon folder
/// (reported by the bridge itself) is replaced and the game is told to reload the addon.
/// </summary>
public static class BridgeUpdater
{
    /// <summary>The bridge source embedded in this build.</summary>
    public static string EmbeddedSource()
    {
        using var s = typeof(BridgeUpdater).Assembly.GetManifestResourceStream("gbbridge.lua");
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Returns a reason it won't update, or null if it should.</summary>
    public static string ShouldUpdate(Session s, Version appVersion, BotSettings cfg)
    {
        if (!cfg.UpdateBridges) return "bridge updates are turned off";
        var bv = Updater.ParseVersion(s.BridgeVersion);
        if (bv == null) return "bridge version unknown";
        if (appVersion == null || appVersion.Major == 0 && appVersion.Minor == 0 && appVersion.Build <= 0) return "this is a local build";
        if (bv >= appVersion) return "bridge is up to date";
        if (string.IsNullOrWhiteSpace(s.BridgePath)) return "bridge didn't report its folder";
        return null;
    }

    /// <summary>Writes the embedded gbbridge.lua into the game's addon folder and reloads it.</summary>
    public static bool Update(Session s, Version appVersion)
    {
        var src = EmbeddedSource();
        if (src == null) { s.Log("This build has no bridge copy to install."); return false; }
        try
        {
            var dir = s.BridgePath;
            var target = Path.Combine(dir, "gbbridge.lua");
            // Only overwrite where a bridge already lives, so a bad path can't write files elsewhere.
            if (!File.Exists(target)) { s.Log($"Bridge file not found at {target}; not updating it."); return false; }
            File.WriteAllText(target + ".new", src);
            File.Move(target + ".new", target, overwrite: true);
            s.Log($"Updated the bridge from {s.BridgeVersion} to {appVersion.ToString(3)}; reloading it in game.");
            s.Echo($"Updating gbbridge to {appVersion.ToString(3)} and reloading...");
            s.Command("/addon reload gbbridge");
            return true;
        }
        catch (Exception e)
        {
            s.Log($"Couldn't update the bridge: {e.Message}");
            return false;
        }
    }
}
