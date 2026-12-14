using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.SubFinder.Core
{
    /// <summary>The Matching tab's choices about which subtitles may be downloaded.</summary>
    public sealed class MatchingRules
    {
        /// <summary>Only subtitles made for this exact file.</summary>
        public bool HashOnly { get; set; }

        /// <summary>Subtitles for the deaf and hard of hearing: taken when there's no regular one.</summary>
        public bool AllowHearingImpaired { get; set; } = true;

        public bool AllowMachineTranslated { get; set; }

        /// <summary>Formats that can be checked and saved.</summary>
        public static bool IsUsableFormat(string format) =>
            string.IsNullOrWhiteSpace(format) || string.Equals(format.Trim().TrimStart('.'), "srt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One subtitle that was offered but won't be downloaded, and why.</summary>
    public sealed class LeftOut
    {
        public Candidate Candidate { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// Puts the subtitles offered for a video in the order to try them. Searching costs nothing and a download uses up
    /// the day's allowance, so the best guess goes first: a hash match, then the release name closest to the video's file
    /// name, then what other people downloaded and rated most.
    /// </summary>
    public static class CandidateRanker
    {
        public const int HashPoints = 1000;
        public const int IdPoints = 20;
        public const int HearingImpairedPenalty = 15;
        public const int MachineTranslatedPenalty = 60;
        public const int SameRuntimePoints = 60;
        public const int OtherRuntimePenalty = 40;

        /// <summary>A running time in the notes this close to the video's is the same copy (rounding, a frame or two).</summary>
        public const long SameRuntimeMs = 3000;

        /// <summary>Further off than this is another cut or another frame rate.</summary>
        public const long OtherRuntimeMs = 60000;

        /// <param name="blocked">Why the download record blocks a candidate for this video, or null.</param>
        /// <param name="leftOut">Every candidate that was dropped, with the reason, for the log.</param>
        public static List<Candidate> Rank(VideoRef video, IEnumerable<Candidate> offered, MatchingRules rules,
            Func<Candidate, string> blocked, out List<LeftOut> leftOut)
        {
            var kept = new List<Candidate>();
            var dropped = new List<LeftOut>();
            var file = ReleaseName.Parse(video.FileName);

            foreach (var c in offered ?? Enumerable.Empty<Candidate>())
            {
                var reason = WhyNot(video, c, rules) ?? blocked?.Invoke(c);
                if (reason != null)
                {
                    dropped.Add(new LeftOut { Candidate = c, Reason = reason });
                    continue;
                }

                var parts = new List<string>();
                var score = 0;
                if (c.Match == MatchKind.Hash) { score += HashPoints; parts.Add("made for this exact file"); }
                else if (c.Match == MatchKind.Ids) { score += IdPoints; parts.Add("found by ID"); }

                score += ReleaseName.Fit(file, ReleaseName.Parse(c.ReleaseName), out var fit);
                parts.Add(fit);

                // The uploader's notes often give the running time of the copy the subtitle was timed for: the surest
                // sign of the same cut short of a hash match, and the only one when the file name is a bare title.
                var noted = SubtitleNotes.Runtime(c.Notes);
                if (noted.HasValue && video.RuntimeMs.HasValue)
                {
                    var off = Math.Abs(noted.Value - video.RuntimeMs.Value);
                    if (off <= SameRuntimeMs) { score += SameRuntimePoints; parts.Add($"+{SameRuntimePoints} notes give the video's running time ({SubtitleNotes.Describe(noted.Value)})"); }
                    else if (off > OtherRuntimeMs) { score -= OtherRuntimePenalty; parts.Add($"-{OtherRuntimePenalty} notes give a running time of {SubtitleNotes.Describe(noted.Value)}, the video is {SubtitleNotes.Describe(video.RuntimeMs.Value)}"); }
                }

                // 10 downloads = 4 points, 1,000 = 12, 100,000 = 20: a popular file is rarely a bad one, but the name counts for more.
                var popularity = (int)Math.Round(Math.Log10(Math.Max(0, c.Downloads) + 1) * 4);
                if (popularity > 0) { score += popularity; parts.Add($"+{popularity} for {c.Downloads:N0} downloads"); }
                if (c.Rating > 0)
                {
                    var rating = (int)Math.Round(c.Rating - 5);   // 0-10 becomes -5..+5
                    score += rating;
                    if (rating != 0) parts.Add($"{rating:+0;-0} rating");
                }
                if (c.Trusted) { score += 5; parts.Add("+5 trusted uploader"); }
                if (c.HearingImpaired) { score -= HearingImpairedPenalty; parts.Add($"-{HearingImpairedPenalty} SDH"); }
                if (c.MachineTranslated) { score -= MachineTranslatedPenalty; parts.Add($"-{MachineTranslatedPenalty} machine-translated"); }

                c.Score = score;
                c.Why = string.Join("; ", parts);
                kept.Add(c);
            }

            leftOut = dropped;
            // The same subtitle from both accounts keeps its place by score; the order they were offered in settles ties.
            return kept.Select((c, i) => new { c, i }).OrderByDescending(x => x.c.Score).ThenBy(x => x.i).Select(x => x.c).ToList();
        }

        /// <summary>Why a subtitle isn't downloaded at all, or null.</summary>
        public static string WhyNot(VideoRef video, Candidate c, MatchingRules rules)
        {
            if (c.Forced) return "forced (only the foreign parts)";
            if (!MatchingRules.IsUsableFormat(c.Format)) return $"it's a {c.Format} file; only .srt can be checked";
            if (rules.HashOnly && c.Match != MatchKind.Hash) return "not a hash match (hash matches only is on)";
            if (c.HearingImpaired && !rules.AllowHearingImpaired) return "SDH (turned off)";
            if (c.MachineTranslated && !rules.AllowMachineTranslated) return "machine-translated (turned off)";
            // Uploaders file subtitles under the wrong film or episode, hash matches included.
            var wrong = video.IsEpisode
                ? HashMatchTitle.WhyNotEpisode(c.ReleaseName, video.Season, video.Episode)
                : HashMatchTitle.WhyNotMovie(c.ReleaseName, video.Name, video.Year, c.WiderSearch ? 2 : 1);
            return wrong == null ? null : wrong + ", so it's probably for another video";
        }
    }
}
