using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Emby.SubFinder.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;

namespace Emby.SubFinder
{
    /// <summary>The movies and episodes of the chosen libraries, as a run needs them.</summary>
    internal static class VideoList
    {
        /// <param name="onlyThese">Only these paths (a retry from the Errors tab); null for every video.</param>
        /// <param name="log">Where the chosen libraries are written down; null for none (the count on the settings page).</param>
        internal static List<VideoRef> Find(ILibraryManager libraryManager, PluginOptions options, ISet<string> onlyThese, ILogger log)
        {
            var selected = new HashSet<string>((options.Libraries ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
            var folders = libraryManager.GetVirtualFolders().Where(f => selected.Contains(f.ItemId)).ToList();
            // One pre-built string: paths may contain braces.
            log?.Info("SubFinder libraries: " + (folders.Count == 0 ? "none found"
                : string.Join(", ", folders.Select(f => $"{f.Name} ({string.Join("; ", f.Locations ?? Array.Empty<string>())})"))));

            // Where each library's folders come in the list, for "Library by library".
            var locations = folders.SelectMany((f, i) => (f.Locations ?? Array.Empty<string>()).Select(l => (Path: WithTrailingSeparator(l), Index: i))).ToList();
            if (locations.Count == 0) return new List<VideoRef>();

            var items = libraryManager.GetItemList(new InternalItemsQuery
            {
                Recursive = true,
                MediaTypes = new[] { "Video" },
                IsVirtualItem = false,
                HasPath = true,
                PathStartsWithAny = locations.Select(l => l.Path).ToArray()
            });

            return items
                .Where(i => (i is Movie || i is Episode) && !i.IsShortcut && !string.IsNullOrEmpty(i.Path))
                .Where(i => PathFilter.Matches(i.Path, options.OnlyPathContains))
                .Where(i => onlyThese == null || onlyThese.Contains(i.Path))
                .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => ToRef(g.First(), locations))
                .ToList();
        }

        private static VideoRef ToRef(BaseItem item, List<(string Path, int Index)> locations)
        {
            var video = new VideoRef
            {
                Path = item.Path,
                Name = item.Name,
                Year = item.ProductionYear,
                ImdbId = item.GetProviderId(MetadataProviders.Imdb),
                TmdbId = item.GetProviderId(MetadataProviders.Tmdb),
                DateAddedUtc = item.DateCreated.UtcDateTime,
                ReleasedUtc = item.PremiereDate?.UtcDateTime,
                SortName = item.SortName,
                RuntimeMs = item.RunTimeTicks.HasValue && item.RunTimeTicks.Value > 0 ? item.RunTimeTicks.Value / TimeSpan.TicksPerMillisecond : (long?)null,
                LibraryIndex = locations.Where(l => item.Path.StartsWith(l.Path, StringComparison.OrdinalIgnoreCase)).Select(l => (int?)l.Index).FirstOrDefault() ?? int.MaxValue,
                Item = item
            };
            if (item is Episode episode)
            {
                video.IsEpisode = true;
                video.SeriesName = episode.SeriesName;
                video.Season = episode.ParentIndexNumber;
                video.Episode = episode.IndexNumber;
                try
                {
                    var series = episode.Series;
                    if (series != null)
                    {
                        video.SeriesImdbId = series.GetProviderId(MetadataProviders.Imdb);
                        video.SeriesTmdbId = series.GetProviderId(MetadataProviders.Tmdb);
                        if (string.IsNullOrEmpty(video.SeriesName)) video.SeriesName = series.Name;
                    }
                }
                catch (Exception)
                {
                    // An episode whose show can't be read is searched by name.
                }
            }
            return video;
        }

        /// <summary>The subtitles a video has, as Emby knows them and as the folder shows them right now.</summary>
        internal static List<SubtitleTrack> TracksOf(VideoRef video)
        {
            var tracks = new List<SubtitleTrack>();
            if (video.Item is BaseItem item)
            {
                tracks.AddRange(item.GetMediaStreams().Where(s => s.Type == MediaStreamType.Subtitle).Select(s => new SubtitleTrack
                {
                    Language = s.Language,
                    IsText = s.IsTextSubtitleStream,
                    IsForced = s.IsForced,
                    IsExternal = s.IsExternal
                }));
            }
            // A file put there since Emby last looked (by a run that was stopped, or by hand).
            tracks.AddRange(SubtitleNeeds.FilesNextTo(video.Path));
            return tracks;
        }

        /// <summary>
        /// How many videos of the chosen libraries still need a subtitle in one of the wanted languages, going by the
        /// subtitles Emby knows of (no folder is opened: on a network share that would take minutes). Null when no
        /// libraries or languages are chosen.
        /// </summary>
        internal static int? CountStillNeeded(ILibraryManager libraryManager, PluginOptions options, CancellationToken ct)
        {
            var languages = options.WantedLanguageList().ToList();
            if (string.IsNullOrWhiteSpace(options.Libraries) || languages.Count == 0) return null;
            var count = 0;
            foreach (var video in Find(libraryManager, options, null, null))
            {
                ct.ThrowIfCancellationRequested();
                if (!(video.Item is BaseItem item)) continue;
                var tracks = item.GetMediaStreams().Where(s => s.Type == MediaStreamType.Subtitle).Select(s => new SubtitleTrack
                {
                    Language = s.Language,
                    IsText = s.IsTextSubtitleStream,
                    IsForced = s.IsForced,
                    IsExternal = s.IsExternal
                });
                if (SubtitleNeeds.Missing(languages, tracks, options.UntaggedCounts, options.PictureSubtitlesCount).Count > 0) count++;
            }
            return count;
        }

        /// <summary>
        /// The episodes people watched in the past <paramref name="days"/> days, as (show, season, episode), for "Next
        /// episodes of shows being watched go first".
        /// </summary>
        internal static List<(string Series, int Season, int Episode)> WatchedLately(ILibraryManager libraryManager, IUserManager users,
            IUserDataManager userData, int days, ILogger log)
        {
            var watched = new List<(string, int, int)>();
            try
            {
                var since = DateTimeOffset.UtcNow.AddDays(-days);
                foreach (var user in users.Users)
                {
                    var played = libraryManager.GetItemList(new InternalItemsQuery(user)
                    {
                        Recursive = true,
                        IncludeItemTypes = new[] { "Episode" },
                        IsPlayed = true,
                        OrderBy = new[] { ("DatePlayed", MediaBrowser.Model.Entities.SortOrder.Descending) },
                        Limit = 300
                    });
                    foreach (var episode in played.OfType<Episode>())
                    {
                        if (!episode.ParentIndexNumber.HasValue || !episode.IndexNumber.HasValue || string.IsNullOrEmpty(episode.SeriesName)) continue;
                        var data = userData.GetUserData(user, episode);
                        if (data?.LastPlayedDate == null || data.LastPlayedDate.Value < since) continue;
                        watched.Add((episode.SeriesName, episode.ParentIndexNumber.Value, episode.IndexNumber.Value));
                    }
                }
            }
            catch (Exception ex)
            {
                log.Warn("SubFinder: couldn't tell which shows are being watched ({0}); the order is used without it", ex.Message);
            }
            return watched;
        }

        private static string WithTrailingSeparator(string path)
        {
            if (path.EndsWith("/") || path.EndsWith("\\")) return path;
            return path + (path.Contains("/") ? "/" : "\\");
        }
    }
}
