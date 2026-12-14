using System;

namespace Emby.SubFinder.Core
{
    /// <summary>How a subtitle was matched to the video, best first.</summary>
    public enum MatchKind
    {
        /// <summary>Made for this exact file.</summary>
        Hash,
        /// <summary>Found by the video's IMDB or TMDB id (and season and episode).</summary>
        Ids,
        /// <summary>Found by title only.</summary>
        Name
    }

    /// <summary>One subtitle a source offers for a video.</summary>
    public sealed class Candidate
    {
        /// <summary><see cref="Accounts.Own"/> or <see cref="Accounts.Emby"/>: whose allowance a download uses.</summary>
        public string Account { get; set; }

        /// <summary>"OpenSubtitles", or the name of Emby's downloader.</summary>
        public string Provider { get; set; }

        /// <summary>What the source wants back to download it.</summary>
        public string DownloadId { get; set; }

        /// <summary>The provider's own number for the subtitle, kept in the download record.</summary>
        public string SubtitleId { get; set; }

        /// <summary>The release it was made for: "Movie.2020.1080p.BluRay.x264-GROUP".</summary>
        public string ReleaseName { get; set; }

        /// <summary>The uploader's notes ("Runtime: 02:31:20, resynced for the extended cut"), or null.</summary>
        public string Notes { get; set; }

        public string Language { get; set; }
        public MatchKind Match { get; set; }
        public bool HearingImpaired { get; set; }
        public bool Forced { get; set; }
        public bool MachineTranslated { get; set; }
        public int Downloads { get; set; }

        /// <summary>0 to 10; 0 when nobody rated it.</summary>
        public double Rating { get; set; }
        public bool Trusted { get; set; }

        /// <summary>"srt", or empty when the source doesn't say.</summary>
        public string Format { get; set; }

        /// <summary>Found by the wider second search (title only, any year): the year check allows two years either way.</summary>
        public bool WiderSearch { get; set; }

        /// <summary>Set by <see cref="CandidateRanker"/>.</summary>
        public int Score { get; set; }

        /// <summary>Set by <see cref="CandidateRanker"/>: what the score is made of, for the log.</summary>
        public string Why { get; set; }

        public string Describe() =>
            $"{Provider} {Language} subtitle \"{(string.IsNullOrWhiteSpace(ReleaseName) ? "(no name)" : ReleaseName)}\"" +
            (HearingImpaired ? " (SDH)" : "") + $" [{MatchWord(Match)} match, score {Score}]";

        public static string MatchWord(MatchKind kind) => kind == MatchKind.Hash ? "hash" : kind == MatchKind.Ids ? "ID" : "name";
    }

    /// <summary>The two OpenSubtitles allowances a run can use.</summary>
    public static class Accounts
    {
        /// <summary>SubFinder's own OpenSubtitles account.</summary>
        public const string Own = "own";

        /// <summary>Emby's subtitle search, with the logins Emby has.</summary>
        public const string Emby = "emby";

        public static string Label(string account) =>
            string.Equals(account, Own, StringComparison.OrdinalIgnoreCase) ? "SubFinder's own account" : "Emby's account";
    }
}
