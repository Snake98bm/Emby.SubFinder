using Emby.SubFinder.Core;
using Xunit;

namespace Emby.SubFinder.Tests;

public class SmallDriftTests
{
    private static readonly List<CueTime> Cues = Film.Cues(300, 6);
    private static readonly SpeechTrack Speech = Film.Speech(Cues);

    // The same cues, late by nothing at the start and by driftMs at the end, plus a fixed amount.
    private static List<CueTime> Drifting(long driftMs, long plusMs = 0)
    {
        double total = Cues[^1].EndMs;
        return Cues.Select(c => new CueTime(c.StartMs + (long)(driftMs * (c.StartMs / total)) + plusMs, c.EndMs + (long)(driftMs * (c.EndMs / total)) + plusMs)).ToList();
    }

    private static CheckResult Judge(List<CueTime> cues) =>
        SubtitleCheck.Judge(Film.Srt(cues), "eng", false, Cues[^1].EndMs + 60_000, Speech, null, new CheckSettings());

    [Fact]
    public void A_file_that_drifts_a_little_is_kept_and_moved_to_the_middle()
    {
        // 0.9 s from first line to last: start, middle and end disagree by about 0.6 s, as The Waterboy's did.
        var r = Judge(Drifting(900, plusMs: 5000));
        Assert.NotEqual(CheckVerdict.Reject, r.Verdict);
        Assert.Equal(CheckVerdict.Shift, r.Verdict);
        // Moved back by the fixed 5 s plus about half the drift, so no line is more than about 0.45 s off.
        Assert.InRange(r.OffsetMs, -5650, -5250);
    }

    [Fact]
    public void A_file_that_drifts_a_lot_is_still_rejected()
    {
        var r = Judge(Drifting(4000));
        Assert.Equal(CheckVerdict.Reject, r.Verdict);
    }
}
