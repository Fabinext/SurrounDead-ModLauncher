// SurrounDead Mod Launcher - rar and 7z support through the archive library that is part of Windows
// (archiveint.dll = libarchive, the same one Explorer and tar.exe use). No extra program, no unpacking to disk:
// the files are copied into a zip, so every check of the installer works the same for all formats.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;

namespace SDModLauncher
{
    static class Archive
    {
        const long MaxBytes = 8L << 30;
        const int MaxFiles = 20000;
        const int Eof = 1, Ok = 0, Retry = -10, Warn = -20;

        // Lower-case extension with the dot; never throws on odd names
        public static string Ext(string name)
        {
            name = name ?? "";
            int dot = name.LastIndexOf('.');
            return dot < 0 || dot < name.LastIndexOfAny(new[] { '/', '\\' }) ? "" : name.Substring(dot).ToLowerInvariant();
        }

        public static bool Supported(string fileName)
        {
            string e = Ext(fileName);
            return e == ".zip" || e == ".rar" || e == ".7z";
        }

        // By content, not by name: "zip", "rar", "7z" or null
        public static string TypeOf(string path)
        {
            var b = new byte[8];
            using (FileStream fs = File.OpenRead(path)) fs.Read(b, 0, b.Length);
            if (b[0] == 'P' && b[1] == 'K' && (b[2] == 3 || b[2] == 5)) return "zip";
            if (b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!' && b[4] == 0x1A && b[5] == 7) return "rar";
            if (b[0] == '7' && b[1] == 'z' && b[2] == 0xBC && b[3] == 0xAF && b[4] == 0x27 && b[5] == 0x1C) return "7z";
            return null;
        }

        public static void ToZip(string source, string zip)
        {
            string type = TypeOf(source);
            if (type == null || type == "zip") throw new InstallError("This file type is not supported");
            try { Convert(source, zip, type); }
            catch (DllNotFoundException) { throw new InstallError("This Windows version cannot open " + type + " files"); }
            catch (EntryPointNotFoundException) { throw new InstallError("This Windows version cannot open " + type + " files"); }
        }

        static void Convert(string source, string zip, string type)
        {
            IntPtr a = archive_read_new();
            if (a == IntPtr.Zero) throw new InstallError("The archive could not be opened");
            try
            {
                // only the formats we need, and no filters (those could start other programs)
                if (type == "7z") Check(a, archive_read_support_format_7zip(a));
                else
                {
                    Check(a, archive_read_support_format_rar(a));
                    Check(a, archive_read_support_format_rar5(a));
                }
                Check(a, archive_read_open_filename_w(a, source, (UIntPtr)65536));

                var buf = new byte[1 << 18];
                long total = 0;
                int count = 0;
                using (ZipArchive z = ZipFile.Open(zip, ZipArchiveMode.Create))
                    while (true)
                    {
                        IntPtr entry;
                        int r = archive_read_next_header(a, out entry);
                        if (r == Eof) break;
                        if (r == Retry) continue;
                        if (r != Warn) Check(a, r);
                        if ((archive_entry_filetype(entry) & 0xF000) != 0x8000) continue;        // folders, links, devices
                        if (archive_entry_hardlink_w(entry) != IntPtr.Zero) continue;
                        string name = Marshal.PtrToStringUni(archive_entry_pathname_w(entry));
                        if (string.IsNullOrEmpty(name)) throw new InstallError("The archive contains an unreadable file name");
                        if (++count > MaxFiles) throw new InstallError("The archive contains too many files");

                        long size = 0;
                        using (Stream s = z.CreateEntry(name.Replace('\\', '/'), CompressionLevel.NoCompression).Open())
                            while (true)
                            {
                                long n = archive_read_data(a, buf, (UIntPtr)buf.Length).ToInt64();
                                if (n == 0) break;
                                if (n == Retry) continue;
                                if (n < 0) throw Error(a);      // also wrong checksums and encrypted files
                                size += n;
                                total += n;
                                if (total > MaxBytes) throw new InstallError("The archive is too large");
                                s.Write(buf, 0, (int)n);
                            }
                        if (archive_entry_size_is_set(entry) != 0 && archive_entry_size(entry) != size)
                            throw new InstallError("The archive is damaged");
                    }
                if (count == 0) throw new InstallError("Mod archive is empty");
            }
            finally { archive_read_free(a); }
        }

        static void Check(IntPtr a, int result) { if (result != Ok && result != Warn) throw Error(a); }

        static InstallError Error(IntPtr a)
        {
            string text = Marshal.PtrToStringAnsi(archive_error_string(a));
            return new InstallError("The archive could not be unpacked" + (string.IsNullOrEmpty(text) ? "" : " (" + text + ")"));
        }

        // Loaded from System32 only, never from the launcher's own folder
        const string Dll = "archiveint.dll";
        const DllImportSearchPath Sys = DllImportSearchPath.System32;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern IntPtr archive_read_new();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_free(IntPtr a);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_support_format_7zip(IntPtr a);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_support_format_rar(IntPtr a);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_support_format_rar5(IntPtr a);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_open_filename_w(IntPtr a, string file, UIntPtr blockSize);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_read_next_header(IntPtr a, out IntPtr entry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern IntPtr archive_read_data(IntPtr a, [Out] byte[] buffer, UIntPtr size);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern IntPtr archive_error_string(IntPtr a);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern IntPtr archive_entry_pathname_w(IntPtr entry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern IntPtr archive_entry_hardlink_w(IntPtr entry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern ushort archive_entry_filetype(IntPtr entry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern int archive_entry_size_is_set(IntPtr entry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Sys)] static extern long archive_entry_size(IntPtr entry);
    }
}
