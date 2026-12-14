using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MediaBrowser.Model.Serialization;

namespace Emby.SubFinder.Core
{
    /// <summary>One run in which a video got no usable subtitle, and why.</summary>
    public class FailedAttempt
    {
        public DateTime Utc { get; set; }
        public string Reason { get; set; }
        public string LogFile { get; set; }
    }

    /// <summary>A video on the Errors tab.</summary>
    public class FailedVideo
    {
        /// <summary>
        /// "checks": its downloads failed the checks. "nothing": no source offered a usable subtitle. "save": a subtitle
        /// couldn't be written next to the video.
        /// </summary>
        public string Kind { get; set; }

        /// <summary>
        /// Runs in a row it failed in, since it was retried or its file changed. For "save", only the runs a download was
        /// spent in: a run that held the download back because the file couldn't have been written isn't counted.
        /// </summary>
        public int Count { get; set; }
        public FileStamp Stamp { get; set; }
        public DateTime FirstUtc { get; set; }
        public DateTime LastUtc { get; set; }
        public string Language { get; set; }
        public List<FailedAttempt> Attempts { get; set; } = new List<FailedAttempt>();

        public string LastReason() => Attempts?.LastOrDefault()?.Reason;
    }

    public static class FailureKinds
    {
        public const string Checks = "checks";
        public const string Nothing = "nothing";

        /// <summary>
        /// A subtitle couldn't be saved next to the video (its folder is read-only or full). Nearly always that is found
        /// out before anything is downloaded, and the video is looked at again in every run at no cost. A download that
        /// was spent and then couldn't be saved is counted in runs like "checks".
        /// </summary>
        public const string Save = "save";
    }

    /// <summary>How many downloads an account had left when it was last asked.</summary>
    public class QuotaSnapshot
    {
        public int? Remaining { get; set; }
        public int? Allowed { get; set; }
        public DateTime? ResetUtc { get; set; }
        public DateTime CheckedUtc { get; set; }

        /// <summary>Why the account couldn't be used (sign-in failed...), or null.</summary>
        public string Problem { get; set; }
    }

    public class RunSummary
    {
        public DateTime FinishedUtc { get; set; }
        public bool TestMode { get; set; }
        public int Videos { get; set; }
        public int Needed { get; set; }
        public int Searched { get; set; }
        public int Kept { get; set; }
        public int Shifted { get; set; }
        public int Rejected { get; set; }
        public int WouldDownload { get; set; }
        public int NothingFound { get; set; }
        public int FailedChecks { get; set; }

        /// <summary>
        /// Videos whose subtitle couldn't be written next to the video: one that passed the checks, or one that wasn't
        /// downloaded because the file couldn't have been written.
        /// </summary>
        public int NotSaved { get; set; }
        public int Skipped { get; set; }

        /// <summary>Skipped videos from the Errors tab that were tried again at the end of the run (1.0.5).</summary>
        public int TriedAgain { get; set; }

        /// <summary>Videos Emby lists whose file wasn't there when the run came to them. Nothing is changed for those.</summary>
        public int NotThere { get; set; }
        public int OwnUsed { get; set; }
        public int EmbyUsed { get; set; }

        /// <summary>Why the run ended before the last video: "the day's downloads are used up"...</summary>
        public string Stopped { get; set; }
        public string Problem { get; set; }
        public string LogFile { get; set; }
    }

    public class FinderStateFile
    {
        public Dictionary<string, FailedVideo> Failures { get; set; } = new Dictionary<string, FailedVideo>(StringComparer.OrdinalIgnoreCase);
        public RunSummary LastRun { get; set; }

        /// <summary>The reset the timer last started a run for, so each day's run starts once.</summary>
        public DateTime? StartedForResetUtc { get; set; }
        public QuotaSnapshot OwnQuota { get; set; }

        /// <summary>When Emby's account last refused a download (its allowance was used up).</summary>
        public DateTime? EmbyRefusedUtc { get; set; }

        /// <summary>The SubFinder version of the last run, so the first run on a new version can retry the Errors list.</summary>
        public string LastVersion { get; set; }
    }

    /// <summary>"SubFinder.state.json" in Emby's plugin settings folder.</summary>
    public class FinderStateStore
    {
        public const string FileName = "SubFinder.state.json";
        private static readonly object InProcess = new object();
        private readonly string _path;
        private readonly IJsonSerializer _json;

        public FinderStateStore(string configurationsFolder, IJsonSerializer json)
        {
            _path = Path.Combine(configurationsFolder, FileName);
            _json = json;
        }

        public string FilePath => _path;

        /// <exception cref="StoreUnreadableException">
        /// The file is there but can't be read. It is not taken as empty: the next save would write over the Errors list,
        /// and videos that kept failing would use downloads again.
        /// </exception>
        public FinderStateFile Load()
        {
            lock (InProcess)
            {
                var state = StoreFiles.Read(_path, "state file", p => _json.DeserializeFromFile<FinderStateFile>(p)) ?? new FinderStateFile();
                state.Failures = new Dictionary<string, FailedVideo>(state.Failures ?? new Dictionary<string, FailedVideo>(), StringComparer.OrdinalIgnoreCase);
                return state;
            }
        }

        public void Save(FinderStateFile state)
        {
            lock (InProcess)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                var temp = _path + ".tmp";
                _json.SerializeToFile(state, temp);
                if (File.Exists(_path)) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
            }
        }

        /// <summary>Loads, changes and saves in one go, for the settings page and the timer.</summary>
        public FinderStateFile Change(Action<FinderStateFile> change)
        {
            lock (InProcess)
            {
                var state = Load();
                change(state);
                Save(state);
                return state;
            }
        }
    }

    /// <summary>The bookkeeping behind the Errors tab. Pure, so it can be tested without Emby.</summary>
    public static class Failures
    {
        public const int KeepAttempts = 10;

        /// <summary>
        /// Whether a run should leave this video alone. One whose downloads failed the checks, or were spent and couldn't
        /// be saved: after <paramref name="maxAttempts"/> runs in a row (0 = never stop). One nothing was found for: until
        /// <paramref name="retryNothingDays"/> days have passed, since new subtitles get uploaded. A video whose file
        /// changed is always tried again.
        /// </summary>
        public static bool ShouldSkip(FinderStateFile state, string path, FileStamp now, int maxAttempts, int retryNothingDays, DateTime nowUtc)
        {
            if (!state.Failures.TryGetValue(path, out var record)) return false;
            if (record.Stamp != null && now != null && !record.Stamp.Matches(now)) return false;
            if (record.Kind == FailureKinds.Nothing)
                return retryNothingDays <= 0 || nowUtc - record.LastUtc < TimeSpan.FromDays(retryNothingDays);
            return maxAttempts > 0 && record.Count >= maxAttempts;
        }

        /// <param name="counted">False for a failure that cost no download: it's noted, but isn't one more failed run.</param>
        public static FailedVideo Record(FinderStateFile state, string path, string kind, string language, FileStamp stamp, string reason, string logFile, DateTime nowUtc,
            bool counted = true)
        {
            if (!state.Failures.TryGetValue(path, out var record)
                || record.Kind != kind
                || (record.Stamp != null && stamp != null && !record.Stamp.Matches(stamp)))
            {
                record = new FailedVideo { FirstUtc = nowUtc, Kind = kind };
                state.Failures[path] = record;
            }
            if (counted) record.Count++;
            record.Stamp = stamp;
            record.LastUtc = nowUtc;
            record.Language = language;
            record.Attempts = record.Attempts ?? new List<FailedAttempt>();
            var text = string.IsNullOrWhiteSpace(reason) ? "no reason was given; see the run log" : reason.Trim();
            var last = record.Attempts.LastOrDefault();
            if (!counted && last != null && last.Reason == text)
            {
                // The same thing found again at no cost, run after run: its note is brought up to date. A new note each
                // time would push what happened before off the list within days.
                last.Utc = nowUtc;
                last.LogFile = logFile;
            }
            else record.Attempts.Add(new FailedAttempt { Utc = nowUtc, Reason = text, LogFile = logFile });
            if (record.Attempts.Count > KeepAttempts) record.Attempts.RemoveRange(0, record.Attempts.Count - KeepAttempts);
            return record;
        }

        public static bool Forget(FinderStateFile state, string path) => state.Failures.Remove(path);

        /// <summary>
        /// The first run on another SubFinder version forgets every video on the Errors list, since the new version may
        /// rank or check subtitles differently. Subtitles rejected before stay in the download record, so a retry never
        /// downloads the same one again. Stamps the version either way; returns the forgotten paths (none on the same version).
        /// </summary>
        public static List<string> ForgetAfterUpdate(FinderStateFile state, string version, bool retryAfterUpdate)
        {
            var forgotten = new List<string>();
            var changed = !string.Equals(state.LastVersion, version, StringComparison.OrdinalIgnoreCase);
            state.LastVersion = version;
            if (!changed || !retryAfterUpdate) return forgotten;
            forgotten.AddRange(state.Failures.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            state.Failures.Clear();
            return forgotten;
        }

        /// <summary>
        /// Failures follow a video that moved: to the one video Emby lists now that has the same file name and is the same
        /// file by size and date. The name alone isn't enough: another video can have it.
        /// </summary>
        /// <param name="stampOf">A video's size and date, or null when it can't be read; null for the real thing.</param>
        public static int FollowMoves(FinderStateFile state, IReadOnlyCollection<string> currentPaths, Func<string, bool> exists, Func<string, FileStamp> stampOf = null)
        {
            stampOf = stampOf ?? FileStamp.OrNull;
            var now = new HashSet<string>(currentPaths, StringComparer.OrdinalIgnoreCase);
            var byName = currentPaths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var moved = 0;
            foreach (var old in state.Failures.Keys.Where(k => !now.Contains(k)).ToList())
            {
                var was = state.Failures[old].Stamp;
                if (was == null || !byName.TryGetValue(Path.GetFileName(old), out var same) || exists(old)) continue;
                var to = MovedVideo.Find(was, same, stampOf);
                if (to == null || state.Failures.ContainsKey(to)) continue;
                state.Failures[to] = state.Failures[old];
                state.Failures.Remove(old);
                moved++;
            }
            return moved;
        }

        public static string Shorten(string reason, int max = 600)
        {
            if (string.IsNullOrEmpty(reason)) return reason;
            var oneLine = string.Join(" ", reason.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
            return oneLine.Length <= max ? oneLine : oneLine.Substring(0, max) + "…";
        }
    }

    /// <summary>
    /// A log that runs add lines to, in Emby's log folder: "subfinder-failures.log" (every failure, skip and retry) and
    /// "subfinder-successes.log" (every subtitle kept). A .log, so it isn't taken for a run log; kept to about 1 MB.
    /// </summary>
    public sealed class EventLog
    {
        public const string FailuresName = "subfinder-failures.log";
        public const string SuccessesName = "subfinder-successes.log";
        private const long MaxBytes = 1_000_000;
        private static readonly object Lock = new object();
        private readonly string _path;

        public EventLog(string logDirectory, string fileName)
        {
            _path = Path.Combine(logDirectory, fileName);
        }

        public static bool IsEventLog(string name) => name == FailuresName || name == SuccessesName;

        public void Write(string line, DateTime? nowLocal = null)
        {
            try
            {
                lock (Lock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    var stamp = (nowLocal ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    File.AppendAllText(_path, stamp + "  " + line.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine, new UTF8Encoding(false));
                    var info = new FileInfo(_path);
                    if (info.Length <= MaxBytes) return;
                    var lines = File.ReadAllLines(_path);
                    var keep = new List<string>();
                    long size = 0;
                    for (var i = lines.Length - 1; i >= 0 && size < MaxBytes / 2; i--)
                    {
                        keep.Insert(0, lines[i]);
                        size += lines[i].Length + 2;
                    }
                    File.WriteAllLines(_path, new[] { "… (older lines removed)" }.Concat(keep), new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
                // A log that can't be written must never stop a run.
            }
        }

        public string ReadAll()
        {
            lock (Lock)
            {
                if (!File.Exists(_path)) return "";
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }

        public string ReadNewestFirst(int maxLines = 500)
        {
            try
            {
                var lines = ReadAll().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                return string.Join(Environment.NewLine, Enumerable.Reverse(lines).Take(maxLines));
            }
            catch (Exception ex)
            {
                return "Couldn't read the log: " + ex.Message;
            }
        }
    }
}
