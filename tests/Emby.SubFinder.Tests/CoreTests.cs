using Emby.SubFinder.Core;
using Xunit;

namespace Emby.SubFinder.Tests;

public class MiniJsonTests
{
    [Fact]
    public void Reads_nested_values_and_tolerates_missing_ones()
    {
        var json = Json.Parse("{\"data\":[{\"id\":\"9\",\"attributes\":{\"download_count\":1234,\"hearing_impaired\":false,\"ratings\":7.5,\"fps\":\"23.976\"," +
                              "\"release\":\"A \\\"quoted\\\" name\\u00e9\",\"files\":[{\"file_id\":77}],\"nothing\":null}}],\"total\":1}");
        var a = json["data"][0]["attributes"];
        Assert.Equal(1234, a["download_count"].Whole);
        Assert.False(a["hearing_impaired"].Flag);
        Assert.Equal(7.5, a["ratings"].Number);
        Assert.Equal(23.976, a["fps"].Number);
        Assert.Equal("A \"quoted\" nameé", a["release"].Text);
        Assert.Equal(77, a["files"][0]["file_id"].Whole);
        Assert.True(a["nothing"].Exists);
        Assert.True(a["nothing"].IsNull);
        Assert.False(a["missing"]["deeper"][3].Exists);
        Assert.Null(a["missing"].Text);
        Assert.Empty(json["total"].Items);
    }

    [Theory]
    [InlineData("<html>502 Bad Gateway</html>")]
    [InlineData("")]
    [InlineData("{\"a\":")]
    [InlineData("{\"a\":1} trailing")]
    public void Text_that_is_not_json_is_missing_not_an_error(string text)
    {
        Assert.False(Json.ParseOrMissing(text).Exists);
        Assert.Throws<FormatException>(() => Json.Parse(text));
    }

    [Fact]
    public void Writes_a_request_body_with_escaped_text()
    {
        Assert.Equal("{\"username\":\"a\\\"b\\\\c\",\"file_id\":42,\"ok\":true}", Json.Write(("username", "a\"b\\c"), ("file_id", 42L), ("ok", true)));
    }

    [Fact]
    public void Nesting_too_deep_is_refused()
    {
        Assert.Throws<FormatException>(() => Json.Parse(new string('[', 200) + new string(']', 200)));
    }
}

public class ReleaseNameTests
{
    [Fact]
    public void Reads_the_parts_of_a_release_name()
    {
        var r = ReleaseName.Parse("My.Movie.2020.Extended.1080p.BluRay.x264-GROUP.mkv");
        Assert.Equal("bluray", r.Source);
        Assert.Equal("1080p", r.Resolution);
        Assert.Equal("h264", r.Codec);
        Assert.Equal("group", r.Group);
        Assert.Contains("extended", r.Editions);
    }

    [Theory]
    [InlineData("Show.S01E02.720p.WEB-DL.DDP5.1.H.264-NTb", "web", "720p", "ntb")]
    [InlineData("Movie 2019 2160p AMZN WEBRip x265-ABC [tag]", "web", "2160p", "abc")]
    [InlineData("Old.Film.1985.DVDRip.XviD-xyz.eng.srt", "dvd", null, null)]
    [InlineData("The Matrix (1999)", null, null, null)]
    public void Reads_other_shapes(string name, string source, string resolution, string group)
    {
        var r = ReleaseName.Parse(name);
        Assert.Equal(source, r.Source);
        Assert.Equal(resolution, r.Resolution);
        Assert.Equal(group, r.Group);
    }

    [Fact]
    public void A_title_word_is_not_a_cut()
    {
        Assert.Empty(ReleaseName.Parse("The Director (2021)").Editions);
        Assert.Contains("directors", ReleaseName.Parse("Movie.2010.Directors.Cut.1080p.BluRay").Editions);
    }

    [Fact]
    public void The_same_release_fits_best_and_another_cut_fits_worst()
    {
        var video = ReleaseName.Parse("My.Movie.2020.1080p.BluRay.x264-GROUP.mkv");
        var same = ReleaseName.Fit(video, ReleaseName.Parse("My.Movie.2020.1080p.BluRay.x264-GROUP"), out _);
        var sameSource = ReleaseName.Fit(video, ReleaseName.Parse("My.Movie.2020.720p.BluRay.x264-OTHER"), out _);
        var web = ReleaseName.Fit(video, ReleaseName.Parse("My.Movie.2020.1080p.WEB-DL.x264-OTHER"), out _);
        var extended = ReleaseName.Fit(video, ReleaseName.Parse("My.Movie.2020.Extended.1080p.BluRay.x264-OTHER"), out var why);
        Assert.True(same > sameSource);
        Assert.True(sameSource > web);
        Assert.True(web > extended);
        Assert.Contains("another cut", why);
    }
}

public class CandidateRankerTests
{
    private static VideoRef Movie() => new() { Path = "/m/My Movie (2020)/My.Movie.2020.1080p.BluRay.x264-GROUP.mkv", Name = "My Movie", Year = 2020, ImdbId = "tt1" };

    private static Candidate C(string name, MatchKind match = MatchKind.Ids, int downloads = 100, bool sdh = false, bool forced = false, bool mt = false, string format = "srt") =>
        new() { Account = Accounts.Own, Provider = "OpenSubtitles", DownloadId = name, SubtitleId = name, ReleaseName = name, Language = "eng", Match = match, Downloads = downloads, HearingImpaired = sdh, Forced = forced, MachineTranslated = mt, Format = format };

    [Fact]
    public void A_hash_match_always_goes_first()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[]
        {
            C("My.Movie.2020.1080p.BluRay.x264-GROUP", downloads: 500000),
            C("My.Movie.2020.HDTV.XviD-OLD", MatchKind.Hash, downloads: 3)
        }, new MatchingRules(), null, out _);
        Assert.Equal(MatchKind.Hash, ranked[0].Match);
    }

    [Fact]
    public void The_closest_release_name_beats_the_most_downloaded()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[]
        {
            C("My.Movie.2020.720p.WEB-DL.x264-POPULAR", downloads: 90000),
            C("My.Movie.2020.1080p.BluRay.x264-GROUP", downloads: 40)
        }, new MatchingRules(), null, out _);
        Assert.Equal("My.Movie.2020.1080p.BluRay.x264-GROUP", ranked[0].ReleaseName);
        Assert.Contains("same group", ranked[0].Why);
    }

    [Fact]
    public void A_regular_subtitle_beats_the_same_one_as_sdh()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[]
        {
            C("My.Movie.2020.1080p.BluRay.x264-GROUP", sdh: true),
            C("My.Movie.2020.1080p.BluRay.x264-GROUP")
        }, new MatchingRules(), null, out _);
        Assert.False(ranked[0].HearingImpaired);
        Assert.Equal(2, ranked.Count);
    }

    [Fact]
    public void Forced_wrong_title_other_formats_and_switched_off_kinds_are_left_out_with_a_reason()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[]
        {
            C("My.Movie.2020.Forced", forced: true),
            C("Another.Film.2020.1080p.BluRay"),
            C("My.Movie.2011.1080p.BluRay"),
            C("My.Movie.2020.1080p.BluRay.ass", format: "ass"),
            C("My.Movie.2020.MT", mt: true),
            C("My.Movie.2020.SDH", sdh: true)
        }, new MatchingRules { AllowHearingImpaired = false }, null, out var leftOut);
        Assert.Empty(ranked);
        Assert.Equal(6, leftOut.Count);
        Assert.Contains(leftOut, l => l.Reason.Contains("forced"));
        Assert.Contains(leftOut, l => l.Reason.Contains("another title"));
        Assert.Contains(leftOut, l => l.Reason.Contains("2011"));
        Assert.Contains(leftOut, l => l.Reason.Contains("only .srt"));
        Assert.Contains(leftOut, l => l.Reason.Contains("machine-translated"));
        Assert.Contains(leftOut, l => l.Reason.Contains("SDH"));
    }

    [Fact]
    public void Hash_only_leaves_out_everything_else()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[] { C("My.Movie.2020.A"), C("My.Movie.2020.B", MatchKind.Hash) },
            new MatchingRules { HashOnly = true }, null, out var leftOut);
        Assert.Single(ranked);
        Assert.Single(leftOut);
    }

    [Fact]
    public void An_episode_named_for_another_episode_is_left_out()
    {
        var episode = new VideoRef { Path = "/tv/Show/S01/Show.S01E02.mkv", IsEpisode = true, SeriesName = "Show", Season = 1, Episode = 2 };
        var ranked = CandidateRanker.Rank(episode, new[] { C("Show.S01E03.720p.WEB"), C("Show.S01E02.720p.WEB"), C("Show - 1x02 - Title") },
            new MatchingRules(), null, out var leftOut);
        Assert.Equal(2, ranked.Count);
        Assert.Contains("S01E03", leftOut.Single().Reason);
    }

    [Fact]
    public void What_the_record_blocks_is_left_out()
    {
        var ranked = CandidateRanker.Rank(Movie(), new[] { C("My.Movie.2020.A"), C("My.Movie.2020.B") }, new MatchingRules(),
            c => c.ReleaseName.EndsWith(".A") ? "rejected before" : null, out var leftOut);
        Assert.Equal("My.Movie.2020.B", ranked.Single().ReleaseName);
        Assert.Equal("rejected before", leftOut.Single().Reason);
    }
}

public class ProcessingOrderTests
{
    private static readonly DateTime Day = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<VideoRef> Library() => new()
    {
        new VideoRef { Path = "/movies/b.mkv", Name = "Beta", SortName = "Beta", DateAddedUtc = Day.AddDays(1), ReleasedUtc = Day.AddYears(-5), LibraryIndex = 1 },
        new VideoRef { Path = "/movies/a.mkv", Name = "Alpha", SortName = "Alpha", DateAddedUtc = Day.AddDays(3), ReleasedUtc = Day.AddYears(-20), LibraryIndex = 1 },
        new VideoRef { Path = "/tv/s/e2.mkv", Name = "Two", IsEpisode = true, SeriesName = "Show", Season = 1, Episode = 2, DateAddedUtc = Day.AddDays(2), ReleasedUtc = Day.AddYears(-1), LibraryIndex = 0 },
        new VideoRef { Path = "/tv/s/e1.mkv", Name = "One", IsEpisode = true, SeriesName = "Show", Season = 1, Episode = 1, DateAddedUtc = Day.AddDays(2), ReleasedUtc = Day.AddYears(-1).AddDays(-7), LibraryIndex = 0 },
        new VideoRef { Path = "/tv/s/e3.mkv", Name = "Three", IsEpisode = true, SeriesName = "Show", Season = 1, Episode = 3, DateAddedUtc = Day, ReleasedUtc = Day.AddYears(-1).AddDays(7), LibraryIndex = 0 }
    };

    private static string Order(OrderGroup group, OrderWithin within, bool nextUp = false, Action<List<VideoRef>> prepare = null)
    {
        var videos = Library();
        prepare?.Invoke(videos);
        return string.Join(" ", ProcessingOrder.Sort(videos, group, within, nextUp).Select(v => System.IO.Path.GetFileNameWithoutExtension(v.Path)));
    }

    [Fact]
    public void Newest_added_first_mixes_movies_and_tv() => Assert.Equal("a e1 e2 b e3", Order(OrderGroup.Mixed, OrderWithin.NewestAdded));

    [Fact]
    public void Oldest_added_first() => Assert.Equal("e3 b e1 e2 a", Order(OrderGroup.Mixed, OrderWithin.OldestAdded));

    [Fact]
    public void Movies_first_then_tv() => Assert.Equal("a b e1 e2 e3", Order(OrderGroup.MoviesFirst, OrderWithin.AToZ));

    [Fact]
    public void Tv_first_then_movies() => Assert.Equal("e1 e2 e3 a b", Order(OrderGroup.TvFirst, OrderWithin.NewestAdded));

    [Fact]
    public void Library_order_follows_the_list_of_libraries() => Assert.Equal("e3 e2 e1 b a", Order(OrderGroup.LibraryOrder, OrderWithin.NewestRelease));

    [Fact]
    public void A_to_z_keeps_a_shows_episodes_in_order() => Assert.Equal("a b e1 e2 e3", Order(OrderGroup.Mixed, OrderWithin.AToZ));

    [Fact]
    public void Next_up_episodes_go_before_everything()
    {
        var order = Order(OrderGroup.MoviesFirst, OrderWithin.AToZ, nextUp: true,
            prepare: videos => Assert.Equal(2, ProcessingOrder.MarkNextUp(videos, new[] { ("Show", 1, 1) })));
        Assert.Equal("e2 e3 a b e1", order);
    }

    [Fact]
    public void Next_up_counts_from_the_furthest_episode_watched_and_ignores_other_shows()
    {
        var videos = Library();
        Assert.Equal(1, ProcessingOrder.MarkNextUp(videos, new[] { ("Show", 1, 1), ("show", 1, 2), ("Unknown", 3, 3) }));
        Assert.Equal("/tv/s/e3.mkv", videos.Single(v => v.NextUp).Path);
    }
}

public class SubtitleNeedsTests
{
    private static SubtitleTrack T(string language, bool text = true, bool forced = false) => new() { Language = language, IsText = text, IsForced = forced };

    [Fact]
    public void A_video_with_no_subtitles_needs_every_wanted_language() =>
        Assert.Equal(new[] { "eng", "fre" }, SubtitleNeeds.Missing(new[] { "eng", "fr" }, Array.Empty<SubtitleTrack>()));

    [Fact]
    public void A_text_subtitle_in_the_language_is_enough() =>
        Assert.Equal(new[] { "fre" }, SubtitleNeeds.Missing(new[] { "eng", "fre" }, new[] { T("en") }));

    [Fact]
    public void A_forced_or_picture_subtitle_is_not_enough()
    {
        Assert.Equal(new[] { "eng" }, SubtitleNeeds.Missing(new[] { "eng" }, new[] { T("eng", forced: true), T("eng", text: false) }));
        Assert.Empty(SubtitleNeeds.Missing(new[] { "eng" }, new[] { T("eng", text: false) }, pictureCounts: true));
    }

    [Fact]
    public void An_untagged_text_subtitle_counts_for_every_language_unless_switched_off()
    {
        Assert.Empty(SubtitleNeeds.Missing(new[] { "eng" }, new[] { T(null) }));
        Assert.Equal(new[] { "eng" }, SubtitleNeeds.Missing(new[] { "eng" }, new[] { T("") }, untaggedCounts: false));
    }

    [Fact]
    public void Files_next_to_the_video_are_read_by_name()
    {
        using var dir = new TempFolder();
        var video = dir.File("Movie (2020).mkv");
        dir.File("Movie (2020).eng.srt");
        dir.File("Movie (2020).fr.forced.srt");
        dir.File("Movie (2020).srt");
        dir.File("Movie (2020) - Trailer.eng.srt");
        dir.File("Other.eng.srt");
        dir.File("Movie (2020).nfo");
        var files = SubtitleNeeds.FilesNextTo(video);
        Assert.Equal(3, files.Count);
        Assert.Contains(files, f => f.Language == "eng" && !f.IsForced);
        Assert.Contains(files, f => f.Language == "fre" && f.IsForced);
        Assert.Contains(files, f => f.Language == "und");
    }

    [Fact]
    public void A_new_file_is_named_like_embys_and_never_over_another()
    {
        // On Windows the folder comes back as "\m", so the expected names are built the same way.
        var m = Path.GetDirectoryName(Path.Combine("/m", "Movie.mkv"));
        var taken = new HashSet<string> { Path.Combine(m, "Movie.eng.srt") };
        Assert.Equal(Path.Combine(m, "Movie.fre.srt"), SubtitleNeeds.FileNameFor(Path.Combine("/m", "Movie.mkv"), "fr", false, taken.Contains));
        Assert.Equal(Path.Combine(m, "Movie.eng.sdh.srt"), SubtitleNeeds.FileNameFor(Path.Combine("/m", "Movie.mkv"), "eng", true, taken.Contains));
        Assert.Equal(Path.Combine(m, "Movie.eng.2.srt"), SubtitleNeeds.FileNameFor(Path.Combine("/m", "Movie.mkv"), "eng", false, taken.Contains));
    }
}

public class QuotaAndScheduleTests
{
    private static DateTime Utc(int hour, int minute = 0, int day = 27) => new(2026, 11, day, hour, minute, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(20, 0, 0, 0, 20)]
    [InlineData(20, 0, 3, 10, 7)]     // SubRemover's 10 hash downloads count
    [InlineData(20, 2, 3, 10, 5)]
    [InlineData(20, 0, 15, 10, 0)]    // never negative
    [InlineData(0, 5, 3, 10, Budget.NoLimit)]
    public void Embys_budget_is_the_limit_less_everything_counted(int limit, int leave, int here, int others, int expected) =>
        Assert.Equal(expected, Budget.ForEmby(limit, leave, here, others));

    [Fact]
    public void The_own_accounts_budget_is_what_it_says_or_else_counted()
    {
        Assert.Equal(17, Budget.ForOwn(17, 20, 9));
        Assert.Equal(0, Budget.ForOwn(0, 20, 0));
        Assert.Equal(11, Budget.ForOwn(null, 20, 9));
        Assert.Equal(Budget.NoLimit, Budget.ForOwn(null, 0, 9));
    }

    [Fact]
    public void The_run_is_due_an_hour_before_midnight_utc_and_only_once()
    {
        var reset = RunSchedule.ResetFor(Utc(22, 59), false, null);
        Assert.Equal(Utc(0, 0, 28), reset);
        Assert.False(RunSchedule.IsDue(Utc(22, 59), reset, 60, null));
        Assert.True(RunSchedule.IsDue(Utc(23, 0), reset, 60, null));
        Assert.True(RunSchedule.IsDue(Utc(23, 40), reset, 60, null));            // Emby was off at 23:00
        Assert.False(RunSchedule.IsDue(Utc(23, 40), reset, 60, reset));           // already started for this reset
        Assert.True(RunSchedule.IsDue(Utc(23, 5), reset, 60, Utc(0, 0, 27)));     // yesterday's doesn't count
    }

    [Fact]
    public void The_next_start_is_today_then_tomorrow()
    {
        Assert.Equal(Utc(23, 0), RunSchedule.NextStartUtc(Utc(10), 60, false, null, null));
        Assert.Equal(Utc(23, 30), RunSchedule.NextStartUtc(Utc(10), 30, false, null, null));
        Assert.Equal(Utc(23, 0, 28), RunSchedule.NextStartUtc(Utc(23, 20), 60, false, null, Utc(0, 0, 28)));
        Assert.Equal(Utc(23, 20), RunSchedule.NextStartUtc(Utc(23, 20), 60, false, null, null));   // due now
    }

    [Fact]
    public void The_own_accounts_reset_is_followed_only_when_asked_and_sensible()
    {
        Assert.Equal(Utc(18), RunSchedule.ResetFor(Utc(10), true, Utc(18)));
        Assert.Equal(Utc(0, 0, 28), RunSchedule.ResetFor(Utc(10), false, Utc(18)));
        Assert.Equal(Utc(0, 0, 28), RunSchedule.ResetFor(Utc(10), true, Utc(9)));              // already past
        Assert.Equal(Utc(0, 0, 28), RunSchedule.ResetFor(Utc(10), true, Utc(10).AddDays(3)));  // nonsense
        Assert.Equal(Utc(17), RunSchedule.NextStartUtc(Utc(10), 60, true, Utc(18), null));
    }
}

public class DownloadRecordTests
{
    private static DownloadEntry Entry(string video, string result, string id = "100", string name = "My.Movie.2020.1080p.BluRay.x264-GROUP", string account = Accounts.Own,
        DateTime? utc = null, string hash = null, bool counted = true) => new()
    {
        VideoPath = video, Result = result, Provider = "OpenSubtitles", SubtitleId = id, ReleaseName = name, Language = "eng", Account = account,
        Utc = utc ?? new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc), TextHash = hash, Reason = "its timing drifts", Counted = counted
    };

    private static Candidate C(string id, string name, string provider = "OpenSubtitles", bool sdh = false) =>
        new() { Provider = provider, SubtitleId = id, ReleaseName = name, Language = "eng", HearingImpaired = sdh };

    [Fact]
    public void A_rejected_subtitle_is_blocked_for_that_video_only_and_survives_a_reload()
    {
        using var dir = new TempFolder();
        new DownloadRecord(dir.Path, new TestJsonSerializer()).Add(Entry("/m/a.mkv", DownloadResults.Rejected));

        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        Assert.Contains("rejected", record.WhyBlocked("/m/a.mkv", C("100", "Whatever")));
        Assert.Contains("its timing drifts", record.WhyBlocked("/M/A.mkv", C("100", "Whatever")));
        Assert.Null(record.WhyBlocked("/m/b.mkv", C("100", "Whatever")));
        Assert.Null(record.WhyBlocked("/m/a.mkv", C("101", "Another.Release")));
    }

    [Fact]
    public void The_same_release_name_is_blocked_from_the_other_account_too()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        record.Add(Entry("/m/a.mkv", DownloadResults.Rejected));
        // Emby's downloader numbers the same file differently, and may write the name a little differently.
        Assert.NotNull(record.WhyBlocked("/m/a.mkv", C("srt-eng-555", "my movie 2020 1080p bluray x264 group", provider: "Open Subtitles")));
        Assert.Null(record.WhyBlocked("/m/a.mkv", C("srt-eng-555", "My.Movie.2020.1080p.BluRay.x264-GROUP", provider: "Open Subtitles", sdh: true)));
    }

    [Fact]
    public void Kept_and_failed_downloads_block_nothing_and_removed_ones_do()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        record.Add(Entry("/m/a.mkv", DownloadResults.Kept, id: "1", name: "A"));
        record.Add(Entry("/m/a.mkv", DownloadResults.Failed, id: "2", name: "B"));
        Assert.Null(record.WhyBlocked("/m/a.mkv", C("1", "A")));
        Assert.Null(record.WhyBlocked("/m/a.mkv", C("2", "B")));

        var kept = record.All().First(e => e.SubtitleId == "1");
        Assert.True(record.Update(kept.Id, e => e.Result = DownloadResults.Removed));
        Assert.Contains("removed", new DownloadRecord(dir.Path, new TestJsonSerializer()).WhyBlocked("/m/a.mkv", C("1", "A")));
    }

    [Fact]
    public void The_same_text_under_another_number_is_recognised()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        var srt = Film.Srt(Film.Cues(30, 1));
        record.Add(Entry("/m/a.mkv", DownloadResults.Rejected, hash: DownloadRecord.TextHashOf(srt)));

        // Saved with other line ends, a byte order mark and other cue numbers: still the same subtitle.
        var again = "﻿" + srt.Replace("\r\n", "\n").Replace("\n1\n", "\n001\n");
        Assert.NotNull(record.WhyBlockedText("/m/a.mkv", DownloadRecord.TextHashOf(again)));
        Assert.Null(record.WhyBlockedText("/m/b.mkv", DownloadRecord.TextHashOf(again)));
        Assert.Null(record.WhyBlockedText("/m/a.mkv", DownloadRecord.TextHashOf(Film.Srt(Film.Cues(30, 2)))));
    }

    [Fact]
    public void Downloads_are_counted_per_account_since_the_reset()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        var midnight = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);
        record.Add(Entry("/m/a.mkv", DownloadResults.Kept, utc: midnight.AddHours(1)));
        record.Add(Entry("/m/b.mkv", DownloadResults.Rejected, utc: midnight.AddHours(2)));
        record.Add(Entry("/m/c.mkv", DownloadResults.Kept, utc: midnight.AddHours(-1)));                       // yesterday
        record.Add(Entry("/m/d.mkv", DownloadResults.Kept, account: Accounts.Emby, utc: midnight.AddHours(3)));
        record.Add(Entry("/m/e.mkv", DownloadResults.Failed, utc: midnight.AddHours(4), counted: false));      // nothing came back
        Assert.Equal(2, record.CountSince(Accounts.Own, midnight));
        Assert.Equal(1, record.CountSince(Accounts.Emby, midnight));
    }

    [Fact]
    public void The_record_follows_a_video_that_moved()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        var old = Path.Combine(dir.Path, "old", "Movie.mkv");
        var entry = Entry(old, DownloadResults.Kept);
        entry.SavedPath = Path.Combine(dir.Path, "old", "Movie.eng.srt");
        record.Add(entry);
        record.Add(Entry(old, DownloadResults.Rejected, id: "7", name: "Bad.One"));

        var now = Path.Combine(dir.Path, "new", "Movie.mkv");
        Assert.Equal(1, record.FollowMoves(new[] { now, Path.Combine(dir.Path, "new", "Other.mkv") }, _ => false));
        Assert.NotNull(record.WhyBlocked(now, C("7", "Bad.One")));
        Assert.Equal(Path.Combine(dir.Path, "new", "Movie.eng.srt"), record.For(now).First(e => e.SavedPath != null).SavedPath);

        // Still where it was, or two videos of that name: nothing is guessed.
        Assert.Equal(0, record.FollowMoves(new[] { Path.Combine(dir.Path, "x", "Movie.mkv") }, _ => true));
        Assert.Equal(0, record.FollowMoves(new[] { Path.Combine(dir.Path, "x", "Movie.mkv"), Path.Combine(dir.Path, "y", "Movie.mkv") }, _ => false));
    }

    [Fact]
    public void An_unreadable_record_is_put_aside_not_written_over()
    {
        using var dir = new TempFolder();
        dir.File(DownloadRecord.FileName, "{ not json");
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        Assert.Empty(record.All());
        record.Add(Entry("/m/a.mkv", DownloadResults.Kept));
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(dir.Path, DownloadRecord.FileName + ".unreadable")));
    }
}

public class FailuresTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 23, 0, 0, DateTimeKind.Utc);
    private static readonly FileStamp Stamp = new() { Size = 10, LastWriteTicksUtc = 5 };

    [Fact]
    public void A_video_whose_downloads_failed_is_skipped_after_the_set_number_of_runs()
    {
        var state = new FinderStateFile();
        Failures.Record(state, "/m/a.mkv", FailureKinds.Checks, "eng", Stamp, "drifts", "log1", Now.AddDays(-1));
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now));
        var record = Failures.Record(state, "/m/a.mkv", FailureKinds.Checks, "eng", Stamp, "drifts again", "log2", Now);
        Assert.Equal(2, record.Count);
        Assert.Equal("drifts again", record.LastReason());
        Assert.True(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now));
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 0, 30, Now));    // 0 = never stop
    }

    [Fact]
    public void A_changed_file_is_tried_again()
    {
        var state = new FinderStateFile();
        Failures.Record(state, "/m/a.mkv", FailureKinds.Checks, "eng", Stamp, "x", "log", Now);
        Failures.Record(state, "/m/a.mkv", FailureKinds.Checks, "eng", Stamp, "x", "log", Now);
        var replaced = new FileStamp { Size = 11, LastWriteTicksUtc = 6 };
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", replaced, 2, 30, Now));
        Assert.Equal(1, Failures.Record(state, "/m/a.mkv", FailureKinds.Checks, "eng", replaced, "x", "log", Now).Count);
    }

    [Fact]
    public void A_video_with_nothing_on_offer_is_asked_about_again_after_the_set_days()
    {
        var state = new FinderStateFile();
        Failures.Record(state, "/m/a.mkv", FailureKinds.Nothing, "eng", Stamp, "nothing", "log", Now);
        Assert.True(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now.AddDays(29)));
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now.AddDays(31)));
        Assert.True(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 0, Now.AddDays(999)));   // 0 = never again
    }

    [Fact]
    public void Failures_survive_a_save_and_follow_a_moved_video()
    {
        using var dir = new TempFolder();
        var store = new FinderStateStore(dir.Path, new TestJsonSerializer());
        var state = store.Load();
        Failures.Record(state, "/old/Movie.mkv", FailureKinds.Checks, "eng", Stamp, "x", "log", Now);
        state.OwnQuota = new QuotaSnapshot { Remaining = 3, CheckedUtc = Now };
        store.Save(state);

        var loaded = store.Load();
        Assert.Equal(3, loaded.OwnQuota.Remaining);
        Assert.Equal(1, Failures.FollowMoves(loaded, new[] { "/new/Movie.mkv" }, _ => false));
        Assert.True(loaded.Failures.ContainsKey("/NEW/movie.mkv"));
    }
}
