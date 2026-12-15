using System;
using System.Threading.Tasks;
using Xunit;

namespace NowPlaying.Tests
{
    public sealed class ReleaseYearLookupTests
    {
        private const string SearchJson =
            "{\"data\":[" +
            "{\"title\":\"Praise The Lord (Da Shine) (feat. Skepta)\"," +
            "\"artist\":{\"name\":\"A$AP Rocky\"}," +
            "\"album\":{\"id\":64182182,\"title\":\"TESTING\"}}," +
            "{\"title\":\"Unrelated Song\",\"artist\":{\"name\":\"Nobody\"}," +
            "\"album\":{\"id\":1,\"title\":\"Nothing\"}}" +
            "]}";

        private static TrackInfo Track(string title = "Praise The Lord (Da Shine) (feat. Skepta)",
            string artist = "A$AP Rocky", string album = "TESTING")
        {
            return new TrackInfo
            {
                HasSession = true,
                Title = title,
                Artist = artist,
                Album = album
            };
        }

        private static string SingleCandidateJson(string title, string artist, string album, string id = "1")
        {
            return "{\"data\":[{\"title\":\"" + title + "\",\"artist\":{\"name\":\"" + artist + "\"}," +
                   "\"album\":{\"id\":" + id + ",\"title\":\"" + album + "\"}}]}";
        }

        [Theory]
        [InlineData("2018-05-25", 2018)]
        [InlineData("1999", 1999)]
        [InlineData("1900-01-01", 1900)]
        [InlineData("2018-12-31", 2018)]
        public void ParseDateYear_ReadsFourDigitYear(string date, int expected)
        {
            Assert.Equal(expected, ReleaseYearLookup.ParseDateYear(date));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("20")]
        [InlineData("201")]
        [InlineData("abcd-01-01")]
        [InlineData(" 2018-01-01")]
        [InlineData("1899-12-31")]
        public void ParseDateYear_RejectsInvalidYears(string date)
        {
            Assert.Null(ReleaseYearLookup.ParseDateYear(date));
        }

        [Fact]
        public void ParseDateYear_AcceptsNextYearRelativeToTheSuppliedNowButNotLater()
        {
            var utcNow = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);

            Assert.Equal(2027, ReleaseYearLookup.ParseDateYear("2027-01-01", utcNow));
            Assert.Null(ReleaseYearLookup.ParseDateYear("2028-01-01", utcNow));
        }

        [Fact]
        public void ParseDateYear_CrossesTheNewYearBoundaryWithoutUsingTheWallClock()
        {
            var beforeNewYear = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
            var afterNewYear = new DateTime(2027, 1, 1, 0, 0, 1, DateTimeKind.Utc);

            Assert.Equal(2027, ReleaseYearLookup.ParseDateYear("2027-06-01", beforeNewYear));
            Assert.Null(ReleaseYearLookup.ParseDateYear("2028-06-01", beforeNewYear));
            Assert.Equal(2027, ReleaseYearLookup.ParseDateYear("2027-06-01", afterNewYear));
            Assert.Equal(2028, ReleaseYearLookup.ParseDateYear("2028-06-01", afterNewYear));
        }

        [Fact]
        public void ParseAlbumYear_ReadsReleaseDate()
        {
            const string json = "{\"title\":\"TESTING\",\"release_date\":\"2018-05-25\"}";

            Assert.Equal(2018, ReleaseYearLookup.ParseAlbumYear(json));
        }

        [Fact]
        public void ParseAlbumYear_ReadsNumericReleaseDate()
        {
            const string json = "{\"title\":\"TESTING\",\"release_date\":2018}";

            Assert.Equal(2018, ReleaseYearLookup.ParseAlbumYear(json));
        }

        [Fact]
        public void ParseAlbumYear_UsesTheSuppliedNowForFutureDates()
        {
            const string json = "{\"title\":\"Album\",\"release_date\":\"2027-01-01\"}";
            var endOf2026 = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
            var in2025 = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);

            Assert.Equal(2027, ReleaseYearLookup.ParseAlbumYear(json, endOf2026));
            Assert.Null(ReleaseYearLookup.ParseAlbumYear(json, in2025));
        }

        [Theory]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("{\"title\":\"TESTING\"}")]
        [InlineData("{\"release_date\":\"unknown\"}")]
        public void ParseAlbumYear_ReturnsNullForMissingOrInvalidDate(string json)
        {
            Assert.Null(ReleaseYearLookup.ParseAlbumYear(json));
        }

        [Fact]
        public void FindAlbumId_ReturnsNumericAlbumIdAsString()
        {
            Assert.Equal("64182182", ReleaseYearLookup.FindAlbumId(SearchJson, Track()));
        }

        [Fact]
        public void FindAlbumId_RejectsUnrelatedTrack()
        {
            Assert.Null(ReleaseYearLookup.FindAlbumId(SearchJson, Track("Other Song", "Other Artist")));
        }

        [Fact]
        public void FindAlbumId_RejectsWrongAlbum()
        {
            Assert.Null(ReleaseYearLookup.FindAlbumId(SearchJson, Track(album: "Wrong Album")));
        }

        [Fact]
        public void FindAlbumId_RejectsWrongArtist()
        {
            Assert.Null(ReleaseYearLookup.FindAlbumId(SearchJson, Track(artist: "Wrong Artist")));
        }

        [Fact]
        public void FindAlbumId_AcceptsTrackWhenAlbumIsUnknown()
        {
            Assert.Equal("64182182", ReleaseYearLookup.FindAlbumId(SearchJson, Track(album: "")));
        }

        [Fact]
        public void FindAlbumId_AcceptsARowWithoutAnAlbumTitle()
        {
            string json = SingleCandidateJson("Song", "Artist", "", "8");

            Assert.Equal("8", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_NormalizesCasePunctuationAndDiacritics()
        {
            const string json =
                "{\"data\":[{\"title\":\"Beyoncé\",\"artist\":{\"name\":\"Beyoncé\"}," +
                "\"album\":{\"id\":99,\"title\":\"Lemonade\"}}]}";

            Assert.Equal("99", ReleaseYearLookup.FindAlbumId(json, Track("beyonce", "BEYONCE", "LEMONADE")));
        }

        [Fact]
        public void FindAlbumId_MatchesArtistlessTrackByTitle()
        {
            Assert.Equal("64182182", ReleaseYearLookup.FindAlbumId(SearchJson, Track(artist: "", album: "TESTING")));
            Assert.Equal("64182182", ReleaseYearLookup.FindAlbumId(SearchJson, Track(artist: "", album: "")));
        }

        [Fact]
        public void FindAlbumId_ForArtistlessTrackDoesNotAwardArtistScore()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song (Remastered)\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":1,\"title\":\"Album\"}}," +
                "{\"title\":\"Song (Live)\",\"artist\":{\"name\":\"\"}," +
                "\"album\":{\"id\":2,\"title\":\"Album\"}}" +
                "]}";

            // Both candidates match the title and album; neither may earn an artist bonus when the
            // local track has no artist, so the first acceptable candidate still wins the tie.
            Assert.Equal("1", ReleaseYearLookup.FindAlbumId(json, Track("Song", "", "Album")));
        }

        [Fact]
        public void FindAlbumId_ForUnknownAlbumDoesNotAwardAlbumScore()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song (Remastered)\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":1,\"title\":\"Some Album\"}}," +
                "{\"title\":\"Song (Live)\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":2,\"title\":\"\"}}" +
                "]}";

            // An empty wanted album is a wildcard, and an empty candidate album must not score.
            Assert.Equal("1", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "")));
        }

        [Fact]
        public void FindAlbumId_MatchesExactShortTitleAndArtist()
        {
            string json = SingleCandidateJson("Up", "Us", "Album", "7");

            Assert.Equal("7", ReleaseYearLookup.FindAlbumId(json, Track("Up", "Us", "Album")));
        }

        [Theory]
        [InlineData("I", "I Will Always Love You")]
        [InlineData("Up", "Up in the Air")]
        [InlineData("Us", "Use Somebody")]
        [InlineData("Art", "Heart")]
        [InlineData("Song", "Songs")]
        [InlineData("Song", "Songbird")]
        public void FindAlbumId_RejectsShortOrPartialTitleMatches(string wantedTitle, string candidateTitle)
        {
            string json = SingleCandidateJson(candidateTitle, "Artist", "Album");

            Assert.Null(ReleaseYearLookup.FindAlbumId(json, Track(wantedTitle, "Artist", "Album")));
        }

        [Theory]
        [InlineData("Us", "Usher")]
        [InlineData("Art", "Artist")]
        [InlineData("The", "The Weeknd")]
        public void FindAlbumId_RejectsShortArtistSubstringMatches(string wantedArtist, string candidateArtist)
        {
            string json = SingleCandidateJson("Song", candidateArtist, "Album");

            Assert.Null(ReleaseYearLookup.FindAlbumId(json, Track("Song", wantedArtist, "Album")));
        }

        [Theory]
        [InlineData("Song (Live)", "Song")]
        [InlineData("Song", "Song (Remastered 2011)")]
        [InlineData("Song (feat. Guest)", "Song")]
        [InlineData("Praise The Lord (Da Shine) (feat. Skepta)", "Praise The Lord (Da Shine)")]
        public void FindAlbumId_AcceptsTitleAnnotations(string wantedTitle, string candidateTitle)
        {
            string json = SingleCandidateJson(candidateTitle, "Artist", "Album", "5");

            Assert.Equal("5", ReleaseYearLookup.FindAlbumId(json, Track(wantedTitle, "Artist", "Album")));
        }

        [Theory]
        [InlineData("Artist feat. Guest", "Artist")]
        [InlineData("Artist", "Artist feat. Guest")]
        [InlineData("A$AP Rocky, Skepta", "A$AP Rocky")]
        public void FindAlbumId_AcceptsArtistFeatureSuffixes(string wantedArtist, string candidateArtist)
        {
            string json = SingleCandidateJson("Song", candidateArtist, "Album", "6");

            Assert.Equal("6", ReleaseYearLookup.FindAlbumId(json, Track("Song", wantedArtist, "Album")));
        }

        [Fact]
        public void FindAlbumId_AcceptsAnnotatedAlbumWhenTitleAndArtistMatch()
        {
            string json = SingleCandidateJson("Song", "Artist", "Album (Deluxe Edition)", "9");

            Assert.Equal("9", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_PrefersTheBestScoringCandidate()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song (Live)\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":1,\"title\":\"Album\"}}," +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":2,\"title\":\"Album\"}}" +
                "]}";

            Assert.Equal("2", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_PrefersAnExactTitleOverAnAnnotatedTitleWithBetterArtistAndAlbum()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song (Live)\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":1,\"title\":\"Album\"}}," +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist feat. Guest\"}," +
                "\"album\":{\"id\":2,\"title\":\"Album (Deluxe)\"}}" +
                "]}";

            Assert.Equal("2", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_PrefersAnExactArtistOverAnExactAlbum()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist feat. Guest\"}," +
                "\"album\":{\"id\":1,\"title\":\"Album\"}}," +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":2,\"title\":\"Album (Deluxe)\"}}" +
                "]}";

            Assert.Equal("2", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_PrefersAnExactAlbumOverAnAnnotatedAlbum()
        {
            const string json =
                "{\"data\":[" +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":1,\"title\":\"Album (Deluxe)\"}}," +
                "{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"id\":2,\"title\":\"Album\"}}" +
                "]}";

            Assert.Equal("2", ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("{\"data\":{}}")]
        [InlineData("{\"data\":[]}")]
        [InlineData("{\"data\":[null]}")]
        [InlineData("{\"data\":[{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}}]}")]
        public void FindAlbumId_ReturnsNullForUnusableResults(string json)
        {
            Assert.Null(ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Fact]
        public void FindAlbumId_IgnoresRowsWithoutAlbumId()
        {
            const string json =
                "{\"data\":[{\"title\":\"Song\",\"artist\":{\"name\":\"Artist\"}," +
                "\"album\":{\"title\":\"Album\"}}]}";

            Assert.Null(ReleaseYearLookup.FindAlbumId(json, Track("Song", "Artist", "Album")));
        }

        [Theory]
        [InlineData("Song", "Artist", "Song Artist")]
        [InlineData("  Song  ", "  Artist  ", "Song Artist")]
        [InlineData("Song", null, "Song")]
        [InlineData("Song", "   ", "Song")]
        [InlineData(null, null, "")]
        [InlineData(null, "Artist", "")]
        [InlineData("", "Artist", "")]
        [InlineData("  ", "Artist", "")]
        [InlineData("!!!", "Artist", "")]
        public void BuildSearchQuery_UsesTheTitleAndAnOptionalArtist(string title, string artist, string expected)
        {
            Assert.Equal(expected, ReleaseYearLookup.BuildSearchQuery(new TrackInfo
            {
                Title = title,
                Artist = artist
            }));
        }

        [Fact]
        public void BuildSearchQuery_WithNullInfoReturnsEmpty()
        {
            Assert.Equal(string.Empty, ReleaseYearLookup.BuildSearchQuery(null));
        }

        [Fact]
        public async Task LookupAsync_WhenDisabledReturnsNullWithoutNetwork()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = false })
            {
                Assert.Null(await lookup.LookupAsync(Track(), TestContext.Current.CancellationToken));
            }
        }

        [Fact]
        public async Task LookupAsync_WhenThereIsNoSessionReturnsNullWithoutNetwork()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = true })
            {
                Assert.Null(await lookup.LookupAsync(TrackInfo.Empty(), TestContext.Current.CancellationToken));
            }
        }

        [Fact]
        public async Task LookupAsync_WithNullInfoReturnsNull()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = true })
            {
                Assert.Null(await lookup.LookupAsync(null, TestContext.Current.CancellationToken));
            }
        }

        [Fact]
        public void Begin_TracksOneInFlightLookupPerKey()
        {
            using (var lookup = new ReleaseYearLookup())
            {
                Assert.True(lookup.Begin("song"));
                Assert.False(lookup.Begin("song"));
                lookup.End("song");
                Assert.True(lookup.Begin("song"));
                lookup.End("song");
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Begin_RejectsEmptyKeys(string key)
        {
            using (var lookup = new ReleaseYearLookup())
            {
                Assert.False(lookup.Begin(key));
            }
        }

        [Fact]
        public void End_IgnoresEmptyKeys()
        {
            using (var lookup = new ReleaseYearLookup())
            {
                lookup.End(null);
                lookup.End(string.Empty);
            }
        }
    }
}
