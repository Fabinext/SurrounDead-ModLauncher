// SurrounDead Mod Launcher - Nexus Mods: API client, login, nxm:// links, update lookup, archive layout.
// Only mods listed in catalog.json are ever shown or installed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace SDModLauncher
{
    // catalog.json: "nexus": { "mod_id": 12, "target": "auto", "combine": false }
    // The whole mod is approved; players choose between its files.
    class NexusRef
    {
        public int ModId;
        public string Target;
        public bool Combine;     // main files can be used together (default: one version at a time)
    }

    // How one Nexus file gets installed
    class NexusOptions
    {
        public NxmLink Link;          // needed without Premium
        public bool Main, Single;     // Main: the one chosen version, Single: the mod had only one main file
        public string Label;          // name of the file on Nexus
        public List<string> Picks;    // chosen pak files, null = all
    }

    class NexusError : InstallError
    {
        public readonly int Code;
        public NexusError(string msg, int code) : base(msg) { Code = code; }
    }

    class NexusAccount
    {
        public string Name;
        public bool Premium;
    }

    class NexusFile
    {
        public int Id, Category;
        public string Name, FileName, Version, Description, Changelog, ScanUrl;
        public long Size, Uploaded;

        // 1 main, 2 update, 3 optional, 5 misc (4 old version, 6 deleted, 7 archived)
        public bool Active { get { return Category == 1 || Category == 2 || Category == 3 || Category == 5; } }
        public bool Usable { get { return Active && Archive.Supported(FileName); } }
    }

    class NexusMod
    {
        public int Id, GameId;
        public string Name, Summary, Version, Author, Picture;
        public bool Available;
        public List<NexusFile> Files = new List<NexusFile>();
        public Dictionary<int, List<int>> Next = new Dictionary<int, List<int>>();   // old file id -> newer file ids

        public static NexusMod FromJson(string info, string files)
        {
            var d = J.Parse(info);
            if (d == null) throw new InvalidDataException("Unexpected answer from Nexus");
            string status = J.Str(d, "status");
            var m = new NexusMod
            {
                Id = (int)J.Long(d, "mod_id"),
                GameId = (int)J.Long(d, "game_id"),
                Name = TextClean.Line(J.Str(d, "name")),
                Summary = TextClean.Html(J.Str(d, "summary")),
                Version = TextClean.Line(J.Str(d, "version")),
                Author = TextClean.Line(J.Str(d, "author")),
                Picture = J.Str(d, "picture_url"),
                Available = J.Bool(d, "available") && (string.IsNullOrEmpty(status) || status == "published"),
            };
            var f = string.IsNullOrEmpty(files) ? null : J.Parse(files);
            if (f == null) return m;
            foreach (object o in J.Arr(f, "files"))
            {
                var x = o as Dictionary<string, object>;
                if (x == null) continue;
                m.Files.Add(new NexusFile
                {
                    Id = (int)J.Long(x, "file_id"),
                    Category = (int)J.Long(x, "category_id"),
                    Name = TextClean.Line(J.Str(x, "name")),
                    FileName = J.Str(x, "file_name"),
                    Version = TextClean.Line(J.Str(x, "version")),
                    Description = TextClean.Html(J.Str(x, "description")).Replace("\n\n", "\n"),
                    Changelog = TextClean.Html(J.Str(x, "changelog_html")),
                    ScanUrl = J.Str(x, "external_virus_scan_url"),
                    Size = J.Long(x, "size_in_bytes"),
                    Uploaded = J.Long(x, "uploaded_timestamp"),
                });
            }
            foreach (object o in J.Arr(f, "file_updates"))
            {
                var x = o as Dictionary<string, object>;
                if (x == null) continue;
                int from = (int)J.Long(x, "old_file_id"), to = (int)J.Long(x, "new_file_id");
                if (from <= 0 || to <= 0) continue;
                if (!m.Next.ContainsKey(from)) m.Next[from] = new List<int>();
                m.Next[from].Add(to);
            }
            return m;
        }

        // Files players can pick: main files first; files replaced by a newer one are left out
        public List<NexusFile> Offers
        {
            get
            {
                return Files.Where(f => f.Usable && Successor(f.Id, false) == f)
                            .OrderBy(f => f.Category == 1 ? 0 : 1).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        // Current file for an installed one. Never guesses between versions: switching can damage a save.
        // Order: the author's update link, a newer file with exactly the same name, the installed file itself,
        // and for mods that only ever had one main file (single) the new main file. Otherwise null = the player chooses.
        public NexusFile Successor(int id, bool single)
        {
            NexusFile start = Files.FirstOrDefault(f => f.Id == id);
            bool usable = start != null && start.Usable;
            List<NexusFile> ends = Ends(id, new HashSet<int> { id });
            if (ends.Count == 1) return ends[0];
            if (ends.Count == 0 && usable) return start;
            if (start != null)
            {
                List<NexusFile> same = (ends.Count > 0 ? ends : Files.Where(f => f.Usable && f.Id > id).ToList())
                    .Where(f => string.Equals(f.Name, start.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.Count == 1) return same[0];
            }
            if (usable) return start;
            List<NexusFile> main = Files.Where(f => f.Usable && f.Category == 1).ToList();
            return single && ends.Count == 0 && main.Count == 1 && main[0].Id > id ? main[0] : null;
        }

        // Newest usable files that can be reached through update links
        List<NexusFile> Ends(int id, HashSet<int> seen)
        {
            var result = new List<NexusFile>();
            List<int> next;
            if (!Next.TryGetValue(id, out next)) return result;
            foreach (int n in next)
            {
                if (!seen.Add(n)) continue;
                List<NexusFile> further = Ends(n, seen);
                NexusFile f = Files.FirstOrDefault(x => x.Id == n);
                if (further.Count > 0) result.AddRange(further);
                else if (f != null && f.Usable) result.Add(f);
            }
            return result;
        }
    }

    // What the player selected for one Nexus mod, compared to what is installed
    class NexusState
    {
        public readonly NexusMod Mod;
        public readonly ModEntry Entry;
        public readonly List<NexusFile> Offers;
        public readonly HashSet<int> Selected = new HashSet<int>();
        public List<InstallRecord> Records;

        public NexusState(ModEntry e, NexusMod mod, List<InstallRecord> records)
        {
            Entry = e; Mod = mod; Records = records;
            Offers = mod.Available ? mod.Offers : new List<NexusFile>();
            Reset();
        }

        // Selection = what is installed. With nothing installed, only an unambiguous main file is preselected.
        public void Reset()
        {
            Selected.Clear();
            foreach (InstallRecord r in Records)
            {
                NexusFile f = Current(r);
                if (f != null) Selected.Add(f.Id);
            }
            if (Records.Count > 0) return;
            List<NexusFile> pick = Offers.Where(f => f.Category == 1).ToList();
            if (pick.Count == 0) pick = Offers;
            if (pick.Count == 1) Selected.Add(pick[0].Id);
        }

        // One version at a time (unless the catalog says main files can be combined)
        public bool IsVersion(NexusFile f) { return f.Category == 1 && !Entry.Nexus.Combine; }
        public NexusFile Current(InstallRecord r)
        {
            NexusFile f = Mod.Available ? Mod.Successor(r.FileId, r.Single) : null;
            return f != null && Offers.Contains(f) ? f : null;
        }
        public InstallRecord RecordOf(NexusFile f) { return Records.FirstOrDefault(r => Current(r) == f); }
        InstallRecord VersionRecord { get { return Records.FirstOrDefault(r => r.Id == Entry.Id); } }

        public void Select(NexusFile f)
        {
            if (IsVersion(f)) foreach (NexusFile o in Offers) if (IsVersion(o)) Selected.Remove(o.Id);
            Selected.Add(f.Id);
        }

        public void Toggle(NexusFile f)
        {
            if (!IsVersion(f) && Selected.Contains(f.Id)) Selected.Remove(f.Id); else Select(f);
        }

        static bool Outdated(InstallRecord r, NexusFile f) { return f.Id > r.FileId; }

        public bool HasUpdate { get { return Records.Any(r => { NexusFile f = Current(r); return f != null && Outdated(r, f); }); } }

        // Selected files that are not installed or have an update
        public List<NexusFile> Missing()
        {
            return Offers.Where(f => Selected.Contains(f.Id)).Where(f => { InstallRecord r = RecordOf(f); return r == null || Outdated(r, f); }).ToList();
        }

        // Installed files that were unselected. A version that gets replaced is not removed first.
        public List<InstallRecord> Unwanted()
        {
            bool replaced = Missing().Any(IsVersion);
            return Records.Where(r =>
            {
                NexusFile f = Current(r);
                return f != null && !Selected.Contains(f.Id) && !(replaced && r.Id == Entry.Id);
            }).ToList();
        }

        // Would this file replace another version?
        public bool IsSwitch(NexusFile f)
        {
            if (!IsVersion(f)) return false;
            return Records.Any(r => r.Main && Current(r) != f) ||
                   Records.Any(r => { NexusFile c = Current(r); return c != null && c != f && IsVersion(c); });
        }

        // Label of the main button, null = nothing to do
        public string Action()
        {
            List<NexusFile> missing = Missing();
            if (Records.Count == 0) return missing.Count > 0 ? "INSTALL" : null;
            if (missing.Any(IsSwitch)) return "SWITCH";
            if (Unwanted().Count > 0 || missing.Any(f => RecordOf(f) == null)) return "APPLY";
            return missing.Count > 0 ? "UPDATE" : null;
        }

        // Record that this file replaces (its update or the previous version)
        public InstallRecord Replaces(NexusFile f) { return RecordOf(f) ?? (IsVersion(f) ? VersionRecord : null); }

        // The version has a fixed id, so a new one replaces the files of the old one. Extras keep the id of their first file.
        public ModEntry Slot(NexusFile f)
        {
            InstallRecord r = RecordOf(f);
            string id = IsVersion(f) ? Entry.Id : r != null ? r.Id : Entry.Id + "-" + f.Id;
            return new ModEntry { Id = id, Name = Entry.Name, Author = Entry.Author, Nexus = Entry.Nexus };
        }

        public NexusOptions Options(NexusFile f, NxmLink link, List<string> picks)
        {
            return new NexusOptions
            {
                Link = link, Picks = picks, Label = f.Name, Main = IsVersion(f),
                Single = f.Category == 1 && Offers.Count(o => o.Category == 1) == 1,
            };
        }
    }

    static class TextClean
    {
        const int Max = 2000;

        public static string Line(string s)
        {
            return s == null ? null : WebUtility.HtmlDecode(s).Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        // Nexus summaries/changelogs are short html; keep line breaks, drop all tags
        public static string Html(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"<\s*br\s*/?\s*>|</\s*(p|li|div)\s*>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]*>", "");
            return Plain(WebUtility.HtmlDecode(s));
        }

        public static string Plain(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s.Replace("\r", ""), @"[ \t\u00A0]*\n[ \t\u00A0]*", "\n");
            s = Regex.Replace(s, @"\n{3,}", "\n\n").Trim();
            return s.Length > Max ? s.Substring(0, Max).TrimEnd() + "..." : s;
        }
    }

    static class NexusApi
    {
        public const string Game = "surroundead";
        const string Base = "https://api.nexusmods.com/v1";
        const long MaxZip = 1L << 30;
        const long CacheDays = 25;   // must stay below the one month that /mods/updated covers

        public static string Key;
        public static string AppName = "SurrounDead Mod Launcher";
        public static bool VerifyMd5 = true;
        public static Func<string, string> Fetch = HttpFetch;   // replaced by the self tests; null = not found

        static string HttpFetch(string path)
        {
            if (string.IsNullOrEmpty(Key)) throw new NexusError("Connect Nexus Mods first", 401);
            HttpWebRequest r = Net.Request(Base + path);
            r.AllowAutoRedirect = false;      // never send the key to another host
            r.Accept = "application/json";
            r.Headers["apikey"] = Key;
            r.Headers["Application-Name"] = AppName;
            r.Headers["Application-Version"] = Catalog.VersionText;
            try
            {
                using (var resp = (HttpWebResponse)r.GetResponse())
                {
                    if ((int)resp.StatusCode != 200) throw new NexusError("Unexpected answer from Nexus", (int)resp.StatusCode);
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp == null) throw;
                int code = (int)resp.StatusCode;
                resp.Close();
                if (code == 404) return null;
                if (code == 401) throw new NexusError("Nexus login expired - connect again in the settings", code);
                if (code == 403) throw new NexusError("Nexus refused the request", code);
                if (code == 410) throw new NexusError("The Nexus link has expired - try again", code);
                if (code == 429) throw new NexusError("Nexus request limit reached - try again later", code);
                throw;
            }
        }

        static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        public static NexusAccount Account()
        {
            string t = Fetch("/users/validate");
            var d = t == null ? null : J.Parse(t);
            if (d == null || string.IsNullOrEmpty(J.Str(d, "name"))) throw new NexusError("Nexus login failed", 401);
            return new NexusAccount { Name = TextClean.Line(J.Str(d, "name")), Premium = J.Bool(d, "is_premium") };
        }

        // Mods the key's owner tracks for this game (used by the approval tool)
        public static List<int> Tracked()
        {
            var list = new List<int>();
            foreach (var d in J.List(Fetch("/user/tracked_mods")))
                if (Game.Equals(J.Str(d, "domain_name"), StringComparison.OrdinalIgnoreCase)) list.Add((int)J.Long(d, "mod_id"));
            return list;
        }

        // mod id -> time of the last change, for everything changed within the last month
        public static Dictionary<int, long> Updated()
        {
            var map = new Dictionary<int, long>();
            foreach (var d in J.List(Fetch("/games/" + Game + "/mods/updated?period=1m")))
                map[(int)J.Long(d, "mod_id")] = Math.Max(J.Long(d, "latest_file_update"), J.Long(d, "latest_mod_activity"));
            return map;
        }

        static string CachePath(int id) { return Path.Combine(Paths.Sub(@"cache\nexus"), id + ".json"); }

        public static void ClearCache()
        {
            try { Directory.Delete(Path.Combine(Paths.Cache, "nexus"), true); } catch (Exception) { }
        }

        static NexusMod ReadCache(int id, out long fetched)
        {
            fetched = 0;
            try
            {
                string p = CachePath(id);
                if (!File.Exists(p)) return null;
                var d = J.Parse(File.ReadAllText(p));
                fetched = J.Long(d, "fetched");
                return NexusMod.FromJson(J.Str(d, "info"), J.Str(d, "files"));
            }
            catch (Exception) { return null; }
        }

        // Uses the cached answer unless Nexus reports a change (updated == null: always ask). cacheOnly = offline.
        public static NexusMod Mod(int id, Dictionary<int, long> updated, bool cacheOnly)
        {
            long fetched;
            NexusMod cached = ReadCache(id, out fetched);
            if (cacheOnly)
            {
                if (cached == null) throw new WebException("offline");
                return cached;
            }
            if (cached != null && updated != null && Now() - fetched < CacheDays * 86400)
            {
                long changed;
                if (!updated.TryGetValue(id, out changed) || changed < fetched - 600) return cached;
            }
            try
            {
                long now = Now();
                string info = Fetch("/games/" + Game + "/mods/" + id);
                if (info == null) return new NexusMod { Id = id };
                NexusMod m = NexusMod.FromJson(info, null);
                if (!m.Available) return m;
                string files = Fetch("/games/" + Game + "/mods/" + id + "/files");
                m = NexusMod.FromJson(info, files);
                File.WriteAllText(CachePath(id), J.Write(new Dictionary<string, object> { { "fetched", now }, { "info", info }, { "files", files } }));
                return m;
            }
            catch (NexusError ex)
            {
                if (ex.Code == 403) return new NexusMod { Id = id };   // hidden or under moderation
                if (ex.Code == 401 || cached == null) throw;
                return cached;
            }
            catch (WebException)
            {
                if (cached == null) throw;
                return cached;
            }
        }

        public static string ModUrl(int mod) { return "https://www.nexusmods.com/" + Game + "/mods/" + mod; }

        // Page with the "Mod Manager Download" button of exactly this file
        public static string FileUrl(int mod, int file) { return ModUrl(mod) + "?tab=files&file_id=" + file + "&nmm=1"; }

        // file = null: only the texts of the mod page
        public static Manifest ToManifest(NexusMod n, NexusRef r, NexusFile f)
        {
            var m = new Manifest
            {
                IsNexus = true, Name = n.Name, Version = n.Version, Description = n.Summary, Banner = n.Picture,
                Notes = ModUrl(r.ModId), Branch = "",
            };
            if (!ModLayout.KnownTarget(r.Target)) m.Unsupported = "target " + r.Target;
            else if (!n.Available || !n.Files.Any(x => x.Active)) m.NexusProblem = "not available on Nexus";
            else if (n.Offers.Count == 0) m.NexusProblem = "file type not supported";
            if (f == null) return m;
            m.NexusFileId = f.Id;
            m.File = f.FileName;
            m.Size = f.Size;
            if (!string.IsNullOrEmpty(f.Version)) m.Version = f.Version;
            m.SetChangelog((f.Changelog ?? "").Split('\n'));
            return m;
        }

        static string ZipPath(int mod, int file) { return Path.Combine(Paths.Sub(@"cache\zips"), "nexus-" + mod + "-f" + file + ".zip"); }

        public static bool HasZip(int mod, int file) { return File.Exists(ZipPath(mod, file)); }

        // Archive entries of a downloaded file
        public static List<string> ZipNames(int mod, int file)
        {
            using (var zip = System.IO.Compression.ZipFile.OpenRead(ZipPath(mod, file)))
                return zip.Entries.Select(x => x.FullName).ToList();
        }

        // link = nxm:// link of the user (needed without Premium), null = direct download (Premium)
        public static string GetZip(int mod, Manifest m, NxmLink link, Action<long, long> progress)
        {
            string zip = ZipPath(mod, m.NexusFileId), dir = Path.GetDirectoryName(zip);
            if (File.Exists(zip)) return zip;   // only verified downloads get this name
            string path = "/games/" + Game + "/mods/" + mod + "/files/" + m.NexusFileId + "/download_link";
            if (link != null)
            {
                if (link.ModId != mod || link.FileId != m.NexusFileId) throw new InstallError("This link is for another file");
                if (link.Expires < Now()) throw new NexusError("The Nexus link has expired - try again", 410);
                path += "?key=" + Uri.EscapeDataString(link.Key) + "&expires=" + link.Expires;
            }
            string url = null;
            foreach (var d in J.List(Fetch(path)))
                if (url == null) url = J.Str(d, "URI");
            if (string.IsNullOrEmpty(url)) throw new NexusError("Nexus sent no download link", 0);

            string fresh = zip + ".new", repacked = zip + ".tmp";
            try
            {
                Net.Download(url, fresh, MaxZip, progress);
                Verify(fresh, mod, m);
                if (Archive.TypeOf(fresh) == "zip") File.Move(fresh, zip);
                else
                {
                    if (File.Exists(repacked)) File.Delete(repacked);
                    Archive.ToZip(fresh, repacked);
                    File.Move(repacked, zip);
                }
            }
            finally
            {
                if (File.Exists(fresh)) File.Delete(fresh);
                if (File.Exists(repacked)) File.Delete(repacked);
            }
            // keep the downloads of installed files (to change the selection later), drop older ones
            List<string> keep = InstallRecord.All().Where(r => r.ModId == mod).Select(r => ZipPath(mod, r.FileId)).ToList();
            foreach (string old in Directory.GetFiles(dir, "nexus-" + mod + "-f*.zip"))
                if (!old.Equals(zip, StringComparison.OrdinalIgnoreCase) && !keep.Contains(old, StringComparer.OrdinalIgnoreCase))
                    try { File.Delete(old); } catch (Exception) { }
            return zip;
        }

        // Nexus must recognise the downloaded file as exactly the one we asked for
        static void Verify(string file, int modId, Manifest m)
        {
            if (m.Size > 0 && new FileInfo(file).Length != m.Size) throw new InstallError("Download has the wrong size");
            if (!VerifyMd5) return;
            string t = Fetch("/games/" + Game + "/mods/md5_search/" + Hash.Md5File(file));
            if (t != null)
                foreach (var d in J.List(t))
                    if (J.Long(d, "mod.mod_id") == modId && J.Long(d, "file_details.file_id") == m.NexusFileId) return;
            throw new InstallError("Nexus could not confirm this download - try again later");
        }
    }

    // Decides where the files of a Nexus archive go. Allowed: pak files in ~mods / LogicMods and UE4SS mod folders.
    static class ModLayout
    {
        public const string Paks = "SurrounDead/Content/Paks/~mods/";
        public const string Logic = "SurrounDead/Content/Paks/LogicMods/";
        public const string Ue4ss = "SurrounDead/Binaries/Win64/ue4ss/Mods/";

        static readonly string[] PakTypes = { ".pak", ".ucas", ".utoc" };
        static readonly string[] Blocked = { ".exe", ".bat", ".cmd", ".com", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta",
                                             ".msi", ".scr", ".lnk", ".url", ".reg", ".pif", ".cpl", ".jar", ".sys", ".asi" };
        // ship with UE4SS itself, never replaced by a mod
        static readonly string[] Reserved = { "shared", "actordumpermod", "bpml_genericfunctions", "bpmodloadermod", "cheatmanagerenablermod",
                                              "consolecommandsmod", "consoleenablermod", "eventviewermod", "jsbluaprofilermod", "keybinds",
                                              "linetracemod", "splitscreenmod", "mods" };

        public static bool IsReserved(string name) { return Reserved.Contains((name ?? "").ToLowerInvariant()); }

        public static bool KnownTarget(string t)
        {
            return string.IsNullOrEmpty(t) || t == "auto" || t == "paks" || t == "logicmods";
        }

        static bool Unsafe(string n)
        {
            return n.Length == 0 || n.Contains(":") || n.StartsWith("/") || n.Split('/').Any(p => p == "..");
        }

        // forward slashes, without "./" parts
        static string Clean(string n)
        {
            return string.Join("/", n.Replace('\\', '/').Split('/').Where(p => p.Length > 0 && p != "."));
        }

        class Item
        {
            public string Name, Rel, Choice;   // Choice: pak in ~mods that may be one of several versions
        }

        static bool IsLogicFolder(string s)
        {
            return s.Replace(" ", "").Replace("_", "").Equals("LogicMods", StringComparison.OrdinalIgnoreCase);
        }

        static List<Item> Scan(IEnumerable<string> names, string target, string fallbackName)
        {
            var result = new List<Item>();
            List<string> all = names.Where(n => n != null && !n.EndsWith("/") && !n.EndsWith("\\")).ToList();
            foreach (string n in all)
                if (Unsafe(n.Replace('\\', '/'))) throw new InstallError("Unsafe path in mod archive: " + n);

            // UE4SS mods: <name>/Scripts/main.lua or <name>/dlls/main.dll
            var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // archive folder -> mod name
            if (target != "paks" && target != "logicmods")
                foreach (string n in all)
                {
                    string[] s = Clean(n).Split('/');
                    if (s.Length < 2) continue;
                    string dir = s[s.Length - 2].ToLowerInvariant(), file = s[s.Length - 1].ToLowerInvariant();
                    if (!(dir == "scripts" && file == "main.lua") && !(dir == "dlls" && file == "main.dll")) continue;
                    string name = Paths.SafeName(s.Length > 2 ? s[s.Length - 3] : fallbackName).Trim('.');
                    if (name.Length == 0 || Reserved.Contains(name.ToLowerInvariant())) continue;
                    roots[string.Join("/", s.Take(s.Length - 2))] = name;
                }

            foreach (string n in all)
            {
                string p = Clean(n), ext = Archive.Ext(p), rel = null, choice = null;
                if (Blocked.Contains(ext)) continue;
                bool pak = PakTypes.Contains(ext);
                string root = roots.Keys.Where(r => r.Length == 0 || p.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))
                                        .OrderByDescending(r => r.Length).FirstOrDefault();
                if (root != null && !pak)
                {
                    string rest = root.Length == 0 ? p : p.Substring(root.Length + 1);
                    if (ext == ".dll" && !rest.StartsWith("dlls/", StringComparison.OrdinalIgnoreCase)) continue;
                    rel = Ue4ss + roots[root] + "/" + rest;
                }
                else if (pak)
                {
                    bool logic = target == "logicmods" || (target != "paks" && p.Split('/').Any(IsLogicFolder));
                    rel = (logic ? Logic : Paks) + p.Substring(p.LastIndexOf('/') + 1);
                    if (!logic) choice = p.Substring(0, p.Length - ext.Length);
                }
                if (rel != null) result.Add(new Item { Name = n, Rel = rel, Choice = choice });
            }
            return result;
        }

        static List<string> Choices(List<Item> items)
        {
            List<string> c = items.Where(i => i.Choice != null).Select(i => i.Choice).Distinct(StringComparer.OrdinalIgnoreCase)
                                  .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            return c.Count > 1 ? c : new List<string>();
        }

        // Pak files the player has to choose from (empty = nothing to choose)
        public static List<string> Choices(IEnumerable<string> names, string target, string fallbackName)
        {
            return Choices(Scan(names, target, fallbackName));
        }

        static string FileOf(string path) { return path.Substring(path.LastIndexOf('/') + 1); }

        // The earlier choice in a new version of the download, null when it has to be made again.
        // Same path, or the same file name in another folder - never a similar name.
        public static List<string> MatchPicks(List<string> old, List<string> choices)
        {
            if (old == null || old.Count == 0 || choices.Count == 0) return null;
            var result = new List<string>();
            foreach (string o in old)
            {
                string hit = choices.FirstOrDefault(c => c.Equals(o, StringComparison.OrdinalIgnoreCase));
                if (hit == null)
                {
                    List<string> same = choices.Where(c => FileOf(c).Equals(FileOf(o), StringComparison.OrdinalIgnoreCase)).ToList();
                    if (same.Count != 1 || old.Count(x => FileOf(x).Equals(FileOf(o), StringComparison.OrdinalIgnoreCase)) != 1) return null;
                    hit = same[0];
                }
                result.Add(hit);
            }
            return result;
        }

        // archive path -> path below the game folder; everything that is not listed is left out
        public static Dictionary<string, string> Map(IEnumerable<string> names, string target, string fallbackName, List<string> picks)
        {
            List<Item> items = Scan(names, target, fallbackName);
            List<string> choices = Choices(items);
            if (choices.Count > 0)
            {
                if (picks == null || picks.Count == 0 || picks.Any(p => !choices.Contains(p, StringComparer.OrdinalIgnoreCase)))
                    throw new InstallError("Choose which files to install");
                items = items.Where(i => i.Choice == null || picks.Contains(i.Choice, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            var result = new Dictionary<string, string>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item i in items)
            {
                if (!used.Add(i.Rel)) throw new InstallError("Two of these files have the same name - choose only one");
                result[i.Name] = i.Rel;
            }
            return result;
        }

        public static bool IsPak(string rel) { return PakTypes.Contains(Archive.Ext(rel)); }

        // UE4SS mod folder names used by these targets
        public static List<string> ModFolders(IEnumerable<string> rels)
        {
            return rels.Where(r => r.StartsWith(Ue4ss, StringComparison.OrdinalIgnoreCase))
                       .Select(r => r.Substring(Ue4ss.Length).Split('/')[0])
                       .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool NeedsUe4ss(IEnumerable<string> rels)
        {
            return rels.Any(r => r.StartsWith(Ue4ss, StringComparison.OrdinalIgnoreCase) || r.StartsWith(Logic, StringComparison.OrdinalIgnoreCase));
        }
    }

    // nxm://surroundead/mods/12/files/345?key=...&expires=...&user_id=...
    class NxmLink
    {
        static readonly Regex Safe = new Regex(@"^nxm://[A-Za-z0-9_\-./]+(\?[A-Za-z0-9_\-.~=&%+]*)?\z", RegexOptions.IgnoreCase);
        static readonly Regex FileLink = new Regex(@"^nxm://([a-z0-9]+)/mods/(\d{1,9})/files/(\d{1,9})/?\?(.*)\z", RegexOptions.IgnoreCase);

        public string Game, Key;
        public int ModId, FileId;
        public long Expires;

        public static bool IsSafe(string s) { return s != null && s.Length < 1024 && Safe.IsMatch(s); }

        public static bool IsOurGame(string s)
        {
            return s != null && s.StartsWith("nxm://" + NexusApi.Game + "/", StringComparison.OrdinalIgnoreCase);
        }

        // null when this is not a complete file link
        public static NxmLink Parse(string s)
        {
            if (!IsSafe(s)) return null;
            Match m = FileLink.Match(s);
            if (!m.Success) return null;
            var l = new NxmLink { Game = m.Groups[1].Value.ToLowerInvariant(), ModId = int.Parse(m.Groups[2].Value), FileId = int.Parse(m.Groups[3].Value) };
            foreach (string part in m.Groups[4].Value.Split('&'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                string name = part.Substring(0, i), val = Uri.UnescapeDataString(part.Substring(i + 1));
                if (name == "key") l.Key = val;
                else if (name == "expires") long.TryParse(val, out l.Expires);
            }
            return string.IsNullOrEmpty(l.Key) || l.Expires <= 0 ? null : l;
        }
    }

    // Hands links from a second launcher process to the running one
    static class NxmInbox
    {
        public static void Drop(string url)
        {
            if (!NxmLink.IsSafe(url)) return;
            string f = Path.Combine(Paths.Sub("inbox"), Guid.NewGuid().ToString("N"));
            File.WriteAllText(f + ".tmp", url);
            File.Move(f + ".tmp", f + ".nxm");
        }

        public static string Take()
        {
            foreach (string f in Directory.GetFiles(Paths.Sub("inbox"), "*.nxm"))
            {
                try
                {
                    bool old = (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes > 10;
                    string url = File.ReadAllText(f);
                    File.Delete(f);
                    if (!old && NxmLink.IsSafe(url)) return url;
                }
                catch (IOException) { }
            }
            return null;
        }
    }

    // Per-user registration for nxm:// links. The previous handler is remembered, gets all links that are
    // not for this launcher, and is restored when the option is switched off.
    static class NxmHandler
    {
        public const string DefaultKey = @"Software\Classes\nxm";
        public static string KeyPath = DefaultKey;     // changed by the self tests
        const string Cmd = @"\shell\open\command";

        static string OwnCommand(string exe) { return "\"" + exe + "\" \"%1\""; }

        static string Read(RegistryKey hive, string path)
        {
            using (RegistryKey k = hive.OpenSubKey(path)) return k == null ? null : k.GetValue("") as string;
        }

        static string UserCommand() { return Read(Registry.CurrentUser, KeyPath + Cmd); }

        static string EffectiveCommand()
        {
            return KeyPath == DefaultKey ? Read(Registry.ClassesRoot, "nxm" + Cmd) : UserCommand();
        }

        public static bool Enabled(Settings s)
        {
            return !string.IsNullOrEmpty(s.NxmCommand) && s.NxmCommand == UserCommand();
        }

        // Is another program handling nxm links right now?
        public static bool OtherHandler(Settings s)
        {
            return !Enabled(s) && !string.IsNullOrEmpty(EffectiveCommand());
        }

        static void Write(string command)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                k.SetValue("", "URL:nxm");
                k.SetValue("URL Protocol", "");
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath + Cmd)) k.SetValue("", command);
        }

        public static void Enable(Settings s, string exe)
        {
            string own = OwnCommand(exe);
            if (!Enabled(s))
            {
                string user = UserCommand();
                if (user != own)
                {
                    s.NxmForward = EffectiveCommand();
                    s.NxmPrevious = user;
                }
            }
            s.NxmCommand = own;
            s.Save();       // remember the previous handler before it is replaced
            Write(own);
        }

        public static void Disable(Settings s)
        {
            if (Enabled(s))
            {
                if (!string.IsNullOrEmpty(s.NxmPrevious)) Write(s.NxmPrevious);
                else Registry.CurrentUser.DeleteSubKeyTree(KeyPath, false);
            }
            s.NxmCommand = s.NxmPrevious = s.NxmForward = null;
            s.Save();
        }

        // The exe was moved: keep our own registration working, never take it back from another program
        public static void Refresh(Settings s, string exe)
        {
            if (Enabled(s) && s.NxmCommand != OwnCommand(exe)) Enable(s, exe);
        }

        // "C:\x\Vortex.exe" "-d" "%1" -> program + arguments
        public static bool Split(string command, string url, out string exe, out string args)
        {
            exe = args = null;
            command = (command ?? "").Trim();
            if (command.Length == 0 || !NxmLink.IsSafe(url)) return false;
            int end;
            if (command[0] == '"')
            {
                end = command.IndexOf('"', 1);
                if (end < 0) return false;
                exe = command.Substring(1, end - 1);
                end++;
            }
            else
            {
                end = command.IndexOf(' ');
                if (end < 0) end = command.Length;
                exe = command.Substring(0, end);
            }
            args = command.Substring(end).Trim();
            args = args.Contains("%1") ? args.Replace("%1", url) : (args + " \"" + url + "\"").Trim();
            return true;
        }

        public static bool Forward(Settings s, string url, string ownExe)
        {
            string exe, args;
            if (!Split(s.NxmForward, url, out exe, out args)) return false;
            try
            {
                exe = Environment.ExpandEnvironmentVariables(exe);
                if (!File.Exists(exe) || Path.GetFullPath(exe).Equals(Path.GetFullPath(ownExe), StringComparison.OrdinalIgnoreCase)) return false;
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    // The user's Nexus key, encrypted for this Windows account
    static class KeyStore
    {
        static readonly byte[] Salt = Encoding.ASCII.GetBytes("SDModLauncher.nexus");
        static string FilePath { get { return Path.Combine(Paths.Data, "nexus.key"); } }

        public static void Save(string key)
        {
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Salt, DataProtectionScope.CurrentUser));
        }

        public static string Load()
        {
            try { return File.Exists(FilePath) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Salt, DataProtectionScope.CurrentUser)) : null; }
            catch (Exception) { return null; }
        }

        public static void Clear() { if (File.Exists(FilePath)) File.Delete(FilePath); }
    }

    // Nexus single sign-on: the user confirms in the browser, the launcher never sees a password
    static class NexusLogin
    {
        public static bool ValidSlug(string slug) { return slug != null && Regex.IsMatch(slug, @"^[A-Za-z0-9_\-]{1,64}\z"); }

        public static string Run(string slug, CancellationToken ct, Action<string> openBrowser)
        {
            if (!ValidSlug(slug)) throw new InstallError("Nexus login is not available yet");
            Net.Init();
            string id = Guid.NewGuid().ToString();
            using (var ws = new ClientWebSocket())
            {
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.ConnectAsync(new Uri("wss://sso.nexusmods.com"), ct).GetAwaiter().GetResult();
                byte[] hello = Encoding.UTF8.GetBytes("{\"id\":\"" + id + "\",\"token\":null,\"protocol\":2}");
                ws.SendAsync(new ArraySegment<byte>(hello), WebSocketMessageType.Text, true, ct).GetAwaiter().GetResult();
                openBrowser("https://www.nexusmods.com/sso?id=" + id + "&application=" + slug);
                while (true)
                {
                    var d = J.Parse(Receive(ws, ct));
                    if (d == null || !J.Bool(d, "success")) throw new InstallError("Nexus login failed");
                    string key = J.Str(d, "data.api_key");
                    if (!string.IsNullOrEmpty(key)) return key;
                }
            }
        }

        static string Receive(ClientWebSocket ws, CancellationToken ct)
        {
            var buf = new byte[4096];
            using (var ms = new MemoryStream())
                while (true)
                {
                    WebSocketReceiveResult r = ws.ReceiveAsync(new ArraySegment<byte>(buf), ct).GetAwaiter().GetResult();
                    if (r.MessageType == WebSocketMessageType.Close || ms.Length > 65536) throw new InstallError("Nexus login failed");
                    ms.Write(buf, 0, r.Count);
                    if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.ToArray());
                }
        }
    }
}
