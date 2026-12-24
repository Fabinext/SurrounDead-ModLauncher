// SurrounDead Mod Launcher - entry point.
// Started with an nxm:// link (Nexus "Mod Manager Download"), it hands the link to the running launcher.
// Test-only arguments: --catalog <url or local file>  --game <folder with SurrounDead.exe>
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SDModLauncher
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            string catalog = Catalog.DefaultUrl, game = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--catalog") catalog = args[i + 1];
                else if (args[i] == "--game") game = args[i + 1];
            }
            string link = args.FirstOrDefault(a => a.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase));
            if (link != null)
            {
                // other games: straight to the mod manager that handled these links before
                if (!NxmLink.IsOurGame(link)) { NxmHandler.Forward(Settings.Load(), link, Application.ExecutablePath); return 0; }
                try { NxmInbox.Drop(link); } catch (Exception) { }
            }
            bool first;
            using (var mutex = new Mutex(true, "SDModLauncher.SingleInstance", out first))
            {
                if (!first) return 0;
                try { SetProcessDPIAware(); } catch (Exception) { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new LauncherForm(catalog, game));
            }
            return 0;
        }
    }
}
