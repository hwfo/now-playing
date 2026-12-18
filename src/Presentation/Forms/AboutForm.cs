using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Serilog;
using NowPlaying.Infrastructure.Windows;
using NowPlaying.Presentation.Controls;
using NowPlaying.Presentation.Tray;
using WinFormsApplication = System.Windows.Forms.Application;

namespace NowPlaying.Presentation.Forms
{
    // The about box is the one place that answers "what is this app, which version is it
    // running, and where is the project?". The project links use the same dark theme as the
    // settings dialog so the two windows do not look like they belong to different apps.
    internal sealed class AboutForm : Form
    {
        internal const string RepositoryUrl = "https://github.com/hwfo/now-playing";

        internal static readonly string[] LinkUrls =
        {
            RepositoryUrl,
            RepositoryUrl + "/releases",
            RepositoryUrl + "/blob/master/PRIVACY.md",
            RepositoryUrl + "/blob/master/LICENSE"
        };

        private static readonly string[] LinkTexts =
        {
            "GitHub repository",
            "Releases and changelog",
            "Privacy policy",
            "License (MIT)"
        };

        private readonly Image _icon;

        public AboutForm() : this(0)
        {
        }

        // simulatedDpi is a test seam: zero lays the dialog out for the real display, while a
        // value such as 144 or 192 lays it out for that simulated display DPI. Layout stays
        // suspended until every control exists so WinForms scales the dialog and its children
        // together; assigning AutoScaleDimensions before adding the controls scaled the form
        // but left the controls at their unscaled 96-DPI coordinates.
        internal AboutForm(int simulatedDpi)
        {
            SuspendLayout();
            Text = "About Now Playing";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(480, 422);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = Theme.AutoScaleDimensionsFor(simulatedDpi, CurrentAutoScaleDimensions);

            _icon = LoadApplicationImage();

            var picture = new PictureBox
            {
                Location = new Point(24, 24),
                Size = new Size(64, 64),
                SizeMode = PictureBoxSizeMode.StretchImage,
                BackColor = Theme.Background,
                Image = _icon
            };

            var heading = MakeLabel("Now Playing", Theme.HeadingFont, Theme.Text, 100, 24, 354, 36);
            var version = MakeLabel(VersionLine(WinFormsApplication.ProductVersion), Theme.BodyFont, Theme.Accent,
                100, 60, 354, 20);
            var tagline = MakeLabel("Spotify now-playing tray app for Windows", Theme.SmallFont, Theme.Muted,
                100, 82, 354, 20);

            var separator = MakeSeparator(24, 118, 432);

            var description = MakeLabel(
                "Shows the track that is playing on any Spotify device \u2014 the desktop app, the web " +
                "player or your phone \u2014 with album art, playback controls, Liked Songs and playlists. " +
                "It lives in the notification area and stays out of the way.",
                Theme.SmallFont, Theme.Text, 24, 132, 432, 64);

            var facts = MakeLabel("Windows 10 / 11  \u00B7  .NET 10  \u00B7  No analytics or telemetry",
                Theme.TinyFont, Theme.Faint, 24, 200, 432, 18);

            var linksHeading = MakeLabel("LINKS", Theme.SectionFont, Theme.Text, 24, 242, 432, 22);

            Controls.Add(picture);
            Controls.Add(heading);
            Controls.Add(version);
            Controls.Add(tagline);
            Controls.Add(separator);
            Controls.Add(description);
            Controls.Add(facts);
            Controls.Add(linksHeading);

            for (int i = 0; i < LinkTexts.Length; i++)
            {
                Controls.Add(MakeLink(LinkTexts[i], LinkUrls[i], 24, 266 + i * 26));
            }

            var footerSeparator = MakeSeparator(24, 366, 432);
            var copyright = MakeLabel(CopyrightLine(), Theme.TinyFont, Theme.Faint, 24, 380, 300, 18);

            var closeButton = MakeButton("Close", 102);
            closeButton.Location = new Point(354, 374);
            closeButton.Click += delegate { Close(); };

            Controls.Add(footerSeparator);
            Controls.Add(copyright);
            Controls.Add(closeButton);
            ResumeLayout(false);

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.EnableDarkTitleBar(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _icon != null)
            {
                _icon.Dispose();
            }
            base.Dispose(disposing);
        }

        // The informational version carries the commit hash after a '+'; the about box shows
        // the version a user recognizes, without the build metadata.
        internal static string FormatVersion(string productVersion)
        {
            if (string.IsNullOrWhiteSpace(productVersion)) return string.Empty;
            string value = productVersion.Trim();
            int metadata = value.IndexOf('+');
            if (metadata >= 0) value = value.Substring(0, metadata);
            if (value.Length > 1 && (value[0] == 'v' || value[0] == 'V')) value = value.Substring(1);
            return value.Trim();
        }

        internal static string VersionLine(string productVersion)
        {
            string version = FormatVersion(productVersion);
            return version.Length == 0 ? "Version unknown" : "Version " + version;
        }

        private static string CopyrightLine()
        {
            try
            {
                var attribute = typeof(AboutForm).Assembly
                    .GetCustomAttribute<AssemblyCopyrightAttribute>();
                if (attribute != null && !string.IsNullOrWhiteSpace(attribute.Copyright))
                {
                    return attribute.Copyright + "  \u00B7  MIT licensed";
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read About copyright metadata");
            }
            return "MIT licensed";
        }

        private static Image LoadApplicationImage()
        {
            try
            {
                using (Icon icon = TrayIconFactory.LoadApplicationIcon())
                using (var sized = new Icon(icon, new Size(64, 64)))
                {
                    return sized.ToBitmap();
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not render the About application icon");
                return null;
            }
        }

        private LinkLabel MakeLink(string text, string url, int x, int y)
        {
            var link = new LinkLabel
            {
                Text = text + " \u2197",
                Location = new Point(x, y),
                Size = new Size(432, 22),
                Font = Theme.SmallFont,
                LinkColor = Theme.Accent,
                ActiveLinkColor = Color.White,
                VisitedLinkColor = Theme.Accent,
                BackColor = Color.Transparent,
                Tag = url
            };
            link.LinkClicked += delegate { OpenLink(url); };
            return link;
        }

        private void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not open the About link at {Url}", url);
                MessageBox.Show(this, "Could not open the link.\n\n" + ex.Message,
                    "Now Playing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static Label MakeLabel(string text, Font font, Color color,
            int x, int y, int width, int height)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, height),
                Font = font,
                ForeColor = color,
                BackColor = Color.Transparent,
                AutoSize = false
            };
        }

        private static Label MakeSeparator(int x, int y, int width)
        {
            return new Label
            {
                Location = new Point(x, y),
                Size = new Size(width, 1),
                BackColor = Theme.Border,
                AutoSize = false
            };
        }

        private static Button MakeButton(string text, int width)
        {
            var button = new Button
            {
                Text = text,
                Size = new Size(width, 34),
                FlatStyle = FlatStyle.Flat,
                Font = Theme.SmallFont,
                BackColor = Color.FromArgb(36, 36, 36),
                ForeColor = Theme.Text,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = Theme.Border;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 48, 48);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(56, 56, 56);
            return button;
        }
    }
}
