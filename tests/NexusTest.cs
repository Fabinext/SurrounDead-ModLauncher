// Self tests for the Nexus part: fake API, temp folders, own registry key. Never touches the real nxm:// handler.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Microsoft.Win32;

namespace SDModLauncher
{
    static partial class SelfTest
    {
        const string Ue = "SurrounDead/Binaries/Win64/ue4ss/Mods/";
        const string TestHive = @"Software\SDModLauncherSelfTest";

        static string Info(int mod, string status, bool available)
        {
            return "{\"mod_id\":" + mod + ",\"name\":\"Better &amp; Bags\",\"summary\":\"Line one<br />Line <b>two</b>\",\"version\":\"1.0\",\"author\":\"me\"," +
                   "\"picture_url\":\"https://x/y.jpg\",\"status\":\"" + status + "\",\"available\":" + (available ? "true" : "false") + "}";
        }

        static string FileJson(int id, int category, string name, string version, long size)
        {
            return "{\"file_id\":" + id + ",\"category_id\":" + category + ",\"name\":\"F" + id + "\",\"file_name\":\"" + name + "\",\"version\":\"" + version +
                   "\",\"size_in_bytes\":" + size + ",\"changelog_html\":\"Fixed A<br>Added B\"}";
        }

        static string FilesJson(string files, string updates)
        {
            return "{\"files\":[" + files + "],\"file_updates\":[" + updates + "]}";
        }

        static string Link(int from, int to) { return "{\"old_file_id\":" + from + ",\"new_file_id\":" + to + "}"; }

        static NexusMod Parse(string files, string updates) { return NexusMod.FromJson(Info(7, "published", true), FilesJson(files, updates)); }

        static int Id(NexusFile f) { return f == null ? 0 : f.Id; }

        static void RunNexus(string tmp)
        {
            Func<string, string> realFetch = NexusApi.Fetch;
            NxmHandler.KeyPath = TestHive + @"\nxm";
            Registry.CurrentUser.DeleteSubKeyTree(TestHive, false);
            try
            {
                CatalogAndText();
                FileChoice();
                Selection();
                LayoutRules();
                Archives(tmp);
                PictureTypes();
                Links(tmp);
                CacheRules();
                Installs(tmp);
            }
            finally
            {
                NexusApi.Fetch = realFetch;
                NexusApi.VerifyMd5 = true;
                Registry.CurrentUser.DeleteSubKeyTree(TestHive, false);
                NxmHandler.KeyPath = NxmHandler.DefaultKey;
            }
        }

        static void CatalogAndText()
        {
            Catalog c = Catalog.FromJson("{\"nexus\":{\"slug\":\"sdml\"},\"mods\":[" +
                "{\"id\":\"a\",\"manifest\":\"https://x/v.json\",\"description\":\"Catalog text\"}," +
                "{\"id\":\"nexus-7\",\"name\":\"Bags\",\"nexus\":{\"mod_id\":7,\"combine\":true,\"target\":\"paks\"}}," +
                "{\"id\":\"NEXUS-7\",\"name\":\"Same id\",\"nexus\":{\"mod_id\":8}},{\"id\":\"again\",\"nexus\":{\"mod_id\":7}}," +
                "{\"id\":\"bad\",\"nexus\":{}},{\"id\":\"none\"}]}");
            Check(c.Mods.Count == 2 && c.Mods[0].Nexus == null && c.Mods[1].Nexus.ModId == 7 && c.Mods[1].Nexus.Combine && c.Mods[1].Nexus.Target == "paks", "catalog with Nexus entries");
            Check(c.NexusSlug == "sdml" && c.NexusVerifyMd5 && c.Mods[0].Description == "Catalog text", "catalog Nexus settings and description");
            Check(!Catalog.FromJson("{\"nexus\":{\"verify_md5\":false}}").NexusVerifyMd5, "md5 check can be switched off in the catalog");
            Check(Manifest.FromJson("{\"description\":\"  Hello\\r\\n\\n\\n\\nWorld \"}").Description == "Hello\n\nWorld", "version.json description");
            Check(TextClean.Html("A <br /> <br /> <br />B C:&#92;Paks&#92;mods") == "A\n\nB C:\\Paks\\mods", "real Nexus text with many line breaks");
            Check(TextClean.Plain(new string('x', 5000)).Length < 2010, "long description is cut");
            NexusMod n = Parse("", "");
            Check(n.Name == "Better & Bags" && n.Summary == "Line one\nLine two", "Nexus html is cleaned");
            Check(!NexusMod.FromJson(Info(7, "hidden", true), null).Available && !NexusMod.FromJson(Info(7, "published", false), null).Available, "hidden mods are unavailable");
        }

        static string Z(int id, int category, string name)
        {
            return "{\"file_id\":" + id + ",\"category_id\":" + category + ",\"name\":\"" + name + "\",\"file_name\":\"a.rar\",\"version\":\"" + id + "\"}";
        }

        static string Ids(IEnumerable<NexusFile> f) { return string.Join(",", f.Select(x => x.Id.ToString())); }

        static void FileChoice()
        {
            // real data of mod 79 (two versions, linked updates)
            var links = "209>215 215>216 216>225 225>226 226>240 240>241 241>259 228>229 229>231 231>232 232>242".Split(' ')
                .Select(x => Link(int.Parse(x.Split('>')[0]), int.Parse(x.Split('>')[1])));
            NexusMod real = Parse(string.Join(",", new[] { 209, 215, 216, 225, 226, 240, 241, 228, 229, 231, 232 }.Select(i => Z(i, 4, "Old " + i))) + "," +
                Z(242, 1, "Option 2 - All Generators") + "," + Z(259, 1, "Option 1 - Foundations"), string.Join(",", links));
            Check(Ids(real.Offers) == "259,242", "both versions are offered, old files are not");
            Check(Id(real.Successor(209, true)) == 259 && Id(real.Successor(241, false)) == 259 && Id(real.Successor(228, false)) == 242, "each version follows its own updates");
            NexusMod gone = Parse(Z(241, 4, "Option 1 - Foundations") + "," + Z(242, 1, "Option 2 - All Generators"), "");
            Check(gone.Successor(241, false) == null, "never switches to the other version");
            Check(Id(Parse(Z(100, 4, "Credits 1000") + "," + Z(120, 1, "Credits 500"), "").Successor(100, false)) == 0, "a similar name is not the same version");
            Check(Id(Parse(Z(100, 4, "Credits 500") + "," + Z(120, 1, "Credits 500") + "," + Z(121, 1, "Credits 1000"), "").Successor(100, false)) == 120, "same name without a link");
            Check(Id(Parse(Z(100, 4, "Extra") + "," + Z(120, 3, "Extra") + "," + Z(121, 1, "Main"), "").Successor(100, false)) == 120, "same extra without a link");
            Check(Id(Parse(Z(100, 4, "Bags 1") + "," + Z(120, 1, "Bags 2"), "").Successor(100, true)) == 120, "mod with a single file: the new single file");
            Check(Id(Parse(Z(100, 4, "Bags 1") + "," + Z(120, 1, "Bags 2") + "," + Z(121, 1, "Bags 3"), "").Successor(100, true)) == 0, "single file became two: the player chooses");
            NexusMod split = Parse(Z(100, 4, "Easy") + "," + Z(110, 1, "Easy") + "," + Z(111, 1, "Hard"), Link(100, 110) + "," + Link(100, 111));
            Check(Id(split.Successor(100, true)) == 110 && split.Offers.Count == 2, "one file was split: same name");
            Check(Id(Parse(Z(100, 4, "All") + "," + Z(110, 1, "Easy") + "," + Z(111, 1, "Hard"), Link(100, 110) + "," + Link(100, 111)).Successor(100, true)) == 0, "one file was split: the player chooses");
            Check(Ids(Parse(Z(100, 1, "Bags") + "," + Z(110, 1, "Bags"), Link(100, 110)).Offers) == "110", "replaced main file is hidden");
            Check(Id(Parse(Z(100, 1, "a") + "," + Z(110, 7, "b"), Link(100, 110)).Successor(100, true)) == 100, "archived update is skipped");
            Check(Id(Parse(Z(100, 1, "a") + "," + Z(110, 1, "b"), Link(100, 110) + "," + Link(110, 100)).Successor(100, true)) == 110, "update loop ends");
            Check(Id(Parse(Z(100, 1, "a") + "," + FileJson(110, 1, "b.exe", "2", 1), Link(100, 110)).Successor(100, true)) == 100, "unsupported update is skipped");

            var r = new NexusRef { ModId = 7 };
            NexusMod exe = Parse(FileJson(100, 1, "a.exe", "1", 1), "");
            Check(NexusApi.ToManifest(exe, r, null).NexusProblem == "file type not supported", "unsupported file type");
            Check(NexusApi.ToManifest(new NexusMod { Id = 7 }, r, null).NexusProblem == "not available on Nexus", "removed mod");
            NexusMod ok = Parse(FileJson(100, 1, "a.7z", "1.5", 9), "");
            Manifest m = NexusApi.ToManifest(ok, r, ok.Offers[0]);
            Check(m.Version == "1.5" && m.NexusFileId == 100 && m.Size == 9 && m.Changelog.Count == 2 && m.Problem(new GameInfo { Branch = "experimental" }) == null, "Nexus manifest");
            r.Target = "somewhere";
            Check(NexusApi.ToManifest(ok, r, null).Problem(new GameInfo()) == "needs a newer launcher", "unknown target");
        }

        static InstallRecord Rec(string id, int file, bool main) { return new InstallRecord { Id = id, ModId = 7, FileId = file, Main = main }; }

        static NexusState State(NexusMod m, bool combine, params InstallRecord[] records)
        {
            return new NexusState(new ModEntry { Id = "nexus-7", Name = "Bags", Nexus = new NexusRef { ModId = 7, Combine = combine } }, m, records.ToList());
        }

        static void Selection()
        {
            NexusMod m = Parse(Z(90, 4, "A") + "," + Z(100, 1, "A") + "," + Z(101, 1, "B") + "," + Z(102, 3, "X") + "," + Z(103, 5, "Y"), Link(90, 100));
            NexusFile a = m.Offers[0], b = m.Offers[1], x = m.Offers[2];

            NexusState s = State(m, false);
            Check(s.Selected.Count == 0 && s.Action() == null, "several versions: nothing is preselected");
            s.Toggle(a); s.Toggle(b); s.Toggle(b); s.Toggle(x);
            Check(Ids(s.Missing()) == "101,102" && s.Action() == "INSTALL" && !s.IsSwitch(b), "one version plus an extra");
            Check(s.Slot(b).Id == "nexus-7" && s.Slot(x).Id == "nexus-7-102" && s.Options(b, null, null).Main && !s.Options(b, null, null).Single && !s.Options(x, null, null).Main, "slots");
            Check(State(Parse(Z(100, 1, "A") + "," + Z(102, 3, "X"), ""), false).Action() == "INSTALL", "a single main file is preselected");
            Check(State(Parse(Z(102, 3, "X"), ""), false).Action() == "INSTALL" && State(Parse(Z(102, 3, "X") + "," + Z(103, 3, "Y"), ""), false).Action() == null, "only optional files");

            s = State(m, false, Rec("nexus-7", 100, true));
            Check(s.Action() == null && !s.HasUpdate, "installed and up to date");
            s.Toggle(b);
            Check(s.Action() == "SWITCH" && s.IsSwitch(b) && s.Unwanted().Count == 0 && Ids(s.Missing()) == "101" && s.Slot(b).Id == "nexus-7", "switch replaces the old version");
            s.Toggle(a); s.Toggle(x);
            Check(s.Action() == "APPLY" && Ids(s.Missing()) == "102", "add an extra");

            s = State(m, false, Rec("nexus-7", 90, true), Rec("nexus-7-80", 102, false));
            Check(s.HasUpdate && s.Action() == "UPDATE" && Ids(s.Missing()) == "100" && !s.IsSwitch(a), "update is no switch");
            Check(s.Slot(x).Id == "nexus-7-80", "an extra keeps its id");
            s.Toggle(x);
            Check(s.Action() == "APPLY" && s.Unwanted().Count == 1 && s.Unwanted()[0].Id == "nexus-7-80", "remove an extra");

            s = State(m, false, Rec("nexus-7", 50, true));
            Check(s.Action() == null && !s.HasUpdate && s.Current(s.Records[0]) == null && s.Unwanted().Count == 0, "installed file is gone: nothing happens by itself");
            s.Toggle(a);
            Check(s.Action() == "SWITCH" && s.Slot(a).Id == "nexus-7", "choosing again asks first");

            s = State(m, true);
            s.Toggle(a); s.Toggle(b);
            Check(Ids(s.Missing()) == "100,101" && s.Slot(a).Id == "nexus-7-100" && s.Slot(b).Id == "nexus-7-101" && !s.IsSwitch(a), "files that can be combined");
            s = State(m, false, Rec("nexus-7-100", 100, false), Rec("nexus-7-101", 101, false));
            s.Toggle(a);
            Check(s.Unwanted().Count == 1 && s.Unwanted()[0].FileId == 101, "no longer combinable: the other file is removed");
            m.Available = false;
            s = State(m, false, Rec("nexus-7", 100, true));
            Check(s.Offers.Count == 0 && s.Action() == null && s.Unwanted().Count == 0, "mod taken down: nothing is removed");
        }

        static Dictionary<string, string> Map(string target, params string[] names) { return ModLayout.Map(names, target, "My Mod", null); }

        static void LayoutRules()
        {
            var m = Map(null, "Folder/Green_P.pak", "Folder/readme.txt", "Folder/setup.exe");
            Check(m.Count == 1 && m["Folder/Green_P.pak"] == ModLayout.Paks + "Green_P.pak", "pak goes to ~mods, the rest is left out");
            Check(Map("auto", "LogicMods/L.pak")["LogicMods/L.pak"] == ModLayout.Logic + "L.pak" && Map("logicmods", "L.pak")["L.pak"] == ModLayout.Logic + "L.pak"
                && Map("paks", "LogicMods/L.pak")["LogicMods/L.pak"] == ModLayout.Paks + "L.pak", "LogicMods and fixed targets");
            m = Map(null, "SurrounDead/Binaries/Win64/ue4ss/Mods/Cool/Scripts/main.lua", "SurrounDead/Binaries/Win64/ue4ss/Mods/Cool/config.txt",
                "SurrounDead/Binaries/Win64/dwmapi.dll", "SurrounDead/Binaries/Win64/ue4ss/UE4SS.dll", "SurrounDead/Binaries/Win64/ue4ss/Mods/mods.txt");
            Check(m.Count == 2 && m.Values.All(v => v.StartsWith(Ue + "Cool/")), "UE4SS mod only, never UE4SS itself");
            m = Map(null, "Scripts/main.lua", "Scripts/run.bat", "dlls/main.dll", "evil.dll", "x.pak");
            Check(m.Count == 3 && m["Scripts/main.lua"] == Ue + "My_Mod/Scripts/main.lua" && m["dlls/main.dll"] == Ue + "My_Mod/dlls/main.dll"
                && m["x.pak"] == ModLayout.Paks + "x.pak", "mod without a folder, no scripts for Windows, dll only in dlls");
            Check(Map(null, "shared/Scripts/main.lua", "Keybinds/Scripts/main.lua", "Mods/Scripts/main.lua").Count == 0, "UE4SS's own mods are never replaced");
            Check(Map(null, "Content/Movies/intro.mp4", "game.exe", "dwmapi.dll", "x.asi").Count == 0, "nothing outside the allowed folders");
            Throws(() => Map(null, "../x.pak"), "Unsafe path", "Nexus zip slip");
            Throws(() => Map(null, "a\\..\\..\\x.pak"), "Unsafe path", "Nexus zip slip with backslashes");
            Throws(() => Map(null, "C:/x.pak"), "Unsafe path", "Nexus absolute path");
            // several paks in one download (names from real mods)
            string[] levels = { "Hard_Difficulty_P.pak", "Insane_Difficulty_P.pak", "Easy_Difficulty_P.pak", "readme.txt" };
            Throws(() => Map(null, levels), "Choose", "several paks need a choice");
            Check(string.Join(",", ModLayout.Choices(levels, null, "x")) == "Easy_Difficulty_P,Hard_Difficulty_P,Insane_Difficulty_P", "list of paks to choose from");
            m = ModLayout.Map(levels, null, "x", new List<string> { "Hard_Difficulty_P" });
            Check(m.Count == 1 && m.ContainsKey("Hard_Difficulty_P.pak"), "only the chosen pak");
            Check(ModLayout.Map(levels, null, "x", new List<string> { "Hard_Difficulty_P", "Easy_Difficulty_P" }).Count == 2, "more than one pak can be chosen");
            Throws(() => ModLayout.Map(levels, null, "x", new List<string> { "Gone_P" }), "Choose", "unknown choice");
            Check(ModLayout.Choices(new[] { "a.pak", "a.ucas", "a.utoc" }, null, "x").Count == 0 && Map(null, "a.pak", "a.ucas", "a.utoc").Count == 3, "files that belong together");
            string[] dup = { "500/Credits.pak", "1000/Credits.pak" };
            Check(ModLayout.Map(dup, null, "x", new List<string> { "500/Credits" }).ContainsKey("500/Credits.pak"), "same name in different folders");
            Throws(() => ModLayout.Map(dup, null, "x", new List<string> { "500/Credits", "1000/Credits" }), "same name", "not both");
            m = Map(null, "Paint Shop Mod Pack/Logic Mods/ModUI.pak", "Paint Shop Mod Pack/mods/Paint_Shop_Mod_P.pak", "Paint Shop Mod Pack/UE4SS_v3.0.1/Mods/Keybinds/Scripts/main.lua", "Paint Shop Mod Pack/UE4SS_v3.0.1/dwmapi.dll");
            Check(m.Count == 2 && m.Values.Contains(ModLayout.Logic + "ModUI.pak") && m.Values.Contains(ModLayout.Paks + "Paint_Shop_Mod_P.pak"), "real mod with a Logic Mods folder and its own UE4SS");
            var picks = ModLayout.MatchPicks(new List<string> { "v1/Hard_P" }, new List<string> { "v2/Easy_P", "v2/Hard_P" });
            Check(picks != null && picks.Count == 1 && picks[0] == "v2/Hard_P", "choice is kept for updates");
            Check(ModLayout.MatchPicks(new List<string> { "Hard_P" }, new List<string> { "Harder_P", "Easy_P" }) == null && ModLayout.MatchPicks(null, new List<string> { "a", "b" }) == null
                && ModLayout.MatchPicks(new List<string> { "a/C" }, new List<string> { "500/C", "1000/C" }) == null && ModLayout.MatchPicks(new List<string> { "a" }, new List<string>()) == null, "unclear choice has to be made again");
            Check(Map(null, "odd|name?.txt", "x.pak").Count == 1, "odd characters do no harm");
            Check(Map(null, "./x.pak")["./x.pak"] == ModLayout.Paks + "x.pak", "harmless ./ in front of a path");
            m = Map(null, "./Scripts/main.lua", "./Cool/Scripts/main.lua");
            Check(m["./Scripts/main.lua"] == Ue + "My_Mod/Scripts/main.lua" && m["./Cool/Scripts/main.lua"] == Ue + "Cool/Scripts/main.lua", "./ in UE4SS mods");
            foreach (string name in new[] { "a..b", "...", "Cool Mod", "x%y" })
                foreach (string rel in Map(null, name + "/Scripts/main.lua").Values)
                    Check(rel.StartsWith(Ue) && rel.Split('/').Length == Ue.Split('/').Length + 2 && ModInstaller.Target(@"C:\game", rel) != null, "odd folder name stays inside: " + rel);
        }

        // ---- small archives made by hand (stored files only)

        static uint Crc(byte[] b, int from, int len)
        {
            uint c = 0xFFFFFFFF;
            for (int i = from; i < from + len; i++)
            {
                c ^= b[i];
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return ~c;
        }

        static byte[] Vint(long v)
        {
            var l = new List<byte>();
            do { byte b = (byte)(v & 0x7F); v >>= 7; l.Add(v > 0 ? (byte)(b | 0x80) : b); } while (v > 0);
            return l.ToArray();
        }

        static byte[] Join(params byte[][] parts) { return parts.SelectMany(p => p).ToArray(); }

        static byte[] Rar5Block(byte[] header)
        {
            byte[] h = Join(Vint(header.Length), header);
            return Join(BitConverter.GetBytes(Crc(h, 0, h.Length)), h);
        }

        static byte[] Rar5(string name, byte[] data)
        {
            byte[] n = System.Text.Encoding.UTF8.GetBytes(name);
            uint crc = Crc(data, 0, data.Length);
            return Join(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 7, 1, 0 }, Rar5Block(new byte[] { 1, 0, 0 }),
                Rar5Block(Join(new byte[] { 2, 2 }, Vint(data.Length), new byte[] { 4 }, Vint(data.Length), new byte[] { 0x20 }, BitConverter.GetBytes(crc), new byte[] { 0, 0 }, Vint(n.Length), n)),
                data, Rar5Block(new byte[] { 5, 0, 0 }));
        }

        static byte[] Rar4Block(byte type, int flags, byte[] rest)
        {
            byte[] h = Join(new[] { type }, BitConverter.GetBytes((ushort)flags), BitConverter.GetBytes((ushort)(7 + rest.Length)), rest);
            return Join(BitConverter.GetBytes((ushort)Crc(h, 0, h.Length)), h);
        }

        static byte[] Rar4(string name, byte[] data)
        {
            byte[] n = System.Text.Encoding.ASCII.GetBytes(name), size = BitConverter.GetBytes(data.Length);
            return Join(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 7, 0 }, Rar4Block(0x73, 0, new byte[6]),
                Rar4Block(0x74, 0x8000, Join(size, size, new byte[] { 2 }, BitConverter.GetBytes(Crc(data, 0, data.Length)), BitConverter.GetBytes(0x5A21A000),
                    new byte[] { 20, 0x30 }, BitConverter.GetBytes((ushort)n.Length), BitConverter.GetBytes(0x20), n)),
                data, Rar4Block(0x7B, 0x4000, new byte[0]));
        }

        static string Content(string zip, string name)
        {
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            using (var r = new StreamReader(z.Entries.First(x => x.FullName == name).Open())) return r.ReadToEnd();
        }

        static void Archives(string tmp)
        {
            Check(Archive.Supported("A.RAR") && Archive.Supported("a.7z") && Archive.Supported("a.zip") && !Archive.Supported("a.exe") && !Archive.Supported(null) && !Archive.Supported("a.rar/b"), "supported formats");
            byte[] data = System.Text.Encoding.ASCII.GetBytes("pak content " + new string('x', 300000));
            string text = System.Text.Encoding.ASCII.GetString(data), f = Path.Combine(tmp, "t.rar"), zip = Path.Combine(tmp, "t.zip");

            File.WriteAllBytes(f, Rar5("Ordner/Größe_P.pak", data));
            Archive.ToZip(f, zip);
            Check(Archive.TypeOf(f) == "rar" && Archive.TypeOf(zip) == "zip" && Content(zip, "Ordner/Größe_P.pak") == text, "rar (version 5)");
            File.Delete(zip);
            byte[] half = Rar5("a.pak", data).Take(1000).ToArray();
            File.WriteAllBytes(f, half);
            Throws(() => Archive.ToZip(f, zip), "", "cut-off rar");
            File.Delete(zip);
            File.WriteAllBytes(f, Rar4("a.pak", data));
            Archive.ToZip(f, zip);
            Check(Content(zip, "a.pak") == text, "rar (version 4)");
            File.Delete(zip);

            // unsafe names stay visible in the zip, so the normal check refuses them
            File.WriteAllBytes(f, Rar5("../../evil.pak", data));
            Archive.ToZip(f, zip);
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
                Throws(() => ModInstaller.CheckZip(z, Path.Combine(tmp, "game")), "Unsafe path", "unsafe path in a rar");
            File.Delete(zip);

            // real compressed 7z made by Windows itself
            string dir = Path.Combine(tmp, "seven"), seven = Path.Combine(tmp, "t.7z");
            Directory.CreateDirectory(Path.Combine(dir, "Sub"));
            File.WriteAllBytes(Path.Combine(dir, @"Sub\Mod_P.pak"), data);
            File.WriteAllText(Path.Combine(dir, "readme.txt"), "hi");
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), "--format 7zip -cf \"" + seven + "\" -C \"" + dir + "\" Sub readme.txt")
                { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi)) p.WaitForExit();
            Archive.ToZip(seven, zip);
            Check(Archive.TypeOf(seven) == "7z" && new FileInfo(seven).Length < data.Length / 2 && Content(zip, "Sub/Mod_P.pak") == text && Content(zip, "readme.txt") == "hi", "compressed 7z");
            File.Delete(zip);
            byte[] broken = File.ReadAllBytes(seven);
            for (int i = 40; i < 60; i++) broken[i] ^= 0x55;
            File.WriteAllBytes(seven, broken);
            Throws(() => Archive.ToZip(seven, zip), "unpacked", "damaged 7z");
            File.Delete(zip);

            File.WriteAllText(f, "this is no archive");
            Throws(() => Archive.ToZip(f, zip), "not supported", "other file renamed to rar");
            File.WriteAllBytes(f, new byte[0]);
            Throws(() => Archive.ToZip(f, zip), "not supported", "empty file");
        }

        static byte[] Encoded(int w, int h, System.Drawing.Imaging.ImageFormat format)
        {
            using (var bmp = new System.Drawing.Bitmap(w, h))
            using (var ms = new MemoryStream()) { bmp.Save(ms, format); return ms.ToArray(); }
        }

        static void PictureTypes()
        {
            byte[] lossless = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");
            byte[] lossy = Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
            foreach (byte[] b in new[] { lossless, lossy })
                using (var img = Pictures.Decode(b, 1000))
                {
                    // GitHub's Windows Server has no WebP decoder (a Store app). Then the launcher just shows no picture.
                    if (img == null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Console.WriteLine("SKIPPED: no WebP decoder on this Windows");
                    else Check(img != null && img.Width == 1 && img.Height == 1, "WebP picture");
                }
            using (var png = Pictures.Decode(Encoded(400, 200, System.Drawing.Imaging.ImageFormat.Png), 100)) Check(png.Width == 100 && png.Height == 50, "png is scaled down");
            using (var jpg = Pictures.Decode(Encoded(80, 40, System.Drawing.Imaging.ImageFormat.Jpeg), 100)) Check(jpg.Width == 80, "small jpg keeps its size");
            Check(!Pictures.Supported(Encoded(8, 8, System.Drawing.Imaging.ImageFormat.Gif)) && Pictures.Decode(new byte[0], 100) == null, "other types are refused");
            Check(Pictures.Decode(lossy.Take(20).ToArray(), 100) == null && Pictures.Decode(Encoded(50, 50, System.Drawing.Imaging.ImageFormat.Png).Take(30).ToArray(), 100) == null, "damaged pictures do no harm");
        }

        static void Links(string tmp)
        {
            NxmLink l = NxmLink.Parse("nxm://SurrounDead/mods/12/files/345?key=ab%2Bc-_&expires=1900000000&user_id=9");
            Check(l != null && l.Game == "surroundead" && l.ModId == 12 && l.FileId == 345 && l.Key == "ab+c-_" && l.Expires == 1900000000, "nxm link");
            string[] bad = { null, "", "https://x", "nxm://surroundead/mods/12/files/345", "nxm://surroundead/mods/12/files/345?key=a", "nxm://surroundead/mods/x/files/1?key=a&expires=1",
                             "nxm://surroundead/mods/1/files/2?key=a\"&expires=5", "nxm://surroundead/mods/1/files/2?key=a b&expires=5", "nxm://surroundead/mods/1/files/2?key=a&expires=5\n",
                             "nxm://surroundead/mods/99999999999/files/2?key=a&expires=5" };
            foreach (string b in bad) Check(NxmLink.Parse(b) == null, "bad nxm link: " + b);
            Check(NxmLink.IsOurGame("nxm://surroundead/x") && !NxmLink.IsOurGame("nxm://skyrim/mods/1/files/2"), "game of a link");

            string exe, args, url = "nxm://skyrim/mods/1/files/2?key=a&expires=5";
            Check(NxmHandler.Split("\"C:\\My Apps\\Vortex.exe\" \"-d\" \"%1\"", url, out exe, out args) && exe == "C:\\My Apps\\Vortex.exe" && args == "\"-d\" \"" + url + "\"", "quoted handler");
            Check(NxmHandler.Split("C:\\mo2\\nxm.exe", url, out exe, out args) && exe == "C:\\mo2\\nxm.exe" && args == "\"" + url + "\"", "plain handler");
            Check(!NxmHandler.Split("\"C:\\x.exe\" \"%1\"", "nxm://a\" & calc", out exe, out args) && !NxmHandler.Split(null, url, out exe, out args), "unsafe link is not forwarded");

            NxmInbox.Drop("nxm://a/b\" x");
            Check(NxmInbox.Take() == null, "inbox refuses unsafe links");
            NxmInbox.Drop(url);
            Check(NxmInbox.Take() == url && NxmInbox.Take() == null, "inbox hands over once");

            // registry: own test key only
            string key = NxmHandler.KeyPath, cmd = key + @"\shell\open\command", vortex = "\"C:\\V\\Vortex.exe\" \"-d\" \"%1\"";
            var s = new Settings();
            Check(!NxmHandler.Enabled(s) && !NxmHandler.OtherHandler(s), "no handler at first");
            NxmHandler.Enable(s, @"C:\a\L.exe");
            Check(NxmHandler.Enabled(s) && Value(cmd) == "\"C:\\a\\L.exe\" \"%1\"", "handler on");
            NxmHandler.Disable(s);
            Check(Value(cmd) == null && !NxmHandler.Enabled(s), "handler off leaves nothing behind");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(cmd)) k.SetValue("", vortex);
            Check(NxmHandler.OtherHandler(s), "other handler found");
            NxmHandler.Enable(s, @"C:\a\L.exe");
            NxmHandler.Enable(s, @"C:\a\L.exe");
            Check(s.NxmForward == vortex && Settings.Load().NxmPrevious == vortex, "previous handler saved, also after a second click");
            NxmHandler.Refresh(s, @"C:\b\L.exe");
            Check(NxmHandler.Enabled(s) && Value(cmd) == "\"C:\\b\\L.exe\" \"%1\"" && s.NxmForward == vortex, "moved exe keeps the previous handler");
            NxmHandler.Disable(s);
            Check(Value(cmd) == vortex, "previous handler restored");
            NxmHandler.Enable(s, @"C:\a\L.exe");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(cmd)) k.SetValue("", "\"C:\\Other.exe\" \"%1\"");
            NxmHandler.Refresh(s, @"C:\b\L.exe");
            NxmHandler.Disable(s);
            Check(Value(cmd) == "\"C:\\Other.exe\" \"%1\"", "a newer handler is left alone");

            KeyStore.Save("secret-key");
            Check(KeyStore.Load() == "secret-key" && !File.ReadAllText(Path.Combine(Paths.Data, "nexus.key")).Contains("secret"), "key is stored encrypted");
            KeyStore.Clear();
            Check(KeyStore.Load() == null, "key removed");
            Check(NexusLogin.ValidSlug("my-app_1") && !NexusLogin.ValidSlug("") && !NexusLogin.ValidSlug("a&b") && !NexusLogin.ValidSlug("a\n"), "login slug");
        }

        static string Value(string path)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path)) return k == null ? null : k.GetValue("") as string;
        }

        static void CacheRules()
        {
            var calls = new List<string>();
            string status = "published";
            int fail = 0;
            NexusApi.Fetch = p =>
            {
                calls.Add(p);
                if (fail == 1) throw new WebException("offline");
                if (fail > 1) throw new NexusError("x", fail);
                if (p.EndsWith("/files")) return FilesJson(FileJson(100, 1, "a.zip", "1", 1), "");
                return Info(7, status, true);
            };
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            var none = new Dictionary<int, long>();
            NexusApi.Mod(7, none, false);
            Check(calls.Count == 2, "first load asks Nexus");
            NexusApi.Mod(7, none, false);
            NexusApi.Mod(7, new Dictionary<int, long> { { 7, now - 5000 } }, false);
            NexusApi.Mod(7, null, true);
            Check(calls.Count == 2, "unchanged mod comes from the cache");
            NexusApi.Mod(7, new Dictionary<int, long> { { 7, now } }, false);
            Check(calls.Count == 4, "changed mod is loaded again");
            fail = 1;
            Check(NexusApi.Mod(7, null, false).Available, "offline: cached answer");
            Throws(() => NexusApi.Mod(8, null, false), "offline", "offline without a cache");
            Throws(() => NexusApi.Mod(8, null, true), "offline", "cache only without a cache");
            fail = 429;
            Check(NexusApi.Mod(7, null, false).Available, "request limit: cached answer");
            fail = 403;
            Check(!NexusApi.Mod(7, null, false).Available, "hidden mod is not offered from the cache");
            fail = 401;
            Throws(() => NexusApi.Mod(7, null, false), "x", "expired login is reported");
            fail = 0; status = "hidden";
            Check(!NexusApi.Mod(7, null, false).Available, "hidden status");
            NexusApi.ClearCache();
            NexusApi.Fetch = p => "[{\"mod_id\":5,\"domain_name\":\"skyrim\"},{\"mod_id\":6,\"domain_name\":\"surroundead\"}]";
            List<int> t = NexusApi.Tracked();
            Check(t.Count == 1 && t[0] == 6, "tracked mods of this game only");
            NexusApi.Fetch = p => "{\"name\":\"Me\",\"is_premium\":true,\"email\":\"x\"}";
            Check(NexusApi.Account().Name == "Me" && NexusApi.Account().Premium, "account");
            NexusApi.Fetch = p => null;
            Throws(() => NexusApi.Account(), "login failed", "bad key");
        }

        static ModEntry Nexus(int mod, int file, string name)
        {
            return new ModEntry { Id = "nexus-" + mod + "-" + file, Name = name, Nexus = new NexusRef { ModId = mod } };
        }

        static Manifest NexusManifest(int file, string version, string zip)
        {
            return new Manifest { IsNexus = true, Branch = "", NexusFileId = file, Version = version, Size = new FileInfo(zip).Length };
        }

        static void Installs(string tmp)
        {
            string root = Path.Combine(tmp, @"nx\steamapps\common\SurrounDead");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "SurrounDead.exe"), "");
            GameInfo g = Steam.Find(root);
            string paks = Path.Combine(root, @"SurrounDead\Content\Paks\~mods"), ue = Path.Combine(root, @"SurrounDead\Binaries\Win64\ue4ss");
            string zip = null, lastPath = null;
            Directory.CreateDirectory(ue);
            File.WriteAllText(Path.Combine(ue, "UE4SS.dll"), "by hand");   // first part: UE4SS is there
            int md5Mod = 7, md5File = 100;
            NexusApi.Fetch = p =>
            {
                if (p.Contains("/md5_search/"))
                {
                    Check(p.EndsWith("/" + Hash.Md5File(zip)), "md5 of the download");
                    return md5Mod == 0 ? null : "[{\"mod\":{\"mod_id\":" + md5Mod + "},\"file_details\":{\"file_id\":" + md5File + "}}]";
                }
                lastPath = p;
                return "[{\"URI\":\"" + zip.Replace("\\", "\\\\") + "\"}]";
            };

            // pak mod: install, verification, update, removal
            ModEntry e = Nexus(7, 100, "Bags");
            zip = MakeZip(Path.Combine(tmp, "n1.zip"), new Dictionary<string, string> { { "Bags_P.pak", "v1" }, { "LogicMods/old.pak", "x" }, { "readme.txt", "r" } });
            md5File = 999;
            Throws(() => ModInstaller.Install(e, NexusManifest(100, "1", zip), g, false, null), "could not confirm", "wrong file is refused");
            md5Mod = 0;
            Throws(() => ModInstaller.Install(e, NexusManifest(100, "1", zip), g, false, null), "could not confirm", "unknown file is refused");
            Manifest wrongSize = NexusManifest(100, "1", zip);
            wrongSize.Size++;
            Throws(() => ModInstaller.Install(e, wrongSize, g, false, null), "wrong size", "wrong size is refused");
            Check(!Directory.Exists(paks) && Directory.GetFiles(Paths.Sub(@"cache\zips"), "nexus-*").Length == 0 && InstallRecord.Load(e.Id) == null, "nothing left after a refused download");
            md5Mod = 7; md5File = 100;

            var other = new NxmLink { Game = "surroundead", ModId = 7, FileId = 101, Key = "k", Expires = 9999999999 };
            Throws(() => ModInstaller.Install(e, NexusManifest(100, "1", zip), g, false, null, new NexusOptions { Link = other }), "another file", "link for another file");
            var expired = new NxmLink { Game = "surroundead", ModId = 7, FileId = 100, Key = "k", Expires = 1000 };
            Throws(() => ModInstaller.Install(e, NexusManifest(100, "1", zip), g, false, null, new NexusOptions { Link = expired }), "expired", "expired link");
            var link = new NxmLink { Game = "surroundead", ModId = 7, FileId = 100, Key = "k+/", Expires = 9999999999 };
            ModInstaller.Install(e, NexusManifest(100, "1", zip), g, false, null, new NexusOptions { Link = link, Main = true, Single = true, Label = "Main" });
            Check(lastPath == "/games/surroundead/mods/7/files/100/download_link?key=k%2B%2F&expires=9999999999", "download link request");
            Check(File.ReadAllText(Path.Combine(paks, "Bags_P.pak")) == "v1" && !File.Exists(Path.Combine(root, "readme.txt")), "pak mod installed");
            Check(InstallRecord.Load(e.Id).FileId == 100 && InstallRecord.Load(e.Id).Name == "Bags" && InstallRecord.OfNexusMod(7).Count == 1 && InstallRecord.Load(e.Id).Single && NexusApi.HasZip(7, 100), "Nexus record");
            Check(NexusApi.ZipNames(7, 100).Count == 3, "contents of a download");

            zip = MakeZip(Path.Combine(tmp, "n2.zip"), new Dictionary<string, string> { { "Bags_P.pak", "v2" } });
            md5File = 110;
            ModInstaller.Install(e, NexusManifest(110, "2", zip), g, false, null);
            Check(lastPath.EndsWith("/files/110/download_link"), "Premium download without a key");
            Check(File.ReadAllText(Path.Combine(paks, "Bags_P.pak")) == "v2" && !File.Exists(Path.Combine(paks, @"..\LogicMods\old.pak")), "update replaces and cleans up");
            md5File = 111;
            zip = MakeZip(Path.Combine(tmp, "n2b.zip"), new Dictionary<string, string> { { "Bags_P.pak", "v2" } });
            NexusApi.GetZip(7, NexusManifest(111, "3", zip), null, null);
            Check(!NexusApi.HasZip(7, 100) && NexusApi.HasZip(7, 110) && NexusApi.HasZip(7, 111), "old download removed, the installed one is kept");

            // same file from another mod
            ModEntry clash = Nexus(9, 900, "Clash");
            zip = MakeZip(Path.Combine(tmp, "n3.zip"), new Dictionary<string, string> { { "x/bags_p.PAK", "other" } });
            md5Mod = 9; md5File = 900;
            Throws(() => ModInstaller.Install(clash, NexusManifest(900, "1", zip), g, false, null), "Conflicts with Bags", "same file of another mod");
            Check(File.ReadAllText(Path.Combine(paks, "Bags_P.pak")) == "v2", "existing mod untouched");

            // a rar is checked as it was downloaded, then installed like a zip
            ModEntry rar = Nexus(10, 500, "Rar");
            string rarFile = Path.Combine(tmp, "real.rar");
            File.WriteAllBytes(rarFile, Rar5("MoreBuildables_P.pak", new byte[] { 1, 2, 3 }));
            zip = rarFile; md5Mod = 10; md5File = 500;
            ModInstaller.Install(rar, NexusManifest(500, "1", zip), g, false, null);
            Check(File.ReadAllBytes(Path.Combine(paks, "MoreBuildables_P.pak")).Length == 3 && Directory.GetFiles(Paths.Sub(@"cache\zips"), "nexus-10-*").Length == 1, "rar mod installed");
            ModInstaller.Uninstall(rar.Id, root);

            // the same pak put into another folder by hand would be loaded twice
            string hand = Path.Combine(root, @"SurrounDead\Content\Paks\mods");
            Directory.CreateDirectory(hand);
            File.WriteAllText(Path.Combine(hand, "morebuildables_p.pak"), "by hand");
            Throws(() => ModInstaller.Install(rar, NexusManifest(500, "1", zip), g, false, null), "already in mods", "pak installed by hand");
            Directory.Delete(hand, true);
            File.WriteAllText(Path.Combine(paks, "MoreBuildables_P.pak"), "by hand");
            Throws(() => ModInstaller.Install(rar, NexusManifest(500, "1", zip), g, false, null), "already in ~mods", "pak installed by hand in ~mods");
            Check(File.ReadAllText(Path.Combine(paks, "MoreBuildables_P.pak")) == "by hand", "pak installed by hand is untouched");
            File.Delete(Path.Combine(paks, "MoreBuildables_P.pak"));

            // choice inside one download, changed later without a new download
            ModEntry level = Nexus(11, 600, "Difficulty");
            zip = MakeZip(Path.Combine(tmp, "lv.zip"), new Dictionary<string, string> { { "Easy_P.pak", "e" }, { "Hard_P.pak", "h" } });
            md5Mod = 11; md5File = 600;
            Throws(() => ModInstaller.Install(level, NexusManifest(600, "1", zip), g, false, null), "Choose", "nothing is installed without a choice");
            Check(!File.Exists(Path.Combine(paks, "Easy_P.pak")) && InstallRecord.Load(level.Id) == null, "no files without a choice");
            ModInstaller.Install(level, NexusManifest(600, "1", zip), g, false, null, new NexusOptions { Picks = new List<string> { "Hard_P" } });
            Check(File.Exists(Path.Combine(paks, "Hard_P.pak")) && !File.Exists(Path.Combine(paks, "Easy_P.pak")) && InstallRecord.Load(level.Id).Picks[0] == "Hard_P", "chosen pak installed and remembered");
            lastPath = null;
            ModInstaller.Install(level, NexusManifest(600, "1", zip), g, false, null, new NexusOptions { Picks = new List<string> { "Easy_P" } });
            Check(!File.Exists(Path.Combine(paks, "Hard_P.pak")) && File.Exists(Path.Combine(paks, "Easy_P.pak")) && lastPath == null, "choice changed without a download");
            ModInstaller.Uninstall(level.Id, root);

            // helper shared by two mods (ModUI.pak)
            ModEntry s1 = Nexus(12, 700, "Paint Shop"), s2 = Nexus(13, 800, "Vehicle Spawner");
            string ui = Path.Combine(root, @"SurrounDead\Content\Paks\LogicMods\ModUI.pak");
            zip = MakeZip(Path.Combine(tmp, "s1.zip"), new Dictionary<string, string> { { "LogicMods/ModUI.pak", "ui 1" }, { "mods/Paint_P.pak", "p" }, { "mods2/same.txt", "" } });
            md5Mod = 12; md5File = 700;
            ModInstaller.Install(s1, NexusManifest(700, "1", zip), g, false, null);
            zip = MakeZip(Path.Combine(tmp, "s2.zip"), new Dictionary<string, string> { { "Logic Mods/ModUI.pak", "ui 2" } });
            md5Mod = 13; md5File = 800;
            ModInstaller.Install(s2, NexusManifest(800, "1", zip), g, false, null);
            Check(File.ReadAllText(ui) == "ui 2", "newest helper is used");
            ModInstaller.Uninstall(s2.Id, root);
            Check(File.Exists(ui), "helper stays while another mod uses it");
            ModInstaller.Uninstall(s1.Id, root);
            Check(!File.Exists(ui), "helper is removed with the last mod");
            File.Delete(Path.Combine(ue, "UE4SS.dll"));

            // UE4SS mod: needs UE4SS, gets enabled.txt, never replaces a mod installed by hand
            ModEntry lua = Nexus(8, 200, "Cool");
            zip = MakeZip(Path.Combine(tmp, "n4.zip"), new Dictionary<string, string> { { "Cool/Scripts/main.lua", "lua" }, { "Cool/run.bat", "x" } });
            md5Mod = 8; md5File = 200;
            Throws(() => ModInstaller.Install(lua, NexusManifest(200, "1", zip), g, false, null), "Needs UE4SS", "UE4SS missing");

            string coopZip = MakeZip(Path.Combine(tmp, "coop.zip"), new Dictionary<string, string> {
                { "SurrounDead/Binaries/Win64/ue4ss/UE4SS.dll", "dll" }, { Ue + "T/Scripts/main.lua", "coop" } });
            Manifest coop = Manifest.FromJson(ManifestJson("1.0", coopZip, Hash.Sha256File(coopZip), "1", "", "").Replace("\"requires_exact_build\":true", "\"requires_exact_build\":false"));
            ModInstaller.Install(new ModEntry { Id = "coop", Name = "Coop", Manifest = "x" }, coop, g, true, null);

            Directory.CreateDirectory(Path.Combine(ue, @"Mods\Cool\Scripts"));
            File.WriteAllText(Path.Combine(ue, @"Mods\Cool\Scripts\main.lua"), "by hand");
            Throws(() => ModInstaller.Install(lua, NexusManifest(200, "1", zip), g, false, null), "already installed", "mod installed by hand");
            Check(File.ReadAllText(Path.Combine(ue, @"Mods\Cool\Scripts\main.lua")) == "by hand", "mod installed by hand is untouched");
            Directory.Delete(Path.Combine(ue, @"Mods\Cool"), true);

            ModInstaller.Install(lua, NexusManifest(200, "1", zip), g, false, null);
            Check(File.Exists(Path.Combine(ue, @"Mods\Cool\enabled.txt")) && !File.Exists(Path.Combine(ue, @"Mods\Cool\run.bat")), "UE4SS mod is switched on, no batch file");
            Check(File.Exists(Path.Combine(ue, @"Mods\T\enabled.txt")), "co-op mod stays active next to add-ons");
            ModInstaller.SetActive("coop", root);
            Check(File.Exists(Path.Combine(ue, @"Mods\Cool\enabled.txt")), "add-on stays on when the co-op mod changes");

            ModInstaller.Uninstall("coop", root);
            Check(File.Exists(Path.Combine(ue, "UE4SS.dll")), "UE4SS stays while an add-on needs it");
            ModInstaller.Uninstall(lua.Id, root);
            ModInstaller.Uninstall(e.Id, root);
            Check(!Directory.Exists(Path.Combine(ue, @"Mods\Cool")) && Directory.GetFiles(Path.Combine(root, "SurrounDead"), "*.pak", SearchOption.AllDirectories).Length == 0
                && InstallRecord.All().Count == 0, "everything removed");
        }
    }
}
