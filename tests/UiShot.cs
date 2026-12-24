// Renders the launcher window off-screen into a PNG (UI check without screen capture).
// UiShot.exe <catalog> <gameFolder> <out.png> [notice|settings|nexus|link|connect|switch|choose|saves|restore|local|localask|crash]
// Needs SDML_DATA (a temp folder), so it can never touch real launcher data. Nexus answers are made up.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SDModLauncher
{
    static class UiShot
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        static void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(20); }
        }

        static string FakeNexus(string path)
        {
            if (path == "/users/validate") return "{\"name\":\"Player\",\"is_premium\":false}";
            if (path.Contains("/updated")) return "[]";
            if (path.EndsWith("/files"))
                return "{\"files\":[" + FileJson(100, 1, "Option 1 - Foundations", "1.3", "Adds new foundations and walls to the construction bench.") + "," +
                       FileJson(101, 1, "Option 2 - All generators", "1.2", "All houses also work as generators.<br /> <br /> <br />Only install one version. Buildings from option 1 are lost when you switch.") + "," +
                       FileJson(102, 3, "Extra storage slots", "1.0", "Optional, works with both options.") + "],\"file_updates\":[]}";
            int id = int.Parse(path.Split('/')[4]);
            return "{\"mod_id\":" + id + ",\"name\":\"Example\",\"author\":\"Someone\",\"version\":\"1.4\",\"status\":\"published\",\"available\":true," +
                   "\"picture_url\":\"" + Environment.GetEnvironmentVariable("SHOT_PICTURE") + "\",\"summary\":\"Example description from the mod page. It can be longer than one line, so the text wraps and the area scrolls with the mouse wheel.<br><br>" +
                   "Second paragraph with more details about what this mod changes, which settings it has and what to keep in mind when playing with friends.<br><br>" +
                   "Third paragraph to show the scroll bar on the right side.\"}";
        }

        static string FileJson(int id, int category, string name, string version, string text)
        {
            return "{\"file_id\":" + id + ",\"category_id\":" + category + ",\"name\":\"" + name + "\",\"file_name\":\"a.rar\",\"version\":\"" + version +
                   "\",\"description\":\"" + text + "\",\"changelog_html\":\"Balanced the new items<br>Fixed a missing icon\"}";
        }

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] a)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SDML_DATA"))) return 2;
            SetProcessDPIAware();   // like the launcher itself, otherwise the WebP decoder changes the scaling later on
            string mode = a.Length > 3 ? a[3] : "";
            NxmHandler.KeyPath = @"Software\SDModLauncherUiShot\nxm";
            NexusApi.Fetch = FakeNexus;
            bool account = mode == "nexus" || mode == "link" || mode == "settings" || mode == "switch" || mode == "choose";
            if (mode == "switch")
                new InstallRecord { Id = "nexus-1", Name = "Example mod 1", ModId = 1, FileId = 100, Main = true, Version = "1.3" }.Save();
            if (mode == "saves" || mode == "restore")
            {
                Directory.CreateDirectory(SaveBackup.SaveDir);
                string[] labels = { "SurrounSync", "SurrounSync + Example mod 1", "Example mod 1 + Example mod 4", "No mods", "SurrounSync", "SurrounSync + Example mod 2" };
                for (int n = 0; n < labels.Length; n++)
                {
                    System.IO.File.WriteAllText(Path.Combine(SaveBackup.SaveDir, "Level.sav"), new string((char)('a' + n), 9000));
                    SaveBackup.Create(labels[n], n == 2);
                }
            }
            new Settings { NoticeSeen = mode == "notice" ? 0 : 1, NexusName = account ? "Player" : null }.Save();
            if (account) KeyStore.Save("made-up-key-for-screenshots"); else KeyStore.Clear();

            var f = new LauncherForm(a[0], a[1]);
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-6000, -6000);
            f.ShowInTaskbar = false;
            f.Show();
            Pump(4000);
            Type t = typeof(LauncherForm);
            if (mode == "settings" || mode == "setup") t.GetField("showSettings", Private).SetValue(f, true);
            if (mode == "saves" || mode == "restore") t.GetMethod("ShowSaves", Private).Invoke(f, null);
            if (mode == "restore") t.GetMethod("AskRestore", Private).Invoke(f, new object[] { SaveBackup.List()[1] });
            if (mode == "local") t.GetField("sel", Private).SetValue(f, ((List<ModView>)t.GetField("mods", Private).GetValue(f)).FindIndex(m => m.Local != null));
            if (mode == "localask") t.GetMethod("AskLocal", Private).Invoke(f, new object[] { new List<string> { "ExampleMod" }, null });
            if (mode == "crash") t.GetMethod("AskPaks", Private).Invoke(f, new object[] { new List<string> { @"C:\x\MoreBuildables4Foundations+ExtraSlots_P.pak" }, null });
            if (mode == "nexus" || mode == "link" || mode == "connect" || mode == "switch" || mode == "choose")
            {
                var mods = (List<ModView>)t.GetField("mods", Private).GetValue(f);
                int i = mods.FindIndex(m => m.Addon);
                t.GetField("sel", Private).SetValue(f, i);
                if (mode == "link" || mode == "switch")
                {
                    mods[i].Nexus.Select(mods[i].Nexus.Offers[1]);
                    t.GetMethod("ApplyNexus", Private).Invoke(f, new object[] { mods[i] });
                }
                if (mode == "choose")
                {
                    var d = new Dialog { Title = "CHOOSE FILES", Text = "This download contains several files. If they are different versions of the same thing, choose only one.",
                                         Yes = "INSTALL", No = "CANCEL", Choices = new List<string> { "Easy_Difficulty_P", "Hard_Difficulty_P", "Insane_Difficulty_P", "Nightmare_Difficulty_P" } };
                    d.Chosen.Add("Hard_Difficulty_P");
                    t.GetField("dialog", Private).SetValue(f, d);
                }
            }
            Pump(300);
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(a[2], System.Drawing.Imaging.ImageFormat.Png);
            }
            f.Close();
            return 0;
        }
    }
}
