using System.Net.Sockets;
using System.Windows.Forms;
using GatherBot.Core;

namespace GatherBot.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool justUpdated = args.Contains("--updated");

        // Remove files the previous update renamed out of the way.
        try { Updater.CleanupOldFiles(AppContext.BaseDirectory); } catch { }

        var cfg = BotSettings.Load();
        BridgeServer server = null;
        // Right after an update the old copy may still be closing and holding the port.
        var deadline = DateTime.UtcNow.AddSeconds(justUpdated ? 15 : 0);
        while (server == null)
        {
            try
            {
                server = new BridgeServer(cfg);
            }
            catch (SocketException)
            {
                if (DateTime.UtcNow < deadline) { Thread.Sleep(500); continue; }
                MessageBox.Show(
                    $"Port {cfg.Port} is already in use. Is GatherBot already running?\n\n" +
                    "If another program uses this port, change \"Port\" in settings.json and run /gbb port <n> in game.",
                    "GatherBot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        server.AppVersion = Updater.AppVersion();

        using (server)
            Application.Run(new MainForm(cfg, server, justUpdated));
    }
}
