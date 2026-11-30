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
        public void ParseDateYear_AcceptsNextYearButNotLater()
        {
            int nextYear = DateTime.UtcNow.Year + 1;
            int laterYear = nextYear + 1;

            Assert.Equal(nextYear, ReleaseYearLookup.ParseDateYear(nextYear + "-01-01"));
            Assert.Null(ReleaseYearLookup.ParseDateYear(laterYear + "-01-01"));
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
        public void FindAlbumId_AcceptsTrackWhenAlbumIsUnknown()
        {
            Assert.Equal("64182182", ReleaseYearLookup.FindAlbumId(SearchJson, Track(album: "")));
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
        [InlineData(null, null, " ")]
        public void BuildSearchQuery_CombinesTitleAndArtist(string title, string artist, string expected)
        {
            Assert.Equal(expected, ReleaseYearLookup.BuildSearchQuery(new TrackInfo
            {
                Title = title,
                Artist = artist
            }));
        }

        [Fact]
        public async Task LookupAsync_WhenDisabledReturnsNullWithoutNetwork()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = false })
            {
                Assert.Null(await lookup.LookupAsync(Track()));
            }
        }

        [Fact]
        public async Task LookupAsync_WhenThereIsNoSessionReturnsNullWithoutNetwork()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = true })
            {
                Assert.Null(await lookup.LookupAsync(TrackInfo.Empty()));
            }
        }

        [Fact]
        public async Task LookupAsync_WithNullInfoReturnsNull()
        {
            using (var lookup = new ReleaseYearLookup { Enabled = true })
            {
                Assert.Null(await lookup.LookupAsync(null));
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
