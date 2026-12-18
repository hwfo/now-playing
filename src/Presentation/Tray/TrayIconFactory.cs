using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using NowPlaying.Infrastructure.Diagnostics;
using NowPlaying.Infrastructure.Windows;
using NowPlaying.Presentation.Controls;

namespace NowPlaying.Presentation.Tray
{
    internal static class TrayIconFactory
    {
        public static Icon CreateDefault()
        {
            using (var bitmap = new Bitmap(64, 64))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                var bounds = new RectangleF(2, 2, 60, 60);
                using (var path = Theme.RoundedRect(bounds, 15))
                using (var brush = new LinearGradientBrush(bounds, Color.FromArgb(35, 235, 110),
                           Color.FromArgb(19, 180, 80), 55f))
                {
                    graphics.FillPath(brush, path);
                }

                using (var font = new Font("Segoe UI Symbol", 31f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(Color.FromArgb(10, 35, 18)))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.DrawString("\u266B", font, brush, bounds, format);
                }

                return CreateIcon(bitmap);
            }
        }

        public static Icon CreateAlbum(byte[] coverBytes, bool playing)
        {
            using (var bitmap = new Bitmap(64, 64))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.Clear(Color.Transparent);

                var bounds = new RectangleF(2, 2, 60, 60);
                using (var path = Theme.RoundedRect(bounds, 12))
                {
                    using (var image = Decode(coverBytes))
                    {
                        if (image != null)
                        {
                            var state = graphics.Save();
                            graphics.SetClip(path, CombineMode.Intersect);
                            DrawCover(graphics, image, bounds);
                            graphics.Restore(state);
                        }
                        else
                        {
                            using (var brush = new SolidBrush(Color.FromArgb(40, 40, 40)))
                            {
                                graphics.FillPath(brush, path);
                            }
                        }
                    }

                    if (!playing)
                    {
                        using (var overlay = new SolidBrush(Color.FromArgb(135, 0, 0, 0)))
                        using (var clip = Theme.RoundedRect(bounds, 12))
                        {
                            graphics.FillPath(overlay, clip);
                        }
                        using (var brush = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                        {
                            graphics.FillRectangle(brush, 24, 22, 6, 20);
                            graphics.FillRectangle(brush, 35, 22, 6, 20);
                        }
                    }
                    else
                    {
                        using (var pen = new Pen(Theme.Accent, 3f))
                        using (var clip = Theme.RoundedRect(bounds, 12))
                        {
                            graphics.DrawPath(pen, clip);
                        }
                    }
                }

                return CreateIcon(bitmap);
            }
        }

        public static Icon LoadApplicationIcon()
        {
            try
            {
                var icon = Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
                if (icon != null) return icon;
                Serilog.Log.Warning("No application icon could be extracted; using the default tray icon");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Could not extract the application icon; using the default tray icon");
            }
            return CreateDefault();
        }

        private static void DrawCover(Graphics g, Image image, RectangleF bounds)
        {
            float scale = Math.Max(bounds.Width / image.Width, bounds.Height / image.Height);
            float width = image.Width * scale;
            float height = image.Height * scale;
            float x = bounds.X + (bounds.Width - width) / 2f;
            float y = bounds.Y + (bounds.Height - height) / 2f;
            g.DrawImage(image, x, y, width, height);
        }

        private static Image Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var stream = new MemoryStream(bytes))
                using (var image = Image.FromStream(stream))
                {
                    var result = new Bitmap(image);
                    Warnings.ResetCategory("decode");
                    return result;
                }
            }
            catch (Exception ex)
            {
                Warnings.Warn("decode", "Could not decode the tray album cover", ex);
                return null;
            }
        }

        private static Icon CreateIcon(Bitmap bitmap)
        {
            IntPtr handle = bitmap.GetHicon();
            try
            {
                using (var temporary = Icon.FromHandle(handle))
                {
                    return (Icon)temporary.Clone();
                }
            }
            finally
            {
                if (NativeMethods.DestroyIcon(handle))
                    Warnings.ResetCategory("icon cleanup");
                else
                {
                    int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                    Warnings.LogOnce("icon cleanup|" + error,
                        () => Serilog.Log.Warning("Could not clean up a tray icon handle (Win32 error {Error})", error));
                }
            }
        }

        private static readonly LogThrottle Warnings = new LogThrottle();
    }
}
