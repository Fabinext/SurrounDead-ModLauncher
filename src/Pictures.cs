// SurrounDead Mod Launcher - picture decoding. PNG and JPG through GDI+, WebP through the decoder that is part of
// Windows (Nexus sends every picture as WebP, whatever the link says). Types are detected by content, not by name.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using Wpf = System.Windows.Media;
using WpfImaging = System.Windows.Media.Imaging;

namespace SDModLauncher
{
    static class Pictures
    {
        const long MaxPixels = 50000000;

        static bool IsWebP(byte[] b)
        {
            return b.Length > 16 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';
        }

        public static bool Supported(byte[] b)
        {
            bool png = b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
            bool jpg = b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;
            return png || jpg || IsWebP(b);
        }

        // Scaled down to maxWidth; null when the picture cannot be shown
        public static Bitmap Decode(byte[] b, int maxWidth)
        {
            if (!Supported(b)) return null;
            try
            {
                if (IsWebP(b)) return WebP(b, maxWidth);
                using (var ms = new MemoryStream(b))
                using (Image img = Image.FromStream(ms))
                    return img.Width <= maxWidth ? new Bitmap(img)
                        : new Bitmap(img, maxWidth, Math.Max(1, (int)((long)img.Height * maxWidth / img.Width)));
            }
            catch (Exception) { return null; }      // damaged, or a Windows without the WebP decoder
        }

        // Own method, so these parts of Windows are only loaded when there is a WebP picture
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Bitmap WebP(byte[] b, int maxWidth)
        {
            using (var ms = new MemoryStream(b))
            {
                WpfImaging.BitmapSource src = WpfImaging.BitmapDecoder.Create(ms, WpfImaging.BitmapCreateOptions.PreservePixelFormat,
                    WpfImaging.BitmapCacheOption.OnLoad).Frames[0];
                if ((long)src.PixelWidth * src.PixelHeight > MaxPixels) return null;
                if (src.PixelWidth > maxWidth)
                {
                    double k = (double)maxWidth / src.PixelWidth;
                    src = new WpfImaging.TransformedBitmap(src, new Wpf.ScaleTransform(k, k));
                }
                src = new WpfImaging.FormatConvertedBitmap(src, Wpf.PixelFormats.Bgra32, null, 0);
                var bmp = new Bitmap(src.PixelWidth, src.PixelHeight, PixelFormat.Format32bppArgb);
                BitmapData d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { src.CopyPixels(System.Windows.Int32Rect.Empty, d.Scan0, d.Stride * d.Height, d.Stride); }
                finally { bmp.UnlockBits(d); }
                return bmp;
            }
        }
    }
}
