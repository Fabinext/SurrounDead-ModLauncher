// SurrounDead Mod Launcher - UE4SS mods that were installed without the launcher. They can only be switched on and
// off (enabled.txt and the line in mods.txt); their files are never changed or deleted.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SDModLauncher
{
    class LocalMod
    {
        public string Name;
        public bool On;
    }

    static class LocalMods
    {
        // Byte-exact round trip, so nothing else in mods.txt changes
        static readonly Encoding Raw = Encoding.GetEncoding(28591);

        static string ModsDir(string root) { return Path.Combine(root, ModLayout.Ue4ss.TrimEnd('/').Replace('/', '\\')); }
        static string ListFile(string root) { return Path.Combine(ModsDir(root), "mods.txt"); }

        static Regex Line(string name)
        {
            return new Regex(@"^([ \t]*" + Regex.Escape(name) + @"[ \t]*:[ \t]*)([01])(?=[ \t]*\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }

        static string ReadList(string root)
        {
            string f = ListFile(root);
            return File.Exists(f) ? Raw.GetString(File.ReadAllBytes(f)) : "";
        }

        static bool InList(string root, string name)
        {
            return Line(name).Matches(ReadList(root)).Cast<Match>().Any(m => m.Groups[2].Value == "1");
        }

        static void SetList(string root, string name, bool on)
        {
            string text = ReadList(root), changed = Line(name).Replace(text, m => m.Groups[1].Value + (on ? "1" : "0"));
            if (changed == text) return;
            string tmp = ListFile(root) + ".sdml";
            File.WriteAllBytes(tmp, Raw.GetBytes(changed));
            File.Replace(tmp, ListFile(root), null);
        }

        public static List<LocalMod> Find(string root)
        {
            var list = new List<LocalMod>();
            if (!Directory.Exists(ModsDir(root))) return list;
            List<string> owned = ModLayout.ModFolders(InstallRecord.All().SelectMany(r => r.Files));
            foreach (string dir in Directory.GetDirectories(ModsDir(root)))
            {
                string name = Path.GetFileName(dir);
                if (ModLayout.IsReserved(name) || owned.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!File.Exists(Path.Combine(dir, @"Scripts\main.lua")) && !File.Exists(Path.Combine(dir, @"dlls\main.dll"))) continue;
                list.Add(new LocalMod { Name = name, On = File.Exists(Path.Combine(dir, "enabled.txt")) || InList(root, name) });
            }
            return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // UE4SS loads a mod when either switch is on. How it was switched on is remembered, to put it back the same way.
        public static void Set(string root, string name, bool on, Settings s)
        {
            if (Steam.IsRunning()) throw new InstallError("Close the game first");
            if (!Find(root).Any(m => m.Name == name)) throw new InstallError(name + " was not found");
            string file = Path.Combine(ModsDir(root), name, "enabled.txt"), off = file + ".off";
            if (on)
            {
                string how;
                if (!s.LocalOff.TryGetValue(name, out how))
                    how = !File.Exists(off) && Line(name).IsMatch(ReadList(root)) ? "list" : "file";
                if (how != "list" && !File.Exists(file))
                {
                    if (File.Exists(off)) File.Move(off, file); else File.WriteAllText(file, "");
                }
                if (how != "file") SetList(root, name, true);
                s.LocalOff.Remove(name);
                s.Save();
                if (!Find(root).Any(m => m.Name == name && m.On)) File.WriteAllText(file, "");
            }
            else
            {
                bool byFile = File.Exists(file), byList = InList(root, name);
                if (!byFile && !byList) return;
                s.LocalOff[name] = byFile && byList ? "both" : byFile ? "file" : "list";
                s.Save();
                if (byFile) { if (File.Exists(off)) File.Delete(off); File.Move(file, off); }
                if (byList) SetList(root, name, false);
            }
        }
    }
}
