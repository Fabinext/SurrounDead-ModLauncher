// SurrounDead Mod Launcher - finds paks that were made for another engine version (they crash the game on loading).
// Every cooked asset starts with a tag and a format number (UE 5.3: -8, UE 5.6: -9). The number is compared with the
// game's own pak, so this keeps working after engine updates. No pak index is needed: plain and Oodle data keep the
// first bytes readable, zlib blocks are unpacked just far enough. Unreadable paks count as fine.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace SDModLauncher
{
    static class PakCheck
    {
        const int Chunk = 4 << 20, Overlap = 4096, MaxHits = 60, MaxTries = 5000;
        const long MaxBytes = 64L << 20;

        public static bool Enabled = true;      // catalog.json: "check_paks"

        static readonly Dictionary<string, List<int>> cache = new Dictionary<string, List<int>>();

        static string PaksDir(string root) { return Path.Combine(root, @"SurrounDead\Content\Paks"); }

        static bool IsTag(byte[] b, int i)
        {
            return b[i] == 0xC1 && b[i + 1] == 0x83 && b[i + 2] == 0x2A && b[i + 3] == 0x9E;
        }

        static void Add(List<int> found, byte[] b, int i, ref int hits)
        {
            int v = BitConverter.ToInt32(b, i + 4);
            if (v > -5 || v < -30) return;
            hits++;
            if (!found.Contains(v)) found.Add(v);
        }

        // Asset format numbers inside a pak (empty = could not be read)
        public static List<int> Formats(Stream s)
        {
            var found = new List<int>();
            var buf = new byte[Chunk + Overlap];
            var head = new byte[8];
            int keep = 0, hits = 0, tries = 0;
            long total = 0;
            while (total < MaxBytes && hits < MaxHits)
            {
                int len = keep, n;
                while (len < buf.Length && (n = s.Read(buf, len, buf.Length - len)) > 0) len += n;
                bool last = len < buf.Length;
                int end = last ? len - 8 : len - Overlap;
                for (int i = 0; i < end && hits < MaxHits; i++)
                {
                    if (buf[i] == 0xC1) { if (IsTag(buf, i)) Add(found, buf, i, ref hits); }
                    else if (buf[i] == 0x78 && (0x7800 + buf[i + 1]) % 31 == 0 && (buf[i + 1] & 0x20) == 0 && tries < MaxTries)
                    {
                        tries++;
                        if (Inflate(buf, i + 2, Math.Min(Overlap, len - i) - 2, head) && IsTag(head, 0)) Add(found, head, 0, ref hits);
                    }
                }
                if (last) break;
                total += Chunk;
                Buffer.BlockCopy(buf, len - Overlap, buf, 0, Overlap);
                keep = Overlap;
            }
            return found;
        }

        static bool Inflate(byte[] b, int start, int length, byte[] head)
        {
            try
            {
                using (var ms = new MemoryStream(b, start, length))
                using (var z = new DeflateStream(ms, CompressionMode.Decompress))
                {
                    int got = 0, n;
                    while (got < head.Length && (n = z.Read(head, got, head.Length - got)) > 0) got += n;
                    return got == head.Length;
                }
            }
            catch (InvalidDataException) { return false; }
        }

        static List<int> Formats(string file)
        {
            var fi = new FileInfo(file);
            string key = file.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            lock (cache)
            {
                List<int> f;
                if (cache.TryGetValue(key, out f)) return f;
            }
            List<int> result;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) result = Formats(fs);
            lock (cache) cache[key] = result;
            return result;
        }

        static bool IsGamePak(string file)
        {
            string n = Path.GetFileName(file).ToLowerInvariant();
            return n.StartsWith("surroundead-") || n.StartsWith("pakchunk") || n.StartsWith("global");
        }

        // Format number of the installed game, 0 = unknown (then nothing is reported)
        public static int Game(string root)
        {
            if (!Enabled || !Directory.Exists(PaksDir(root))) return 0;
            try
            {
                string pak = Directory.GetFiles(PaksDir(root), "*.pak").Where(IsGamePak).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                List<int> f0 = pak == null ? new List<int>() : Formats(pak);
                return f0.Count == 1 ? f0[0] : 0;
            }
            catch (IOException) { return 0; }
        }

        static bool Wrong(List<int> formats, int game) { return game != 0 && formats.Any(f => f != game); }

        public static bool Wrong(Stream pak, string root)
        {
            int game = Game(root);
            return game != 0 && Wrong(Formats(pak), game);
        }

        public static bool Wrong(string file, string root)
        {
            int game = Game(root);
            try { return game != 0 && File.Exists(file) && Wrong(Formats(file), game); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Every mod pak that does not fit the game, also those that were installed by hand
        public static List<string> Bad(string root)
        {
            var list = new List<string>();
            if (Game(root) == 0) return list;
            foreach (string f in Directory.GetFiles(PaksDir(root), "*.pak", SearchOption.AllDirectories))
            {
                bool inRoot = Path.GetDirectoryName(f).Equals(PaksDir(root), StringComparison.OrdinalIgnoreCase);
                if (!(inRoot && IsGamePak(f)) && Wrong(f, root)) list.Add(f);
            }
            return list;
        }
    }
}
