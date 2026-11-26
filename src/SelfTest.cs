using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NowPlaying
{
    internal static class SelfTest
    {
        private static readonly List<string> Lines = new List<string>();

        public static int Run()
        {
            int failures = 0;
            int total = 0;
            Lines.Clear();

            Check("PKCE challenge matches RFC 7636 vector", ref total, ref failures,
                SpotifyClient.CreateCodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") ==
                "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");

            string verifier = SpotifyClient.CreateCodeVerifier();
            Check("PKCE verifier length is in range", ref total, ref failures,
                verifier.Length >= 43 && verifier.Length <= 128,
                "length=" + verifier.Length);

            var query = SpotifyClient.ParseQuery("?code=abc%2F123&state=xyz&empty=");
            Check("OAuth query parser decodes values", ref total, ref failures,
                query.Count == 3 && query["code"] == "abc/123" && query["state"] == "xyz",
                "count=" + query.Count);

            Check("Release year parses ISO date", ref total, ref failures,
                ReleaseYearLookup.ParseDateYear("2018-05-25") == 2018);
            Check("Release year rejects impossible dates", ref total, ref failures,
                ReleaseYearLookup.ParseDateYear("nope") == null);

            Check("Artist/title normalization", ref total, ref failures,
                Theme.Normalize("A$AP Rocky") == "aap rocky",
                Theme.Normalize("A$AP Rocky"));

            Check("Tooltip truncation", ref total, ref failures,
                Theme.Truncate("abcdefghij", 6) == "abcde\u2026");

            string authorizeUrl = SpotifyClient.BuildAuthorizeUrl("client123", "challenge123", "state123");
            Check("Authorize URL contains PKCE and scopes", ref total, ref failures,
                authorizeUrl.Contains("code_challenge=challenge123") &&
                authorizeUrl.Contains("code_challenge_method=S256") &&
                authorizeUrl.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A8765%2Fcallback") &&
                authorizeUrl.Contains("user-read-currently-playing") &&
                authorizeUrl.Contains("user-modify-playback-state"));

            var info = new TrackInfo
            {
                HasSession = true,
                Title = "Praise The Lord (Da Shine) (feat. Skepta)",
                Artist = "A$AP Rocky, Skepta",
                Album = "TESTING"
            };

            const string spotifyJson =
                "{\"is_playing\":true,\"progress_ms\":43000,\"device\":{\"name\":\"Phone\"}," +
                "\"actions\":{\"disallows\":{\"skipping_next\":true}}," +
                "\"item\":{\"name\":\"Praise The Lord (Da Shine) (feat. Skepta)\",\"duration_ms\":200000," +
                "\"artists\":[{\"name\":\"A$AP Rocky\"},{\"name\":\"Skepta\"}]," +
                "\"album\":{\"name\":\"TESTING\",\"release_date\":\"2018-05-25\"," +
                "\"images\":[{\"url\":\"https://i.scdn.co/image/abc\",\"width\":640,\"height\":640}]}}}";
            var parsed = SpotifyClient.ParseNowPlaying(spotifyJson);
            Check("Spotify API response parses playback metadata", ref total, ref failures,
                parsed != null && parsed.Year == 2018 && parsed.Album == "TESTING" &&
                parsed.CoverUrl == "https://i.scdn.co/image/abc" && parsed.Artist.Contains("A$AP Rocky") &&
                parsed.IsPlaying && parsed.DeviceName == "Phone" && !parsed.CanSkipNext &&
                Math.Abs(parsed.Progress - 0.215) < 0.001,
                parsed == null ? "track=null" : "year=" + parsed.Year + " album=" + parsed.Album +
                " image=" + parsed.CoverUrl + " artist=" + parsed.Artist +
                " device=" + parsed.DeviceName + " progress=" + parsed.Progress);

            const string deezerSearch =
                "{\"data\":[{\"title\":\"Praise The Lord (Da Shine) (feat. Skepta)\"," +
                "\"artist\":{\"name\":\"A$AP Rocky\"}," +
                "\"album\":{\"id\":64182182,\"title\":\"TESTING\"}}]}";
            string albumId = ReleaseYearLookup.FindAlbumId(deezerSearch, info);
            Check("Deezer search finds the matching album", ref total, ref failures, albumId == "64182182",
                "id=" + (albumId ?? "null"));

            const string deezerAlbum = "{\"title\":\"TESTING\",\"release_date\":\"2018-05-25\"}";
            int? deezerYear = ReleaseYearLookup.ParseAlbumYear(deezerAlbum);
            Check("Deezer album parses release year", ref total, ref failures, deezerYear == 2018,
                "year=" + (deezerYear.HasValue ? deezerYear.Value.ToString() : "null"));

            var wrongInfo = new TrackInfo
            {
                HasSession = true,
                Title = "Completely Different Song",
                Artist = "Nobody",
                Album = "Nothing"
            };
            Check("Deezer rejects unrelated matches", ref total, ref failures,
                ReleaseYearLookup.FindAlbumId(deezerSearch, wrongInfo) == null);

            Console.WriteLine();
            Console.WriteLine(total - failures + "/" + total + " checks passed.");
            Console.Out.Flush();
            WriteReport(total, failures);
            return failures == 0 ? 0 : 1;
        }

        private static void WriteReport(int total, int failures)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "nowplaying-selftest.txt");
                Lines.Add(string.Empty);
                Lines.Add(total - failures + "/" + total + " checks passed.");
                File.WriteAllLines(path, Lines.ToArray(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static void Check(string name, ref int total, ref int failures, bool condition, string detail = null)
        {
            total++;
            string line;
            if (condition)
            {
                line = "[PASS] " + name;
            }
            else
            {
                failures++;
                line = "[FAIL] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " (" + detail + ")");
            }
            Lines.Add(line);
            Console.WriteLine(line);
        }
    }

#if SELFTEST
    internal static class SelfTestRunner
    {
        [STAThread]
        private static int Main()
        {
            return SelfTest.Run();
        }
    }
#endif
}
