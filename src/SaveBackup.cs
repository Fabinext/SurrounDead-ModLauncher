// SurrounDead Mod Launcher - backups of all save games (one checked zip per backup).
// Automatic backups are only made when the saves have changed. Restoring always backs up the current saves first.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SDModLauncher
{
    class SaveInfo
    {
        public string File, Label, Print;
        public DateTime Time;       // UTC, so a clock change (summer time) does not mix up the order
        public bool Manual;
        public long Size;
    }

    static class SaveBackup
    {
        const string Meta = "_launcher_backup.json";
        const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fffffff";
        const string SteamFile = "steam_autocloud.vdf";     // belongs to Steam, never backed up or replaced
        const int KeepAutomatic = 20;                       // plus the very first one; manual backups are never deleted

        // With SDML_DATA (tests) the real saves are never touched
        public static string SaveDir = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SDML_DATA"))
            ? Path.Combine(Environment.GetEnvironmentVariable("SDML_DATA"), "SaveGames")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SurrounDead\Saved\SaveGames");

        public static string Dir { get { return Paths.Sub("saves"); } }
        static string Old { get { return SaveDir + ".sdml_old"; } }
        static string Fresh { get { return SaveDir + ".sdml_new"; } }

        // relative path (with /) -> full path
        static SortedDictionary<string, string> Files()
        {
            var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(SaveDir)) return d;
            string root = Path.GetFullPath(SaveDir).TrimEnd('\\') + "\\";
            foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                if (!Path.GetFileName(f).Equals(SteamFile, StringComparison.OrdinalIgnoreCase))
                    d[f.Substring(root.Length).Replace('\\', '/')] = f;
            return d;
        }

        static FileStream OpenRead(string f) { return new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }

        static string Print(IEnumerable<KeyValuePair<string, string>> hashes)
        {
            var sb = new StringBuilder();
            foreach (var kv in hashes) sb.Append(kv.Key).Append('|').Append(kv.Value).Append('\n');
            return Hash.Sha1Text(sb.ToString());
        }

        static string CurrentPrint()
        {
            return Print(Files().Select(kv => { using (FileStream fs = OpenRead(kv.Value)) return new KeyValuePair<string, string>(kv.Key, Hash.Sha256(fs)); }));
        }

        static SaveInfo Read(string file)
        {
            try
            {
                using (ZipArchive z = ZipFile.OpenRead(file))
                using (var sr = new StreamReader(z.GetEntry(Meta).Open()))
                {
                    var d = J.Parse(sr.ReadToEnd());
                    return new SaveInfo
                    {
                        File = file, Label = J.Str(d, "label"), Print = J.Str(d, "print"), Manual = J.Bool(d, "manual"), Size = new FileInfo(file).Length,
                        Time = DateTime.ParseExact(J.Str(d, "time"), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                    };
                }
            }
            catch (Exception) { return null; }      // damaged or not ours: not listed and never deleted
        }

        // Newest first
        public static List<SaveInfo> List()
        {
            return Directory.GetFiles(Dir, "*.zip").Select(Read).Where(s => s != null).OrderByDescending(s => s.Time).ThenByDescending(s => s.File, StringComparer.Ordinal).ToList();
        }

        // null when there are no saves
        public static SaveInfo Create(string label, bool manual)
        {
            SortedDictionary<string, string> files = Files();
            if (files.Count == 0) return null;
            // always later than the newest backup, also within the same moment
            DateTime now = DateTime.UtcNow;
            SaveInfo last = List().FirstOrDefault();
            if (last != null && now <= last.Time && last.Time - now < TimeSpan.FromDays(1)) now = last.Time.AddTicks(1);
            string name = Path.Combine(Dir, now.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + (manual ? "_manual" : "_auto")), target = name + ".zip";
            for (int i = 2; File.Exists(target); i++) target = name + "_" + i + ".zip";
            string tmp = target + ".tmp";
            try
            {
                var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
                using (ZipArchive z = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var kv in files)
                    {
                        ZipArchiveEntry e = z.CreateEntry(kv.Key, CompressionLevel.Fastest);
                        DateTime t = File.GetLastWriteTime(kv.Value);
                        if (t.Year >= 1980 && t.Year < 2100) e.LastWriteTime = t;
                        // read once, so the zip and its checksum always belong together
                        byte[] data;
                        using (FileStream fs = OpenRead(kv.Value))
                        using (var ms = new MemoryStream()) { fs.CopyTo(ms); data = ms.ToArray(); }
                        using (Stream s = e.Open()) s.Write(data, 0, data.Length);
                        using (var ms = new MemoryStream(data)) hashes[kv.Key] = Hash.Sha256(ms);
                    }
                    using (var sw = new StreamWriter(z.CreateEntry(Meta).Open()))
                        sw.Write(J.Write(new Dictionary<string, object> { { "label", label }, { "manual", manual }, { "print", Print(hashes) },
                            { "time", now.ToString(TimeFormat, CultureInfo.InvariantCulture) } }));
                }
                Check(tmp);
                File.Move(tmp, target);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            Prune();
            return Read(target);
        }

        // Reads every file of the zip and compares the checksums
        static void Check(string zip)
        {
            SaveInfo info = Read(zip);
            var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (info != null)
                using (ZipArchive z = ZipFile.OpenRead(zip))
                    foreach (ZipArchiveEntry e in z.Entries)
                        if (e.FullName != Meta)
                            using (Stream s = e.Open()) hashes[e.FullName] = Hash.Sha256(s);
            if (info == null || hashes.Count == 0 || Print(hashes) != info.Print) throw new InstallError("The save backup is damaged");
        }

        // Only when something changed since the newest backup
        public static void Auto(string label)
        {
            SaveInfo newest = List().FirstOrDefault();
            if (newest != null && newest.Print == CurrentPrint()) return;
            Create(label, false);
        }

        static void Prune()
        {
            List<SaveInfo> all = List().Where(s => !s.Manual).ToList();
            foreach (SaveInfo s in all.Skip(KeepAutomatic).Take(Math.Max(0, all.Count - KeepAutomatic - 1)))
                try { File.Delete(s.File); } catch (IOException) { }
        }

        // Finishes or undoes a restore that was interrupted (power cut, crash)
        public static void Recover()
        {
            if (!Directory.Exists(Old)) return;
            if (!Directory.Exists(SaveDir)) Directory.Move(Old, SaveDir);
            else Directory.Delete(Old, true);       // the new saves are in place and the old ones were backed up before
        }

        // Replaces all saves. The current ones are backed up first and stay untouched until the new ones are ready.
        public static void Restore(SaveInfo b, string currentLabel)
        {
            if (Steam.IsRunning()) throw new InstallError("Close the game first");
            Recover();
            Check(b.File);
            if (Directory.Exists(Fresh)) Directory.Delete(Fresh, true);
            try
            {
                using (ZipArchive z = ZipFile.OpenRead(b.File))
                    foreach (ZipArchiveEntry e in z.Entries)
                    {
                        if (e.FullName == Meta || e.FullName.EndsWith("/")) continue;
                        string target = ModInstaller.Target(Fresh, e.FullName);
                        if (target == null) throw new InstallError("Unsafe path in the save backup");
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, false);
                    }
                if (Files().Count > 0) Create(currentLabel, false);
                if (Directory.Exists(SaveDir))
                {
                    string steam = Path.Combine(SaveDir, SteamFile);
                    if (File.Exists(steam)) File.Copy(steam, Path.Combine(Fresh, SteamFile), true);
                    Directory.Move(SaveDir, Old);
                }
                else Directory.CreateDirectory(Path.GetDirectoryName(SaveDir));
                try { Directory.Move(Fresh, SaveDir); }
                catch (Exception)
                {
                    if (Directory.Exists(Old) && !Directory.Exists(SaveDir)) Directory.Move(Old, SaveDir);
                    throw;
                }
            }
            finally { if (Directory.Exists(Fresh)) try { Directory.Delete(Fresh, true); } catch (IOException) { } }
            if (Directory.Exists(Old)) try { Directory.Delete(Old, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // Mods that are on right now, as a label: the saves were last played with these
        public static string Describe(string root)
        {
            var names = new List<string>();
            foreach (InstallRecord r in InstallRecord.All())
            {
                string on = string.IsNullOrEmpty(r.EnabledBy) ? null : ModInstaller.Target(root, r.EnabledBy);
                if (r.ModId > 0 || (on != null && File.Exists(on))) names.Add(r.Name ?? r.Id);
            }
            names.AddRange(LocalMods.Find(root).Where(m => m.On).Select(m => m.Name));
            return names.Count == 0 ? "No mods" : string.Join(" + ", names.Distinct(StringComparer.OrdinalIgnoreCase));
        }
    }
}
