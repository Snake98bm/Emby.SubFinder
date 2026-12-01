using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.SubFinder.Core
{
    /// <summary>What a download brought back.</summary>
    public sealed class Downloaded
    {
        /// <summary>The subtitle file's bytes, when the source hands them over.</summary>
        public byte[] Bytes { get; set; }

        /// <summary>Where the source saved it itself (Emby's subtitle search does), or null.</summary>
        public string SavedPath { get; set; }

        /// <summary>What the source said about its allowance after this download, or null.</summary>
        public QuotaInfo Quota { get; set; }
    }

    /// <summary>Somewhere subtitles come from, with its own daily allowance.</summary>
    public interface ISubtitleSource
    {
        /// <summary><see cref="Accounts.Own"/> or <see cref="Accounts.Emby"/>.</summary>
        string Account { get; }

        /// <summary>
        /// True when the source writes a download to disk itself and says where (Emby's subtitle search does). False when
        /// it hands the bytes over: SubFinder then saves the file next to the video, and can make sure that will work
        /// before a download is spent.
        /// </summary>
        bool SavesItself { get; }

        /// <summary>Searching uses none of the allowance.</summary>
        Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct);

        /// <summary>
        /// The wider second search, for a movie the first search found nothing usable for: by title only, any year
        /// (a film can be listed under its festival year and its release year). A source that can't do it returns none.
        /// </summary>
        Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct);

        /// <exception cref="QuotaUsedUpException">The day's downloads are gone.</exception>
        /// <exception cref="SourceUnavailableException">The source can't be used for the rest of the run.</exception>
        Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct);
    }

    /// <summary>The source refused a download because the day's allowance is used up.</summary>
    public sealed class QuotaUsedUpException : Exception
    {
        public QuotaUsedUpException(string message, DateTime? resetUtc = null) : base(message)
        {
            ResetUtc = resetUtc;
        }

        public DateTime? ResetUtc { get; }
    }

    /// <summary>The source can't be used at all right now: the sign-in failed, or it can't be reached.</summary>
    public sealed class SourceUnavailableException : Exception
    {
        public SourceUnavailableException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }
}
