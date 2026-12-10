using System;
using System.Threading;
using System.Windows.Forms;
using Serilog;

namespace NowPlaying
{
    internal static class Program
    {
        private const string MutexName = @"Local\NowPlaying.SingleInstance";
        private const string ShowEventName = @"Local\NowPlaying.Show";
        private const string SettingsEventName = @"Local\NowPlaying.Settings";

        internal static TrayAppContext Context;

        [STAThread]
        private static void Main(string[] args)
        {
            Logging.Initialize();
            try
            {
                MainCore(args);
            }
            finally
            {
                Logging.Shutdown();
            }
        }

        private static void MainCore(string[] args)
        {
            int previewIndex = Array.IndexOf(args, "--preview");
            if (previewIndex >= 0)
            {
                string previewPath = previewIndex + 1 < args.Length
                    ? args[previewIndex + 1]
                    : System.IO.Path.Combine(AppContext.BaseDirectory, "preview.png");
                RenderPreview(previewPath,
                    Array.IndexOf(args, "--sample") >= 0,
                    Array.IndexOf(args, "--year") >= 0,
                    Array.IndexOf(args, "--playing") >= 0,
                    Array.IndexOf(args, "--api") >= 0);
                return;
            }

            int compareIndex = Array.IndexOf(args, "--compare");
            if (compareIndex >= 0)
            {
                string comparePath = compareIndex + 1 < args.Length
                    ? args[compareIndex + 1]
                    : System.IO.Path.Combine(AppContext.BaseDirectory, "compare.txt");
                WriteComparison(comparePath);
                return;
            }

            int settingsPreviewIndex = Array.IndexOf(args, "--settings-preview");
            if (settingsPreviewIndex >= 0)
            {
                string settingsPath = settingsPreviewIndex + 1 < args.Length
                    ? args[settingsPreviewIndex + 1]
                    : System.IO.Path.Combine(AppContext.BaseDirectory, "settings.png");
                RenderSettingsPreview(settingsPath);
                return;
            }

            int aboutPreviewIndex = Array.IndexOf(args, "--about-preview");
            if (aboutPreviewIndex >= 0)
            {
                string aboutPath = aboutPreviewIndex + 1 < args.Length
                    ? args[aboutPreviewIndex + 1]
                    : System.IO.Path.Combine(AppContext.BaseDirectory, "about.png");
                RenderAboutPreview(aboutPath);
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    SignalExisting(args);
                    return;
                }

                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    Log.Fatal(e.Exception, "Unhandled UI exception");
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    Log.Fatal(e.ExceptionObject as Exception, "Unhandled application exception");
                };

                bool show = Array.IndexOf(args, "--show") >= 0;
                bool settings = Array.IndexOf(args, "--settings") >= 0;

                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                using (var settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsEventName))
                {
                    var listener = new Thread(delegate()
                    {
                        var handles = new WaitHandle[] { showEvent, settingsEvent };
                        while (true)
                        {
                            int index = WaitHandle.WaitAny(handles);
                            TrayAppContext context = Context;
                            if (context != null)
                            {
                                context.SignalShow(index == 1);
                            }
                        }
                    });
                    listener.IsBackground = true;
                    listener.Name = "NowPlaying second-instance listener";
                    listener.Start();

                    var context = new TrayAppContext(show, settings);
                    Context = context;
                    Application.Run(context);
                    Context = null;
                }
            }
        }

        private static void RenderPreview(string path, bool sample, bool lookupYear, bool forcePlaying, bool useApi)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            var cache = new MediaCache();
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
                // The preview shows the card as a connected account sees it.
                form.SetLibraryState(true, true, true);
                form.SetLikeState(false);
                form.Show();
                Application.DoEvents();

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
                System.IO.File.WriteAllText(System.IO.Path.ChangeExtension(path, ".txt"), details);
                form.Hide();
            }
        }

        private static void WriteComparison(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            var cache = new MediaCache();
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
            System.IO.File.WriteAllText(path, builder.ToString());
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

        private static void RenderSettingsPreview(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var config = AppConfig.Load();
            using (var spotify = new SpotifyClient(config))
            using (var form = new SettingsForm(config, spotify, delegate { }, delegate { }))
            {
                form.CreateControl();
                form.Show();
                Application.DoEvents();
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Hide();
            }
        }

        private static void RenderAboutPreview(string path)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var form = new AboutForm())
            {
                form.CreateControl();
                form.Show();
                Application.DoEvents();
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                form.Hide();
            }
        }

        private static void SignalExisting(string[] args)
        {
            bool settings = Array.IndexOf(args, "--settings") >= 0;
            string name = settings ? SettingsEventName : ShowEventName;
            for (int attempt = 0; attempt < 15; attempt++)
            {
                try
                {
                    using (var handle = EventWaitHandle.OpenExisting(name))
                    {
                        handle.Set();
                        return;
                    }
                }
                catch
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}
