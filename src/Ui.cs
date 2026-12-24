// SurrounDead Mod Launcher - main window (custom drawn, borderless).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SDModLauncher
{
    class ModView
    {
        public ModEntry Entry;
        public Manifest Manifest;
        public InstallRecord Record;
        public string Problem;
        public Image Icon, Banner;
        public Bitmap Placeholder;
        public List<Image> Shots = new List<Image>();

        public LocalMod Local;  // installed without the launcher: can only be switched on and off
        public bool WrongPak;   // an installed pak does not fit the game version
        public bool Delisted;   // installed, but no longer in the catalog

        public NexusState Nexus;   // null while the mod page is not loaded
        public List<InstallRecord> Records = new List<InstallRecord>();   // Nexus mods: one per installed file

        public bool Addon { get { return Entry.Nexus != null; } }
        public bool Installed { get { return Addon ? Records.Count > 0 : Record != null; } }
        public bool HasUpdate
        {
            get
            {
                if (Addon) return Nexus != null && Nexus.HasUpdate;
                return Record != null && Manifest != null && Ver.Compare(Manifest.Version, Record.Version) > 0;
            }
        }

        public void LoadRecords()
        {
            if (!Addon) { Record = InstallRecord.Load(Entry.Id); return; }
            Records = InstallRecord.OfNexusMod(Entry.Nexus.ModId);
            if (Nexus != null) Nexus.Records = Records;
        }

        // Version and changes of the selected file
        public void ShowSelected()
        {
            if (Nexus != null)
                Manifest = NexusApi.ToManifest(Nexus.Mod, Entry.Nexus, Nexus.Offers.FirstOrDefault(f => Nexus.Selected.Contains(f.Id)));
        }

        public string VersionLine
        {
            get
            {
                if (Manifest == null || string.IsNullOrEmpty(Manifest.Version)) return "";
                InstallRecord old = !HasUpdate ? null : !Addon ? Record :
                    Records.FirstOrDefault(r => { NexusFile f = Nexus.Current(r); return f != null && f.Id == Manifest.NexusFileId && f.Id > r.FileId; });
                return (old != null && old.Version != Manifest.Version ? "v" + old.Version + "  →  " : "") + "v" + Manifest.Version;
            }
        }
        public string Description
        {
            get
            {
                string d = Manifest == null ? null : Manifest.Description;
                return string.IsNullOrEmpty(d) ? Entry.Description ?? "" : d;
            }
        }
    }

    // Small message box drawn inside the window
    class Dialog
    {
        public string Title, Text, Yes, Alt, No;
        public Action OnYes, OnAlt;
        public List<string> Choices;    // optional check boxes, at least one must be ticked
        public HashSet<string> Chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Scroll;

        public bool Ready { get { return Choices == null || Chosen.Count > 0; } }
        public string Label(string choice)
        {
            string name = choice.Substring(choice.LastIndexOf('/') + 1);
            bool unique = Choices.Count(c => c.Substring(c.LastIndexOf('/') + 1).Equals(name, StringComparison.OrdinalIgnoreCase)) == 1;
            return unique ? name : choice;
        }
    }

    static class Images
    {
        const long Max = 2 * 1024 * 1024;

        public static Image Load(string url) { return Load(url, Max, 1920); }

        // Nexus pictures can be large: scaled down to save memory
        public static Image LoadNexus(string url) { return Load(url, 4 * Max, 1000); }

        public static Image Thumb(Image img)
        {
            if (img == null) return null;
            var bmp = new Bitmap(96, 96);
            using (Graphics g = Graphics.FromImage(bmp)) Pixel.DrawImageCover(g, img, new Rectangle(0, 0, 96, 96), false);
            return bmp;
        }

        static Image Load(string url, long maxBytes, int maxWidth)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                string p = Path.Combine(Paths.Sub(@"cache\images"), Hash.Sha1Text(url) + ".img");
                if (!File.Exists(p)) Net.Download(url, p, maxBytes, null);
                byte[] b = File.ReadAllBytes(p);
                if (!Pictures.Supported(b)) { File.Delete(p); return null; }
                return Pictures.Decode(b, maxWidth);
            }
            catch (Exception) { return null; }
        }
    }

    class LauncherForm : Form
    {
        static readonly Color Bg = Color.FromArgb(20, 20, 20), Panel = Color.FromArgb(17, 17, 17), Bar = Color.FromArgb(15, 15, 15),
            Line = Color.FromArgb(38, 38, 38), Txt = Color.FromArgb(216, 214, 207), Muted = Color.FromArgb(138, 136, 127),
            Dim = Color.FromArgb(85, 85, 85), Amber = Color.FromArgb(242, 169, 0), AmberLight = Color.FromArgb(255, 210, 94),
            AmberDark = Color.FromArgb(183, 127, 0), Green = Color.FromArgb(95, 184, 90), Red = Color.FromArgb(226, 86, 79),
            Sel = Color.FromArgb(31, 31, 31), Field = Color.FromArgb(30, 30, 30);

        readonly string catalogUrl, gameOverride;
        readonly Settings settings = Settings.Load();
        readonly List<ModView> mods = new List<ModView>();
        readonly List<KeyValuePair<Rectangle, Action>> hits = new List<KeyValuePair<Rectangle, Action>>();
        readonly Font uiFont = new Font("Segoe UI", 9.5f), uiBold = new Font("Segoe UI Semibold", 10f), smallFont = new Font("Segoe UI", 8.5f), linkFont = new Font("Segoe UI", 8.5f, FontStyle.Underline);
        readonly Timer anim = new Timer { Interval = 80 }, inbox = new Timer { Interval = 400 };
        const int NoticeVersion = 1;   // raise to show the first-start notice again
#if NEXUS_TEST
        static readonly bool TestBuild = true;    // build for the Nexus review: personal API key instead of the login
#else
        static readonly bool TestBuild = false;
#endif
        Catalog catalog;
        GameInfo game;
        int sel;
        List<SaveInfo> saves = new List<SaveInfo>();
        int savesScroll;
        bool showSaves, busy, loading = true, showSettings, needAdmin, statusInfo, reloadAgain;
        int listScroll, listMax, detailScroll, detailMax;
        Rectangle listArea;
        Dialog dialog;
        System.Threading.CancellationTokenSource login;   // running Nexus login
        float progress = -1;
        string status;
        DateTime removeArmedUntil;
        Point mouse;
        Image viewer;
        DateTime lastGameCheck;
        float S = 1f;

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);

        public LauncherForm(string catalogUrl, string gameOverride)
        {
            this.catalogUrl = catalogUrl;
            this.gameOverride = gameOverride;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            Text = "SurrounDead Mods";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            using (Graphics g = CreateGraphics()) S = g.DpiX / 96f;
            ClientSize = new Size(Sc(960), Sc(600));
            using (Bitmap ico = Pixel.SpriteBitmap(Pixel.Tower, 3, Amber, Color.FromArgb(20, 20, 20))) Icon = System.Drawing.Icon.FromHandle(ico.GetHicon());
            anim.Tick += (s, e) => { if (busy) Invalidate(); };
            anim.Start();
            KeyPreview = true;
            inbox.Tick += (s, e) => CheckInbox();
            inbox.Start();
            try { NxmHandler.Refresh(settings, Application.ExecutablePath); } catch (Exception ex) { Log(ex); }
            try { if (!Steam.IsRunning()) SaveBackup.Recover(); } catch (Exception ex) { Log(ex); }
            if (settings.NoticeSeen < NoticeVersion) dialog = FirstNotice();
            Shown += (s, e) => Reload(true);
        }

        Dialog FirstNotice()
        {
            return new Dialog
            {
                Title = "BEFORE YOU START",
                Text = "Every mod is checked before it is added here. Updates are not checked again, so a mod can change later.\n\n" +
                       "Please be careful and only install mods you trust. You can turn off auto-update in the settings.",
                Yes = "GOT IT",
                OnYes = () => { settings.NoticeSeen = NoticeVersion; settings.Save(); Reload(true); },
            };
        }

        bool Connected { get { return NexusApi.Key != null; } }
        bool CanLogin { get { return TestBuild || (catalog != null && NexusLogin.ValidSlug(catalog.NexusSlug)); } }

        void Say(string text, bool info) { status = text; statusInfo = info; Invalidate(); }

        int Sc(int v) { return (int)Math.Round(v * S); }
        int Px(int v) { return Math.Max(1, (int)Math.Round(v * S)); }
        ModView Current { get { return sel >= 0 && sel < mods.Count ? mods[sel] : null; } }

        // ------------------------------------------------------------------ background work

        void Ui(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch (Exception) { }
        }

        void Work(Action job, Action done)
        {
            if (busy) return;
            busy = true; status = null; statusInfo = false; needAdmin = false; progress = -1;
            Invalidate();
            Task.Factory.StartNew(() =>
            {
                string err = null; bool admin = false;
                try { job(); }
                catch (Exception ex) { err = Explain(ex, out admin); Log(ex); }
                Ui(() =>
                {
                    busy = false; progress = -1;
                    if (err != null) { status = err; needAdmin = admin; }
                    if (done != null) done();
                    Invalidate();
                });
            });
        }

        static string Explain(Exception ex, out bool admin)
        {
            admin = false;
            if (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException;
            if (ex is InstallError) return ex.Message;
            if (ex is UnauthorizedAccessException) { admin = true; return "No write access to the game folder"; }
            if (ex is WebException) return "Download failed - check your connection";
            if (ex is IOException) return "A file is in use - close the game and try again";
            return "Something went wrong (see launcher.log)";
        }

        static void Log(Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Paths.Data, "launcher.log"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine); }
            catch (Exception) { }
        }

        void Progress(long done, long total)
        {
            if (total <= 0) return;
            float p = (float)done / total;
            if (Math.Abs(p - progress) < 0.02f && p < 1) return;
            progress = p;
            Ui(Invalidate);
        }

        void Reload(bool startup)
        {
            if (busy) { if (startup) reloadAgain = true; return; }
            loading = true;
            Work(() =>
            {
                Net.AllowLocal = Net.AllowLocal || IsLocal(catalogUrl);
                GameInfo g = Steam.Find(string.IsNullOrEmpty(gameOverride) ? settings.GamePath : gameOverride);
                Catalog c = Catalog.Load(catalogUrl);
                NexusApi.VerifyMd5 = c.NexusVerifyMd5;
                PakCheck.Enabled = c.CheckPaks;
                NexusApi.Key = KeyStore.Load();
                bool nexusOffline = false;
                Dictionary<int, long> changed = null;
                if (Connected && c.Mods.Any(m => m.Nexus != null))
                {
                    try
                    {
                        if (startup) SetAccount(NexusApi.Account());
                        changed = NexusApi.Updated();
                    }
                    catch (NexusError ex) { Log(ex); if (ex.Code == 401) NexusApi.Key = null; else nexusOffline = true; }
                    catch (WebException ex) { Log(ex); nexusOffline = true; }
                }
                var list = new List<ModView>();
                foreach (ModEntry e in c.Mods)
                {
                    var v = new ModView { Entry = e, Placeholder = Pixel.PlaceholderBanner(e.Id) };
                    v.LoadRecords();
                    try
                    {
                        if (e.Nexus == null) v.Manifest = Manifest.Load(e);
                        else if (Connected)
                        {
                            v.Nexus = new NexusState(e, NexusApi.Mod(e.Nexus.ModId, changed, nexusOffline), v.Records);
                            v.ShowSelected();
                        }
                        v.Problem = v.Manifest != null ? v.Manifest.Problem(g) : "login";
                    }
                    catch (Exception ex) { Log(ex); v.Problem = "offline"; }
                    list.Add(v);
                }
                foreach (InstallRecord r in InstallRecord.All())
                {
                    if (r.ModId > 0 ? list.Any(x => x.Addon && x.Entry.Nexus.ModId == r.ModId)
                                    : c.Mods.Any(m => m.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase))) continue;
                    var e = new ModEntry { Id = r.Id, Name = r.Name ?? r.Id, Nexus = r.ModId > 0 ? new NexusRef { ModId = r.ModId } : null };
                    var v = new ModView { Entry = e, Delisted = true, Problem = "delisted", Placeholder = Pixel.PlaceholderBanner(r.Id) };
                    v.LoadRecords();
                    list.Add(v);
                }
                if (g != null)
                {
                    foreach (ModView v in list)
                        v.WrongPak = v.Records.Any(r => r.Files.Any(f => Archive.Ext(f) == ".pak" && PakCheck.Wrong(ModInstaller.Target(g.Root, f), g.Root)));
                    foreach (LocalMod m in LocalMods.Find(g.Root))
                        list.Add(new ModView { Entry = new ModEntry { Id = "local:" + m.Name, Name = m.Name, Description = "Installed without the launcher. While it is on, it loads every time you play." },
                                               Local = m, Placeholder = Pixel.PlaceholderBanner(m.Name) });
                }
                list = list.OrderBy(v => v.Local != null ? 2 : v.Addon ? 1 : 0).ToList();   // co-op mods first
                Ui(() =>
                {
                    game = g; catalog = c;
                    string selId = Current != null ? Current.Entry.Id : settings.ActiveMod;
                    mods.Clear(); mods.AddRange(list);
                    sel = Math.Max(0, mods.FindIndex(m => m.Entry.Id == selId));
                    loading = false;
                    Invalidate();
                });
                foreach (ModView v in list)
                {
                    ModView mv = v;
                    string icon = mv.Manifest != null && !string.IsNullOrEmpty(mv.Manifest.Icon) ? mv.Manifest.Icon : mv.Entry.Icon;
                    string banner = mv.Manifest != null && !string.IsNullOrEmpty(mv.Manifest.Banner) ? mv.Manifest.Banner : mv.Entry.Banner;
                    Image bb = mv.Addon ? Images.LoadNexus(banner) : Images.Load(banner);
                    Image ii = mv.Addon && string.IsNullOrEmpty(icon) ? Images.Thumb(bb) : Images.Load(icon);
                    Ui(() => { mv.Icon = ii; mv.Banner = bb; Invalidate(); });
                    if (mv.Manifest != null)
                        foreach (string su in mv.Manifest.Screenshots)
                        {
                            Image si = Images.Load(su);
                            if (si != null) Ui(() => { mv.Shots.Add(si); Invalidate(); });
                        }
                }
                // Nothing updates by itself before the first-start notice was confirmed. Nexus only allows
                // automatic downloads with Premium; everyone else gets the UPDATE button.
                if (startup && settings.AutoUpdate && settings.NoticeSeen >= NoticeVersion && g != null)
                {
                    Exception first = null;
                    foreach (ModView v in list)
                    {
                        if (!v.HasUpdate || v.Problem != null || (v.Addon && !settings.NexusPremium)) continue;
                        try
                        {
                            if (v.Addon) UpdateNexus(v, g);
                            else ModInstaller.Install(v.Entry, v.Manifest, g, settings.ActiveMod == v.Entry.Id, Progress);
                        }
                        catch (Exception ex) { Log(ex); if (first == null) first = ex; }
                        v.LoadRecords();
                    }
                    if (first != null) throw first;
                }
            }, () =>
            {
                loading = false;
                if (reloadAgain) { reloadAgain = false; Reload(true); }
            });
        }

        void SetAccount(NexusAccount a)
        {
            settings.NexusName = a.Name;
            settings.NexusPremium = a.Premium;
            settings.Save();
        }

        // ------------------------------------------------------------------ Nexus

        void ToggleNexus()
        {
            if (busy) return;
            if (login != null) { login.Cancel(); return; }
            if (Connected)
            {
                KeyStore.Clear();
                NexusApi.ClearCache();
                NexusApi.Key = null;
                SetAccount(new NexusAccount());
                Reload(false);
                return;
            }
#if NEXUS_TEST
            string key = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            if (key.Length < 20 || key.Any(char.IsWhiteSpace) || key.Contains("://")) { Say("No API key copied - click GET KEY, scroll down and copy your personal key", false); return; }
            Connect(ct => key);
#else
            string slug = catalog == null ? null : catalog.NexusSlug;
            Connect(ct => NexusLogin.Run(slug, ct, url => Ui(() => Open(url))));
#endif
        }

        void Connect(Func<System.Threading.CancellationToken, string> getKey)
        {
            var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(5));
            login = cts;
            Say(null, false);
            Task.Factory.StartNew(() =>
            {
                string err = null;
                string before = NexusApi.Key;
                try
                {
                    string key = getKey(cts.Token);
                    NexusApi.Key = key;
                    NexusAccount a = NexusApi.Account();
                    KeyStore.Save(key);
                    SetAccount(a);
                }
                catch (Exception ex)
                {
                    NexusApi.Key = before;
                    bool admin;
                    var refused = ex as NexusError;
                    if (cts.IsCancellationRequested) err = "Nexus login cancelled";
                    else if (refused != null && refused.Code == 401)
                        err = TestBuild ? "Nexus does not accept this key - copy your personal API key again" : "Nexus login failed - try again";
                    else { Log(ex); err = ex is InstallError ? Explain(ex, out admin) : "Could not reach Nexus - try again later"; }
                }
                Ui(() =>
                {
                    login = null;
                    cts.Dispose();
                    if (err != null) Say(err, false); else Reload(false);
                });
            });
        }

        bool EnableLinks()
        {
            try { NxmHandler.Enable(settings, Application.ExecutablePath); return true; }
            catch (Exception ex) { Log(ex); Say("Could not set up Nexus links", false); return false; }
        }

        void ToggleLinks()
        {
            if (!NxmHandler.Enabled(settings)) { EnableLinks(); return; }
            try { NxmHandler.Disable(settings); }
            catch (Exception ex) { Log(ex); Say("Could not change Nexus links", false); }
        }

        Manifest FileManifest(ModView v, NexusFile f) { return NexusApi.ToManifest(v.Nexus.Mod, v.Entry.Nexus, f); }

        // Downloads a file and lists the pak files to choose from. picks = the earlier choice for this file, if it still fits.
        List<string> Prepare(ModView v, NexusFile f, NxmLink link, out List<string> picks)
        {
            int mod = v.Entry.Nexus.ModId;
            NexusApi.GetZip(mod, FileManifest(v, f), link, Progress);
            List<string> choices = ModLayout.Choices(NexusApi.ZipNames(mod, f.Id), v.Entry.Nexus.Target, v.Entry.Name);
            InstallRecord r = v.Nexus.RecordOf(f);
            picks = ModLayout.MatchPicks(r == null ? null : r.Picks, choices);
            return choices;
        }

        // Automatic updates (Premium). Waits for the player when the files have to be chosen again.
        void UpdateNexus(ModView v, GameInfo g)
        {
            foreach (InstallRecord r in v.Records.ToList())
            {
                NexusFile f = v.Nexus.Current(r);
                if (f == null || f.Id <= r.FileId) continue;
                List<string> picks;
                if (Prepare(v, f, null, out picks).Count > 0 && picks == null) continue;
                ModInstaller.Install(v.Nexus.Slot(f), FileManifest(v, f), g, false, Progress, v.Nexus.Options(f, null, picks));
            }
        }

        void ApplyNexus(ModView v)
        {
            if (game == null) { showSettings = true; return; }
            if (v.Nexus.Missing().Any(v.Nexus.IsSwitch)) AskSwitch(() => RunNexus(v)); else RunNexus(v);
        }

        void AskSwitch(Action go)
        {
            dialog = new Dialog
            {
                Title = "SWITCH VERSION?",
                Text = "Another version can damage your save, for example remove buildings or items.\n\n" +
                       "Read the author's notes and back up your save first.",
                Yes = "SWITCH", No = "CANCEL", OnYes = go,
            };
        }

        void RunNexus(ModView v)
        {
            List<InstallRecord> remove = v.Nexus.Unwanted();
            if (remove.Count == 0) { NextFile(v); return; }
            bool ok = false;
            Work(() =>
            {
                try { foreach (InstallRecord r in remove) ModInstaller.Uninstall(r.Id, game.Root); ok = true; }
                finally { v.LoadRecords(); }
            }, () => { if (ok) NextFile(v); });
        }

        bool Direct(ModView v, NexusFile f) { return settings.NexusPremium || NexusApi.HasZip(v.Entry.Nexus.ModId, f.Id); }

        void NextFile(ModView v)
        {
            NexusFile f = v.Nexus.Missing().FirstOrDefault();
            if (f == null) return;
            if (Direct(v, f)) { GetFile(v, f, null, false); return; }
            Action go = () =>
            {
                Open(NexusApi.FileUrl(v.Entry.Nexus.ModId, f.Id));
                Say("Start the download on the Nexus page", true);
            };
            if (NxmHandler.Enabled(settings)) { go(); return; }
            dialog = new Dialog
            {
                Title = "NEXUS DOWNLOADS",
                Text = "Without Premium, downloads start on the Nexus page. Allow the launcher to open Nexus download links?" +
                       (NxmHandler.OtherHandler(settings) ? "\n\nLinks for other games and mods still go to your current mod manager." : ""),
                Yes = "ALLOW", No = "CANCEL",
                OnYes = () => { if (EnableLinks()) go(); },
            };
        }

        // change = ask for the files even when the earlier choice still fits
        void GetFile(ModView v, NexusFile f, NxmLink link, bool change)
        {
            List<string> choices = null, picks = null;
            Work(() =>
            {
                try { choices = Prepare(v, f, link, out picks); }
                catch (NexusError ex)
                {
                    if (ex.Code != 403) throw;
                    if (link != null) throw new InstallError("Nexus refused the download - use the same account in the browser");
                    settings.NexusPremium = false;
                    settings.Save();
                    throw new InstallError("No Nexus Premium - press the button again");
                }
            }, () =>
            {
                if (choices == null) return;
                if (choices.Count == 0 || (picks != null && !change)) { InstallFile(v, f, picks); return; }
                var d = new Dialog
                {
                    Title = "CHOOSE FILES",
                    Text = "This download contains several files. If they are different versions of the same thing, choose only one.",
                    Yes = "INSTALL", No = "CANCEL", Choices = choices,
                };
                if (picks != null) d.Chosen.UnionWith(picks);
                d.OnYes = () => InstallFile(v, f, choices.Where(d.Chosen.Contains).ToList());
                dialog = d;
            });
        }

        void InstallFile(ModView v, NexusFile f, List<string> picks)
        {
            if (game == null) return;
            bool ok = false;
            Work(() =>
            {
                try { ModInstaller.Install(v.Nexus.Slot(f), FileManifest(v, f), game, false, Progress, v.Nexus.Options(f, null, picks)); ok = true; v.WrongPak = false; }
                finally { v.LoadRecords(); }
            }, () =>
            {
                List<NexusFile> more = v.Nexus.Missing();
                if (!ok || more.Count == 0 || more.Contains(f)) return;
                if (Direct(v, more[0])) NextFile(v);
                else Say("Press the button again for the next file (" + more.Count + " left)", true);
            });
        }

        void CheckInbox()
        {
            if (busy || loading || catalog == null || dialog != null) return;
            string url = null;
            try { url = NxmInbox.Take(); } catch (Exception) { }
            if (url != null) HandleLink(url);
        }

        // Only files the launcher offers for a listed mod are accepted
        void HandleLink(string url)
        {
            NxmLink l = NxmLink.Parse(url);
            int i = l == null || l.Game != NexusApi.Game ? -1 : mods.FindIndex(m => m.Nexus != null &&
                m.Entry.Nexus.ModId == l.ModId && m.Nexus.Offers.Any(f => f.Id == l.FileId));
            if (i < 0 && NxmHandler.Forward(settings, url, Application.ExecutablePath)) return;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (i < 0) { Say(Connected ? "That download is not in the launcher" : "Connect Nexus Mods first", false); return; }
            showSettings = showSaves = false; viewer = null;
            Select(i);
            ModView v = mods[i];
            if (v.Problem != null) { Say(v.Problem, false); return; }
            NexusFile file = v.Nexus.Offers.First(f => f.Id == l.FileId);
            v.Nexus.Select(file);
            v.ShowSelected();
            if (!v.Nexus.Missing().Contains(file)) Say("Already installed", true);
            else if (v.Nexus.IsSwitch(file)) AskSwitch(() => GetFile(v, file, l, false));
            else GetFile(v, file, l, false);
        }

        void Select(int i)
        {
            sel = i; detailScroll = 0; removeArmedUntil = DateTime.MinValue; viewer = null;
            Invalidate();
        }

        static bool IsLocal(string url)
        {
            return url != null && (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || (url.Length > 2 && url[1] == ':'));
        }

        void InstallOrActivate(ModView v)
        {
            if (game == null || v.Manifest == null) return;
            Work(() =>
            {
                if (!v.Installed || v.HasUpdate)
                    ModInstaller.Install(v.Entry, v.Manifest, game, true, Progress);
                else
                {
                    if (Steam.IsRunning()) throw new InstallError("Close the game first");
                    SaveBackup.Auto(SaveBackup.Describe(game.Root));
                    ModInstaller.EnsureShared(v.Entry, v.Manifest, game, Progress);
                    ModInstaller.SetActive(v.Entry.Id, game.Root);
                }
                v.Record = InstallRecord.Load(v.Entry.Id);
                settings.ActiveMod = v.Entry.Id;
                settings.Save();
            }, null);
        }

        void Remove(ModView v)
        {
            if (DateTime.Now > removeArmedUntil) { removeArmedUntil = DateTime.Now.AddSeconds(3); Invalidate(); return; }
            removeArmedUntil = DateTime.MinValue;
            if (game == null) return;
            Work(() =>
            {
                try
                {
                    if (v.Addon) foreach (InstallRecord r in v.Records.ToList()) ModInstaller.Uninstall(r.Id, game.Root);
                    else ModInstaller.Uninstall(v.Entry.Id, game.Root);
                }
                finally { v.LoadRecords(); }
                if (settings.ActiveMod == v.Entry.Id) { settings.ActiveMod = null; settings.Save(); }
            }, () =>
            {
                if (v.Installed) return;
                if (v.Nexus != null) { v.Nexus.Reset(); v.ShowSelected(); }
                if (!v.Delisted) return;
                mods.Remove(v);
                Select(Math.Max(0, Math.Min(sel, mods.Count - 1)));
            });
        }

        void PlayGame()
        {
            if (game == null) { showSettings = true; showSaves = false; Invalidate(); return; }
            ModView active = mods.FirstOrDefault(m => m.Entry.Id == settings.ActiveMod);
            List<string> bad = null, local = null;
            bool backup = false;
            Work(() =>
            {
                if (active != null && settings.AutoUpdate && active.HasUpdate && active.Problem == null)
                {
                    ModInstaller.Install(active.Entry, active.Manifest, game, true, Progress);
                    active.Record = InstallRecord.Load(active.Entry.Id);
                }
                bad = PakCheck.Bad(game.Root);
                local = LocalMods.Find(game.Root).Where(m => m.On).Select(m => m.Name).ToList();
                try { if (!Steam.IsRunning()) SaveBackup.Auto(SaveBackup.Describe(game.Root)); backup = true; }
                catch (Exception ex) { Log(ex); }
            }, () =>
            {
                if (status != null || local == null) return;
                // one question after the other, then start
                Action start = () => { Steam.Launch(); if (settings.CloseOnLaunch) Close(); };
                Action checkLocal = () => AskLocal(local, start);
                Action checkPaks = () => AskPaks(bad, checkLocal);
                if (backup) checkPaks();
                else Warn("BACKUP FAILED", "Your saves could not be backed up.", checkPaks);
            });
        }

        void Ask(string title, string text, string yes, Action go)
        {
            dialog = new Dialog { Title = title, Text = text, Yes = yes, No = "CANCEL", OnYes = go };
        }

        // Going back is the highlighted choice
        void Warn(string title, string text, Action go)
        {
            dialog = new Dialog { Title = title, Text = text, Yes = "GO BACK", OnYes = () => { }, Alt = "PLAY ANYWAY", OnAlt = go };
        }

        void AskPaks(List<string> bad, Action go)
        {
            if (bad.Count == 0) { go(); return; }
            string names = string.Join("\n", bad.Take(5).Select(f => "-  " + Path.GetFileName(f))) + (bad.Count > 5 ? "\n-  ..." : "");
            Warn("GAME MAY CRASH", "These mods were made for another game version and will most likely crash the game:\n\n" + names +
                "\n\nRemove them or wait for an update.", go);
        }

        void AskLocal(List<string> local, Action go)
        {
            string key = string.Join("|", local);
            if (local.Count == 0 || key == settings.LocalOk) { go(); return; }
            dialog = new Dialog
            {
                Title = "OTHER MODS ARE ON",
                Text = "These mods were installed without the launcher and will load too:\n\n" + string.Join("\n", local.Take(6).Select(n => "-  " + n)),
                Yes = "TURN OFF", Alt = "KEEP ON", No = "CANCEL",
                OnYes = () => SetLocal(local, false, go),
                OnAlt = () => { settings.LocalOk = key; settings.Save(); go(); },
            };
        }

        void SetLocal(List<string> names, bool on, Action done)
        {
            if (game == null) return;
            List<LocalMod> now = null;
            bool ok = false;
            Work(() =>
            {
                if (Steam.IsRunning()) throw new InstallError("Close the game first");
                SaveBackup.Auto(SaveBackup.Describe(game.Root));
                try { foreach (string n in names) LocalMods.Set(game.Root, n, on, settings); ok = true; }
                finally { now = LocalMods.Find(game.Root); }
            }, () =>
            {
                if (now != null)
                    foreach (ModView v in mods.Where(m => m.Local != null))
                        v.Local.On = now.Any(m => m.Name == v.Local.Name && m.On);
                if (ok && done != null) done();
            });
        }

        // ------------------------------------------------------------------ save backups

        void ShowSaves()
        {
            showSaves = !showSaves; showSettings = false; viewer = null; savesScroll = 0;
            if (showSaves) LoadSaves();
        }

        void LoadSaves()
        {
            try { saves = SaveBackup.List(); } catch (Exception ex) { Log(ex); saves = new List<SaveInfo>(); }
        }

        string ModsOn() { return game == null ? "Unknown mods" : SaveBackup.Describe(game.Root); }

        void BackupNow()
        {
            SaveInfo made = null;
            bool ok = false;
            Work(() =>
            {
                if (Steam.IsRunning()) throw new InstallError("Close the game first");   // it could be saving right now
                made = SaveBackup.Create(ModsOn(), true);
                ok = true;
            }, () =>
            {
                LoadSaves();
                if (ok) Say(made != null ? "Saves backed up" : "There are no saves yet", made != null);
            });
        }

        void AskRestore(SaveInfo b)
        {
            Ask("RESTORE SAVES?", "All current saves are replaced with the backup from " + When(b.Time) + ". The current saves are backed up first.\n\n" +
                "Mods in this backup: " + b.Label + "\nTurn on the same mods before you play.\n\n" +
                "If Steam asks about cloud saves, choose the files on this PC.", "RESTORE", () =>
            {
                bool ok = false;
                Work(() => { SaveBackup.Restore(b, ModsOn()); ok = true; }, () => { LoadSaves(); if (ok) Say("Saves restored", true); });
            });
        }

        static string When(DateTime utc) { return utc.ToLocalTime().ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture); }

        void PaintSaves(Graphics g, int top, int bottom, int W)
        {
            int x = Sc(30), w = W - Sc(60), y = top + Sc(22), rowH = Sc(52);
            Pixel.Text(g, "SAVE BACKUPS", x, y, Px(3), Txt);
            y += Sc(34);
            TextRenderer.DrawText(g, "Also made before every start and mod change, when your saves have changed.", smallFont, new Point(x, y), Muted, TextFormatFlags.NoPrefix);
            y += Sc(30);
            int bw = busy ? Chip(g, "PLEASE WAIT", x, y, Dim) : Button(g, "BACK UP NOW", Pixel.Down, x, y, true, BackupNow);
            IconBox(g, Pixel.Folder, x + bw + Sc(14), y + Sc(4), () => { try { Process.Start("explorer.exe", "\"" + SaveBackup.Dir + "\""); } catch (Exception ex) { Log(ex); } });
            IconBox(g, Pixel.Back, x + w - Sc(34), y + Sc(4), () => { showSaves = false; });
            y += Sc(52);
            HLine(g, y, x, x + w);
            int rows = Math.Max(1, (bottom - y) / rowH);
            savesScroll = Math.Max(0, Math.Min(saves.Count - rows, savesScroll));
            if (saves.Count == 0) Pixel.Text(g, "NO BACKUPS", x, y + Sc(20), Px(2), Dim);
            ScrollBar(g, new Rectangle(x, y + 1, w + Sc(14), rows * rowH), savesScroll * rowH, Math.Max(0, saves.Count - rows) * rowH);
            foreach (SaveInfo item in saves.Skip(savesScroll).Take(rows))
            {
                SaveInfo b = item;
                int aw = Sc(120);
                TextRenderer.DrawText(g, When(b.Time) + (b.Manual ? "   ·   manual" : ""), uiBold, new Point(x, y + Sc(7)), Txt, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, b.Label ?? "", smallFont, new Rectangle(x, y + Sc(27), w - aw - Sc(100), Sc(20)), Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, (b.Size / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB", smallFont,
                    new Rectangle(x + w - aw - Sc(90), y, Sc(76), rowH), Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (!busy) OutlineButton(g, "RESTORE", new Rectangle(x + w - aw, y + (rowH - Sc(30)) / 2, aw, Sc(30)), () => AskRestore(b));
                y += rowH;
                HLine(g, y, x, x + w);
            }
        }

        void PickFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Select the SurrounDead folder (the one with SurrounDead.exe)" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!File.Exists(Path.Combine(d.SelectedPath, "SurrounDead.exe"))) { Say("SurrounDead.exe not found in that folder", false); return; }
                settings.GamePath = d.SelectedPath;
                settings.Save();
                Reload(false);
            }
        }

        void RestartAsAdmin()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(a => "\"" + a + "\"")));
                psi.Verb = "runas";
                Process.Start(psi);
                Close();
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ input

        void Hit(Rectangle r, Action a) { hits.Add(new KeyValuePair<Rectangle, Action>(r, a)); }

        Action HitAt(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].Key.Contains(p)) return hits[i].Value;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = e.Location;
            Cursor = HitAt(e.Location) != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (dialog != null && dialog.Choices != null)
            {
                dialog.Scroll = Math.Max(0, Math.Min(dialog.Choices.Count - DialogRows, dialog.Scroll - Math.Sign(e.Delta)));
                Invalidate();
            }
            if (dialog == null && showSaves) { savesScroll = Math.Max(0, savesScroll - Math.Sign(e.Delta)); Invalidate(); }
            if (dialog != null || viewer != null || showSettings || showSaves) return;
            int step = -e.Delta * Sc(50) / 120;
            if (listArea.Contains(e.Location)) listScroll = Math.Max(0, Math.Min(listMax, listScroll + step));
            else detailScroll = Math.Max(0, Math.Min(detailMax, detailScroll + step));
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Action a = HitAt(e.Location);
            if (a != null) { a(); Invalidate(); return; }
            if (e.Y < Sc(34)) { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); }
        }

        // ------------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            hits.Clear();
            int W = ClientSize.Width, H = ClientSize.Height, titleH = Sc(34), bottomH = Sc(58);
            g.Clear(Bg);
            using (var p = new Pen(Line)) g.DrawRectangle(p, 0, 0, W - 1, H - 1);

            // title bar
            Fill(g, Bar, new Rectangle(1, 1, W - 2, titleH - 1));
            HLine(g, titleH, 0, W);
            int px2 = Px(2);
            Pixel.Sprite(g, Pixel.Tower, Sc(12), (titleH - 12 * px2) / 2, px2, Amber);
            int tx = Sc(12) + 13 * px2;
            Pixel.Text(g, "SURROUNDEAD", tx, (titleH - 7 * px2) / 2, px2, Amber);
            Pixel.Text(g, "MODS", tx + Pixel.TextWidth("SURROUNDEAD ", px2), (titleH - 7 * px2) / 2, px2, Muted);
            IconButton(g, Pixel.Close, W - Sc(30), titleH, () => Close());
            IconButton(g, Pixel.Minimize, W - Sc(58), titleH, () => { WindowState = FormWindowState.Minimized; });
            IconButton(g, Pixel.Gear, W - Sc(90), titleH, () => { showSettings = !showSettings; showSaves = false; viewer = null; });
            IconButton(g, Pixel.Refresh, W - Sc(120), titleH, () => { if (!busy) { viewer = null; Reload(false); } });
            // Discord invite comes from catalog.json ("discord"), so it can change without a new launcher
            if (catalog != null && IsDiscord(catalog.Discord))
            {
                string invite = catalog.Discord;
                IconButton(g, Pixel.Discord, W - Sc(152), titleH, () => Open(invite), Color.FromArgb(88, 101, 242));
            }

            int top = titleH + 1;
            if (catalog != null && (!string.IsNullOrEmpty(catalog.Notice) || catalog.LauncherTooOld))
            {
                int nh = Sc(24);
                Fill(g, Color.FromArgb(32, 27, 14), new Rectangle(1, top, W - 2, nh));
                string n = catalog.LauncherTooOld ? "A new launcher version is required" : catalog.Notice;
                TextRenderer.DrawText(g, n, smallFont, new Rectangle(Sc(14), top, W - Sc(28), nh), Amber, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (catalog.LauncherTooOld && !string.IsNullOrEmpty(catalog.LauncherUrl))
                    Hit(new Rectangle(1, top, W - 2, nh), () => Open(catalog.LauncherUrl));
                top += nh;
            }
            int bottom = H - bottomH;

            if (showSettings) PaintSettings(g, top, bottom, W);
            else if (showSaves) PaintSaves(g, top, bottom, W);
            else { PaintMain(g, top, bottom, W); PaintViewer(g, top, bottom, W); }
            PaintBottom(g, bottom, W, H);
            if (dialog != null) PaintDialog(g, titleH, W, H);
        }

        const int DialogRows = 8;

        // Covers everything below the title bar; only its own buttons, minimize and close stay clickable
        void PaintDialog(Graphics g, int titleH, int W, int H)
        {
            hits.Clear();
            using (var b = new SolidBrush(Color.FromArgb(215, 10, 10, 10))) g.FillRectangle(b, 1, titleH + 1, W - 2, H - titleH - 2);
            IconButton(g, Pixel.Close, W - Sc(30), titleH, () => Close());
            IconButton(g, Pixel.Minimize, W - Sc(58), titleH, () => { WindowState = FormWindowState.Minimized; });
            Dialog d = dialog;
            int bw = Sc(500), pad = Sc(26), tw = bw - 2 * pad, px = Px(2);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int textH = TextRenderer.MeasureText(g, d.Text, uiFont, new Size(tw, 10000), flags).Height;
            int rowH = Sc(30), rows = d.Choices == null ? 0 : Math.Min(DialogRows, d.Choices.Count);
            int bh = pad + 7 * px + Sc(18) + textH + (rows > 0 ? Sc(14) + rows * rowH : 0) + Sc(24) + Sc(36) + pad;
            var r = new Rectangle((W - bw) / 2, titleH + (H - titleH - bh) / 2, bw, bh);
            Fill(g, Panel, r);
            using (var p = new Pen(Dim, px)) g.DrawRectangle(p, r.X + px / 2, r.Y + px / 2, r.Width - px, r.Height - px);
            int y = r.Y + pad;
            Pixel.Text(g, d.Title, r.X + pad, y, px, Amber);
            y += 7 * px + Sc(18);
            TextRenderer.DrawText(g, d.Text, uiFont, new Rectangle(r.X + pad, y, tw, textH), Txt, flags);
            y += textH;
            if (rows > 0)
            {
                y += Sc(14);
                ScrollBar(g, new Rectangle(r.X + pad, y, tw + Sc(12), rows * rowH), d.Scroll * rowH, (d.Choices.Count - rows) * rowH);
                for (int i = 0; i < rows; i++, y += rowH)
                {
                    string c = d.Choices[d.Scroll + i];
                    var row = new Rectangle(r.X + pad, y, tw, rowH);
                    if (row.Contains(mouse)) Fill(g, Sel, row);
                    Mark(g, row.X + Sc(6), y + (rowH - Sc(14)) / 2, d.Chosen.Contains(c), false);
                    TextRenderer.DrawText(g, d.Label(c), uiFont, new Rectangle(row.X + Sc(30), y, tw - Sc(34), rowH), Txt,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    Hit(row, () => { if (!d.Chosen.Remove(c)) d.Chosen.Add(c); });
                }
            }
            y += Sc(24);
            int w = d.Ready ? Button(g, d.Yes, Pixel.Check, r.X + pad, y, true, () => { dialog = null; d.OnYes(); }) : Chip(g, d.Yes, r.X + pad, y, Dim);
            if (d.Alt != null)
            {
                int altW = Sc(28) + Pixel.TextWidth(d.Alt, px);
                OutlineButton(g, d.Alt, new Rectangle(r.X + pad + w + Sc(12), y, altW, Sc(36)), () => { dialog = null; d.OnAlt(); });
                w += altW + Sc(12);
            }
            if (d.No != null)
                OutlineButton(g, d.No, new Rectangle(r.X + pad + w + Sc(12), y, Sc(28) + Pixel.TextWidth(d.No, px), Sc(36)), () => { dialog = null; });
        }

        void PaintMain(Graphics g, int top, int bottom, int W)
        {
            int leftW = Sc(210);
            Fill(g, Panel, new Rectangle(1, top, leftW, bottom - top));
            VLine(g, leftW + 1, top, bottom);

            if (loading && mods.Count == 0) Pixel.Text(g, "...", Sc(20), top + Sc(20), Px(2), Dim);
            else if (mods.Count == 0) Pixel.Text(g, "NO MODS", Sc(20), top + Sc(20), Px(2), Dim);

            listArea = new Rectangle(1, top, leftW, bottom - top);
            Region clip = g.Clip;
            g.SetClip(listArea);
            int y = top + Sc(8) - listScroll, rowH = Sc(48);
            string group = "";
            for (int i = 0; i < mods.Count; i++)
            {
                ModView v = mods[i];
                string label = v.Local != null ? "OTHER" : v.Addon ? "NEXUS" : "";
                if (label != group)
                {
                    group = label;
                    Pixel.Text(g, label, Sc(14), y + Sc(10), Px(2), Dim);
                    y += Sc(32);
                }
                var r = new Rectangle(1, y, leftW, rowH);
                y += rowH + Sc(2);
                var visible = Rectangle.Intersect(r, listArea);
                if (visible.Height <= 0) continue;
                if (i == sel) { Fill(g, Sel, r); Fill(g, Amber, new Rectangle(1, r.Y, Sc(3), rowH)); }
                else if (visible.Contains(mouse)) Fill(g, Color.FromArgb(24, 24, 24), r);
                var ir = new Rectangle(Sc(14), r.Y + Sc(8), Sc(32), Sc(32));
                Fill(g, Color.FromArgb(29, 29, 29), ir);
                if (v.Icon != null) Pixel.DrawImageCover(g, v.Icon, ir, v.Icon.Width <= 64);
                else Pixel.Sprite(g, Pixel.Tower, ir.X + (ir.Width - 12 * Px(2)) / 2, ir.Y + (ir.Height - 12 * Px(2)) / 2, Px(2), Dim);
                Color nameC = v.Problem != null && !(v.Addon && v.Installed) ? Muted : Txt;
                TextRenderer.DrawText(g, v.Entry.Name, uiBold, new Rectangle(Sc(56), r.Y, leftW - Sc(84), rowH), nameC,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                Fill(g, DotColor(v), new Rectangle(leftW - Sc(22), r.Y + (rowH - Sc(8)) / 2, Sc(8), Sc(8)));
                int idx = i;
                Hit(visible, () => Select(idx));
            }
            g.Clip = clip;
            listMax = Math.Max(0, y + listScroll + Sc(6) - bottom);
            if (listScroll > listMax) { listScroll = listMax; Invalidate(); }
            ScrollBar(g, listArea, listScroll, listMax);

            ModView cur = Current;
            var banner = new Rectangle(leftW + 2, top, W - leftW - 3, Sc(220));
            if (cur == null) return;
            if (cur.Banner != null)
            {
                Image full = cur.Banner;
                Pixel.DrawImageCover(g, full, banner, false);
                if (cur.Addon) Hit(banner, () => { viewer = full; });
            }
            else Pixel.DrawImageCover(g, cur.Placeholder, banner, true);
            using (var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                g.FillRectangle(shade, banner.X, banner.Bottom - Sc(64), banner.Width, Sc(64));
            int px4 = Px(4);
            string name = cur.Entry.Name.ToUpperInvariant();
            while (name.Length > 3 && Pixel.TextWidth(name, px4) > banner.Width - Sc(40)) px4 = Math.Max(Px(2), px4 - 1);
            Pixel.Text(g, name, banner.X + Sc(20), banner.Bottom - Sc(56), px4, Color.FromArgb(244, 242, 234));
            string ver = cur.VersionLine;
            if (!string.IsNullOrEmpty(cur.Entry.Author)) ver += (ver.Length > 0 ? "   ·   " : "") + cur.Entry.Author;
            TextRenderer.DrawText(g, ver, smallFont, new Point(banner.X + Sc(20), banner.Bottom - Sc(22)), Color.FromArgb(185, 183, 174), TextFormatFlags.NoPrefix);

            int ax = banner.X + Sc(20), ay = banner.Bottom + Sc(22);
            PaintDetails(g, cur, ax, ay + Sc(54), bottom, W);
            if (busy) return;
            if (cur.Local != null)
            {
                var one = new List<string> { cur.Local.Name };
                if (!cur.Local.On) { Button(g, "TURN ON", Pixel.Check, ax, ay, true, () => SetLocal(one, true, null)); return; }
                int cw = Chip(g, "ON", ax, ay, Green);
                OutlineButton(g, "TURN OFF", new Rectangle(ax + cw + Sc(12), ay, Sc(28) + Pixel.TextWidth("TURN OFF", Px(2)), Sc(36)), () => SetLocal(one, false, null));
                return;
            }
            if (cur.Addon || cur.Delisted) { PaintAddon(g, cur, ax, ay, W); return; }
            if (cur.Problem != null)
            {
                int w = Chip(g, cur.Problem == "offline" ? "OFFLINE" : cur.Problem.StartsWith("needs a newer") ? "UPDATE LAUNCHER" : "WRONG GAME VERSION", ax, ay, Red);
                if (cur.Problem.StartsWith("needs")) TextRenderer.DrawText(g, cur.Problem, smallFont, new Rectangle(ax + w + Sc(14), ay, Sc(300), Sc(34)), Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (cur.Installed) TrashButton(g, cur, W, ay);
                return;
            }
            bool active = cur.Installed && settings.ActiveMod == cur.Entry.Id;
            if (!cur.Installed) Button(g, "INSTALL", Pixel.Down, ax, ay, true, () => InstallOrActivate(cur));
            else if (cur.HasUpdate) Button(g, "UPDATE", Pixel.Down, ax, ay, true, () => InstallOrActivate(cur));
            else if (!active) Button(g, "ACTIVATE", Pixel.Check, ax, ay, true, () => InstallOrActivate(cur));
            else Chip(g, "ACTIVE", ax, ay, Green);
            if (cur.Installed) TrashButton(g, cur, W, ay);
        }

        // Buttons of Nexus mods (install/remove only, any number can be on) and of delisted mods
        void PaintAddon(Graphics g, ModView v, int x, int y, int W)
        {
            if (v.Installed) TrashButton(g, v, W, y);
            if (v.Delisted) { Chip(g, "NO LONGER LISTED", x, y, Red); return; }
            string action = v.Problem == null && v.Nexus != null ? v.Nexus.Action() : null;
            if (v.Installed && v.WrongPak)
            {
                int bad = action != null ? Button(g, action, Pixel.Down, x, y, true, () => ApplyNexus(v)) : Chip(g, "WRONG GAME VERSION", x, y, Red);
                TextRenderer.DrawText(g, "It can crash the game. Please remove it.", uiFont, new Rectangle(x + bad + Sc(14), y, Sc(320), Sc(36)), Red, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            if (action != null) { Button(g, action, Pixel.Down, x, y, true, () => ApplyNexus(v)); return; }
            if (v.Installed || v.Problem == null)
            {
                bool lost = v.Installed && v.Nexus != null && v.Problem == null && v.Records.Any(r => v.Nexus.Current(r) == null);
                int cw = v.Installed ? Chip(g, "INSTALLED", x, y, Green) + Sc(14) : 0;
                string hint = lost ? "This version is no longer on Nexus" : v.Installed ? null : "Choose a version below";
                if (hint != null)
                    TextRenderer.DrawText(g, hint, uiFont, new Rectangle(x + cw, y, Sc(360), Sc(36)), Amber, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            if (v.Problem == "login")
            {
                if (CanLogin) Button(g, "CONNECT NEXUS", Pixel.Check, x, y, true, () => { showSettings = true; });
                return;
            }
            bool old = v.Problem.StartsWith("needs a newer");
            int w = Chip(g, v.Problem == "offline" ? "OFFLINE" : old ? "UPDATE LAUNCHER" : "NOT AVAILABLE", x, y, Red);
            if (v.Problem != "offline" && !old)
                TextRenderer.DrawText(g, v.Problem, smallFont, new Rectangle(x + w + Sc(14), y, Sc(300), Sc(34)), Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        void LinkText(Graphics g, string label, int x, int y, Rectangle area, string url)
        {
            var r = new Rectangle(x, y, Sc(125), Sc(20));
            var visible = Rectangle.Intersect(r, area);
            TextRenderer.DrawText(g, label, visible.Contains(mouse) ? linkFont : smallFont, r, Muted,
                TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.PreserveGraphicsClipping);
            if (visible.Height > 0) Hit(visible, () => Open(url));
        }

        // Round-ish mark for "one of these", box with a check for "any of these"
        void Mark(Graphics g, int x, int y, bool on, bool single)
        {
            int s = Sc(14), b = Px(2);
            using (var p = new Pen(on ? Amber : Muted, b)) g.DrawRectangle(p, x + b / 2, y + b / 2, s - b, s - b);
            if (!on) return;
            if (single) { Fill(g, Amber, new Rectangle(x + Sc(4), y + Sc(4), s - 2 * Sc(4), s - 2 * Sc(4))); return; }
            Size c = Pixel.SpriteSize(Pixel.Check, Px(1));
            Pixel.Sprite(g, Pixel.Check, x + (s - c.Width) / 2, y + (s - c.Height) / 2, Px(1), Amber);
        }

        // Versions and extras of a Nexus mod, each with the author's notes; returns the next y
        int PaintFiles(Graphics g, ModView v, int x, int y, int w, Rectangle area)
        {
            const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            const TextFormatFlags draw = wrap | TextFormatFlags.PreserveGraphicsClipping;
            NexusState n = v.Nexus;
            int tx = x + Sc(28), tw = w - Sc(28), vw = Sc(110);
            bool anyVersion = n.Offers.Any(n.IsVersion);
            string group = null;
            if (n.Offers.Count > 1)
            {
                foreach (NexusFile file in n.Offers)
                {
                    NexusFile f = file;
                    bool version = n.IsVersion(f), on = n.Selected.Contains(f.Id);
                    string label = version ? "VERSION" : anyVersion ? "EXTRAS" : "FILES";
                    if (label != group)
                    {
                        if (group != null) y += Sc(6);
                        Pixel.Text(g, label, x, y, Px(2), Dim);
                        y += Sc(20);
                        group = label;
                    }
                    int nh = TextRenderer.MeasureText(g, f.Name, uiBold, new Size(tw - vw, 10000), wrap).Height;
                    int dh = f.Description.Length == 0 ? 0 : TextRenderer.MeasureText(g, f.Description, smallFont, new Size(tw - Sc(8), 10000), wrap).Height + Sc(2);
                    var row = new Rectangle(x, y, w, nh + dh + Sc(12));
                    var visible = Rectangle.Intersect(row, area);
                    if (on || visible.Contains(mouse)) Fill(g, on ? Sel : Color.FromArgb(24, 24, 24), row);
                    Mark(g, x + Sc(7), y + Sc(8), on, version);
                    TextRenderer.DrawText(g, f.Name, uiBold, new Rectangle(tx, y + Sc(6), tw - vw, nh), Txt, draw);
                    TextRenderer.DrawText(g, string.IsNullOrEmpty(f.Version) ? "" : "v" + f.Version, smallFont, new Rectangle(x + w - vw, y + Sc(7), vw - Sc(8), Sc(20)), Muted,
                        TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    if (dh > 0) TextRenderer.DrawText(g, f.Description, smallFont, new Rectangle(tx, y + Sc(6) + nh + Sc(2), tw - Sc(8), dh), Muted, draw);
                    if (visible.Height > 0 && !busy) Hit(visible, () => { n.Toggle(f); v.ShowSelected(); });
                    y += row.Height + Sc(3);
                }
                y += Sc(10);
            }
            foreach (InstallRecord r in v.Records)
            {
                NexusFile f = n.Current(r);
                if (r.Picks == null || r.Picks.Count == 0) continue;
                string names = "Installed: " + string.Join(", ", r.Picks.Select(p => p.Substring(p.LastIndexOf('/') + 1)));
                int h = TextRenderer.MeasureText(g, names, smallFont, new Size(w - Sc(70), 10000), wrap).Height;
                TextRenderer.DrawText(g, names, smallFont, new Rectangle(x, y, w - Sc(70), h), Txt, draw);
                var lr = new Rectangle(x + w - Sc(64), y, Sc(64), Sc(20));
                var lv = Rectangle.Intersect(lr, area);
                if (f != null && Direct(v, f))
                {
                    TextRenderer.DrawText(g, "Change", lv.Contains(mouse) ? linkFont : smallFont, lr, Amber, TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    if (lv.Height > 0 && !busy) Hit(lv, () => GetFile(v, f, null, true));
                }
                y += h + Sc(12);
            }
            return y;
        }

        void ScrollBar(Graphics g, Rectangle area, int pos, int max)
        {
            if (max <= 0 || area.Height < Sc(30)) return;
            int h = Math.Max(Sc(20), (int)((long)area.Height * area.Height / (area.Height + max)));
            Fill(g, Color.FromArgb(70, 70, 70), new Rectangle(area.Right - Sc(4), area.Y + (int)((long)(area.Height - h) * pos / max), Sc(3), h));
        }

        // Description and changes (scrollable) with the screenshots below, for any mod state
        void PaintDetails(Graphics g, ModView cur, int x, int y, int bottom, int W)
        {
            Manifest m = cur.Manifest;
            int right = W - Sc(24), tw = Sc(128), th = Sc(72);
            int shotsTop = bottom - Sc(16) - th;
            int maxY = cur.Shots.Count > 0 ? shotsTop - Sc(10) : bottom - Sc(10);
            var area = new Rectangle(x, y, right - x + Sc(10), Math.Max(0, maxY - y));
            const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int ly = y - detailScroll, textW = right - x;
            Region clip = g.Clip;
            g.SetClip(area);

            if (cur.Nexus != null && cur.Problem == null) ly = PaintFiles(g, cur, x, ly, textW, area);
            string desc = cur.Description;
            if (desc.Length > 0)
            {
                int h = TextRenderer.MeasureText(g, desc, uiFont, new Size(textW, 100000), wrap).Height;
                TextRenderer.DrawText(g, desc, uiFont, new Rectangle(x, ly, textW, h), Txt, wrap | TextFormatFlags.PreserveGraphicsClipping);
                ly += h + Sc(14);
            }
            if (m != null && m.Changelog.Count > 0)
            {
                Pixel.Text(g, "CHANGES", x, ly, Px(2), Dim);
                ly += Sc(22);
                foreach (string line in m.Changelog)
                {
                    int h = TextRenderer.MeasureText(g, line, smallFont, new Size(textW - Sc(14), 10000), wrap).Height;
                    Fill(g, Amber, new Rectangle(x, ly + Sc(6), Sc(4), Sc(4)));
                    TextRenderer.DrawText(g, line, smallFont, new Rectangle(x + Sc(14), ly, textW - Sc(14), h), Txt, wrap | TextFormatFlags.PreserveGraphicsClipping);
                    ly += h + Sc(3);
                }
                ly += Sc(4);
            }
            string url = cur.Addon ? NexusApi.ModUrl(cur.Entry.Nexus.ModId) : m == null ? null : m.Notes;
            if (!string.IsNullOrEmpty(url))
            {
                LinkText(g, cur.Addon ? "View on Nexus" : m.Changelog.Count > 0 ? "Full changelog" : "Changelog", x, ly, area, url);
                if (cur.Addon) LinkText(g, "Pictures on Nexus", x + Sc(130), ly, area, url + "?tab=images");
                ly += Sc(22);
            }
            g.Clip = clip;
            detailMax = Math.Max(0, ly + detailScroll - area.Bottom);
            if (detailScroll > detailMax) { detailScroll = detailMax; Invalidate(); }
            ScrollBar(g, area, detailScroll, detailMax);

            int tx = x;
            foreach (Image img in cur.Shots)
            {
                if (tx + tw > right) break;
                var r = new Rectangle(tx, shotsTop, tw, th);
                Fill(g, Color.FromArgb(29, 29, 29), r);
                Pixel.DrawImageCover(g, img, r, false);
                using (var p = new Pen(r.Contains(mouse) ? Amber : Line, Px(1))) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                Image im = img;
                Hit(r, () => { viewer = im; });
                tx += tw + Sc(8);
            }
        }

        // Full view of a screenshot over the main area; click or Esc closes it
        void PaintViewer(Graphics g, int top, int bottom, int W)
        {
            if (viewer == null) return;
            var area = new Rectangle(1, top, W - 2, bottom - top);
            using (var b = new SolidBrush(Color.FromArgb(240, 10, 10, 10))) g.FillRectangle(b, area);
            float s = Math.Min((float)(area.Width - Sc(40)) / viewer.Width, (float)(area.Height - Sc(40)) / viewer.Height);
            int iw = (int)(viewer.Width * s), ih = (int)(viewer.Height * s);
            var ir = new Rectangle(area.X + (area.Width - iw) / 2, area.Y + (area.Height - ih) / 2, iw, ih);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(viewer, ir);
            g.InterpolationMode = InterpolationMode.Default;
            Hit(area, () => { viewer = null; });
        }

        // Game updated while the launcher was open: re-read build/branch when the window gets focus again
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (busy || catalog == null || (DateTime.Now - lastGameCheck).TotalSeconds < 2) return;
            lastGameCheck = DateTime.Now;
            GameInfo gi = Steam.Find(string.IsNullOrEmpty(gameOverride) ? settings.GamePath : gameOverride);
            bool changed = (gi == null) != (game == null) || (gi != null && (gi.Build != game.Build || gi.Branch != game.Branch || gi.Root != game.Root));
            if (!changed) return;
            game = gi;
            foreach (ModView v in mods) if (v.Manifest != null) v.Problem = v.Manifest.Problem(gi);
            status = null;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode != Keys.Escape) return;
            if (dialog != null) { if (dialog.No != null) dialog = null; }
            else viewer = null;
            Invalidate();
        }


        void PaintSettings(Graphics g, int top, int bottom, int W)
        {
            int x = Sc(30), y = top + Sc(24), w = W - Sc(60), rowH = Sc(46);
            string path = game != null ? game.Root : "Not found";
            SettingRow(g, "Game folder", x, y, w, rowH);
            var pr = new Rectangle(x + Sc(180), y, w - Sc(230), rowH);
            TextRenderer.DrawText(g, path, smallFont, pr, game != null ? Muted : Red, TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
            IconBox(g, Pixel.Folder, x + w - Sc(34), y + (rowH - Sc(28)) / 2, PickFolder);
            y += rowH;
            SettingRow(g, "Auto-update", x, y, w, rowH);
            Toggle(g, x + w - Sc(46), y + (rowH - Sc(18)) / 2, settings.AutoUpdate, () => { settings.AutoUpdate = !settings.AutoUpdate; settings.Save(); });
            y += rowH;
            SettingRow(g, "Close on launch", x, y, w, rowH);
            Toggle(g, x + w - Sc(46), y + (rowH - Sc(18)) / 2, settings.CloseOnLaunch, () => { settings.CloseOnLaunch = !settings.CloseOnLaunch; settings.Save(); });
            y += rowH;
            if (CanLogin || Connected)
            {
                SettingRow(g, "Nexus Mods", x, y, w, rowH);
                string account = login != null ? "Confirm in your browser" :
                    Connected ? (settings.NexusName ?? "Connected") + (settings.NexusPremium ? "  ·  Premium" : "") : "Not connected";
                string action = login != null ? "CANCEL" : Connected ? "DISCONNECT" : TestBuild ? "PASTE KEY" : "CONNECT";
                int aw = Sc(150);
#if NEXUS_TEST
                if (!Connected && login == null)
                    OutlineButton(g, "GET KEY", new Rectangle(x + w - 2 * aw - Sc(10), y + (rowH - Sc(30)) / 2, aw, Sc(30)), () => Open("https://www.nexusmods.com/settings/api-keys"));
#endif
                TextRenderer.DrawText(g, account, smallFont, new Rectangle(x + Sc(180), y, w - Sc(190) - aw, rowH), Connected ? Txt : Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                OutlineButton(g, action, new Rectangle(x + w - aw, y + (rowH - Sc(30)) / 2, aw, Sc(30)), ToggleNexus);
                y += rowH;
#if NEXUS_TEST
                if (!Connected && login == null)
                {
                    TextRenderer.DrawText(g, "Click GET KEY, scroll down to the very bottom, copy your Personal API Key, then click PASTE KEY.", smallFont,
                        new Rectangle(x, y + Sc(2), w, Sc(30)), Amber, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    y += Sc(34);
                }
#endif
                SettingRow(g, "Open Nexus links", x, y, w, rowH);
                Toggle(g, x + w - Sc(46), y + (rowH - Sc(18)) / 2, NxmHandler.Enabled(settings), ToggleLinks);
                y += rowH;
            }
            y += Sc(20);
            IconBox(g, Pixel.Back, x, y, () => { showSettings = false; });
            string v = "Launcher " + Catalog.VersionText + (TestBuild ? "  ·  Nexus test" : "");
            if (catalog != null && catalog.LauncherUpdate) v += "  ·  update available";
            var vr = new Rectangle(x + w - Sc(260), bottom - Sc(30), Sc(260), Sc(20));
            TextRenderer.DrawText(g, v, smallFont, vr, Dim, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            if (catalog != null && catalog.LauncherUpdate && !string.IsNullOrEmpty(catalog.LauncherUrl)) Hit(vr, () => Open(catalog.LauncherUrl));
        }

        void PaintBottom(Graphics g, int bottom, int W, int H)
        {
            Fill(g, Bar, new Rectangle(1, bottom, W - 2, H - bottom - 1));
            HLine(g, bottom, 0, W);
            int mid = bottom + (H - bottom) / 2;
            string info = game == null ? "Game not found" : "Build " + (game.Build ?? "?") + (game.Branch != "" ? "  ·  " + game.Branch : "");
            Color infoC = game == null ? Red : Dim;
            if (status != null) { info = status; infoC = statusInfo ? Amber : Red; }
            var ir = new Rectangle(Sc(14), bottom, W / 2 - Sc(40), H - bottom);
            TextRenderer.DrawText(g, info, smallFont, ir, infoC, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            int playW = Sc(150), playX = W - playW - Sc(14);
            if (needAdmin)
            {
                var ar = new Rectangle(playX - Sc(160), mid - Sc(16), Sc(146), Sc(32));
                OutlineButton(g, "RUN AS ADMIN", ar, RestartAsAdmin);
            }
            else if (!busy)
            {
                int sw2 = Sc(24) + Pixel.TextWidth("SAVES", Px(2));
                OutlineButton(g, "SAVES", new Rectangle(playX - sw2 - Sc(14), mid - Sc(17), sw2, Sc(34)), ShowSaves);
            }
            else
            {
                int bx = W / 2 - Sc(20), bw = playX - Sc(24) - bx, seg = 20, gap = Px(2);
                int sw = (bw - gap * (seg - 1)) / seg;
                for (int i = 0; i < seg; i++)
                {
                    bool on = progress >= 0 ? i < progress * seg : ((Environment.TickCount / 90) % seg) == i;
                    Fill(g, on ? Amber : Color.FromArgb(32, 32, 32), new Rectangle(bx + i * (sw + gap), mid - Sc(4), sw, Sc(8)));
                }
            }
            var pr = new Rectangle(playX, mid - Sc(19), playW, Sc(38));
            AmberBox(g, pr, !busy);
            int px3 = Px(3);
            Size ps = Pixel.SpriteSize(Pixel.Play, px3);
            int tw = ps.Width + Sc(10) + Pixel.TextWidth("PLAY", px3);
            int sx = pr.X + (pr.Width - tw) / 2;
            Color ink = busy ? Color.FromArgb(90, 70, 20) : Color.FromArgb(26, 19, 0);
            Pixel.Sprite(g, Pixel.Play, sx, pr.Y + (pr.Height - ps.Height) / 2, px3, ink);
            Pixel.Text(g, "PLAY", sx + ps.Width + Sc(10), pr.Y + (pr.Height - 7 * px3) / 2, px3, ink);
            if (!busy) Hit(pr, PlayGame);
        }

        // ------------------------------------------------------------------ widgets

        Color DotColor(ModView v)
        {
            if (v.Local != null) return v.Local.On ? Green : Dim;
            if (v.Installed && v.WrongPak) return Red;
            if (v.Addon && v.Installed && !v.Delisted) return v.Problem == null && v.HasUpdate ? Amber : Green;
            if (v.Problem != null) return v.Installed ? Red : Color.FromArgb(70, 40, 38);
            if (!v.Installed) return Dim;
            if (v.HasUpdate) return Amber;
            return settings.ActiveMod == v.Entry.Id ? Green : Muted;
        }

        void AmberBox(Graphics g, Rectangle r, bool enabled)
        {
            bool hover = enabled && r.Contains(mouse);
            Fill(g, enabled ? (hover ? AmberLight : Amber) : Color.FromArgb(120, 90, 20), r);
            int b = Px(2);
            using (var p = new Pen(enabled ? AmberLight : Color.FromArgb(140, 110, 40), b))
                g.DrawRectangle(p, r.X + b / 2, r.Y + b / 2, r.Width - b, r.Height - b);
            if (enabled)
            {
                Fill(g, AmberDark, new Rectangle(r.X + b, r.Bottom - b - Px(3), r.Width - 2 * b, Px(3)));
                Fill(g, AmberDark, new Rectangle(r.Right - b - Px(3), r.Y + b, Px(3), r.Height - 2 * b));
            }
        }

        int Button(Graphics g, string label, string[] icon, int x, int y, bool amber, Action a)
        {
            int px = Px(2);
            Size isz = Pixel.SpriteSize(icon, px);
            int w = Sc(28) + isz.Width + Sc(8) + Pixel.TextWidth(label, px), h = Sc(36);
            var r = new Rectangle(x, y, w, h);
            AmberBox(g, r, true);
            Color ink = Color.FromArgb(26, 19, 0);
            Pixel.Sprite(g, icon, x + Sc(14), y + (h - isz.Height) / 2, px, ink);
            Pixel.Text(g, label, x + Sc(14) + isz.Width + Sc(8), y + (h - 7 * px) / 2, px, ink);
            Hit(r, a);
            return w;
        }

        int Chip(Graphics g, string label, int x, int y, Color c)
        {
            int px = Px(2), w = Sc(24) + Pixel.TextWidth(label, px), h = Sc(36);
            using (var p = new Pen(c, Px(2))) g.DrawRectangle(p, x + Px(1), y + Px(1), w - Px(2), h - Px(2));
            Pixel.Text(g, label, x + Sc(12), y + (h - 7 * px) / 2, px, c);
            return w;
        }

        void OutlineButton(Graphics g, string label, Rectangle r, Action a)
        {
            bool hover = r.Contains(mouse);
            using (var p = new Pen(hover ? Amber : Dim, Px(2))) g.DrawRectangle(p, r.X + Px(1), r.Y + Px(1), r.Width - Px(2), r.Height - Px(2));
            int px = Px(2);
            Pixel.Text(g, label, r.X + (r.Width - Pixel.TextWidth(label, px)) / 2, r.Y + (r.Height - 7 * px) / 2, px, hover ? Amber : Txt);
            Hit(r, a);
        }

        void TrashButton(Graphics g, ModView v, int W, int y)
        {
            bool armed = DateTime.Now < removeArmedUntil;
            int h = Sc(36);
            if (armed)
            {
                int px = Px(2), w = Sc(24) + Pixel.TextWidth("REMOVE?", px);
                var r = new Rectangle(W - Sc(24) - w, y, w, h);
                Chip(g, "REMOVE?", r.X, r.Y, Red);
                Hit(r, () => Remove(v));
            }
            else
            {
                var r = new Rectangle(W - Sc(24) - h, y, h, h);
                int px = Px(2);
                Size s = Pixel.SpriteSize(Pixel.Trash, px);
                Pixel.Sprite(g, Pixel.Trash, r.X + (h - s.Width) / 2, r.Y + (h - s.Height) / 2, px, r.Contains(mouse) ? Red : Dim);
                Hit(r, () => Remove(v));
            }
        }

        static bool IsDiscord(string url)
        {
            return url != null && (url.StartsWith("https://discord.gg/", StringComparison.OrdinalIgnoreCase) ||
                                   url.StartsWith("https://discord.com/invite/", StringComparison.OrdinalIgnoreCase));
        }

        void IconButton(Graphics g, string[] icon, int cx, int titleH, Action a)
        {
            IconButton(g, icon, cx, titleH, a, Txt);
        }

        void IconButton(Graphics g, string[] icon, int cx, int titleH, Action a, Color hoverColor)
        {
            int px = Px(2);
            Size s = Pixel.SpriteSize(icon, px);
            var r = new Rectangle(cx - Sc(13), 1, Sc(26), titleH - 2);
            bool hover = r.Contains(mouse);
            if (hover) Fill(g, Color.FromArgb(32, 32, 32), r);
            Pixel.Sprite(g, icon, r.X + (r.Width - s.Width) / 2, (titleH - s.Height) / 2, px, hover ? hoverColor : Muted);
            Hit(r, a);
        }

        void IconBox(Graphics g, string[] icon, int x, int y, Action a)
        {
            var r = new Rectangle(x, y, Sc(34), Sc(28));
            bool hover = r.Contains(mouse);
            using (var p = new Pen(hover ? Amber : Dim, Px(2))) g.DrawRectangle(p, r.X + Px(1), r.Y + Px(1), r.Width - Px(2), r.Height - Px(2));
            int px = Px(2);
            Size s = Pixel.SpriteSize(icon, px);
            Pixel.Sprite(g, icon, r.X + (r.Width - s.Width) / 2, r.Y + (r.Height - s.Height) / 2, px, hover ? Amber : Txt);
            Hit(r, a);
        }

        void SettingRow(Graphics g, string label, int x, int y, int w, int h)
        {
            TextRenderer.DrawText(g, label, uiFont, new Rectangle(x, y, Sc(180), h), Txt, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            HLine(g, y + h - 1, x, x + w);
        }

        void Toggle(Graphics g, int x, int y, bool on, Action a)
        {
            var r = new Rectangle(x, y, Sc(40), Sc(18));
            using (var p = new Pen(on ? Amber : Dim, Px(2))) g.DrawRectangle(p, r.X + Px(1), r.Y + Px(1), r.Width - Px(2), r.Height - Px(2));
            int k = Sc(10);
            Fill(g, on ? Amber : Color.FromArgb(110, 110, 110), new Rectangle(on ? r.Right - k - Sc(4) : r.X + Sc(4), r.Y + (r.Height - k) / 2, k, k));
            Hit(r, a);
        }

        static void Fill(Graphics g, Color c, Rectangle r) { using (var b = new SolidBrush(c)) g.FillRectangle(b, r); }
        static void HLine(Graphics g, int y, int x0, int x1) { using (var p = new Pen(Line)) g.DrawLine(p, x0, y, x1, y); }
        static void VLine(Graphics g, int x, int y0, int y1) { using (var p = new Pen(Line)) g.DrawLine(p, x, y0, x, y1); }

        static void Open(string url)
        {
            if (url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                try { Process.Start(url); } catch (Exception) { }
        }
    }
}
