using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Serialization;

namespace Emby.SubFinder.Core
{
    /// <summary>What became of one download. Text, so the record stays readable and survives a new version.</summary>
    public static class DownloadResults
    {
        /// <summary>Passed the checks and was saved as it was.</summary>
        public const string Kept = "Kept";
        /// <summary>Was off by a fixed amount: every line was moved, then it was saved.</summary>
        public const string Shifted = "Shifted";
        /// <summary>Failed a check and was deleted. Never downloaded for this video again.</summary>
        public const string Rejected = "Rejected";
        /// <summary>Was kept, then removed with "Remove and try another". Never downloaded for this video again.</summary>
        public const string Removed = "Removed";
        /// <summary>The download itself didn't work (no file came back). May be tried again.</summary>
        public const string Failed = "Failed";

        public static bool IsSuccess(string result) => result == Kept || result == Shifted;
        public static bool IsBad(string result) => result == Rejected || result == Removed;
    }

    /// <summary>One download, and what became of it.</summary>
    public class DownloadEntry
    {
        public string Id { get; set; }
        public string VideoPath { get; set; }
        public DateTime Utc { get; set; }

        /// <summary><see cref="Accounts.Own"/> or <see cref="Accounts.Emby"/>.</summary>
        public string Account { get; set; }
        public string Provider { get; set; }
        public string SubtitleId { get; set; }
        public string ReleaseName { get; set; }
        public string Language { get; set; }

        /// <summary>"hash", "ID" or "name".</summary>
        public string Match { get; set; }
        public bool Sdh { get; set; }
        public int Score { get; set; }

        /// <summary>A checksum of the subtitle's lines, so the same file under another number is recognised.</summary>
        public string TextHash { get; set; }

        /// <summary>A <see cref="DownloadResults"/> value.</summary>
        public string Result { get; set; }

        /// <summary>Why it was rejected or removed, or what the timing check found.</summary>
        public string Reason { get; set; }

        /// <summary>How far every line was moved, for a shifted one.</summary>
        public long OffsetMs { get; set; }
        public string SavedPath { get; set; }

        /// <summary>
        /// The video's size and date at the time, so the entry only follows that same file when the video is moved.
        /// Null in entries from before 1.0.3 until a run finds their video where it was.
        /// </summary>
        public FileStamp VideoStamp { get; set; }
        public string LogFile { get; set; }

        /// <summary>False when the provider gave nothing back, so nothing came off the day's allowance.</summary>
        public bool Counted { get; set; } = true;
    }

    public class DownloadRecordFile
    {
        public int Version { get; set; } = 1;
        public List<DownloadEntry> Entries { get; set; } = new List<DownloadEntry>();
    }

    /// <summary>
    /// "SubFinder.downloads.json" in Emby's plugin settings folder: every subtitle SubFinder downloaded and what became of
    /// it. A run reads it before downloading, so a copy that turned out bad is never downloaded for that video again, and
    /// it's where the Successes tab and the day's count come from.
    /// </summary>
    public class DownloadRecord
    {
        public const string FileName = "SubFinder.downloads.json";

        /// <summary>Good downloads older than this many days leave the record once it is this long; bad ones always stay.</summary>
        public const int MaxEntries = 50000;

        private static readonly object InProcess = new object();
        private readonly string _path;
        private readonly IJsonSerializer _json;
        private DownloadRecordFile _file;

        public DownloadRecord(string configurationsFolder, IJsonSerializer json)
        {
            _path = Path.Combine(configurationsFolder, FileName);
            _json = json;
        }

        public string FilePath => _path;

        /// <exception cref="StoreUnreadableException">
        /// The file is there but can't be read. The record doesn't start again from nothing: the first save would write
        /// over every download it holds, and the bad copies in it would be downloaded again.
        /// </exception>
        private DownloadRecordFile File_
        {
            get
            {
                if (_file != null) return _file;
                var file = StoreFiles.Read(_path, "download record", p => _json.DeserializeFromFile<DownloadRecordFile>(p)) ?? new DownloadRecordFile();
                file.Entries = file.Entries ?? new List<DownloadEntry>();
                return _file = file;
            }
        }

        /// <summary>Reads the file now, so a record that can't be read is found out before anything depends on it.</summary>
        /// <exception cref="StoreUnreadableException">The file is there but can't be read.</exception>
        public void Open()
        {
            lock (InProcess)
            {
                var unused = File_;
            }
        }

        public List<DownloadEntry> All()
        {
            lock (InProcess) return File_.Entries.ToList();
        }

        public void Add(DownloadEntry entry)
        {
            lock (InProcess)
            {
                if (string.IsNullOrEmpty(entry.Id)) entry.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
                File_.Entries.Add(entry);
                Trim(File_);
                Save();
            }
        }

        /// <summary>Changes one entry and saves. False when there's no entry with that id.</summary>
        public bool Update(string id, Action<DownloadEntry> change)
        {
            lock (InProcess)
            {
                var entry = File_.Entries.FirstOrDefault(e => e.Id == id);
                if (entry == null) return false;
                change(entry);
                Save();
                return true;
            }
        }

        /// <summary>Downloads that came off an account's allowance since <paramref name="sinceUtc"/>.</summary>
        public int CountSince(string account, DateTime sinceUtc)
        {
            lock (InProcess)
                return File_.Entries.Count(e => e.Counted && e.Utc >= sinceUtc && string.Equals(e.Account, account, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The entries of one video.</summary>
        public List<DownloadEntry> For(string videoPath)
        {
            lock (InProcess)
                return File_.Entries.Where(e => string.Equals(e.VideoPath, videoPath, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>
        /// Why a subtitle isn't downloaded for this video again, or null: it was rejected or removed before, under the same
        /// number at the same provider, or under the same release name (the two accounts number the same file differently).
        /// </summary>
        public string WhyBlocked(string videoPath, Candidate c)
        {
            foreach (var e in For(videoPath).Where(e => DownloadResults.IsBad(e.Result)))
            {
                if (!string.Equals(Languages.Normalize(e.Language), Languages.Normalize(c.Language), StringComparison.OrdinalIgnoreCase)) continue;
                var sameNumber = !string.IsNullOrEmpty(c.SubtitleId) && c.SubtitleId == e.SubtitleId
                                 && string.Equals(e.Provider, c.Provider, StringComparison.OrdinalIgnoreCase);
                var sameName = !string.IsNullOrWhiteSpace(c.ReleaseName) && e.Sdh == c.HearingImpaired
                               && string.Equals(NameKey(e.ReleaseName), NameKey(c.ReleaseName), StringComparison.Ordinal);
                if (sameNumber || sameName)
                    return $"{(e.Result == DownloadResults.Removed ? "removed" : "rejected")} for this video on {e.Utc.ToLocalTime():d MMM yyyy}" +
                           (string.IsNullOrEmpty(e.Reason) ? "" : $" ({e.Reason})");
            }
            return null;
        }

        /// <summary>Why a file just downloaded is one that was bad for this video before (the same lines), or null.</summary>
        public string WhyBlockedText(string videoPath, string textHash)
        {
            if (string.IsNullOrEmpty(textHash)) return null;
            var e = For(videoPath).FirstOrDefault(x => DownloadResults.IsBad(x.Result) && x.TextHash == textHash);
            return e == null ? null
                : $"the same file as one {(e.Result == DownloadResults.Removed ? "removed" : "rejected")} on {e.Utc.ToLocalTime():d MMM yyyy}" +
                  (string.IsNullOrEmpty(e.Reason) ? "" : $" ({e.Reason})");
        }

        /// <summary>
        /// Videos moved or renamed on the share keep their entries: an entry whose video is gone follows the one video
        /// Emby lists now that has the same file name and is the same file by size and date. The name alone isn't enough:
        /// a different video of that name would get this one's entries, and its own subtitle would be listed, and could
        /// be removed, as one SubFinder downloaded.
        /// </summary>
        /// <param name="stampOf">A video's size and date, or null when it can't be read; null for the real thing.</param>
        /// <returns>How many videos were followed.</returns>
        public int FollowMoves(IReadOnlyCollection<string> currentPaths, Func<string, bool> exists, Func<string, FileStamp> stampOf = null)
        {
            lock (InProcess)
            {
                stampOf = stampOf ?? FileStamp.OrNull;
                var now = new HashSet<string>(currentPaths, StringComparer.OrdinalIgnoreCase);
                var byName = currentPaths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                // Entries from before 1.0.3 have no size and date. They take those of their video while it's still where
                // the entry says, so they can follow it later. One whose video is already gone can't be checked and stays.
                var stamped = false;
                foreach (var group in File_.Entries.Where(e => e.VideoStamp == null && !string.IsNullOrEmpty(e.VideoPath) && now.Contains(e.VideoPath))
                             .GroupBy(e => e.VideoPath, StringComparer.OrdinalIgnoreCase).ToList())
                {
                    var stamp = stampOf(group.Key);
                    if (stamp == null) continue;
                    foreach (var e in group) e.VideoStamp = stamp;
                    stamped = true;
                }

                var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var old in File_.Entries.Select(e => e.VideoPath).Where(p => !string.IsNullOrEmpty(p) && !now.Contains(p))
                             .Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                {
                    if (!byName.TryGetValue(Path.GetFileName(old), out var same) || exists(old)) continue;
                    var was = File_.Entries.Where(e => e.VideoStamp != null && string.Equals(e.VideoPath, old, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.Utc).Select(e => e.VideoStamp).FirstOrDefault();
                    var to = MovedVideo.Find(was, same, stampOf);
                    if (to != null) moved[old] = to;
                }
                if (moved.Count == 0)
                {
                    if (stamped) Save();
                    return 0;
                }
                foreach (var e in File_.Entries)
                {
                    if (e.VideoPath == null || !moved.TryGetValue(e.VideoPath, out var to)) continue;
                    // The subtitle file sits next to the video and moved with it.
                    if (!string.IsNullOrEmpty(e.SavedPath) && string.Equals(Path.GetDirectoryName(e.SavedPath), Path.GetDirectoryName(e.VideoPath), StringComparison.OrdinalIgnoreCase))
                    {
                        var oldStem = Path.GetFileNameWithoutExtension(e.VideoPath);
                        var file = Path.GetFileName(e.SavedPath);
                        if (file.StartsWith(oldStem, StringComparison.OrdinalIgnoreCase))
                            e.SavedPath = Path.Combine(Path.GetDirectoryName(to) ?? string.Empty, Path.GetFileNameWithoutExtension(to) + file.Substring(oldStem.Length));
                    }
                    e.VideoPath = to;
                }
                Save();
                return moved.Count;
            }
        }

        /// <summary>
        /// A checksum of what the viewer reads and when: the cue times and lines, without cue numbers, blank lines or
        /// byte order marks, so the same subtitle saved a little differently is still recognised.
        /// </summary>
        public static string TextHashOf(string srtText)
        {
            var lines = (srtText ?? string.Empty).Replace("﻿", "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !Regex.IsMatch(l, @"^\d+$"));
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
                return BitConverter.ToString(bytes, 0, 16).Replace("-", "").ToLowerInvariant();
            }
        }

        // "Movie.2020.1080p.BluRay.x264-GROUP" and "movie 2020 1080p bluray x264 group" are the same release.
        private static string NameKey(string releaseName) =>
            Regex.Replace((releaseName ?? string.Empty).ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

        // Bad downloads are what the record is for, so they always stay; the oldest good ones go first.
        private static void Trim(DownloadRecordFile file)
        {
            if (file.Entries.Count <= MaxEntries) return;
            var drop = file.Entries.Where(e => !DownloadResults.IsBad(e.Result)).OrderBy(e => e.Utc).Take(file.Entries.Count - MaxEntries).ToList();
            foreach (var e in drop) file.Entries.Remove(e);
        }

        private void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temp = _path + ".tmp";
            _json.SerializeToFile(File_, temp);
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
        }
    }
}
