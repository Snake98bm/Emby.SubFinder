using System;

namespace Emby.SubFinder.Core
{
    /// <summary>What SubFinder needs to know about one movie or episode, taken from Emby when a run starts.</summary>
    public sealed class VideoRef
    {
        public string Path { get; set; }

        /// <summary>The movie's title, or the episode's.</summary>
        public string Name { get; set; }
        public int? Year { get; set; }

        public bool IsEpisode { get; set; }
        public string SeriesName { get; set; }
        public int? Season { get; set; }
        public int? Episode { get; set; }

        /// <summary>"tt0133093"; for an episode, the episode's own id.</summary>
        public string ImdbId { get; set; }
        public string TmdbId { get; set; }
        public string SeriesImdbId { get; set; }
        public string SeriesTmdbId { get; set; }

        public DateTime DateAddedUtc { get; set; }
        public DateTime? ReleasedUtc { get; set; }

        /// <summary>The name Emby sorts by ("Matrix, The"); episodes sort by show, season and episode.</summary>
        public string SortName { get; set; }

        public long? RuntimeMs { get; set; }

        /// <summary>Where the video's library comes in the list on the settings page (0 = first).</summary>
        public int LibraryIndex { get; set; }

        /// <summary>One of the next episodes of a show somebody is watching.</summary>
        public bool NextUp { get; set; }

        /// <summary>Emby's own item, for Emby's subtitle search. Null in tests.</summary>
        public object Item { get; set; }

        public bool HasIds => !string.IsNullOrEmpty(ImdbId) || !string.IsNullOrEmpty(TmdbId)
                              || (IsEpisode && (!string.IsNullOrEmpty(SeriesImdbId) || !string.IsNullOrEmpty(SeriesTmdbId)) && Season.HasValue && Episode.HasValue);

        /// <summary>"The Matrix (1999)" or "Some Show S01E02".</summary>
        public string Title =>
            IsEpisode
                ? $"{SeriesName} S{Season ?? 0:00}E{Episode ?? 0:00}"
                : Name + (Year.HasValue ? $" ({Year})" : "");

        public string FileName => System.IO.Path.GetFileName(Path ?? string.Empty);
    }
}
