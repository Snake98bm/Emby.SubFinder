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
        /// <summary>"checks": its downloads failed the checks. "nothing": no source offered a usable subtitle.</summary>
        public string Kind { get; set; }

        /// <summary>Runs in a row it failed in, since it was retried or its file changed.</summary>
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
        public int Skipped { get; set; }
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

        public FinderStateFile Load()
        {
            lock (InProcess)
            {
                FinderStateFile state = null;
                try { state = File.Exists(_path) ? _json.DeserializeFromFile<FinderStateFile>(_path) : null; }
                catch (Exception) { }
                state = state ?? new FinderStateFile();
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
        /// Whether a run should leave this video alone. One whose downloads failed the checks: after
        /// <paramref name="maxAttempts"/> runs in a row (0 = never stop). One nothing was found for: until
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

        public static FailedVideo Record(FinderStateFile state, string path, string kind, string language, FileStamp stamp, string reason, string logFile, DateTime nowUtc)
        {
            if (!state.Failures.TryGetValue(path, out var record)
                || record.Kind != kind
                || (record.Stamp != null && stamp != null && !record.Stamp.Matches(stamp)))
            {
                record = new FailedVideo { FirstUtc = nowUtc, Kind = kind };
                state.Failures[path] = record;
            }
            record.Count++;
            record.Stamp = stamp;
            record.LastUtc = nowUtc;
            record.Language = language;
            record.Attempts = record.Attempts ?? new List<FailedAttempt>();
            record.Attempts.Add(new FailedAttempt { Utc = nowUtc, Reason = string.IsNullOrWhiteSpace(reason) ? "no reason was given; see the run log" : reason.Trim(), LogFile = logFile });
            if (record.Attempts.Count > KeepAttempts) record.Attempts.RemoveRange(0, record.Attempts.Count - KeepAttempts);
            return record;
        }

        public static bool Forget(FinderStateFile state, string path) => state.Failures.Remove(path);

        /// <summary>Failures follow a video that moved: the one video of the same file name Emby lists now.</summary>
        public static int FollowMoves(FinderStateFile state, IReadOnlyCollection<string> currentPaths, Func<string, bool> exists)
        {
            var now = new HashSet<string>(currentPaths, StringComparer.OrdinalIgnoreCase);
            var byName = currentPaths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var moved = 0;
            foreach (var old in state.Failures.Keys.Where(k => !now.Contains(k)).ToList())
            {
                if (!byName.TryGetValue(Path.GetFileName(old), out var same) || same.Count != 1 || state.Failures.ContainsKey(same[0]) || exists(old)) continue;
                state.Failures[same[0]] = state.Failures[old];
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
