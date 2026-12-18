using System;
using System.IO;
using System.Windows.Forms;
using NowPlaying.Application.Startup;
using NowPlaying.Core;
using NowPlaying.Infrastructure.Media;
using NowPlaying.Infrastructure.Spotify;
using NowPlaying.Infrastructure.Storage;
using NowPlaying.Presentation.Controls;
using NowPlaying.Presentation.Forms;
using WinFormsApplication = System.Windows.Forms.Application;
using NowPlaying.Properties;

namespace NowPlaying.Hosting
{
    internal sealed class DiagnosticCommands(Lazy<ConfigLoadResult> settings)
    {
        public void Run(StartupOptions options)
        {
            switch (options.Mode)
            {
                case StartupMode.Preview:
                    RenderPreview(options.OutputPath, options.Sample, options.LookupYear,
                        options.ForcePlaying, options.UseApi);
                    break;
                case StartupMode.Compare:
                    WriteComparison(options.OutputPath);
                    break;
                case StartupMode.SettingsPreview:
                    RenderSettingsPreview(options.OutputPath);
                    break;
                case StartupMode.AboutPreview:
                    RenderAboutPreview(options.OutputPath);
                    break;
            }
        }

        private void RenderPreview(string path, bool sample, bool lookupYear, bool forcePlaying, bool useApi)
        {
            var config = settings.Value.Config;
            using var cache = new MediaCache();
            TrackInfo info;
            string source;
            using (var spotify = new SpotifyClient(config, cache))
            {
                if (useApi && spotify.IsConnected)
                {
                    info = spotify.GetNowPlayingAsync().GetAwaiter().GetResult();
                    if (info == null) info = TrackInfo.Empty();
                    source = "api";
                }
                else
                {
                    info = new MediaSessionReader().ReadAsync().GetAwaiter().GetResult();
                    source = "windows-media-session";
                }
            }

            if (lookupYear && info.HasSession && !info.Year.HasValue && source != "api")
            {
                using (var lookup = new ReleaseYearLookup { Enabled = true })
                {
                    info.Year = lookup.LookupAsync(info).GetAwaiter().GetResult();
                }
            }
            if (forcePlaying && info.HasSession)
            {
                info.IsPlaying = true;
                info.Progress = Math.Max(0.35, info.Progress);
            }
            if (sample)
            {
                info.HasSession = true;
                info.Source = "api";
                info.Title = "Praise The Lord (Da Shine) (feat. Skepta)";
                info.Artist = "A$AP Rocky, Skepta";
                info.Album = "TESTING";
                info.Year = 2018;
                info.IsPlaying = true;
                info.Progress = 0.43;
            }

            using (var form = new NowPlayingForm(config))
            {
                form.CreateControl();
                form.UpdateTrack(info);
                form.SetLibraryState(true, true, true);
                form.SetLikeState(false);
                form.Show();
                WinFormsApplication.DoEvents();

                using (var captured = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(captured, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    using (var output = new System.Drawing.Bitmap(form.Width, form.Height,
                               System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var graphics = System.Drawing.Graphics.FromImage(output))
                    {
                        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        graphics.Clear(System.Drawing.Color.Transparent);
                        float scale = form.DeviceDpi / 96f;
                        using (var clip = Theme.RoundedRect(
                                   new System.Drawing.RectangleF(0, 0, form.Width, form.Height), 15f * scale))
                        {
                            graphics.SetClip(clip);
                            graphics.DrawImage(captured, 0, 0);
                        }
                        output.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }

                string details = "source=" + source + Environment.NewLine +
                                 "session=" + info.HasSession + Environment.NewLine +
                                 "title=" + info.Title + Environment.NewLine +
                                 "artist=" + info.Artist + Environment.NewLine +
                                 "album=" + info.Album + Environment.NewLine +
                                 "year=" + (info.Year.HasValue ? info.Year.Value.ToString() : "null") + Environment.NewLine +
                                 "device=" + info.DeviceName + Environment.NewLine +
                                 "playing=" + info.IsPlaying + Environment.NewLine +
                                 "canPlayPause=" + info.CanTogglePlayPause + Environment.NewLine +
                                 "canPrevious=" + info.CanSkipPrevious + Environment.NewLine +
                                 "canNext=" + info.CanSkipNext + Environment.NewLine +
                                 "coverBytes=" + (info.CoverBytes == null ? 0 : info.CoverBytes.Length) + Environment.NewLine +
                                 "form=" + form.Width + "x" + form.Height;
                File.WriteAllText(Path.ChangeExtension(path, ".txt"), details);
                form.Hide();
            }
        }

        private void WriteComparison(string path)
        {
            var config = settings.Value.Config;
            using var cache = new MediaCache();
            TrackInfo apiInfo = null;
            TrackInfo localInfo = new MediaSessionReader().ReadAsync().GetAwaiter().GetResult();
            bool connected;
            using (var spotify = new SpotifyClient(config, cache))
            {
                connected = spotify.IsConnected;
                if (connected)
                {
                    apiInfo = spotify.GetNowPlayingAsync().GetAwaiter().GetResult();
                }
            }

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("spotifyConnected=" + connected);
            builder.AppendLine("api=" + Describe(apiInfo));
            builder.AppendLine("local=" + Describe(localInfo));
            File.WriteAllText(path, builder.ToString());
        }

        private static string Describe(TrackInfo info)
        {
            if (info == null) return "null";
            return "session=" + info.HasSession +
                   " | title=" + info.Title +
                   " | artist=" + info.Artist +
                   " | album=" + info.Album +
                   " | year=" + (info.Year.HasValue ? info.Year.Value.ToString() : "null") +
                   " | playing=" + info.IsPlaying +
                   " | device=" + info.DeviceName +
                   " | coverUrl=" + info.CoverUrl +
                   " | coverBytes=" + (info.CoverBytes == null ? 0 : info.CoverBytes.Length);
        }

        private void RenderSettingsPreview(string path)
        {
            var config = settings.Value.Config;
            using (var spotify = new SpotifyClient(config))
            using (var form = new SettingsForm(config, spotify, delegate { }, delegate { }))
            {
                SaveFormPreview(form, path);
            }
        }

        private static void RenderAboutPreview(string path)
        {
            using (var form = new AboutForm())
            {
                SaveFormPreview(form, path);
            }
        }

        private static void SaveFormPreview(Form form, string path)
        {
            form.CreateControl();
            form.Show();
            WinFormsApplication.DoEvents();
            using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            form.Hide();
        }
    }
}
