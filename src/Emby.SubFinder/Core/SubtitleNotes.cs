using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// What an uploader's notes on a subtitle say about the copy it was timed for. Many write the running time of their
    /// video ("Runtime: 02:31:20"), which tells a theatrical cut from an extended one better than the release name.
    /// </summary>
    public static class SubtitleNotes
    {
        // "Runtime: 02:31:20", "Duration 2:31:20.123", "Length - 1:58:04", "Running time: 151:20"
        private static readonly Regex RuntimeText = new Regex(
            @"\b(?:run\s*-?\s*time|running\s+time|duration|length)\b\s*[:=\-]?\s*(\d{1,3}):([0-5]\d)(?::([0-5]\d))?(?:[.,]\d+)?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The running time the notes give, in milliseconds, or null when they give none.</summary>
        public static long? Runtime(string notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return null;
            var m = RuntimeText.Match(notes);
            if (!m.Success) return null;
            int a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), b = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            long seconds = m.Groups[3].Success
                ? a * 3600L + b * 60L + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)   // h:mm:ss
                : a * 60L + b;                                                                         // m:ss (151:20)
            // A film or episode: one minute to six hours. Anything else isn't a running time.
            if (seconds < 60 || seconds > 6 * 3600) return null;
            return seconds * 1000;
        }

        /// <summary>"2:31:20".</summary>
        public static string Describe(long ms)
        {
            var t = TimeSpan.FromMilliseconds(ms);
            return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
        }
    }
}
