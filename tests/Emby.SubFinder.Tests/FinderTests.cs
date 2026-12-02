using Emby.SubFinder.Core;
using Xunit;

namespace Emby.SubFinder.Tests;

public class SubtitleCheckTests
{
    private static readonly List<CueTime> Cues = Film.Cues(150, 3);
    private static readonly SpeechTrack Speech = Film.Speech(Cues);
    private static long VideoMs => Cues[^1].EndMs + 60_000;

    private static CheckResult Judge(string srt, bool hash = false, CheckSettings settings = null, SpeechTrack speech = null, long? videoMs = null, bool noSpeech = false) =>
        SubtitleCheck.Judge(srt, "eng", hash, videoMs ?? VideoMs, noSpeech ? null : speech ?? Speech, noSpeech ? "no audio" : null, settings ?? new CheckSettings());

    [Fact]
    public void A_subtitle_in_sync_is_kept()
    {
        var r = Judge(Film.Srt(Cues));
        Assert.Equal(CheckVerdict.Keep, r.Verdict);
        Assert.Contains("in sync", r.Reason);
    }

    [Fact]
    public void A_subtitle_off_by_a_fixed_amount_is_moved()
    {
        var r = Judge(Film.Srt(Film.Moved(Cues, 2500)));
        Assert.Equal(CheckVerdict.Shift, r.Verdict);
        Assert.InRange(r.OffsetMs, -2540, -2460);
    }

    [Fact]
    public void A_subtitle_for_another_frame_rate_is_rejected()
    {
        var stretched = Film.Stretched(Film.Cues(300, 6));
        var r = Judge(Film.Srt(stretched), speech: Film.Speech(Film.Cues(300, 6)), videoMs: stretched[^1].EndMs + 60_000);
        Assert.Equal(CheckVerdict.Reject, r.Verdict);
        Assert.True(r.Reason.Contains("moving it can't fix that") || r.Reason.Contains("couldn't be confirmed"), r.Reason);
    }

    [Fact]
    public void The_wrong_language_is_rejected_before_anything_else()
    {
        var r = Judge(Film.Srt(Cues, french: true));
        Assert.Equal(CheckVerdict.Reject, r.Verdict);
        Assert.Contains("fre", r.Reason);
    }

    [Fact]
    public void A_subtitle_that_runs_past_the_video_or_stops_half_way_is_rejected()
    {
        var longFilm = Film.Cues(300, 6);
        var late = Judge(Film.Srt(longFilm), videoMs: longFilm[^1].EndMs - 10 * 60_000);
        Assert.Equal(CheckVerdict.Reject, late.Verdict);
        Assert.Contains("longer cut", late.Reason);

        var early = Judge(Film.Srt(Cues), videoMs: Cues[^1].EndMs * 3);
        Assert.Equal(CheckVerdict.Reject, early.Verdict);
        Assert.Contains("something shorter", early.Reason);
    }

    [Fact]
    public void Something_that_is_not_a_subtitle_is_rejected()
    {
        Assert.Equal(CheckVerdict.Reject, Judge("<html>Too many requests</html>").Verdict);
        Assert.Equal(CheckVerdict.Reject, Judge(Film.Srt(Cues.Take(3))).Verdict);
    }

    [Theory]
    [InlineData(UnsureTiming.KeepHashMatches, true, CheckVerdict.Keep)]
    [InlineData(UnsureTiming.KeepHashMatches, false, CheckVerdict.Reject)]
    [InlineData(UnsureTiming.Keep, false, CheckVerdict.Keep)]
    [InlineData(UnsureTiming.Reject, true, CheckVerdict.Reject)]
    public void When_the_timing_cannot_be_measured_the_setting_decides(UnsureTiming setting, bool hash, CheckVerdict expected)
    {
        // The audio couldn't be read.
        Assert.Equal(expected, Judge(Film.Srt(Cues), hash, new CheckSettings { Unsure = setting }, noSpeech: true).Verdict);
        // Speech that has nothing to do with the cues.
        Assert.Equal(expected, Judge(Film.Srt(Cues), hash, new CheckSettings { Unsure = setting }, speech: SpeechTrack.FromEnergies(Enumerable.Repeat(2f, 400_000).ToArray())).Verdict);
    }

    [Fact]
    public void With_the_timing_check_off_only_language_and_length_count()
    {
        var r = Judge(Film.Srt(Film.Moved(Cues, 30_000)), settings: new CheckSettings { CheckTiming = false }, videoMs: VideoMs + 30_000);
        Assert.Equal(CheckVerdict.Keep, r.Verdict);
    }

    [Fact]
    public void The_tolerance_decides_what_is_left_as_it_is()
    {
        var off = Film.Srt(Film.Moved(Cues, 700));
        Assert.Equal(CheckVerdict.Shift, Judge(off).Verdict);
        Assert.Equal(CheckVerdict.Keep, Judge(off, settings: new CheckSettings { ToleranceMs = 1000 }).Verdict);
    }
}

/// <summary>A made-up subtitle source: what it offers per video, what each download gives back, and when it runs out.</summary>
internal sealed class FakeSource : ISubtitleSource
{
    public FakeSource(string account) { Account = account; }

    public string Account { get; }
    public Dictionary<string, List<Candidate>> Offers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the wider search (title only, any year) offers per video.</summary>
    public Dictionary<string, List<Candidate>> TitleOffers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> TitleSearched { get; } = new();
    public Dictionary<string, string> Files { get; } = new();
    public List<string> Searched { get; } = new();
    public List<string> Downloads { get; } = new();

    /// <summary>The source refuses once this many downloads were made (its own count, like a provider's).</summary>
    public int RefuseAfter { get; set; } = int.MaxValue;
    public Exception SearchFails { get; set; }

    /// <summary>A search that fails for some videos only: the error for a video's path, or null to answer.</summary>
    public Func<string, Exception> SearchFailsFor { get; set; }
    public Exception DownloadFails { get; set; }

    /// <summary>A download that fails for some offers only: the error for an offer's number, or null to hand the file over.</summary>
    public Func<string, Exception> DownloadFailsFor { get; set; }
    public string SaveInto { get; set; }
    public bool SavesItself => SaveInto != null;

    public Candidate Offer(string videoPath, string id, string release, MatchKind match = MatchKind.Ids, string srt = null, bool sdh = false)
    {
        var c = new Candidate
        {
            Account = Account, Provider = Account == Accounts.Own ? "OpenSubtitles" : "Open Subtitles", DownloadId = id, SubtitleId = id,
            ReleaseName = release, Language = "eng", Match = match, HearingImpaired = sdh, Format = "srt", Downloads = 100
        };
        if (!Offers.TryGetValue(videoPath, out var list)) Offers[videoPath] = list = new List<Candidate>();
        list.Add(c);
        if (srt != null) Files[id] = srt;
        return c;
    }

    public Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct)
    {
        Searched.Add(video.Path);
        if (SearchFails != null) throw SearchFails;
        var failure = SearchFailsFor?.Invoke(video.Path);
        if (failure != null) throw failure;
        return Task.FromResult(Offers.TryGetValue(video.Path, out var list) ? list.ToList() : new List<Candidate>());
    }

    public Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct)
    {
        TitleSearched.Add(video.Path);
        return Task.FromResult(TitleOffers.TryGetValue(video.Path, out var list) ? list.ToList() : new List<Candidate>());
    }

    /// <summary>An offer only the wider search finds.</summary>
    public Candidate OfferByTitle(string videoPath, string id, string release, string srt = null)
    {
        var c = Offer(videoPath, id, release, MatchKind.Name, srt);
        Offers[videoPath].Remove(c);
        c.WiderSearch = true;
        if (!TitleOffers.TryGetValue(videoPath, out var list)) TitleOffers[videoPath] = list = new List<Candidate>();
        list.Add(c);
        return c;
    }

    public Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct)
    {
        if (Downloads.Count >= RefuseAfter) throw new QuotaUsedUpException("You have downloaded your allowed 20 subtitles for 24h");
        if (DownloadFails != null) throw DownloadFails;
        var failure = DownloadFailsFor?.Invoke(candidate.DownloadId);
        if (failure != null) throw failure;
        Downloads.Add(candidate.DownloadId);
        var bytes = Film.Bytes(Files[candidate.DownloadId]);
        if (SaveInto == null) return Task.FromResult(new Downloaded { Bytes = bytes });
        // Like Emby's subtitle search: saves the file itself and says where.
        var path = Path.Combine(SaveInto, Path.GetFileNameWithoutExtension(video.Path) + ".en.srt");
        File.WriteAllBytes(path, bytes);
        return Task.FromResult(new Downloaded { SavedPath = path });
    }
}

public sealed class SubtitleFinderTests : IDisposable
{
    private readonly TempFolder _dir = new();
    private readonly ListLogger _log = new();
    private readonly FinderStateFile _state = new();
    private readonly DownloadRecord _record;
    private readonly FakeSource _own = new(Accounts.Own);
    private readonly FakeSource _emby = new(Accounts.Emby);
    private readonly List<CueTime> _cues = Film.Cues(150, 3);
    private readonly string _good;
    private readonly string _drifting;
    private DateTime _now = new(2026, 11, 27, 23, 0, 0, DateTimeKind.Utc);

    public SubtitleFinderTests()
    {
        _record = new DownloadRecord(_dir.Path, new TestJsonSerializer());
        _good = Film.Srt(_cues);
        _drifting = Film.Srt(Film.Stretched(_cues));
        _emby.SaveInto = _dir.Path;
    }

    public void Dispose() => _dir.Dispose();

    private VideoRef Video(string name) => new()
    {
        Path = _dir.File(name + ".1080p.BluRay.x264-GRP.mkv"), Name = name, Year = 2020, ImdbId = "tt1", RuntimeMs = _cues[^1].EndMs + 60_000
    };

    /// <summary>Where SubFinder saves the subtitle of one of these videos itself.</summary>
    private string OwnSubtitle(string name) => Path.Combine(_dir.Path, name + ".1080p.BluRay.x264-GRP.eng.srt");

    /// <summary>Where the made-up Emby search saves one.</summary>
    private string EmbySubtitle(string name) => Path.Combine(_dir.Path, name + ".1080p.BluRay.x264-GRP.en.srt");

    /// <summary>
    /// Makes the folder refuse a subtitle under this name, the way a full or read-only share does: the file it is first
    /// written as can't be made, because a folder of that name is in the way.
    /// </summary>
    private static string Block(string subtitlePath)
    {
        var inTheWay = SaveCheck.TempFor(subtitlePath);
        Directory.CreateDirectory(inTheWay);
        return inTheWay;
    }

    /// <param name="canSave">What the "can a file be written here?" check answers; null for the real check.</param>
    private async Task<(SubtitleFinder Finder, List<SourceBudget> Budgets)> Run(IList<VideoRef> videos, int own = 20, int emby = 20, FinderSettings settings = null,
        bool ownOnly = false, bool embyOnly = false, Func<string, string> canSave = null, CancellationToken? ct = null, Func<VideoRef, IList<string>> needs = null)
    {
        var budgets = new List<SourceBudget>();
        if (!embyOnly) budgets.Add(new SourceBudget(_own, own));
        if (!ownOnly) budgets.Add(new SourceBudget(_emby, emby));
        var finder = new SubtitleFinder(budgets, _record, _state, settings ?? new FinderSettings(), _log, "subfinder-test.txt")
        {
            ReadSpeech = (_, _) => Task.FromResult<(SpeechTrack, string)>((Film.Speech(_cues), null)),
            Pause = _ => Task.CompletedTask,
            UtcNow = () => _now
        };
        if (canSave != null) finder.CanSave = canSave;
        await finder.Run(videos, needs ?? (_ => new List<string> { "eng" }), null, ct ?? TestContext.Current.CancellationToken);
        return (finder, budgets);
    }

    [Fact]
    public async Task A_good_subtitle_is_saved_next_to_the_video_and_recorded()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, budgets) = await Run(new[] { video });

        var saved = Path.Combine(_dir.Path, "Alpha.1080p.BluRay.x264-GRP.eng.srt");
        Assert.True(File.Exists(saved));
        Assert.Equal(1, finder.Totals.Kept);
        Assert.Equal(1, finder.Totals.OwnUsed);
        Assert.Equal(19, budgets[0].Left);
        var entry = _record.All().Single();
        Assert.Equal(DownloadResults.Kept, entry.Result);
        Assert.Equal(saved, entry.SavedPath);
        Assert.Equal(Accounts.Own, entry.Account);
        Assert.Equal("ID", entry.Match);
        Assert.True(FileStamp.Of(video.Path).Matches(entry.VideoStamp));     // so the entry only follows this same file when it moves
        Assert.Empty(_emby.Searched);      // nothing more to look for
        Assert.Empty(_state.Failures);
        Assert.Empty(Directory.GetFileSystemEntries(_dir.Path, SaveCheck.TempPattern));
    }

    [Fact]
    public async Task A_subtitle_off_by_a_fixed_amount_is_moved_then_saved()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: Film.Srt(Film.Moved(_cues, 3000)));
        var (finder, _) = await Run(new[] { video });

        Assert.Equal(1, finder.Totals.Shifted);
        var entry = _record.All().Single();
        Assert.Equal(DownloadResults.Shifted, entry.Result);
        Assert.InRange(entry.OffsetMs, -3040, -2960);
        // What's on disk is in sync now.
        var onDisk = SrtTimes.Read(File.ReadAllText(entry.SavedPath));
        Assert.InRange(onDisk[0].StartMs - _cues[0].StartMs, -40, 40);
    }

    [Fact]
    public async Task A_bad_download_is_rejected_and_the_next_best_is_tried()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _drifting);
        _own.Offer(video.Path, "2", "Alpha.2020.720p.BluRay.x264-OTHER", srt: _good);
        var (finder, budgets) = await Run(new[] { video });

        Assert.Equal(new[] { "1", "2" }, _own.Downloads);
        Assert.Equal(1, finder.Totals.Rejected);
        Assert.Equal(1, finder.Totals.Kept);
        Assert.Equal(18, budgets[0].Left);        // the rejected one counts against the day too
        Assert.Equal(DownloadResults.Rejected, _record.All().Single(e => e.SubtitleId == "1").Result);
        Assert.Empty(_state.Failures);
    }

    [Fact]
    public async Task A_rejected_copy_is_never_downloaded_again()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _drifting);
        await Run(new[] { video }, ownOnly: true);
        Assert.Equal(FailureKinds.Checks, _state.Failures[video.Path].Kind);

        // The next day: the same offer, from both accounts. Nothing is downloaded.
        _now = _now.AddDays(1);
        _emby.Offer(video.Path, "emby-1", "alpha 2020 1080p bluray x264 grp", srt: _drifting);
        var (finder, budgets) = await Run(new[] { video });
        Assert.Equal(new[] { "1" }, _own.Downloads);
        Assert.Empty(_emby.Downloads);
        Assert.Equal(20, budgets[0].Left);
        Assert.Equal(20, budgets[1].Left);
        Assert.Contains(_log.Lines, l => l.Contains("rejected for this video"));
        Assert.Equal(1, finder.Totals.NothingFound);
    }

    [Fact]
    public async Task The_same_bad_file_under_another_name_costs_one_download_then_is_blocked()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _drifting);
        await Run(new[] { video }, ownOnly: true, settings: new FinderSettings { MaxFailedRuns = 0 });

        _own.Offers.Clear();
        _own.Offer(video.Path, "9", "Alpha.2020.Reupload", srt: _drifting);
        await Run(new[] { video }, ownOnly: true, settings: new FinderSettings { MaxFailedRuns = 0 });
        var again = _record.All().Single(e => e.SubtitleId == "9");
        Assert.Equal(DownloadResults.Rejected, again.Result);
        Assert.Contains("the same file as one rejected", again.Reason);
    }

    [Fact]
    public async Task When_the_own_account_runs_out_the_run_carries_on_with_embys_in_the_middle_of_a_video()
    {
        var a = Video("Alpha");
        var b = Video("Beta");
        var c = Video("Gamma");
        foreach (var v in new[] { a, b, c })
        {
            _own.Offer(v.Path, "own-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
            _emby.Offer(v.Path, "emby-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        }
        _own.RefuseAfter = 1;       // the provider's count says one was left, whatever ours says
        var (finder, budgets) = await Run(new[] { a, b, c });

        Assert.Equal(new[] { "own-Alpha" }, _own.Downloads);
        Assert.Equal(new[] { "emby-Beta", "emby-Gamma" }, _emby.Downloads);   // Beta kept its place
        Assert.Equal(3, finder.Totals.Kept);
        Assert.Equal(1, finder.Totals.OwnUsed);
        Assert.Equal(2, finder.Totals.EmbyUsed);
        Assert.True(budgets[0].Refused);
        Assert.Equal(new[] { Accounts.Own, Accounts.Emby, Accounts.Emby }, _record.All().OrderBy(e => e.VideoPath).Select(e => e.Account));
        Assert.Contains(_log.Lines, l => l.Contains("out of downloads") && l.Contains("carrying on with Emby's account"));
    }

    [Fact]
    public async Task The_run_stops_when_both_budgets_are_spent_and_later_videos_wait_unrecorded()
    {
        var videos = Enumerable.Range(1, 5).Select(i => Video("Film" + i)).ToList();
        foreach (var v in videos) _own.Offer(v.Path, "own-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        foreach (var v in videos) _emby.Offer(v.Path, "emby-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, _) = await Run(videos, own: 2, emby: 1);

        Assert.Equal(3, finder.Totals.Kept);
        Assert.Equal(new[] { "own-Film1", "own-Film2" }, _own.Downloads);
        Assert.Equal(new[] { "emby-Film3" }, _emby.Downloads);
        Assert.Contains("no downloads are left", finder.Totals.Stopped);
        Assert.Empty(_state.Failures);                                 // Film4 and Film5 simply wait
        Assert.DoesNotContain(videos[3].Path, _own.Searched);
    }

    [Fact]
    public async Task Embys_refusal_ends_the_run_and_is_noted()
    {
        var a = Video("Alpha");
        var b = Video("Beta");
        _emby.Offer(a.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        _emby.Offer(b.Path, "2", "Beta.2020.1080p.BluRay.x264-GRP", srt: _good);
        _emby.RefuseAfter = 0;      // Emby used the day's downloads itself; our count didn't know
        var (finder, budgets) = await Run(new[] { a, b }, embyOnly: true);

        Assert.Equal(0, finder.Totals.Kept);
        Assert.True(budgets[0].Refused);
        Assert.Empty(_record.All());
        Assert.Empty(_state.Failures);
        Assert.Single(_emby.Searched);
    }

    [Fact]
    public async Task Emby_saves_the_file_itself_and_a_rejected_one_is_deleted()
    {
        var video = Video("Alpha");
        _emby.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _drifting);
        _emby.Offer(video.Path, "2", "Alpha.2020.720p.BluRay.x264-OTHER", srt: Film.Srt(Film.Moved(_cues, -1500)));
        var (finder, _) = await Run(new[] { video }, embyOnly: true);

        Assert.Equal(1, finder.Totals.Rejected);
        Assert.Equal(1, finder.Totals.Shifted);
        var saved = Path.Combine(_dir.Path, "Alpha.1080p.BluRay.x264-GRP.en.srt");
        Assert.Equal(saved, _record.All().Single(e => e.Result == DownloadResults.Shifted).SavedPath);
        // The file Emby saved was rewritten in place, in sync.
        Assert.InRange(SrtTimes.Read(File.ReadAllText(saved))[0].StartMs - _cues[0].StartMs, -40, 40);
        Assert.Single(Directory.GetFiles(_dir.Path, "*.srt"));
    }

    [Fact]
    public async Task Nothing_on_offer_is_remembered_and_not_asked_again_until_the_days_have_passed()
    {
        var video = Video("Alpha");
        var (first, _) = await Run(new[] { video });
        Assert.Equal(1, first.Totals.NothingFound);
        Assert.Equal(FailureKinds.Nothing, _state.Failures[video.Path].Kind);
        Assert.Single(_own.Searched);

        _now = _now.AddDays(5);
        var (second, _) = await Run(new[] { video });
        Assert.Equal(1, second.Totals.Skipped);
        Assert.Single(_own.Searched);

        _now = _now.AddDays(30);
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (third, _) = await Run(new[] { video });
        Assert.Equal(1, third.Totals.Kept);
        Assert.Empty(_state.Failures);
    }

    [Fact]
    public async Task A_video_stops_being_tried_after_the_set_number_of_failed_runs()
    {
        var video = Video("Alpha");
        for (var i = 1; i <= 4; i++) _own.Offer(video.Path, i.ToString(), $"Alpha.2020.Release{i}", srt: Film.Srt(Film.Stretched(Film.Cues(150, 3 + i))));
        var settings = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 2 };
        await Run(new[] { video }, ownOnly: true, settings: settings);
        await Run(new[] { video }, ownOnly: true, settings: settings);
        var (third, _) = await Run(new[] { video }, ownOnly: true, settings: settings);

        Assert.Equal(new[] { "1", "2" }, _own.Downloads);
        Assert.Equal(1, third.Totals.Skipped);
        Assert.Equal(2, _state.Failures[video.Path].Count);
        Assert.Contains("failed the checks", _state.Failures[video.Path].LastReason());
    }

    [Fact]
    public async Task Skipped_videos_are_tried_again_at_the_end_with_their_own_number_of_downloads_and_never_the_same_subtitle()
    {
        var video = Video("Alpha");
        for (var i = 1; i <= 6; i++) _own.Offer(video.Path, i.ToString(), $"Alpha.2020.Release{i}", srt: Film.Srt(Film.Stretched(Film.Cues(150, 3 + i))));
        var off = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 2 };
        await Run(new[] { video }, ownOnly: true, settings: off);
        await Run(new[] { video }, ownOnly: true, settings: off);
        Assert.Equal(new[] { "1", "2" }, _own.Downloads);

        var on = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 2, RetryErrorsWhenDone = true, RetryErrorDownloads = 3 };
        var (third, _) = await Run(new[] { video }, ownOnly: true, settings: on);
        // Three new ones; the two rejected before are never downloaded again.
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, _own.Downloads);
        Assert.Equal(1, third.Totals.TriedAgain);
        Assert.Equal(0, third.Totals.Skipped);
        Assert.Contains("1 from the Errors tab tried again", SubtitleFinder.Describe(third.Totals));
    }

    [Fact]
    public async Task Skipped_videos_are_tried_again_only_after_every_other_video_and_a_good_one_comes_off_the_Errors_tab()
    {
        var alpha = Video("Alpha");
        var beta = Video("Beta");
        _own.Offer(alpha.Path, "1", "Alpha.2020.Release1", srt: Film.Srt(Film.Stretched(Film.Cues(150, 4))));
        var off = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 1 };
        await Run(new[] { alpha }, ownOnly: true, settings: off);
        Assert.True(_state.Failures.ContainsKey(alpha.Path));

        _own.Offer(alpha.Path, "2", "Alpha.2020.Release2", srt: _good);
        _own.Offer(beta.Path, "3", "Beta.2020.Release3", srt: _good);
        var on = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 1, RetryErrorsWhenDone = true, RetryErrorDownloads = 2 };
        var (run, _) = await Run(new[] { alpha, beta }, ownOnly: true, settings: on);
        // Beta first, though Alpha comes first in the list: the skipped video waits for the end.
        Assert.Equal(new[] { "1", "3", "2" }, _own.Downloads);
        Assert.Equal(2, run.Totals.Kept);
        Assert.False(_state.Failures.ContainsKey(alpha.Path));
    }

    [Fact]
    public async Task Skipped_videos_are_not_tried_again_when_the_run_stopped_early_or_the_option_is_off()
    {
        var alpha = Video("Alpha");
        var beta = Video("Beta");
        _own.Offer(alpha.Path, "1", "Alpha.2020.Release1", srt: Film.Srt(Film.Stretched(Film.Cues(150, 4))));
        var off = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 1 };
        await Run(new[] { alpha }, ownOnly: true, settings: off);

        _own.Offer(alpha.Path, "2", "Alpha.2020.Release2", srt: _good);
        _own.Offer(beta.Path, "3", "Beta.2020.Release3", srt: _good);
        // Only one download left for the day: Beta uses it, and the run stops before the second go.
        var on = new FinderSettings { DownloadsPerVideo = 1, MaxFailedRuns = 1, RetryErrorsWhenDone = true };
        var (stopped, _) = await Run(new[] { alpha, beta }, own: 1, ownOnly: true, settings: on);
        Assert.Equal(new[] { "1", "3" }, _own.Downloads);
        Assert.Equal(0, stopped.Totals.TriedAgain);

        var (offRun, _) = await Run(new[] { alpha }, ownOnly: true, settings: off);
        Assert.Equal(new[] { "1", "3" }, _own.Downloads);
        Assert.Equal(1, offRun.Totals.Skipped);
    }

    [Fact]
    public async Task Videos_skipped_because_nothing_was_on_offer_are_not_tried_again_early()
    {
        var video = Video("Alpha");
        await Run(new[] { video });
        Assert.Equal(FailureKinds.Nothing, _state.Failures[video.Path].Kind);
        _now = _now.AddDays(1);
        var (second, _) = await Run(new[] { video }, settings: new FinderSettings { RetryErrorsWhenDone = true });
        Assert.Equal(1, second.Totals.Skipped);
        Assert.Equal(0, second.Totals.TriedAgain);
        Assert.Single(_own.Searched);
    }

    [Fact]
    public async Task Test_mode_downloads_and_records_nothing_but_says_what_it_would_do()
    {
        var a = Video("Alpha");
        var b = Video("Beta");
        _own.Offer(a.Path, "1", "Alpha.2020.720p.WEB.x264-OTHER", srt: _good);
        _own.Offer(a.Path, "2", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, budgets) = await Run(new[] { a, b }, settings: new FinderSettings { TestMode = true });

        Assert.Empty(_own.Downloads);
        Assert.Empty(_record.All());
        Assert.Empty(_state.Failures);
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.srt"));
        Assert.Equal(1, finder.Totals.WouldDownload);
        Assert.Equal(1, finder.Totals.NothingFound);
        Assert.Equal(19, budgets[0].Left);
        Assert.Contains(_log.Lines, l => l.Contains("TEST MODE") && l.Contains("would download") && l.Contains("x264-GRP"));
    }

    [Fact]
    public async Task A_source_that_cannot_be_searched_is_dropped_and_the_other_carries_on()
    {
        var video = Video("Alpha");
        _own.SearchFails = new SourceUnavailableException("the OpenSubtitles sign-in failed (HTTP 401)");
        _emby.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, budgets) = await Run(new[] { video, Video("Beta") });

        Assert.Equal(1, finder.Totals.Kept);
        Assert.Contains("sign-in failed", budgets[0].Finished);
        Assert.Single(_own.Searched);                       // not asked again for Beta
        // Beta had nothing from Emby, and the own account wasn't asked: it's noted as nothing found by the source that answered.
        Assert.Equal(2, _emby.Searched.Count);
    }

    [Fact]
    public async Task Three_failed_downloads_in_a_row_end_a_sources_part_of_the_run()
    {
        var video = Video("Alpha");
        for (var i = 1; i <= 5; i++) _own.Offer(video.Path, i.ToString(), $"Alpha.2020.Release{i}", srt: _good);
        _own.DownloadFails = new IOException("HTTP 503");
        var (finder, budgets) = await Run(new[] { video }, ownOnly: true, settings: new FinderSettings { DownloadsPerVideo = 5 });

        Assert.Contains("3 downloads in a row", budgets[0].Finished);
        Assert.Equal(20, budgets[0].Left);                                  // nothing came off the allowance
        Assert.Equal(3, _record.All().Count(e => e.Result == DownloadResults.Failed && !e.Counted));
        Assert.Empty(_state.Failures);                                      // not the video's fault
        Assert.Equal(0, finder.Totals.Kept);
    }

    [Fact]
    public async Task The_search_cap_ends_a_run_and_videos_that_need_nothing_do_not_count()
    {
        var videos = Enumerable.Range(1, 6).Select(i => Video("Film" + i)).ToList();
        var budgets = new List<SourceBudget> { new(_own, 20) };
        var finder = new SubtitleFinder(budgets, _record, _state, new FinderSettings { SearchesPerRun = 2 }, _log, "log") { Pause = _ => Task.CompletedTask, UtcNow = () => _now };
        // Film1 and Film2 have their subtitle already.
        await finder.Run(videos, v => v.Name is "Film1" or "Film2" ? new List<string>() : new List<string> { "eng" }, null, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { videos[2].Path, videos[3].Path }, _own.Searched);
        Assert.Contains("the most for one run", finder.Totals.Stopped);
    }

    [Fact]
    public async Task Ads_are_taken_out_before_a_subtitle_is_saved()
    {
        var video = Video("Alpha");
        var withAd = _good + $"151\r\n{SrtTimes.Format(_cues[^1].EndMs + 2000)} --> {SrtTimes.Format(_cues[^1].EndMs + 5000)}\r\nSupport us and become VIP member to remove all ads from www.OpenSubtitles.org\r\n\r\n";
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: withAd);
        await Run(new[] { video }, settings: new FinderSettings { AdRules = new SubtitleAdRules(SubtitleAdRules.DefaultList) });

        var saved = File.ReadAllText(_record.All().Single().SavedPath);
        Assert.DoesNotContain("OpenSubtitles", saved);
        Assert.Contains("I don't know what you want from me.", saved);
    }

    // ---- a source that is slow or down (found in the code review)

    [Fact]
    public async Task A_search_that_gets_no_answer_in_time_does_not_stop_the_run_and_the_video_waits()
    {
        var a = Video("Alpha");
        var b = Video("Beta");
        // What a source's own time limit raises: the same error as Stop.
        _own.SearchFailsFor = p => p == a.Path ? new TaskCanceledException("A task was canceled.") : null;
        _own.Offer(b.Path, "2", "Beta.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, budgets) = await Run(new[] { a, b }, ownOnly: true);

        Assert.Equal(1, finder.Totals.Kept);                // the run went on to Beta
        Assert.Null(finder.Totals.Stopped);
        Assert.Null(budgets[0].Finished);                   // one slow answer doesn't end the account's part of the run
        Assert.Empty(_state.Failures);                      // Alpha waits for the next run, with nothing held against it
        Assert.Contains(_log.Lines, l => l.Contains(a.Path) && l.Contains("it gave no answer in time") && l.Contains("waits for the next run"));
        Assert.DoesNotContain(_log.Lines, l => l.Contains("A task was canceled"));
    }

    [Fact]
    public async Task Three_searches_in_a_row_that_fail_end_a_sources_part_of_the_run_and_the_other_carries_on()
    {
        var videos = Enumerable.Range(1, 5).Select(i => Video("Film" + i)).ToList();
        _own.SearchFails = new IOException("the OpenSubtitles search failed (HTTP 503)");
        foreach (var v in videos) _emby.Offer(v.Path, "emby-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, budgets) = await Run(videos);

        Assert.Equal(3, _own.Searched.Count);               // not asked a fourth time
        Assert.Contains("couldn't be searched: the OpenSubtitles search failed (HTTP 503)", budgets[0].Finished);
        Assert.Equal(5, finder.Totals.Kept);                // Emby's account found one for every video
        Assert.Equal(5, finder.Totals.EmbyUsed);
        Assert.Empty(_state.Failures);
    }

    [Fact]
    public async Task A_search_that_answers_starts_the_count_of_failed_ones_again()
    {
        var videos = Enumerable.Range(1, 6).Select(i => Video("Film" + i)).ToList();
        // Two fail, one answers, two fail, one answers: never three in a row.
        _own.SearchFailsFor = p => p == videos[2].Path || p == videos[5].Path ? null : new TimeoutException("OpenSubtitles didn't answer within 60 seconds, twice");
        var (finder, budgets) = await Run(videos, ownOnly: true);

        Assert.Null(budgets[0].Finished);
        Assert.Equal(6, _own.Searched.Count);
        // Only the two that got an answer are on record as having nothing on offer; the other four wait.
        Assert.Equal(new[] { videos[2].Path, videos[5].Path }, _state.Failures.Keys.OrderBy(k => k));
        Assert.Equal(2, finder.Totals.NothingFound);
    }

    [Fact]
    public async Task Stop_still_stops_a_run()
    {
        using var stop = new CancellationTokenSource();
        _own.SearchFailsFor = _ =>
        {
            stop.Cancel();
            return new OperationCanceledException(stop.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new[] { Video("Alpha"), Video("Beta") }, ownOnly: true, ct: stop.Token));

        Assert.Single(_own.Searched);
        Assert.Empty(_state.Failures);
    }

    [Fact]
    public async Task A_download_that_gets_no_answer_in_time_is_a_failed_download_and_the_next_one_is_tried()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        _own.Offer(video.Path, "2", "Alpha.2020.720p.BluRay.x264-OTHER", srt: _good);
        _own.DownloadFailsFor = id => id == "1" ? new TaskCanceledException("A task was canceled.") : null;
        var (finder, budgets) = await Run(new[] { video }, ownOnly: true);

        Assert.Equal(1, finder.Totals.Kept);
        Assert.Equal(new[] { "2" }, _own.Downloads);
        Assert.Equal(19, budgets[0].Left);
        var failed = _record.All().Single(e => e.Result == DownloadResults.Failed);
        Assert.Equal("1", failed.SubtitleId);
        Assert.Equal("it gave no answer in time", failed.Reason);
        Assert.False(failed.Counted);
        Assert.Empty(_state.Failures);
    }

    // ---- a subtitle that can't be saved (found in the code review)

    [Fact]
    public async Task A_subtitle_that_could_not_be_saved_is_not_downloaded()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        Block(OwnSubtitle("Alpha"));
        var (finder, budgets) = await Run(new[] { video }, ownOnly: true);

        Assert.Empty(_own.Downloads);
        Assert.Equal(20, budgets[0].Left);
        Assert.Empty(_record.All());
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.srt"));
        Assert.Equal(1, finder.Totals.NotSaved);
        Assert.Equal(0, finder.Totals.FailedChecks);
        Assert.Equal(0, finder.Totals.NothingFound);
        var failed = _state.Failures[video.Path];
        Assert.Equal(FailureKinds.Save, failed.Kind);
        Assert.Equal(0, failed.Count);                      // no download was used, so it isn't a failed run
        Assert.StartsWith("no English subtitle was downloaded, because it couldn't be saved next to the video: ", failed.LastReason());
        Assert.Contains(_log.Lines, l => l.StartsWith("Warn") && l.Contains("couldn't be saved next to the video"));
    }

    [Fact]
    public async Task A_video_whose_subtitle_could_not_be_saved_is_not_asked_about_again_until_it_can_be_and_then_carries_on_by_itself()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        var inTheWay = Block(OwnSubtitle("Alpha"));
        await Run(new[] { video }, ownOnly: true);
        Assert.Single(_own.Searched);

        // Day after day with the folder as it is: no search, no download, and never a failed run however many pass.
        for (var day = 1; day <= 5; day++)
        {
            _now = _now.AddDays(1);
            _log.Lines.Clear();
            var (again, _) = await Run(new[] { video }, ownOnly: true);
            Assert.Equal(0, again.Totals.Searched);
            Assert.Equal(0, again.Totals.Skipped);
            Assert.Equal(1, again.Totals.NotSaved);
            // Said once, on the first day: after that only in the details.
            Assert.DoesNotContain(_log.Lines, l => l.StartsWith("Warn"));
        }
        Assert.Single(_own.Searched);
        Assert.Empty(_own.Downloads);
        Assert.Equal(0, _state.Failures[video.Path].Count);
        Assert.Single(_state.Failures[video.Path].Attempts);

        // The folder is put right: the next run gets the subtitle, with nothing to press.
        Directory.Delete(inTheWay);
        _now = _now.AddDays(1);
        var (after, _) = await Run(new[] { video }, ownOnly: true);
        Assert.Equal(1, after.Totals.Kept);
        Assert.True(File.Exists(OwnSubtitle("Alpha")));
        Assert.Empty(_state.Failures);
        Assert.Empty(Directory.GetFileSystemEntries(_dir.Path, SaveCheck.TempPattern));
    }

    [Fact]
    public async Task Embys_search_still_gets_its_turn_for_a_video_SubFinder_cannot_save_a_subtitle_for()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        _emby.Offer(video.Path, "emby-1", "Alpha.2020.720p.WEB.x264-OTHER", srt: _good);
        Block(OwnSubtitle("Alpha"));
        var (finder, _) = await Run(new[] { video });

        Assert.Empty(_own.Downloads);
        Assert.Equal(new[] { "emby-1" }, _emby.Downloads);  // Emby saves where Emby is set to, which may well work
        Assert.Equal(1, finder.Totals.Kept);
        Assert.Equal(0, finder.Totals.NotSaved);
        Assert.Empty(_state.Failures);
    }

    [Fact]
    public async Task A_download_that_was_spent_and_could_not_be_saved_is_not_a_failed_check_and_no_second_one_is_spent()
    {
        var video = Video("Alpha");
        _own.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        _own.Offer(video.Path, "2", "Alpha.2020.720p.BluRay.x264-OTHER", srt: _good);
        _emby.Offer(video.Path, "emby-1", "Alpha.2020.720p.WEB.x264-THIRD", srt: _good);
        Block(OwnSubtitle("Alpha"));
        // The folder took a file when it was asked, and not a moment later (it filled up in between).
        var (finder, budgets) = await Run(new[] { video }, canSave: _ => null, settings: new FinderSettings { DownloadsPerVideo = 5 });

        Assert.Equal(new[] { "1" }, _own.Downloads);        // not a second one that would end the same way
        Assert.Empty(_emby.Downloads);
        Assert.Equal(19, budgets[0].Left);
        Assert.Equal(0, finder.Totals.Rejected);
        Assert.Equal(0, finder.Totals.FailedChecks);
        Assert.Equal(1, finder.Totals.NotSaved);
        Assert.Null(finder.Totals.Stopped);
        var failed = _state.Failures[video.Path];
        Assert.Equal(FailureKinds.Save, failed.Kind);
        Assert.Equal(1, failed.Count);                      // a download was used: this one is a failed run
        Assert.StartsWith("the English subtitle that passed the checks couldn't be saved: ", failed.LastReason());
        var entry = _record.All().Single();
        Assert.Equal(DownloadResults.Failed, entry.Result);
        Assert.StartsWith("couldn't save it: ", entry.Reason);
        Assert.True(entry.Counted);                         // it came off the day's allowance
        // Not a bad copy: it may be downloaded again once the folder takes files.
        Assert.Null(_record.WhyBlocked(video.Path, _own.Offers[video.Path][0]));
        Assert.Null(_record.WhyBlockedText(video.Path, entry.TextHash));
        Assert.Empty(Directory.GetFiles(_dir.Path, "*.srt"));
    }

    [Fact]
    public async Task Two_downloads_in_a_row_that_could_not_be_saved_end_the_run()
    {
        var videos = Enumerable.Range(1, 4).Select(i => Video("Film" + i)).ToList();
        foreach (var v in videos)
        {
            _own.Offer(v.Path, "own-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
            Block(OwnSubtitle(v.Name));
        }
        var (finder, budgets) = await Run(videos, ownOnly: true, canSave: _ => null);

        Assert.Equal(new[] { "own-Film1", "own-Film2" }, _own.Downloads);
        Assert.Equal(18, budgets[0].Left);                  // two were lost, not one for every video in the library
        Assert.Equal(2, finder.Totals.NotSaved);
        Assert.StartsWith("2 subtitles in a row were downloaded but couldn't be saved (", finder.Totals.Stopped);
        Assert.EndsWith("check that Emby can write to the media folders and that they have room", finder.Totals.Stopped);
        Assert.DoesNotContain(videos[2].Path, _own.Searched);
    }

    [Fact]
    public async Task A_subtitle_that_is_saved_starts_the_count_of_unsaved_ones_again()
    {
        var videos = Enumerable.Range(1, 4).Select(i => Video("Film" + i)).ToList();
        foreach (var v in videos) _own.Offer(v.Path, "own-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        // One folder in two is in trouble: that is those folders, not the whole library.
        Block(OwnSubtitle("Film1"));
        Block(OwnSubtitle("Film3"));
        var (finder, _) = await Run(videos, ownOnly: true, canSave: _ => null);

        Assert.Null(finder.Totals.Stopped);
        Assert.Equal(2, finder.Totals.Kept);
        Assert.Equal(2, finder.Totals.NotSaved);
        Assert.Equal(4, _own.Downloads.Count);
    }

    [Fact]
    public async Task A_video_that_failed_to_save_twice_with_a_download_spent_is_left_alone_like_one_that_failed_the_checks()
    {
        var video = Video("Alpha");
        for (var i = 1; i <= 4; i++) _own.Offer(video.Path, i.ToString(), $"Alpha.2020.Release{i}", srt: _good);
        Block(OwnSubtitle("Alpha"));
        var settings = new FinderSettings { MaxFailedRuns = 2 };
        await Run(new[] { video }, ownOnly: true, canSave: _ => null, settings: settings);
        await Run(new[] { video }, ownOnly: true, canSave: _ => null, settings: settings);
        var (third, _) = await Run(new[] { video }, ownOnly: true, canSave: _ => null, settings: settings);

        Assert.Equal(2, _own.Downloads.Count);
        Assert.Equal(1, third.Totals.Skipped);
        Assert.Equal(2, _state.Failures[video.Path].Count);
    }

    [Fact]
    public async Task A_file_Emby_saved_out_of_sync_is_deleted_when_it_cannot_be_put_right()
    {
        var video = Video("Alpha");
        _emby.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: Film.Srt(Film.Moved(_cues, -1500)));
        Block(EmbySubtitle("Alpha"));
        var (finder, _) = await Run(new[] { video }, embyOnly: true);

        // Left there, a second and a half out, it would count as the video's subtitle and never be replaced.
        Assert.False(File.Exists(EmbySubtitle("Alpha")));
        Assert.Equal(0, finder.Totals.Shifted);
        Assert.Equal(1, finder.Totals.NotSaved);
        Assert.Equal(FailureKinds.Save, _state.Failures[video.Path].Kind);
        Assert.Equal(DownloadResults.Failed, _record.All().Single().Result);
    }

    [Fact]
    public async Task A_file_Emby_saved_in_sync_stays_when_only_its_ads_could_not_be_taken_out()
    {
        var video = Video("Alpha");
        var withAd = _good + $"151\r\n{SrtTimes.Format(_cues[^1].EndMs + 2000)} --> {SrtTimes.Format(_cues[^1].EndMs + 5000)}\r\nSupport us and become VIP member to remove all ads from www.OpenSubtitles.org\r\n\r\n";
        _emby.Offer(video.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: withAd);
        Block(EmbySubtitle("Alpha"));
        var (finder, _) = await Run(new[] { video }, embyOnly: true, settings: new FinderSettings { AdRules = new SubtitleAdRules(SubtitleAdRules.DefaultList) });

        Assert.Equal(1, finder.Totals.Kept);
        Assert.Equal(0, finder.Totals.NotSaved);
        Assert.Contains("OpenSubtitles", File.ReadAllText(EmbySubtitle("Alpha")));    // as Emby saved it: it couldn't be rewritten
        var entry = _record.All().Single();
        Assert.Equal(DownloadResults.Kept, entry.Result);
        Assert.Equal(EmbySubtitle("Alpha"), entry.SavedPath);
        Assert.Empty(_state.Failures);
        Assert.Contains(_log.Lines, l => l.Contains("kept the") && l.Contains("1 ad line couldn't be taken out"));
    }

    [Fact]
    public async Task A_video_that_was_not_asked_about_does_not_count_towards_the_most_for_one_run()
    {
        var videos = Enumerable.Range(1, 4).Select(i => Video("Film" + i)).ToList();
        foreach (var v in videos) _own.Offer(v.Path, "own-" + v.Name, v.Name + ".2020.1080p.BluRay.x264-GRP", srt: _good);
        // The first two are known not to take a subtitle file, and still don't.
        foreach (var v in videos.Take(2))
        {
            Block(OwnSubtitle(v.Name));
            Failures.Record(_state, v.Path, FailureKinds.Save, "eng", FileStamp.Of(v.Path), "the folder is read-only", "log", _now.AddDays(-1), counted: false);
        }
        var (finder, _) = await Run(videos, ownOnly: true, settings: new FinderSettings { SearchesPerRun = 2 });

        Assert.Equal(new[] { videos[2].Path, videos[3].Path }, _own.Searched);
        Assert.Equal(2, finder.Totals.Searched);
        Assert.Equal(2, finder.Totals.Kept);
        Assert.Equal(2, finder.Totals.NotSaved);
    }

    [Fact]
    public async Task A_video_whose_file_is_not_there_keeps_its_place_on_the_Errors_tab_and_its_count()
    {
        var gone = Video("Alpha");      // its share is off, or it was deleted and Emby hasn't noticed
        var has = Video("Beta");        // has its subtitle now
        var wants = Video("Gamma");
        Failures.Record(_state, gone.Path, FailureKinds.Checks, "eng", FileStamp.Of(gone.Path), "its timing drifts", "log", _now.AddDays(-1));
        Failures.Record(_state, has.Path, FailureKinds.Checks, "eng", FileStamp.Of(has.Path), "its timing drifts", "log", _now.AddDays(-1));
        _own.Offer(gone.Path, "1", "Alpha.2020.1080p.BluRay.x264-GRP", srt: _good);
        _own.Offer(wants.Path, "3", "Gamma.2020.1080p.BluRay.x264-GRP", srt: _good);
        var (finder, _) = await Run(new[] { gone, has, wants }, ownOnly: true,
            needs: v => v == gone ? null : v == has ? new List<string>() : new List<string> { "eng" });

        // Not seen isn't "has what it needs": one failed run stays one failed run.
        Assert.Equal(1, _state.Failures[gone.Path].Count);
        Assert.False(_state.Failures.ContainsKey(has.Path));
        Assert.Equal(new[] { wants.Path }, _own.Searched);
        Assert.Equal(1, finder.Totals.NotThere);
        Assert.Equal(1, finder.Totals.Kept);
        Assert.Contains(_log.Lines, l => l.StartsWith("Warn") && l.Contains("1 video file wasn't there when the run came to it"));
    }

    [Fact]
    public void The_summary_reads_as_a_sentence()
    {
        var text = SubtitleFinder.Describe(new RunSummary { Kept = 3, Shifted = 1, Rejected = 2, Searched = 9, NothingFound = 4, OwnUsed = 5, EmbyUsed = 1, Stopped = "no downloads are left" });
        Assert.StartsWith("4 subtitles kept (1 moved to fit), 2 rejected; 9 videos asked about, 4 with nothing on offer.", text);
        Assert.Contains("5 on SubFinder's own account, 1 on Emby's", text);
        Assert.EndsWith("Stopped early: no downloads are left.", text);

        Assert.DoesNotContain("couldn't be saved", text);
        Assert.Contains(", 2 whose subtitle couldn't be saved (Errors tab)", SubtitleFinder.Describe(new RunSummary { NotSaved = 2 }));
        Assert.DoesNotContain("wasn't there", text);
        Assert.Contains(", 7 whose file wasn't there.", SubtitleFinder.Describe(new RunSummary { NotThere = 7 }));
    }
}
