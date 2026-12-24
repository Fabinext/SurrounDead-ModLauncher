// Self tests for the engine check, mods installed by hand and save backups. Temp folders only, never the real saves.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SDModLauncher
{
    static partial class SelfTest
    {
        static byte[] Asset(int format)
        {
            return Join(new byte[] { 0xC1, 0x83, 0x2A, 0x9E }, BitConverter.GetBytes(format), new byte[200]);
        }

        static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var z = new DeflateStream(ms, CompressionMode.Compress, true)) z.Write(data, 0, data.Length);
                return ms.ToArray();
            }
        }

        static string FormatsOf(byte[] b)
        {
            using (var ms = new MemoryStream(b)) return string.Join(",", PakCheck.Formats(ms).OrderBy(x => x));
        }

        static void RunSafety(string tmp)
        {
            string root = Path.Combine(tmp, @"safe\steamapps\common\SurrounDead");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "SurrounDead.exe"), "");
            Engine(tmp, root);
            ByHand(root);
            Saves(tmp, root);
        }

        static void Engine(string tmp, string root)
        {
            var noise = new byte[5000000];
            new Random(5).NextBytes(noise);
            Check(FormatsOf(noise) == "" && FormatsOf(new byte[0]) == "" && FormatsOf(new byte[] { 0xC1, 0x83, 0x2A, 0x9E }) == "", "nothing readable");
            Check(FormatsOf(Join(new byte[53], Asset(-8), noise)) == "-8", "plain asset");
            Check(FormatsOf(Join(new byte[53], Zlib(Asset(-8)), noise)) == "-8", "zlib asset");
            Check(FormatsOf(Join(noise.Take((4 << 20) + 4090).ToArray(), Asset(-9), noise.Take(9000).ToArray())) == "-9", "asset on the border of two blocks");
            Check(FormatsOf(Join(Asset(-8), Zlib(Asset(-9)))) == "-9,-8", "mixed pak");
            Check(FormatsOf(Asset(7)) == "", "other data after the tag");

            string paks = Path.Combine(root, @"SurrounDead\Content\Paks"), mods = Path.Combine(paks, "mods");
            Directory.CreateDirectory(mods);
            string old = Path.Combine(mods, "Old_P.pak");
            File.WriteAllBytes(old, Zlib(Asset(-8)));
            Check(PakCheck.Game(root) == 0 && PakCheck.Bad(root).Count == 0 && !PakCheck.Wrong(old, root), "unknown game version: nothing is reported");
            File.WriteAllBytes(Path.Combine(paks, "SurrounDead-Windows.pak"), Join(Asset(-9), Asset(-9)));
            File.WriteAllBytes(Path.Combine(mods, "New_P.pak"), Asset(-9));
            File.WriteAllBytes(Path.Combine(mods, "Unknown_P.pak"), new byte[500]);
            File.WriteAllBytes(Path.Combine(paks, "InRoot_P.pak"), Asset(-8));
            Check(PakCheck.Game(root) == -9 && string.Join(",", PakCheck.Bad(root).Select(Path.GetFileName).OrderBy(x => x)) == "InRoot_P.pak,Old_P.pak", "only paks for another engine are reported");
            PakCheck.Enabled = false;
            Check(PakCheck.Bad(root).Count == 0, "check can be switched off");
            PakCheck.Enabled = true;
            Check(!Catalog.FromJson("{\"check_paks\":false}").CheckPaks && Catalog.FromJson("{}").CheckPaks, "switch in the catalog");
            File.Delete(Path.Combine(paks, "InRoot_P.pak"));
            Directory.Delete(mods, true);

            // a mod for another engine is never installed
            GameInfo g = Steam.Find(root);
            Func<string, string> before = NexusApi.Fetch;
            bool md5 = NexusApi.VerifyMd5;
            try
            {
                NexusApi.VerifyMd5 = false;
                string zip = Path.Combine(tmp, "engine.zip");
                foreach (int format in new[] { -8, -9 })
                {
                    if (File.Exists(zip)) File.Delete(zip);
                    using (ZipArchive z = ZipFile.Open(zip, ZipArchiveMode.Create))
                    using (Stream s = z.CreateEntry("Mod_P.pak").Open()) { byte[] a = Zlib(Asset(format)); s.Write(a, 0, a.Length); }
                    NexusApi.Fetch = p => "[{\"URI\":\"" + zip.Replace("\\", "\\\\") + "\"}]";
                    ModEntry e = Nexus(50 - format, 1, "Engine");
                    string target = Path.Combine(paks, @"~mods\Mod_P.pak");
                    if (format == -8)
                    {
                        Throws(() => ModInstaller.Install(e, NexusManifest(1, "1", zip), g, false, null), "another game version", "mod for another engine is refused");
                        Check(!File.Exists(target) && InstallRecord.Load(e.Id) == null, "nothing installed");
                    }
                    else
                    {
                        ModInstaller.Install(e, NexusManifest(1, "1", zip), g, false, null);
                        Check(File.Exists(target), "mod for this engine is installed");
                        ModInstaller.Uninstall(e.Id, root);
                    }
                }
            }
            finally { NexusApi.Fetch = before; NexusApi.VerifyMd5 = md5; }
        }

        static string LocalState(string root) { return string.Join(",", LocalMods.Find(root).Select(m => m.Name + (m.On ? "+" : "-"))); }

        static void ByHand(string root)
        {
            string ue = Path.Combine(root, @"SurrounDead\Binaries\Win64\ue4ss\Mods"), list = Path.Combine(ue, "mods.txt");
            Check(LocalMods.Find(root).Count == 0, "no mods folder");
            foreach (string n in new[] { "Both", "ByFile", "ByList", "Off", "Keybinds", "shared", "Both2" })
            {
                Directory.CreateDirectory(Path.Combine(ue, n, "Scripts"));
                File.WriteAllText(Path.Combine(ue, n, @"Scripts\main.lua"), n);
            }
            Directory.CreateDirectory(Path.Combine(ue, "Empty"));
            File.WriteAllText(Path.Combine(ue, @"Both\enabled.txt"), "keep me");
            File.WriteAllText(Path.Combine(ue, @"ByFile\enabled.txt"), "");
            byte[] text = Encoding.GetEncoding(28591).GetBytes("; Größe ÿ\r\nBoth : 1\r\nByList :1  \r\nOff : 0\nBoth2 : 0\r\nKeybinds : 1");
            File.WriteAllBytes(list, text);
            var s = new Settings();
            Check(LocalState(root) == "Both+,Both2-,ByFile+,ByList+,Off-", "mods installed by hand: " + LocalState(root));

            foreach (string n in new[] { "Both", "ByFile", "ByList" }) LocalMods.Set(root, n, false, s);
            Check(LocalState(root) == "Both-,Both2-,ByFile-,ByList-,Off-", "all switched off");
            string now = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(list));
            Check(now == Encoding.GetEncoding(28591).GetString(text).Replace("Both : 1", "Both : 0").Replace("ByList :1", "ByList :0"), "only these switches changed in mods.txt");
            Check(File.Exists(Path.Combine(ue, @"Both\Scripts\main.lua")) && Settings.Load().LocalOff["Both"] == "both", "mod files stay, state is remembered");
            LocalMods.Set(root, "Both", false, s);
            Check(Settings.Load().LocalOff["Both"] == "both", "switching off twice changes nothing");

            s = Settings.Load();
            foreach (string n in new[] { "Both", "ByFile", "ByList" }) LocalMods.Set(root, n, true, s);
            Check(File.ReadAllBytes(list).SequenceEqual(text) && File.ReadAllText(Path.Combine(ue, @"Both\enabled.txt")) == "keep me"
                && !File.Exists(Path.Combine(ue, @"ByList\enabled.txt")) && Settings.Load().LocalOff.Count == 0, "everything is exactly as before");
            LocalMods.Set(root, "Off", true, s);
            Check(LocalState(root).Contains("Off+"), "mod that was off from the start");
            LocalMods.Set(root, "Off", false, s);
            File.Delete(list);
            LocalMods.Set(root, "Off", true, s);
            Check(LocalState(root).Contains("Off+"), "still works without mods.txt");
            LocalMods.Set(root, "Off", false, s);
            Throws(() => LocalMods.Set(root, "Keybinds", false, s), "not found", "UE4SS's own mods cannot be switched");
            Throws(() => LocalMods.Set(root, @"..\x", false, s), "not found", "no other folders");

            // mods of the launcher are not listed as installed by hand
            new InstallRecord { Id = "own", Name = "Own", Files = new List<string> { Ue + "ByFile/Scripts/main.lua" } }.Save();
            Check(!LocalState(root).Contains("ByFile"), "own mods are not listed");
            InstallRecord.Load("own").Delete();
            Check(SaveBackup.Describe(root) == "Both + ByFile" , "label: " + SaveBackup.Describe(root));
        }

        static string Tree(string dir)
        {
            if (!Directory.Exists(dir)) return "-";
            return string.Join(";", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => f.Substring(dir.Length + 1) + "=" + File.ReadAllText(f)));
        }

        static void Saves(string tmp, string root)
        {
            string dir = SaveBackup.SaveDir, slot = Path.Combine(dir, "Slot1"), steam = Path.Combine(dir, "steam_autocloud.vdf");
            foreach (string f in Directory.GetFiles(SaveBackup.Dir)) File.Delete(f);
            Check(SaveBackup.Create("x", true) == null && SaveBackup.List().Count == 0, "no saves, no backup");
            SaveBackup.Auto("x");
            Check(SaveBackup.List().Count == 0, "no automatic backup without saves");

            Directory.CreateDirectory(slot);
            File.WriteAllText(Path.Combine(slot, "Level.sav"), "level 1");
            File.WriteAllText(Path.Combine(dir, "Slot1_Quests.sav"), "quests 1");
            File.WriteAllText(steam, "steam 1");
            string first = Tree(dir);
            SaveBackup.Auto("Mod A");
            SaveBackup.Auto("Mod A");
            File.WriteAllText(steam, "steam 2");
            File.SetLastWriteTime(Path.Combine(slot, "Level.sav"), DateTime.Now.AddHours(-5));
            SaveBackup.Auto("Mod B");
            Check(SaveBackup.List().Count == 1 && SaveBackup.List()[0].Label == "Mod A" && !SaveBackup.List()[0].Manual, "only one automatic backup while nothing changed");
            SaveInfo a = SaveBackup.List()[0];
            using (ZipArchive z = ZipFile.OpenRead(a.File)) Check(z.Entries.Count == 3 && z.Entries.All(x => !x.FullName.Contains("steam")), "contents without the Steam file");

            File.WriteAllText(Path.Combine(slot, "Level.sav"), "level 2");
            File.WriteAllText(Path.Combine(slot, "New.sav"), "new");
            SaveBackup.Auto("Mod B");
            SaveInfo m = SaveBackup.Create("Mod B", true);
            Check(SaveBackup.List().Count == 3 && m.Manual && m.Label == "Mod B", "changed saves, manual backup");

            // restore: exact old state, Steam file kept, current state backed up
            string second = Tree(dir);
            SaveBackup.Restore(a, "Mod C");
            Check(Tree(dir) == first.Replace("steam 1", "steam 2"), "old saves are back: " + Tree(dir));
            Check(!Directory.Exists(dir + ".sdml_old") && !Directory.Exists(dir + ".sdml_new"), "no leftovers");
            SaveInfo safety = SaveBackup.List().First(s => s.Label == "Mod C");
            SaveBackup.Restore(safety, "Mod D");
            Check(Tree(dir) == second, "restore can be undone");

            // damaged or manipulated backups change nothing
            string state = Tree(dir), broken = Path.Combine(SaveBackup.Dir, "broken.zip");
            byte[] bytes = File.ReadAllBytes(a.File);
            int count = SaveBackup.List().Count;
            File.Copy(a.File, broken);
            using (ZipArchive z = ZipFile.Open(broken, ZipArchiveMode.Update))
            {
                z.GetEntry("Slot1/Level.sav").Delete();
                using (var w = new StreamWriter(z.CreateEntry("Slot1/Level.sav").Open())) w.Write("changed");
            }
            SaveInfo bad = SaveBackup.List().First(s => s.File == broken);
            Throws(() => SaveBackup.Restore(bad, "x"), "damaged", "changed backup is refused");
            File.WriteAllBytes(broken, bytes.Take(bytes.Length / 2).ToArray());
            Check(SaveBackup.List().Count == count, "half a backup is not listed");
            Throws(() => SaveBackup.Restore(bad, "x"), "damaged", "half a backup is refused");
            File.Delete(broken);
            string evilHash = Hash.Sha1Text("../evil.sav|" + Hash.Sha256(new MemoryStream(Encoding.UTF8.GetBytes("evil"))) + "\n");
            using (ZipArchive z = ZipFile.Open(broken, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("../evil.sav").Open())) w.Write("evil");
                using (var w = new StreamWriter(z.CreateEntry("_launcher_backup.json").Open()))
                    w.Write("{\"label\":\"x\",\"manual\":false,\"print\":\"" + evilHash + "\",\"time\":\"2026-01-01 00:00:00.0000000\"}");
            }
            Throws(() => SaveBackup.Restore(SaveBackup.List().First(s => s.File == broken), "x"), "Unsafe path", "unsafe path in a backup");
            File.Delete(broken);
            Check(Tree(dir) == state && !File.Exists(Path.Combine(tmp, "evil.sav")), "saves are untouched after refused backups");

            // a file that is in use: nothing is lost
            using (new FileStream(Path.Combine(slot, "Level.sav"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                try { SaveBackup.Restore(a, "x"); } catch (Exception) { }
                Check(File.Exists(Path.Combine(slot, "Level.sav")), "saves stay when a file is in use");
            }
            SaveBackup.Recover();
            if (Tree(dir) != state) SaveBackup.Restore(SaveBackup.List().First(s => s.Label == "x"), "y");
            Check(Tree(dir) == state, "state after a blocked restore");

            // interrupted restore
            Directory.Move(dir, dir + ".sdml_old");
            SaveBackup.Recover();
            Check(Tree(dir) == state && !Directory.Exists(dir + ".sdml_old"), "interrupted before the switch: old saves come back");
            Directory.CreateDirectory(dir + ".sdml_old");
            SaveBackup.Recover();
            Check(Tree(dir) == state && !Directory.Exists(dir + ".sdml_old"), "interrupted after the switch: cleaned up");

            // restore into an empty installation
            Directory.Delete(dir, true);
            SaveBackup.Restore(a, "none");
            Check(Tree(dir) == first.Replace(";steam_autocloud.vdf=steam 1", ""), "restore without existing saves: " + Tree(dir));

            // old automatic backups are removed, the first one and manual ones stay
            string firstAuto = SaveBackup.List().Last().File;
            for (int i = 0; i < 25; i++)
            {
                File.WriteAllText(Path.Combine(slot, "Level.sav"), "run " + i);
                SaveBackup.Auto("run " + i);
            }
            List<SaveInfo> all = SaveBackup.List();
            Check(string.Join(",", all.Where(s => s.Label.StartsWith("run ")).Select(s => s.Label.Substring(4))) == string.Join(",", Enumerable.Range(5, 20).Reverse()),
                "newest first, also within one second, and the oldest are removed: " + string.Join(",", all.Select(s => s.Label)));
            Check(all[0].Time.Kind == DateTimeKind.Utc && Math.Abs((DateTime.UtcNow - all[0].Time).TotalMinutes) < 5, "backup time");
            Check(all.Count(s => !s.Manual) == 21 && all.Any(s => s.Label == "run 24") && File.Exists(firstAuto) && File.Exists(m.File), "cleanup keeps the newest, the first and manual backups");

            // every change of the mods makes a backup first
            File.WriteAllText(Path.Combine(slot, "Level.sav"), "before a mod change");
            string zip = MakeZip(Path.Combine(tmp, "sv.zip"), new Dictionary<string, string> { { Ue + "SaveTest/Scripts/main.lua", "x" } });
            Manifest mf = Manifest.FromJson(ManifestJson("1.0", zip, Hash.Sha256File(zip), "1", "", "").Replace("\"requires_exact_build\":true", "\"requires_exact_build\":false").Replace("Mods/T/", "Mods/SaveTest/"));
            ModInstaller.Install(new ModEntry { Id = "savetest", Name = "SaveTest", Manifest = "x" }, mf, Steam.Find(root), true, null);
            Check(SaveBackup.List()[0].Label == "Both + ByFile" && SaveBackup.List()[0].Print != all[0].Print, "backup before an install, labelled with the earlier mods");
            File.WriteAllText(Path.Combine(slot, "Level.sav"), "before a removal");
            ModInstaller.Uninstall("savetest", root);
            Check(SaveBackup.List()[0].Label == "SaveTest + Both + ByFile", "backup before a removal: " + SaveBackup.List()[0].Label);
        }
    }
}
