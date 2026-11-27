using System;

namespace Emby.SubFinder.Core
{
    /// <summary>What a source says about its allowance; null fields when it doesn't say.</summary>
    public sealed class QuotaInfo
    {
        public int? Remaining { get; set; }
        public int? Allowed { get; set; }
        public DateTime? ResetUtc { get; set; }
    }

    /// <summary>How many downloads a run may make on each account.</summary>
    public static class Budget
    {
        public const int NoLimit = 1_000_000;

        /// <summary>
        /// Emby's account doesn't say what's left, so it's counted: the daily limit, less what SubFinder, SubRemover and
        /// AudioRemover downloaded since the last reset, less the downloads to leave unused. A limit of 0 means no limit.
        /// </summary>
        public static int ForEmby(int dailyLimit, int leaveUnused, int usedBySubFinder, int usedByOtherPlugins)
        {
            if (dailyLimit <= 0) return NoLimit;
            return Math.Max(0, dailyLimit - Math.Max(0, leaveUnused) - Math.Max(0, usedBySubFinder) - Math.Max(0, usedByOtherPlugins));
        }

        /// <summary>
        /// SubFinder's own account: what OpenSubtitles says is left; when it didn't say, its daily limit less what the
        /// record shows since the last reset.
        /// </summary>
        public static int ForOwn(int? remaining, int dailyLimitWhenUnknown, int usedSinceReset)
        {
            if (remaining.HasValue) return Math.Max(0, remaining.Value);
            return dailyLimitWhenUnknown <= 0 ? NoLimit : Math.Max(0, dailyLimitWhenUnknown - Math.Max(0, usedSinceReset));
        }
    }

    /// <summary>
    /// When the daily run starts: a set number of minutes before the allowance resets. OpenSubtitles resets at midnight
    /// UTC, so the start is worked out in UTC and doesn't move when the clocks change.
    /// </summary>
    public static class RunSchedule
    {
        /// <summary>The next midnight UTC after <paramref name="nowUtc"/>.</summary>
        public static DateTime NextMidnightUtc(DateTime nowUtc) => nowUtc.Date.AddDays(1);

        /// <summary>The last midnight UTC at or before <paramref name="nowUtc"/>: when today's allowance began.</summary>
        public static DateTime LastMidnightUtc(DateTime nowUtc) => nowUtc.Date;

        /// <summary>
        /// The reset the next run is timed for: midnight UTC, or the time the own account reported when
        /// <paramref name="followOwn"/> is on and that time is still ahead (and no more than a day away).
        /// </summary>
        public static DateTime ResetFor(DateTime nowUtc, bool followOwn, DateTime? ownResetUtc)
        {
            if (followOwn && ownResetUtc.HasValue && ownResetUtc.Value > nowUtc && ownResetUtc.Value - nowUtc <= TimeSpan.FromHours(24))
                return ownResetUtc.Value;
            return NextMidnightUtc(nowUtc);
        }

        public static DateTime StartFor(DateTime resetUtc, int minutesBefore) =>
            resetUtc.AddMinutes(-Math.Max(1, Math.Min(minutesBefore, 23 * 60)));

        /// <summary>
        /// Whether the timer should start the run now: inside the window before the reset, and not started for this reset
        /// yet. Emby being off at the start time still gets a run, as long as it comes back before the reset.
        /// </summary>
        public static bool IsDue(DateTime nowUtc, DateTime resetUtc, int minutesBefore, DateTime? startedForResetUtc) =>
            nowUtc >= StartFor(resetUtc, minutesBefore) && nowUtc < resetUtc
            && !(startedForResetUtc.HasValue && Math.Abs((startedForResetUtc.Value - resetUtc).TotalMinutes) < 1);

        /// <summary>The next time the run starts by itself.</summary>
        public static DateTime NextStartUtc(DateTime nowUtc, int minutesBefore, bool followOwn, DateTime? ownResetUtc, DateTime? startedForResetUtc)
        {
            var reset = ResetFor(nowUtc, followOwn, ownResetUtc);
            if (IsDue(nowUtc, reset, minutesBefore, startedForResetUtc)) return nowUtc;
            var start = StartFor(reset, minutesBefore);
            if (start > nowUtc) return start;
            // Today's run is done (or its window is over): the one before the reset after this one.
            return StartFor(NextMidnightUtc(reset), minutesBefore);
        }
    }
}
