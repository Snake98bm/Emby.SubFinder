using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.SubFinder.Core
{
    /// <summary>What "Remove and try another" did.</summary>
    public sealed class RemovalResult
    {
        /// <summary>Ticked subtitles that are on the list (kept or moved to fit).</summary>
        public int Chosen { get; set; }

        /// <summary>Deleted (or already gone) and marked as bad, so the next run tries another.</summary>
        public int Removed { get; set; }

        /// <summary>Couldn't be deleted or marked (the file is in use or read-only).</summary>
        public int Failed { get; set; }

        public string Describe()
        {
            var text = Removed == 0
                ? "No subtitle was removed."
                : $"Removed {Removed} subtitle{(Removed == 1 ? "" : "s")}; the next run tries another for {(Removed == 1 ? "that video" : "those videos")}.";
            if (Failed > 0) text += $" {Failed} couldn't be deleted (the file is in use or read-only).";
            return text;
        }
    }

    /// <summary>
    /// "Remove and try another" on the Successes tab: deletes the ticked subtitle files and marks them bad in the download
    /// record. Knows nothing of Emby, so it can be tested.
    /// </summary>
    public static class SuccessRemoval
    {
        /// <param name="state">Already read: with the state file unreadable nothing must be deleted.</param>
        /// <exception cref="StoreUnreadableException">The download record can't be read. Nothing was deleted.</exception>
        public static RemovalResult Remove(DownloadRecord record, FinderStateFile state, IEnumerable<string> ids, EventLog log)
        {
            var chosen = new HashSet<string>(ids ?? Enumerable.Empty<string>());
            var entries = record.All().Where(e => chosen.Contains(e.Id) && DownloadResults.IsSuccess(e.Result)).ToList();
            var result = new RemovalResult { Chosen = entries.Count };
            foreach (var e in entries)
            {
                try
                {
                    // Only a file the record says SubFinder saved, and only an .srt.
                    if (!string.IsNullOrEmpty(e.SavedPath) && File.Exists(e.SavedPath) && string.Equals(Path.GetExtension(e.SavedPath), ".srt", StringComparison.OrdinalIgnoreCase))
                        File.Delete(e.SavedPath);
                    record.Update(e.Id, x =>
                    {
                        x.Result = DownloadResults.Removed;
                        x.Reason = "removed on the Successes tab";
                    });
                    Failures.Forget(state, e.VideoPath);
                    log?.Write($"REMOVED  {e.SavedPath}: \"{e.ReleaseName}\" won't be downloaded for this video again; the next run tries another");
                    result.Removed++;
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    log?.Write($"COULDN'T REMOVE {e.SavedPath}: {ex.Message}");
                }
            }
            return result;
        }
    }
}
