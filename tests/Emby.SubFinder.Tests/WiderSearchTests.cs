using Emby.SubFinder.Core;
using Xunit;

namespace Emby.SubFinder.Tests;

/// <summary>1.0.2: a second search by title only, any year, when the first finds nothing usable; apostrophes in titles.</summary>
public sealed class WiderSearchTests : IDisposable
{
    private readonly TempFolder _dir = new();
    private readonly ListLogger _log = new();
    private readonly FinderStateFile _state = new();
    private readonly DownloadRecord _record;
    private readonly FakeSource _own = new(Accounts.Own);
    private readonly List<CueTime> _cues = Film.Cues(150, 3);

    public WiderSearchTests() { _record = new DownloadRecord(_dir.Path, new TestJsonSerializer()); }

    public void Dispose() => _dir.Dispose();

    private VideoRef Movie(string name, int year) => new()
    {
        Path = _dir.File(name + " (" + year + ").mkv"), Name = name, Year = year, ImdbId = "tt1", RuntimeMs = _cues[^1].EndMs + 60_000
    };

    private async Task Run(params VideoRef[] videos)
    {
        var finder = new SubtitleFinder(new List<SourceBudget> { new(_own, 20) }, _record, _state, new FinderSettings(), _log, "subfinder-test.txt")
        {
            ReadSpeech = (_, _) => Task.FromResult<(SpeechTrack, string)>((Film.Speech(_cues), null)),
            Pause = _ => Task.CompletedTask,
            UtcNow = () => new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc)
        };
        await finder.Run(videos, _ => new List<string> { "eng" }, null, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Nothing_found_by_id_then_the_title_search_finds_it_under_another_year()
    {
        var video = Movie("Multiverse", 2021);
        _own.OfferByTitle(video.Path, "9", "Multiverse.2019.1080p.WEB-DL", Film.Srt(_cues));
        await Run(video);
        Assert.Single(_own.TitleSearched);
        Assert.Equal(new[] { "9" }, _own.Downloads);
        Assert.True(File.Exists(Path.ChangeExtension(video.Path, null) + ".eng.srt"));
    }

    [Fact]
    public async Task The_title_search_is_not_asked_when_the_first_search_has_something_usable()
    {
        var video = Movie("Alpha", 2020);
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay", srt: Film.Srt(_cues));
        _own.OfferByTitle(video.Path, "2", "Alpha.2020.720p");
        await Run(video);
        Assert.Empty(_own.TitleSearched);
        Assert.Equal(new[] { "1" }, _own.Downloads);
    }

    [Fact]
    public async Task The_title_search_still_turns_down_other_titles_and_years_too_far_off()
    {
        var video = Movie("Multiverse", 2021);
        _own.OfferByTitle(video.Path, "1", "Multiverse.2015.DVDRip");
        _own.OfferByTitle(video.Path, "2", "Some.Other.Film.2021.1080p");
        await Run(video);
        Assert.Empty(_own.Downloads);
    }

    [Fact]
    public async Task Episodes_get_no_title_search()
    {
        var ep = new VideoRef { Path = _dir.File("Show S01E01.mkv"), IsEpisode = true, SeriesName = "Show", Season = 1, Episode = 1, SeriesImdbId = "tt2" };
        await Run(ep);
        Assert.Empty(_own.TitleSearched);
    }

    [Theory]
    [InlineData("The.Hitmans.Bodyguard.2017.720p.BluRay.X264-AMIABLE", "The Hitman's Bodyguard")]
    [InlineData("The Hitman\u2019s Bodyguard (2017)", "The Hitman's Bodyguard")]
    [InlineData("Ocean's.Eleven.2001.1080p", "Ocean\u2019s Eleven")]
    public void An_apostrophe_in_the_title_does_not_make_it_another_title(string release, string title)
    {
        Assert.Null(HashMatchTitle.WhyNotMovie(release, title, null));
    }

    [Theory]
    [InlineData("Multiverse", 2019L, true)]          // Emby: Multiverse 2021 under another IMDB id
    [InlineData("multiverse", null, true)]
    [InlineData("Doctor Strange in the Multiverse of Madness", 2022L, false)]
    [InlineData("Multiverse", 2015L, false)]
    public void The_wider_search_takes_only_the_same_film(string title, long? year, bool same)
    {
        Assert.Equal(same, OpenSubtitlesSource.SameFilm(title, year, new VideoRef { Name = "Multiverse", Year = 2021 }));
    }

    [Theory]
    [InlineData("Obsession", 2026L, "Obsession", 2025, true)]  // Emby's id tt37740234, OpenSubtitles' tt37287335
    [InlineData("The King's Man", 2021L, "The Kings Man", 2021, true)]
    [InlineData("Obsession", 1976L, "Obsession", 2025, false)]
    public void Same_film_ignores_case_the_and_apostrophes(string title, long? year, string videoName, int videoYear, bool same)
    {
        Assert.Equal(same, OpenSubtitlesSource.SameFilm(title, year, new VideoRef { Name = videoName, Year = videoYear }));
    }

    [Fact]
    public void Only_the_wider_search_allows_two_years_either_way()
    {
        Assert.NotNull(HashMatchTitle.WhyNotMovie("Multiverse.2019.1080p", "Multiverse", 2021));
        Assert.Null(HashMatchTitle.WhyNotMovie("Multiverse.2019.1080p", "Multiverse", 2021, yearSlack: 2));
        Assert.NotNull(HashMatchTitle.WhyNotMovie("Multiverse.2018.1080p", "Multiverse", 2021, yearSlack: 2));
    }
}
