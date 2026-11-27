using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace Emby.SubFinder.Core
{
    /// <summary>"Which first": movies and TV. Each value's [Description] is its label on the settings page.</summary>
    public enum OrderGroup
    {
        [Description("Movies and TV mixed")]
        Mixed,
        [Description("Movies first, then TV")]
        MoviesFirst,
        [Description("TV first, then movies")]
        TvFirst,
        [Description("Library by library, in the order they're listed")]
        LibraryOrder
    }

    /// <summary>"In this order": within movies, within TV, or within each library.</summary>
    public enum OrderWithin
    {
        [Description("Newest added to Emby first")]
        NewestAdded,
        [Description("Oldest added to Emby first")]
        OldestAdded,
        [Description("Newest release first")]
        NewestRelease,
        [Description("A to Z")]
        AToZ
    }

    /// <summary>
    /// The order a run goes through the videos in. With some 20 downloads a day and thousands of videos, the order decides
    /// which ones get a subtitle this month.
    /// </summary>
    public static class ProcessingOrder
    {
        public static List<VideoRef> Sort(IEnumerable<VideoRef> videos, OrderGroup group, OrderWithin within, bool nextUpFirst)
        {
            IOrderedEnumerable<VideoRef> ordered = videos.OrderBy(v => nextUpFirst && v.NextUp ? 0 : 1);
            switch (group)
            {
                case OrderGroup.MoviesFirst: ordered = ordered.ThenBy(v => v.IsEpisode ? 1 : 0); break;
                case OrderGroup.TvFirst: ordered = ordered.ThenBy(v => v.IsEpisode ? 0 : 1); break;
                case OrderGroup.LibraryOrder: ordered = ordered.ThenBy(v => v.LibraryIndex); break;
            }
            switch (within)
            {
                case OrderWithin.NewestAdded: ordered = ordered.ThenByDescending(v => v.DateAddedUtc); break;
                case OrderWithin.OldestAdded: ordered = ordered.ThenBy(v => v.DateAddedUtc); break;
                case OrderWithin.NewestRelease: ordered = ordered.ThenByDescending(v => v.ReleasedUtc ?? DateTime.MinValue); break;
            }
            // Always the same order for the same library: by name, a show's episodes in their own order, then by path.
            return ordered
                .ThenBy(v => v.IsEpisode ? v.SeriesName : v.SortName ?? v.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(v => v.Season ?? 0)
                .ThenBy(v => v.Episode ?? 0)
                .ThenBy(v => v.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// The next episodes of the shows people are watching: for each episode somebody watched lately, the
        /// <paramref name="ahead"/> episodes after it in the same show. Marks them <see cref="VideoRef.NextUp"/>.
        /// </summary>
        /// <param name="watched">Episodes watched lately, as (show, season, episode).</param>
        /// <returns>How many were marked.</returns>
        public static int MarkNextUp(IList<VideoRef> videos, IEnumerable<(string Series, int Season, int Episode)> watched, int ahead = 3)
        {
            var byShow = videos.Where(v => v.IsEpisode && !string.IsNullOrEmpty(v.SeriesName) && v.Season.HasValue && v.Episode.HasValue)
                .GroupBy(v => v.SeriesName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderBy(v => v.Season.Value).ThenBy(v => v.Episode.Value).ToList(), StringComparer.OrdinalIgnoreCase);
            var marked = 0;
            // The furthest episode watched in each show: what comes after it is what's up next.
            foreach (var show in watched.Where(w => !string.IsNullOrEmpty(w.Series)).GroupBy(w => w.Series, StringComparer.OrdinalIgnoreCase))
            {
                if (!byShow.TryGetValue(show.Key, out var episodes)) continue;
                var last = show.OrderByDescending(w => w.Season).ThenByDescending(w => w.Episode).First();
                // Specials (season 0) aren't "next" after anything.
                foreach (var next in episodes.Where(v => v.Season.Value > 0 && (v.Season.Value > last.Season || (v.Season.Value == last.Season && v.Episode.Value > last.Episode))).Take(ahead))
                {
                    if (!next.NextUp) marked++;
                    next.NextUp = true;
                }
            }
            return marked;
        }
    }
}
