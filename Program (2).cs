using GatherBot.Core;

Console.WriteLine($"Built version: {Updater.AppVersion()}  repo metadata: '{Updater.BuiltFromRepo()}'");
if (args.Length > 0 && args[0] == "version") return;

string api = args[0];
var appDir = Path.Combine(Path.GetTempPath(), "gb-appdir");
if (Directory.Exists(appDir)) Directory.Delete(appDir, true);
Directory.CreateDirectory(appDir);
File.WriteAllText(Path.Combine(appDir, "GatherBot.exe"), "OLD EXE");
File.WriteAllText(Path.Combine(appDir, "settings.json"), "{\"keep\":true}");
Directory.CreateDirectory(Path.Combine(appDir, "routes"));
File.WriteAllText(Path.Combine(appDir, "routes", "mine.json"), "{}");

foreach (var cur in new[] { "1.1.0", "1.2.0", "1.3.0" })
{
    var u = await new Updater("me/gatherbot", Updater.ParseVersion(cur)) { ApiBase = api }.CheckAsync();
    Console.WriteLine($"current {cur}: " + (u == null ? "no update" : $"update {u.Version} zip={u.ZipUrl} notes='{u.Notes.Trim()}'"));
}
var up = new Updater("me/gatherbot", new Version(1, 1, 0)) { ApiBase = api };
var info = await up.CheckAsync();
var dir = await up.DownloadAsync(info);
Updater.InstallApp(dir, appDir);
Console.WriteLine("exe now: " + File.ReadAllText(Path.Combine(appDir, "GatherBot.exe")));
Console.WriteLine("settings kept: " + File.ReadAllText(Path.Combine(appDir, "settings.json")));
Console.WriteLine("route kept: " + File.Exists(Path.Combine(appDir, "routes", "mine.json")));
File.WriteAllText(Path.Combine(appDir, "x.old"), "");
Updater.CleanupOldFiles(appDir);
Console.WriteLine("files: " + string.Join(", ", Directory.GetFiles(appDir).Select(Path.GetFileName).OrderBy(x => x)));
try { await new Updater("me/norepo", new Version(1, 0, 0)) { ApiBase = api }.CheckAsync().ContinueWith(t => Console.WriteLine("no releases (404): " + (t.Result == null ? "no update, no error" : "??"))); }
catch (Exception e) { Console.WriteLine("404 case threw: " + e.Message); }
Console.WriteLine("embedded bridge: " + (BridgeUpdater.EmbeddedSource()?.Split('\n').First(l => l.StartsWith("addon.version")) ?? "MISSING"));
