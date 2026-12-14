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

    [Fact]
    public void A_bare_title_says_nothing_about_the_cut()
    {
        var video = ReleaseName.Parse("The Martian (2015).mkv");
        Assert.False(video.NamesTheCopy);
        var extended = ReleaseName.Fit(video, ReleaseName.Parse("The.Martian.2015.EXTENDED.RERiP.720p.BluRay.x264-SADPANDA"), out var why);
        var theatrical = ReleaseName.Fit(video, ReleaseName.Parse("The.Martian.2015.720p.BluRay.x264-SPARKS"), out _);
        Assert.Equal(theatrical, extended);
        Assert.DoesNotContain("cut", why);
    }

    [Theory]
    [InlineData("Runtime: 02:31:20", 9080000L)]
    [InlineData("Resynced. Duration 2:31:20.120 for the extended cut", 9080000L)]
    [InlineData("running time - 141:24", 8484000L)]
    [InlineData("Length=1:58:04", 7084000L)]
    public void Notes_give_a_running_time(string notes, long ms) => Assert.Equal(ms, SubtitleNotes.Runtime(notes));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Synced 00:01:20 earlier")]
    [InlineData("Fixed line 12:34")]
    [InlineData("runtime: 0:00:30")]
    public void Notes_without_a_running_time_give_none(string notes) => Assert.Null(SubtitleNotes.Runtime(notes));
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
    public void An_extended_subtitle_with_the_videos_running_time_goes_first_for_a_bare_file_name()
    {
        var video = new VideoRef { Path = "/m/The Martian (2015)/The Martian (2015).mkv", Name = "The Martian", Year = 2015, ImdbId = "tt3659388", RuntimeMs = 9080000 };
        var theatrical = C("The.Martian.2015.720p.BluRay.x264-SPARKS", downloads: 300000);
        theatrical.Notes = "Runtime: 02:21:24";
        var plain = C("The.Martian.2015.1080p.BluRay.x264-GECKOS", downloads: 200000);
        var extended = C("The.Martian.2015.EXTENDED.RERiP.720p.BluRay.x264-SADPANDA", downloads: 90000);
        extended.Notes = "Runtime: 02:31:20";
        var ranked = CandidateRanker.Rank(video, new[] { theatrical, plain, extended }, new MatchingRules(), null, out _);
        Assert.Equal(extended.ReleaseName, ranked[0].ReleaseName);
        Assert.Contains("running time (2:31:20)", ranked[0].Why);
        Assert.Equal(theatrical.ReleaseName, ranked[2].ReleaseName);
        Assert.Contains("the video is 2:31:20", ranked[2].Why);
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

    private static readonly FileStamp TheFile = new() { Size = 700_000_000, LastWriteTicksUtc = new DateTime(2020, 5, 1, 12, 0, 0, DateTimeKind.Utc).Ticks };

    // The same file somewhere else: the same size, and a date that a move to another share rounded by a second.
    private static FileStamp TheFileMoved => new() { Size = TheFile.Size, LastWriteTicksUtc = TheFile.LastWriteTicksUtc + TimeSpan.FromSeconds(1).Ticks };
    private static readonly FileStamp AnotherFile = new() { Size = 700_000_001, LastWriteTicksUtc = TheFile.LastWriteTicksUtc };

    private static DownloadRecord RecordWithMovie(TempFolder dir, out string old, FileStamp stamp)
    {
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        old = Path.Combine(dir.Path, "old", "Movie.mkv");
        var entry = Entry(old, DownloadResults.Kept);
        entry.SavedPath = Path.Combine(dir.Path, "old", "Movie.eng.srt");
        entry.VideoStamp = stamp;
        record.Add(entry);
        var bad = Entry(old, DownloadResults.Rejected, id: "7", name: "Bad.One");
        bad.VideoStamp = stamp;
        record.Add(bad);
        return record;
    }

    [Fact]
    public void The_record_follows_a_video_that_moved()
    {
        using var dir = new TempFolder();
        var record = RecordWithMovie(dir, out _, TheFile);

        var now = Path.Combine(dir.Path, "new", "Movie.mkv");
        Assert.Equal(1, record.FollowMoves(new[] { now, Path.Combine(dir.Path, "new", "Other.mkv") }, _ => false, _ => TheFileMoved));
        Assert.NotNull(record.WhyBlocked(now, C("7", "Bad.One")));
        Assert.Equal(Path.Combine(dir.Path, "new", "Movie.eng.srt"), record.For(now).First(e => e.SavedPath != null).SavedPath);
        // It is saved: a new look at the file knows where the video is now.
        Assert.Equal(2, new DownloadRecord(dir.Path, new TestJsonSerializer()).For(now).Count);

        // Still where it was, or two copies of it under that name: nothing is guessed.
        Assert.Equal(0, record.FollowMoves(new[] { Path.Combine(dir.Path, "x", "Movie.mkv") }, _ => true, _ => TheFileMoved));
        Assert.Equal(0, record.FollowMoves(new[] { Path.Combine(dir.Path, "x", "Movie.mkv"), Path.Combine(dir.Path, "y", "Movie.mkv") }, _ => false, _ => TheFileMoved));
    }

    [Fact]
    public void Another_video_of_the_same_file_name_does_not_get_the_record()
    {
        using var dir = new TempFolder();
        var record = RecordWithMovie(dir, out var old, TheFile);

        // The video is gone and one other "Movie.mkv" is in the library: another film, or a new copy of this one.
        var other = Path.Combine(dir.Path, "other", "Movie.mkv");
        Assert.Equal(0, record.FollowMoves(new[] { other }, _ => false, _ => AnotherFile));
        Assert.Empty(record.For(other));                    // its own subtitle isn't listed, or removed, as one SubFinder saved
        Assert.Equal(Path.Combine(dir.Path, "old", "Movie.eng.srt"), record.For(old).First(e => e.SavedPath != null).SavedPath);
        // Nor when the other video can't be looked at.
        Assert.Equal(0, record.FollowMoves(new[] { other }, _ => false, _ => null));
        Assert.Empty(record.For(other));
    }

    [Fact]
    public void Entries_from_before_1_0_3_take_their_videos_size_and_date_and_follow_it_from_then_on()
    {
        using var dir = new TempFolder();
        var record = RecordWithMovie(dir, out var old, stamp: null);        // as 1.0.2 wrote them: no size and date
        var gone = Path.Combine(dir.Path, "gone", "Lost.mkv");
        record.Add(Entry(gone, DownloadResults.Rejected, id: "9", name: "Lost.One"));

        // The video is still where the entries say: they take its size and date, and that is saved.
        Assert.Equal(0, record.FollowMoves(new[] { old }, _ => true, _ => TheFile));
        Assert.All(new DownloadRecord(dir.Path, new TestJsonSerializer()).For(old), e => Assert.True(TheFile.Matches(e.VideoStamp)));

        // Later it moves, and is followed. The one that was gone before anything was known about it can't be, and stays.
        var now = Path.Combine(dir.Path, "new", "Movie.mkv");
        var lost = Path.Combine(dir.Path, "new", "Lost.mkv");
        Assert.Equal(1, record.FollowMoves(new[] { now, lost }, _ => false, _ => TheFileMoved));
        Assert.Equal(2, record.For(now).Count);
        Assert.Single(record.For(gone));
        Assert.Empty(record.For(lost));
    }

    [Fact]
    public void An_unreadable_record_is_never_taken_as_empty_or_written_over()
    {
        using var dir = new TempFolder();
        var path = dir.File(DownloadRecord.FileName, "{ not json");
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());

        // Not an empty record: the first download saved would write over every rejected copy it holds.
        var ex = Assert.Throws<StoreUnreadableException>(() => record.Open());
        Assert.Contains("download record", ex.Message);
        Assert.Equal(path, ex.FilePath);
        Assert.Throws<StoreUnreadableException>(() => record.Add(Entry("/m/a.mkv", DownloadResults.Kept)));
        Assert.Equal("{ not json", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void A_missing_or_empty_record_file_is_a_new_start()
    {
        using var dir = new TempFolder();
        Assert.Empty(new DownloadRecord(dir.Path, new TestJsonSerializer()).All());

        dir.File(DownloadRecord.FileName, "");                // cut off before anything was written
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        Assert.Empty(record.All());
        record.Add(Entry("/m/a.mkv", DownloadResults.Kept));
        Assert.Single(new DownloadRecord(dir.Path, new TestJsonSerializer()).All());
    }
}

public class SaveCheckTests
{
    [Fact]
    public void A_folder_that_takes_files_passes_and_nothing_is_left_behind()
    {
        using var dir = new TempFolder();
        var subtitle = Path.Combine(dir.Path, "Movie.eng.srt");
        Assert.Null(SaveCheck.WhyNot(subtitle));
        Assert.Empty(Directory.GetFileSystemEntries(dir.Path));

        SaveCheck.Write(subtitle, new byte[] { 1, 2, 3 });
        SaveCheck.Write(subtitle, new byte[] { 4, 5 });         // over the one that is there
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(subtitle));
        Assert.Equal(new[] { subtitle }, Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public void A_folder_that_takes_no_files_says_why_and_a_failed_save_leaves_what_was_there()
    {
        using var dir = new TempFolder();
        var gone = Path.Combine(dir.Path, "no-such-folder", "Movie.eng.srt");
        Assert.False(string.IsNullOrWhiteSpace(SaveCheck.WhyNot(gone)));
        Assert.ThrowsAny<IOException>(() => SaveCheck.Write(gone, new byte[] { 1 }));

        // The file it is first written as can't be made: the subtitle that is there stays as it was.
        var subtitle = dir.File("Movie.eng.srt", "the one Emby saved");
        Directory.CreateDirectory(SaveCheck.TempFor(subtitle));
        Assert.False(string.IsNullOrWhiteSpace(SaveCheck.WhyNot(subtitle)));
        Assert.ThrowsAny<Exception>(() => SaveCheck.Write(subtitle, new byte[] { 1 }));
        Assert.Equal("the one Emby saved", File.ReadAllText(subtitle));
    }

    [Fact]
    public void The_name_a_subtitle_is_first_written_under_is_short_and_always_the_same()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Some Film (2020)");
        var longName = new string('x', 240) + ".eng.srt";       // as long as a file name may be on most disks
        var temp = SaveCheck.TempFor(Path.Combine(folder, longName));

        Assert.Equal(folder, Path.GetDirectoryName(temp));      // the same folder, so it is a rename and not a copy
        Assert.Equal(23, Path.GetFileName(temp).Length);        // however long the video's name is
        Assert.Matches(@"^\.subfinder-[0-9a-f]{8}\.tmp$", Path.GetFileName(temp));
        Assert.Equal(temp, SaveCheck.TempFor(Path.Combine(folder, longName.ToUpperInvariant())));
        Assert.NotEqual(temp, SaveCheck.TempFor(Path.Combine(folder, "Other.eng.srt")));

        // A half-written one isn't taken for a subtitle of the video.
        using var dir = new TempFolder();
        var video = dir.File("Movie.mkv");
        File.WriteAllText(SaveCheck.TempFor(Path.Combine(dir.Path, "Movie.eng.srt")), "1\r\n00:00:01,000 --> 00:00:02,000\r\nHalf");
        Assert.Empty(SubtitleNeeds.FilesNextTo(video));
        Assert.Single(Directory.GetFiles(dir.Path, SaveCheck.TempPattern));
    }
}

public class StoreFilesTests
{
    [Fact]
    public void A_missing_or_empty_file_is_a_new_start()
    {
        using var dir = new TempFolder();
        Assert.Null(StoreFiles.Read(Path.Combine(dir.Path, "none.json"), "state file", File.ReadAllText));
        Assert.Null(StoreFiles.Read(dir.File("empty.json", ""), "state file", File.ReadAllText));
    }

    [Fact]
    public void A_file_that_is_busy_for_a_moment_is_read_at_the_next_try()
    {
        using var dir = new TempFolder();
        var path = dir.File("state.json", "{}");
        var tries = 0;
        Assert.Equal("{}", StoreFiles.Read(path, "state file", p => ++tries < StoreFiles.Attempts ? throw new IOException("in use") : File.ReadAllText(p)));
        Assert.Equal(StoreFiles.Attempts, tries);
    }

    [Fact]
    public void A_file_that_stays_unreadable_is_an_error_that_names_it()
    {
        using var dir = new TempFolder();
        var path = dir.File("state.json", "{");
        var tries = 0;
        var ex = Assert.Throws<StoreUnreadableException>(() => StoreFiles.Read<string>(path, "state file", _ => { tries++; throw new IOException("in use"); }));
        Assert.Equal(StoreFiles.Attempts, tries);
        Assert.Contains("state file", ex.Message);
        Assert.Contains("in use", ex.Message);
        Assert.Contains(path, ex.Message);
        Assert.Equal("{", File.ReadAllText(path));
    }
}

public class SuccessRemovalTests
{
    private static DownloadEntry Kept(string id, string video, string saved) => new()
    {
        Id = id, VideoPath = video, SavedPath = saved, Result = DownloadResults.Kept, Provider = "OpenSubtitles", SubtitleId = "100",
        ReleaseName = "Movie.2020.1080p.BluRay.x264-GROUP", Language = "eng", Account = Accounts.Own, Utc = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)
    };

    [Fact]
    public void Removing_deletes_the_file_blocks_the_subtitle_and_forgets_the_videos_failures()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        var video = Path.Combine(dir.Path, "m", "Movie.mkv");
        var saved = dir.File(Path.Combine("m", "Movie.eng.srt"));
        record.Add(Kept("a", video, saved));
        var state = new FinderStateFile();
        Failures.Record(state, video, FailureKinds.Checks, "eng", null, "x", "log", DateTime.UtcNow);

        var result = SuccessRemoval.Remove(record, state, new[] { "a", "not-on-the-list" }, null);

        Assert.Equal((1, 1, 0), (result.Chosen, result.Removed, result.Failed));
        Assert.StartsWith("Removed 1 subtitle;", result.Describe());
        Assert.False(File.Exists(saved));
        Assert.Empty(state.Failures);                   // the next run tries the video again
        var again = new DownloadRecord(dir.Path, new TestJsonSerializer());
        Assert.Equal(DownloadResults.Removed, again.All().Single().Result);
        Assert.Contains("removed", again.WhyBlocked(video, new Candidate { Provider = "OpenSubtitles", SubtitleId = "100", ReleaseName = "Whatever", Language = "eng" }));
    }

    [Fact]
    public void With_the_download_record_unreadable_nothing_is_deleted()
    {
        using var dir = new TempFolder();
        dir.File(DownloadRecord.FileName, "{ not json");
        var saved = dir.File("Movie.eng.srt");
        Assert.Throws<StoreUnreadableException>(() =>
            SuccessRemoval.Remove(new DownloadRecord(dir.Path, new TestJsonSerializer()), new FinderStateFile(), new[] { "a" }, null));
        Assert.True(File.Exists(saved));
    }

    [Fact]
    public void Only_an_srt_file_is_ever_deleted_and_one_that_is_gone_already_is_no_error()
    {
        using var dir = new TempFolder();
        var record = new DownloadRecord(dir.Path, new TestJsonSerializer());
        var other = dir.File("Movie.eng.ass");
        record.Add(Kept("a", Path.Combine(dir.Path, "Movie.mkv"), other));
        record.Add(Kept("b", Path.Combine(dir.Path, "Gone.mkv"), Path.Combine(dir.Path, "Gone.eng.srt")));

        var result = SuccessRemoval.Remove(record, new FinderStateFile(), new[] { "a", "b" }, null);

        Assert.Equal((2, 2, 0), (result.Chosen, result.Removed, result.Failed));
        Assert.True(File.Exists(other));
        Assert.All(record.All(), e => Assert.Equal(DownloadResults.Removed, e.Result));
    }
}

public class FailuresTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 23, 0, 0, DateTimeKind.Utc);
    private static readonly FileStamp Stamp = new() { Size = 10, LastWriteTicksUtc = 5 };

    [Fact]
    public void The_first_run_on_a_new_version_forgets_the_errors_list_once()
    {
        var state = new FinderStateFile { LastVersion = "1.0.7" };
        Failures.Record(state, "/m/martian.mkv", FailureKinds.Checks, "eng", Stamp, "drifts", "log", Now);
        Failures.Record(state, "/m/short.mkv", FailureKinds.Nothing, "eng", Stamp, "nothing", "log", Now);

        Assert.Empty(Failures.ForgetAfterUpdate(state, "1.0.7", true));
        Assert.Equal(2, state.Failures.Count);

        var forgotten = Failures.ForgetAfterUpdate(state, "1.0.8", true);
        Assert.Equal(new[] { "/m/martian.mkv", "/m/short.mkv" }, forgotten);
        Assert.Empty(state.Failures);
        Assert.Equal("1.0.8", state.LastVersion);

        Failures.Record(state, "/m/martian.mkv", FailureKinds.Checks, "eng", Stamp, "drifts", "log", Now);
        Assert.Empty(Failures.ForgetAfterUpdate(state, "1.0.8", true));
        Assert.Single(state.Failures);
    }

    [Fact]
    public void A_state_from_before_the_version_was_kept_counts_as_an_update()
    {
        var state = new FinderStateFile();
        Failures.Record(state, "/m/martian.mkv", FailureKinds.Checks, "eng", Stamp, "drifts", "log", Now);
        Assert.Single(Failures.ForgetAfterUpdate(state, "1.0.8", true));
    }

    [Fact]
    public void With_the_option_off_an_update_keeps_the_list_but_notes_the_version()
    {
        var state = new FinderStateFile { LastVersion = "1.0.7" };
        Failures.Record(state, "/m/martian.mkv", FailureKinds.Checks, "eng", Stamp, "drifts", "log", Now);
        Assert.Empty(Failures.ForgetAfterUpdate(state, "1.0.8", false));
        Assert.Single(state.Failures);
        Assert.Equal("1.0.8", state.LastVersion);
    }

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
        Assert.Equal(1, Failures.FollowMoves(loaded, new[] { "/new/Movie.mkv" }, _ => false, _ => new FileStamp { Size = Stamp.Size, LastWriteTicksUtc = Stamp.LastWriteTicksUtc }));
        Assert.True(loaded.Failures.ContainsKey("/NEW/movie.mkv"));
    }

    [Fact]
    public void Failures_do_not_follow_to_another_video_of_the_same_file_name()
    {
        var state = new FinderStateFile();
        Failures.Record(state, "/old/Movie.mkv", FailureKinds.Checks, "eng", Stamp, "x", "log", Now);
        Failures.Record(state, "/old/Movie.mkv", FailureKinds.Checks, "eng", Stamp, "x", "log", Now);

        // Another film of that name, or a new copy: it gets its own turns, not this one's two failed runs.
        Assert.Equal(0, Failures.FollowMoves(state, new[] { "/other/Movie.mkv" }, _ => false, _ => new FileStamp { Size = 11, LastWriteTicksUtc = 5 }));
        Assert.Equal(0, Failures.FollowMoves(state, new[] { "/other/Movie.mkv" }, _ => false, _ => null));
        Assert.False(state.Failures.ContainsKey("/other/Movie.mkv"));
        Assert.True(state.Failures.ContainsKey("/old/Movie.mkv"));
    }

    [Fact]
    public void An_unreadable_state_file_is_never_taken_as_empty_or_written_over()
    {
        using var dir = new TempFolder();
        const string cutOff = "{ \"Failures\": {";
        var path = dir.File(FinderStateStore.FileName, cutOff);
        var store = new FinderStateStore(dir.Path, new TestJsonSerializer());

        // Not an empty state: saving that would empty the Errors list, and videos that kept failing would use downloads again.
        var ex = Assert.Throws<StoreUnreadableException>(() => store.Load());
        Assert.Contains("state file", ex.Message);
        Assert.Equal(path, ex.FilePath);
        Assert.Throws<StoreUnreadableException>(() => store.Change(s => s.OwnQuota = null));
        Assert.Equal(cutOff, File.ReadAllText(path));
    }

    [Fact]
    public void A_missing_or_empty_state_file_is_a_new_start()
    {
        using var dir = new TempFolder();
        var store = new FinderStateStore(dir.Path, new TestJsonSerializer());
        Assert.Empty(store.Load().Failures);
        dir.File(FinderStateStore.FileName, "");
        Assert.Empty(store.Load().Failures);
        store.Change(s => s.OwnQuota = new QuotaSnapshot { Remaining = 7, CheckedUtc = Now });
        Assert.Equal(7, store.Load().OwnQuota.Remaining);
    }

    [Fact]
    public void A_subtitle_held_back_because_it_could_not_be_saved_is_not_a_failed_run()
    {
        var state = new FinderStateFile();
        for (var run = 0; run < 5; run++)
            Failures.Record(state, "/m/a.mkv", FailureKinds.Save, "eng", Stamp, "the folder is read-only", "log" + run, Now.AddDays(run), counted: false);
        var held = state.Failures["/m/a.mkv"];
        Assert.Equal(0, held.Count);
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now.AddDays(5)));   // looked at again in every run: that costs nothing
        // One note, kept up to date: a new one for every run would push what happened before off the list.
        var note = Assert.Single(held.Attempts);
        Assert.Equal(Now.AddDays(4), note.Utc);
        Assert.Equal("log4", note.LogFile);
        Assert.Equal(Now, held.FirstUtc);
        Assert.Equal(Now.AddDays(4), held.LastUtc);

        // A download that was spent and then couldn't be saved counts like a failed check, and each one is noted.
        Failures.Record(state, "/m/a.mkv", FailureKinds.Save, "eng", Stamp, "the disk is full", "log", Now.AddDays(6));
        Assert.False(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now.AddDays(6)));
        Failures.Record(state, "/m/a.mkv", FailureKinds.Save, "eng", Stamp, "the disk is full", "log", Now.AddDays(7));
        Assert.True(Failures.ShouldSkip(state, "/m/a.mkv", Stamp, 2, 30, Now.AddDays(7)));
        Assert.Equal(3, held.Attempts.Count);
    }
}
