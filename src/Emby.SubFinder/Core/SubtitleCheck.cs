using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.SubFinder.Core
{
    public enum CheckVerdict
    {
        /// <summary>Right language, fits the video, in sync: save it as it is.</summary>
        Keep,
        /// <summary>Off by the same amount all the way through: move every line, then save it.</summary>
        Shift,
        /// <summary>Wrong language, another cut, or doesn't match the speech: delete it and never download it again.</summary>
        Reject
    }

    /// <summary>"When the timing can't be measured". Each value's [Description] is its label on the settings page.</summary>
    public enum UnsureTiming
    {
        [Description("Keep hash matches, reject the rest (recommended)")]
        KeepHashMatches,
        [Description("Keep it")]
        Keep,
        [Description("Reject it")]
        Reject
    }

    public sealed class CheckResult
    {
        public CheckVerdict Verdict { get; set; }
        public long OffsetMs { get; set; }

        /// <summary>Why it was rejected, or what the checks found for one that's kept.</summary>
        public string Reason { get; set; }
    }

    public sealed class CheckSettings
    {
        /// <summary>A file off by less than this is left as it is (nobody sees it).</summary>
        public long ToleranceMs { get; set; } = SubtitleSync.DefaultMinShiftMs;
        public UnsureTiming Unsure { get; set; } = UnsureTiming.KeepHashMatches;

        /// <summary>Off: only the language and the length are checked.</summary>
        public bool CheckTiming { get; set; } = true;
    }

    /// <summary>
    /// The checks every download goes through before it stays next to a video, the same ones SubRemover uses on subtitle
    /// files: the text must be the language asked for, it must fit the length of the video, and its lines must fall on
    /// the speech in the audio.
    /// </summary>
    public static class SubtitleCheck
    {
        /// <summary>The last line may come this long after the end of the video (credits, a slightly longer cut).</summary>
        public const long PastEndMs = 90_000;

        /// <summary>A subtitle whose last line comes before this share of a video is for something shorter.</summary>
        public const double MinCoverage = 0.5;

        /// <summary>Videos shorter than this aren't judged by length.</summary>
        public const long MinVideoMsForLength = 10 * 60_000;

        public const int MinCues = 5;

        /// <summary>A file whose start, middle and end disagree by no more than this is still kept, moved to the middle.</summary>
        public const long SmallDriftMs = 700;

        /// <param name="videoMs">The video's length, or null when unknown.</param>
        /// <param name="speech">The video's speech; null when it couldn't be read (see <paramref name="speechProblem"/>).</param>
        public static CheckResult Judge(string srtText, string language, bool hashMatch, long? videoMs, SpeechTrack speech, string speechProblem, CheckSettings settings)
        {
            var cues = SrtTimes.Read(srtText);
            if (cues.Count < MinCues)
                return Reject(cues.Count == 0 ? "it isn't an .srt subtitle (no timed lines)" : $"it has only {cues.Count} lines");

            var notLanguage = SubtitleTextCheck.WhyNot(srtText, language);
            if (notLanguage != null) return Reject(notLanguage);

            var last = cues.Max(c => c.EndMs);
            if (videoMs.HasValue && videoMs.Value >= MinVideoMsForLength)
            {
                if (last > videoMs.Value + PastEndMs)
                    return Reject($"its last line is at {Minutes(last)}, but the video is {Minutes(videoMs.Value)} long, so it's for a longer cut or another video");
                if (cues.Max(c => c.StartMs) < videoMs.Value * MinCoverage)
                    return Reject($"its last line is at {Minutes(last)} of a {Minutes(videoMs.Value)} video, so it's for something shorter");
            }

            if (!settings.CheckTiming) return new CheckResult { Verdict = CheckVerdict.Keep, Reason = "language and length fit (timing check is off)" };

            TimingResult timing = null;
            string unsure;
            if (speech == null || speech.Level.Length == 0) unsure = "the video's audio couldn't be read" + (string.IsNullOrEmpty(speechProblem) ? "" : $" ({speechProblem})");
            else if (cues.Count < SubtitleSync.MinCues) unsure = $"only {cues.Count} lines, too few to measure";
            else
            {
                timing = SubtitleSync.Measure(speech, cues, minShiftMs: Math.Max(100, settings.ToleranceMs));
                switch (timing.Verdict)
                {
                    case TimingVerdict.InSync:
                        return new CheckResult { Verdict = CheckVerdict.Keep, Reason = timing.Describe() };
                    case TimingVerdict.Shift:
                        return new CheckResult { Verdict = CheckVerdict.Shift, OffsetMs = timing.OffsetMs, Reason = timing.Describe() };
                    case TimingVerdict.Drifts:
                        // Start, middle and end nearly agree: moved to the middle one, no line is more than half the
                        // spread off, which nobody sees. (The first live run rejected files drifting 0.44 s and 0.58 s.)
                        var parts = (timing.PartOffsetsMs ?? new long[0]).OrderBy(o => o).ToArray();
                        if (parts.Length == 3 && parts[2] - parts[0] <= SmallDriftMs)
                        {
                            var middle = (long)Math.Round(parts[1] / 10.0) * 10;
                            var slight = $"drifts slightly (start/middle/end {string.Join(" / ", timing.PartOffsetsMs.Select(SrtTimes.Describe))}), within {SmallDriftMs / 1000.0:0.0} s";
                            return Math.Abs(middle) < Math.Max(100, settings.ToleranceMs)
                                ? new CheckResult { Verdict = CheckVerdict.Keep, Reason = slight + "; kept as it is" }
                                : new CheckResult { Verdict = CheckVerdict.Shift, OffsetMs = middle, Reason = slight + $"; moving every cue {SrtTimes.Describe(middle)}" };
                        }
                        return Reject($"its timing {timing.Needs()}; moving it can't fix that");
                }
                unsure = timing.Describe();
            }

            // The timing couldn't be told: a hash match was made for this file, anything else is a guess.
            var keep = settings.Unsure == UnsureTiming.Keep || (settings.Unsure == UnsureTiming.KeepHashMatches && hashMatch);
            return keep
                ? new CheckResult { Verdict = CheckVerdict.Keep, Reason = "timing not measured: " + unsure + (hashMatch ? "; kept as a hash match" : "; kept anyway") }
                : Reject("its timing couldn't be confirmed: " + unsure);
        }

        private static CheckResult Reject(string reason) => new CheckResult { Verdict = CheckVerdict.Reject, Reason = reason };

        private static string Minutes(long ms) => (ms / 60000.0).ToString("0", CultureInfo.InvariantCulture) + " min";
    }

    /// <summary>
    /// The dialogue of a video's main audio track as a <see cref="SpeechTrack"/>: the centre channel of 5.1 and 7.1 audio
    /// (where films put the dialogue), else everything mixed to mono; 200 Hz - 3.5 kHz, 8 kHz. The same reading
    /// SubRemover's timing fix uses.
    /// </summary>
    public sealed class SpeechReader
    {
        private readonly FfmpegRunner _runner;

        public SpeechReader(FfmpegRunner runner)
        {
            _runner = runner;
        }

        /// <returns>The speech, or null with why.</returns>
        public async Task<(SpeechTrack Speech, string Problem)> Read(string videoPath, CancellationToken ct)
        {
            var probe = await _runner.RunFfprobe(new List<string>
            {
                "-v", "error", "-select_streams", "a", "-show_entries", "stream=index,channels:stream_disposition=default",
                "-of", "csv=p=0", videoPath
            }, ct).ConfigureAwait(false);
            if (!probe.Success) return (null, $"ffprobe failed (exit {probe.ExitCode}): {Short(probe.StdErr)}");

            var streams = probe.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(','))
                .Where(p => p.Length >= 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .Select(p => (Index: int.Parse(p[0], CultureInfo.InvariantCulture),
                    Channels: int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 2,
                    Default: p.Length > 2 && p[2].Trim() == "1"))
                .ToList();
            if (streams.Count == 0) return (null, "the video has no audio");
            var audio = streams.Any(s => s.Default) ? streams.First(s => s.Default) : streams[0];

            var filter = (audio.Channels >= 6 ? "pan=mono|c0=c2," : "") + "highpass=f=200,lowpass=f=3500";
            var args = new List<string>
            {
                "-hide_banner", "-nostdin", "-v", "error", "-i", videoPath, "-map", "0:" + audio.Index.ToString(CultureInfo.InvariantCulture),
                "-vn", "-sn", "-dn", "-af", filter, "-ac", "1", "-ar", SpeechTrack.SampleRate.ToString(CultureInfo.InvariantCulture),
                "-f", "s16le", "pipe:1"
            };
            var (result, track) = await _runner.RunFfmpegBinary(args, SpeechTrack.FromPcm, ct).ConfigureAwait(false);
            if (!result.Success || track == null || track.Level.Length == 0)
                return (null, $"ffmpeg couldn't read the audio (exit {result.ExitCode}): {Short(result.StdErr)}");
            return (track, null);
        }

        private static string Short(string text)
        {
            var line = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return line.Length <= 300 ? line : line.Substring(0, 300) + "…";
        }
    }
}
