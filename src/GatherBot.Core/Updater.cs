using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace GatherBot.Core;

public sealed class UpdateInfo
{
    public Version Version;
    public string Tag;
    public string Notes;
    public string ZipUrl;
    public string PageUrl;
}

/// <summary>
/// Updates the app and the gbbridge addon from the latest GitHub Release of the repo the app was
/// built from. A release zip holds  app/  (GatherBot.exe and friends) and  gbbridge/  (the addon, for first-time
/// installs; the exe carries its own copy and updates connected bridges itself, see BridgeUpdater).
///
/// The running exe can't be overwritten on Windows, but it can be renamed, so each locked file is
/// moved to *.old, the new one copied in, and the app restarts. Leftover *.old files are deleted on
/// the next start. settings.json and the routes folder are never touched.
/// </summary>
public sealed class Updater
{
    private static readonly HttpClient http = CreateClient();

    public string Repo { get; }
    public Version Current { get; }
    /// <summary>API root; overridable for tests.</summary>
    public string ApiBase { get; set; } = "https://api.github.com";

    public Updater(string repo, Version current)
    {
        Repo = repo;
        Current = current;
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GatherBot", "1"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    // ------------------------------------------------------------------------------------------------
    // Versions
    // ------------------------------------------------------------------------------------------------

    /// <summary>The app's own version (from the build) and the repo it was built from.</summary>
    public static Version AppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ParseVersion(info) ?? asm.GetName().Version ?? new Version(0, 0);
    }

    public static string BuiltFromRepo()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        return asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "";
    }

    /// <summary>Parses "v1.2.3", "1.2.3+abc", "1.2" into a Version; null if it can't.</summary>
    public static Version ParseVersion(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) s = s[..cut];
        return Version.TryParse(s, out var v) ? v : null;
    }

    // ------------------------------------------------------------------------------------------------
    // Check
    // ------------------------------------------------------------------------------------------------

    /// <summary>Returns the latest release if it's newer than this build, otherwise null.</summary>
    public async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Repo) || !Repo.Contains('/'))
            throw new InvalidOperationException("No update repository is set (Options tab).");

        using var resp = await http.GetAsync($"{ApiBase}/repos/{Repo}/releases/latest", ct);
        if ((int)resp.StatusCode == 404) return null;   // repo has no releases yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString();
        var ver = ParseVersion(tag);
        if (ver == null || ver <= Current) return null;

        string zip = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.StartsWith("GatherBot", StringComparison.OrdinalIgnoreCase))
                zip = a.GetProperty("browser_download_url").GetString();
        }
        if (zip == null) return null;   // release still uploading, or not one of ours

        return new UpdateInfo
        {
            Version = ver,
            Tag = tag,
            Notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            ZipUrl = zip,
            PageUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() : "",
        };
    }

    // ------------------------------------------------------------------------------------------------
    // Install
    // ------------------------------------------------------------------------------------------------

    /// <summary>Downloads and unpacks a release into a fresh temp folder. Returns that folder.</summary>
    public async Task<string> DownloadAsync(UpdateInfo u, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "GatherBot-update-" + u.Version);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, "update.zip");
        using (var resp = await http.GetAsync(u.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(zipPath);
            await resp.Content.CopyToAsync(fs, ct);
        }
        var outDir = Path.Combine(dir, "files");
        ZipFile.ExtractToDirectory(zipPath, outDir);
        if (!Directory.Exists(Path.Combine(outDir, "app")))
            throw new InvalidDataException("The update zip doesn't contain an app folder.");
        return outDir;
    }

    /// <summary>Replaces the app's files with the new ones (locked files are renamed to *.old first).</summary>
    public static void InstallApp(string unpacked, string appFolder)
    {
        CopyTree(Path.Combine(unpacked, "app"), appFolder, renameLocked: true);
    }

    private static void CopyTree(string src, string dest, bool renameLocked)
    {
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                File.Copy(file, target, overwrite: true);
            }
            catch (IOException) when (renameLocked && File.Exists(target))
            {
                File.Move(target, target + ".old", overwrite: true);
                File.Copy(file, target, overwrite: true);
            }
            catch (UnauthorizedAccessException) when (renameLocked && File.Exists(target))
            {
                File.Move(target, target + ".old", overwrite: true);
                File.Copy(file, target, overwrite: true);
            }
        }
    }

    /// <summary>Deletes *.old files left by the previous update.</summary>
    public static void CleanupOldFiles(string appFolder)
    {
        foreach (var f in Directory.GetFiles(appFolder, "*.old", SearchOption.AllDirectories))
        {
            try { File.Delete(f); } catch { /* still in use; next time */ }
        }
    }
}
