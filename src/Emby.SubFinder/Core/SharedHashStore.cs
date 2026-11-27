using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Serialization;

namespace Emby.SubFinder.Core
{
    /// <summary>One video's line in SubRemover's and AudioRemover's record (only what SubFinder reads of it).</summary>
    public class SharedHashEntry
    {
        public string Hash { get; set; }
        public DateTime CheckedUtc { get; set; }
        public List<string> Downloaded { get; set; }
        public int Rejected { get; set; }
    }

    /// <summary>
    /// "Subremover.hashes.json" in Emby's plugin settings folder, written by SubRemover and AudioRemover: each video's
    /// hash from before they first rewrote it, and the hash-matched subtitles they downloaded. SubFinder only reads it:
    /// for the hash a rewritten video had when subtitles were made for it, and so their downloads count towards the
    /// same daily limit. Missing (neither plugin installed) is fine.
    /// </summary>
    public class SharedHashStore
    {
        public const string FileName = "Subremover.hashes.json";
        private readonly string _path;
        private readonly IJsonSerializer _json;
        private Dictionary<string, SharedHashEntry> _loaded;

        public SharedHashStore(string configurationsFolder, IJsonSerializer json)
        {
            _path = Path.Combine(configurationsFolder, FileName);
            _json = json;
        }

        private Dictionary<string, SharedHashEntry> Entries
        {
            get
            {
                if (_loaded != null) return _loaded;
                try
                {
                    var saved = File.Exists(_path) ? _json.DeserializeFromFile<Dictionary<string, SharedHashEntry>>(_path) : null;
                    _loaded = new Dictionary<string, SharedHashEntry>(saved ?? new Dictionary<string, SharedHashEntry>(), StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception)
                {
                    _loaded = new Dictionary<string, SharedHashEntry>(StringComparer.OrdinalIgnoreCase);
                }
                return _loaded;
            }
        }

        /// <summary>Subtitle files the other plugins downloaded since <paramref name="sinceUtc"/> (rejected ones count too).</summary>
        public int DownloadsSince(DateTime sinceUtc) =>
            Entries.Values.Where(r => r != null && r.CheckedUtc >= sinceUtc).Sum(r => (r.Downloaded?.Count ?? 0) + r.Rejected);

        /// <summary>The hash a video had before it was rewritten, or null when it never was.</summary>
        public string OriginalHashOf(string videoPath) =>
            Entries.TryGetValue(videoPath, out var entry) && !string.IsNullOrEmpty(entry?.Hash) ? entry.Hash : null;
    }
}
