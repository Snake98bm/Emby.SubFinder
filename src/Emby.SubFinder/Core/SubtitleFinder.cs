using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.SubFinder.Core
{
    public sealed class FinderSettings
    {
        /// <summary>Only log what would be downloaded; nothing is downloaded, saved or recorded.</summary>
        public bool TestMode { get; set; }

        /// <summary>Downloads tried for one video and language in one run.</summary>
        public int DownloadsPerVideo { get; set; } = 2;

        /// <summary>A run stops after asking the sources about this many videos (0 = no limit): searches are free but not endless.</summary>
        public int SearchesPerRun { get; set; } = 200;

        public int MaxFailedRuns { get; set; } = 2;
        public int RetryNothingDays { get; set; } = 30;
        public MatchingRules Matching { get; set; } = new MatchingRules();
        public CheckSettings Checks { get; set; } = new CheckSettings();

        /// <summary>Takes ads out of a subtitle before it is saved; null leaves them in.</summary>
        public SubtitleAdRules AdRules { get; set; }
    }

    /// <summary>One source and how many downloads the run may still make with it.</summary>
    public sealed class SourceBudget
    {
        public SourceBudget(ISubtitleSource source, int downloads)
        {
            Source = source;
            Left = downloads;
            Start = downloads;
        }

        public ISubtitleSource Source { get; }
        public int Left { get; set; }
        public int Start { get; }
        public int Used { get; set; }

        /// <summary>Why the source is finished for this run, or null while it can still be used.</summary>
        public string Finished { get; set; }

        /// <summary>The source's own word on its allowance, from its last download.</summary>
        public QuotaInfo LastQuota { get; set; }

        /// <summary>The source refused a download because its day's allowance was gone.</summary>
        public bool Refused { get; set; }
        internal int FailuresInARow;

        public bool Usable => Finished == null && Left > 0;
    }

    /// <summary>
    /// One run: goes through the videos in order and, for each language a video still needs, asks the sources for
    /// subtitles, downloads the best candidate, checks it, and keeps it or rejects it. The sources are used in the order
    /// given (SubFinder's own account, then Emby's); when one runs out the next takes over, in the middle of a video if
    /// need be. Knows nothing of Emby, so it can be tested with made-up sources.
    /// </summary>
    public sealed class SubtitleFinder
    {
        private readonly IList<SourceBudget> _sources;
        private readonly DownloadRecord _record;
        private readonly FinderStateFile _state;
        private readonly FinderSettings _settings;
        private readonly ILogger _log;
        private readonly string _logFile;

        /// <summary>The video's speech and length, read once per video and only when a download is to be checked.</summary>
        public Func<VideoRef, CancellationToken, Task<(SpeechTrack Speech, string Problem)>> ReadSpeech { get; set; }

        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <summary>A little room between requests: providers turn away clients that ask too fast.</summary>
        public Func<CancellationToken, Task> Pause { get; set; } = ct => Task.Delay(TimeSpan.FromMilliseconds(600), ct);

        /// <summary>Called for each subtitle kept, so Emby can be told about the new file.</summary>
        public Action<VideoRef, string> Saved { get; set; }

        public EventLog FailureLog { get; set; }
        public EventLog SuccessLog { get; set; }

        /// <summary>Saves the state now and then, so a stopped run loses nothing.</summary>
        public Action SaveState { get; set; }

        public RunSummary Totals { get; } = new RunSummary();

        public SubtitleFinder(IList<SourceBudget> sources, DownloadRecord record, FinderStateFile state, FinderSettings settings, ILogger log, string logFile)
        {
            _sources = sources;
            _record = record;
            _state = state;
            _settings = settings;
            _log = log;
            _logFile = logFile;
        }

        /// <param name="needs">The languages a video still needs a subtitle in (empty: it has what it needs).</param>
        public async Task Run(IList<VideoRef> videos, Func<VideoRef, IList<string>> needs, IProgress<double> progress, CancellationToken ct)
        {
            Totals.TestMode = _settings.TestMode;
            Totals.Videos = videos.Count;
            Totals.LogFile = _logFile;
            var position = 0;
            foreach (var video in videos)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(100.0 * position++ / Math.Max(1, videos.Count));
                if (!_sources.Any(s => s.Usable))
                {
                    Totals.Stopped = WhyStopped();
                    break;
                }
                if (_settings.SearchesPerRun > 0 && Totals.Searched >= _settings.SearchesPerRun)
                {
                    Totals.Stopped = $"it asked about {Totals.Searched} videos, the most for one run; the next run carries on";
                    break;
                }

                var stamp = FileStamp.OrNull(video.Path);
                if (!_settings.TestMode && Failures.ShouldSkip(_state, video.Path, stamp, _settings.MaxFailedRuns, _settings.RetryNothingDays, UtcNow()))
                {
                    // Looked at before with nothing to show for it: no search, so the run gets on to other videos.
                    Totals.Skipped++;
                    continue;
                }

                IList<string> languages;
                try { languages = needs(video) ?? new List<string>(); }
                catch (Exception ex)
                {
                    _log.Warn($"SubFinder: couldn't tell which subtitles {video.Path} has ({ex.Message}); left for the next run");
                    continue;
                }
                if (languages.Count == 0)
                {
                    // It has its subtitle now (downloaded by hand, or by an earlier run): off the Errors tab.
                    if (!_settings.TestMode) Failures.Forget(_state, video.Path);
                    continue;
                }

                Totals.Needed++;
                Totals.Searched++;
                (SpeechTrack Speech, string Problem)? speech = null;
                foreach (var language in languages)
                {
                    ct.ThrowIfCancellationRequested();
                    speech = await FindOne(video, language, stamp, speech, ct).ConfigureAwait(false);
                }
                if (position % 10 == 0) SaveState?.Invoke();
            }
            foreach (var s in _sources)
            {
                if (s.Source.Account == Accounts.Own) Totals.OwnUsed = s.Used;
                else Totals.EmbyUsed = s.Used;
            }
            progress?.Report(100);
        }

        private string WhyStopped()
        {
            if (_sources.Count == 0) return "there is no subtitle source to use";
            return "no downloads are left: " + string.Join("; ", _sources.Select(s =>
                $"{Accounts.Label(s.Source.Account)} {(s.Finished ?? (s.Start == 0 ? "had none left when the run started" : "has used the " + s.Start + " it had for this run"))}"));
        }

        /// <summary>The wider second search; what the first search offered is left out. A failure only skips it.</summary>
        private async Task<List<Candidate>> WiderSearch(SourceBudget budget, VideoRef video, string language, List<Candidate> already, CancellationToken ct)
        {
            try
            {
                var more = await budget.Source.SearchByTitle(video, language, ct).ConfigureAwait(false) ?? new List<Candidate>();
                await Pause(ct).ConfigureAwait(false);
                var seen = new HashSet<string>(already.Select(c => c.Provider + "|" + c.DownloadId), StringComparer.OrdinalIgnoreCase);
                return more.Where(c => seen.Add(c.Provider + "|" + c.DownloadId)).ToList();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.Debug($"SubFinder: the wider search of {Accounts.Label(budget.Source.Account)} failed for {video.Path}: {ex.Message}");
                return new List<Candidate>();
            }
        }

        // One video, one language. Returns the video's speech if it was read, for its next language.
        private async Task<(SpeechTrack, string)?> FindOne(VideoRef video, string language, FileStamp stamp, (SpeechTrack Speech, string Problem)? speech, CancellationToken ct)
        {
            var downloads = 0;
            var offered = 0;
            var rejections = new List<string>();
            var leftOutNotes = new List<string>();
            var searchedAny = false;
            var searchFailed = false;
            var langName = Languages.NameOf(Languages.Normalize(language));

            foreach (var budget in _sources)
            {
                if (!budget.Usable) continue;
                if (downloads >= _settings.DownloadsPerVideo) break;

                List<Candidate> found;
                try
                {
                    found = await budget.Source.Search(video, language, ct).ConfigureAwait(false) ?? new List<Candidate>();
                    await Pause(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // A search that fails isn't the video's fault: the source is done for this run, and the video waits.
                    budget.Finished = "couldn't be searched: " + ex.Message;
                    searchFailed = true;
                    _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} couldn't be searched ({ex.Message}); not used again in this run");
                    FailureLog?.Write($"SOURCE   {Accounts.Label(budget.Source.Account)}: {ex.Message} [{_logFile}]");
                    continue;
                }

                searchedAny = true;
                var ranked = CandidateRanker.Rank(video, found, _settings.Matching, c => _record.WhyBlocked(video.Path, c), out var leftOut);
                offered += ranked.Count;
                foreach (var l in leftOut)
                {
                    leftOutNotes.Add(l.Reason);
                    _log.Debug($"SubFinder: not taking the {l.Candidate.Describe()} for {video.Path}: {l.Reason}");
                }
                if (ranked.Count == 0 && !video.IsEpisode)
                {
                    // Nothing usable: once more by title only, any year (a film listed under another year or other ids).
                    var wider = await WiderSearch(budget, video, language, found, ct).ConfigureAwait(false);
                    if (wider.Count > 0)
                    {
                        found = found.Concat(wider).ToList();
                        ranked = CandidateRanker.Rank(video, wider, _settings.Matching, c => _record.WhyBlocked(video.Path, c), out var widerLeftOut);
                        offered += ranked.Count;
                        foreach (var l in widerLeftOut)
                        {
                            leftOutNotes.Add(l.Reason);
                            _log.Debug($"SubFinder: not taking the {l.Candidate.Describe()} (wider search) for {video.Path}: {l.Reason}");
                        }
                        if (ranked.Count > 0)
                            _log.Info($"SubFinder: the wider search (title only, any year) of {Accounts.Label(budget.Source.Account)} found {ranked.Count} to try for {video.Path}");
                    }
                }
                if (ranked.Count == 0)
                {
                    _log.Debug($"SubFinder: {Accounts.Label(budget.Source.Account)} offers no usable {langName} subtitle for {video.Path}" +
                               (found.Count > 0 ? $" ({found.Count} offered, none usable)" : ""));
                    continue;
                }

                if (_settings.TestMode)
                {
                    var best = ranked[0];
                    _log.Info($"SubFinder [TEST MODE - nothing downloaded]: would download the {best.Describe()} for {video.Path} with {Accounts.Label(budget.Source.Account)}" +
                              $" ({ranked.Count} to choose from; {best.Why})");
                    Totals.WouldDownload++;
                    budget.Left--;
                    budget.Used++;
                    return speech;
                }

                foreach (var candidate in ranked)
                {
                    if (downloads >= _settings.DownloadsPerVideo || !budget.Usable) break;
                    ct.ThrowIfCancellationRequested();

                    Downloaded file;
                    try
                    {
                        file = await budget.Source.Download(video, candidate, ct).ConfigureAwait(false);
                        await Pause(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (QuotaUsedUpException ex)
                    {
                        budget.Finished = "refused a download: its allowance for the day is used up";
                        budget.Refused = true;
                        budget.Left = 0;
                        if (ex.ResetUtc.HasValue) budget.LastQuota = new QuotaInfo { Remaining = 0, ResetUtc = ex.ResetUtc };
                        _log.Info($"SubFinder: {Accounts.Label(budget.Source.Account)} is out of downloads ({ex.Message}); " +
                                  (_sources.Any(s => s.Usable) ? "carrying on with " + Accounts.Label(_sources.First(s => s.Usable).Source.Account) : "nothing else to use"));
                        break;
                    }
                    catch (SourceUnavailableException ex)
                    {
                        budget.Finished = "can't be used: " + ex.Message;
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} can't be used ({ex.Message}); not used again in this run");
                        FailureLog?.Write($"SOURCE   {Accounts.Label(budget.Source.Account)}: {ex.Message} [{_logFile}]");
                        break;
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"SubFinder: downloading the {candidate.Describe()} for {video.Path} failed: {ex.Message}");
                        Record(video, candidate, DownloadResults.Failed, ex.Message, null, 0, null, counted: false);
                        // Three in a row is the source, not the subtitles.
                        if (++budget.FailuresInARow >= 3)
                        {
                            budget.Finished = "failed 3 downloads in a row: " + ex.Message;
                            _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} failed 3 downloads in a row; not used again in this run");
                            break;
                        }
                        continue;
                    }

                    budget.FailuresInARow = 0;
                    budget.Left--;
                    budget.Used++;
                    downloads++;
                    if (file.Quota != null)
                    {
                        budget.LastQuota = file.Quota;
                        // The account's own count wins over ours (downloads made elsewhere come off it too).
                        if (file.Quota.Remaining.HasValue && file.Quota.Remaining.Value < budget.Left) budget.Left = Math.Max(0, file.Quota.Remaining.Value);
                    }

                    if (speech == null && _settings.Checks.CheckTiming && ReadSpeech != null)
                    {
                        try { speech = await ReadSpeech(video, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { speech = (null, ex.Message); }
                    }

                    var outcome = Settle(video, candidate, language, file, speech);
                    if (outcome == null)
                    {
                        Failures.Forget(_state, video.Path);
                        return speech;
                    }
                    rejections.Add(outcome);
                }
            }

            if (_settings.TestMode)
            {
                if (offered == 0) Totals.NothingFound++;
                _log.Debug($"SubFinder [TEST MODE]: no usable {langName} subtitle is offered for {video.Path}");
                return speech;
            }

            if (downloads > 0)
            {
                Totals.FailedChecks++;
                var reason = $"{downloads} {langName} download{(downloads == 1 ? "" : "s")} failed the checks: " + string.Join(" | ", rejections);
                var record = Failures.Record(_state, video.Path, FailureKinds.Checks, language, stamp, reason, _logFile, UtcNow());
                _log.Info($"SubFinder: no {langName} subtitle kept for {video.Path}: {reason}");
                FailureLog?.Write($"FAILED   {video.Path}: {reason} (run {record.Count}" +
                                  (_settings.MaxFailedRuns > 0 ? $" of {_settings.MaxFailedRuns}" : "") + $") [{_logFile}]");
            }
            else if (offered == 0 && searchedAny && !searchFailed)
            {
                Totals.NothingFound++;
                var reason = $"no usable {langName} subtitle is offered" +
                             (leftOutNotes.Count > 0 ? $" ({leftOutNotes.Count} offered but left out: {string.Join("; ", leftOutNotes.Distinct().Take(3))})" : "");
                Failures.Record(_state, video.Path, FailureKinds.Nothing, language, stamp, reason, _logFile, UtcNow());
                _log.Debug($"SubFinder: {reason} for {video.Path}; asked again in {_settings.RetryNothingDays} days");
                FailureLog?.Write($"NOTHING  {video.Path}: {reason} [{_logFile}]");
            }
            // Otherwise the downloads ran out before this video's turn: it waits for the next run, with nothing recorded.
            return speech;
        }

        /// <summary>Checks one downloaded file and keeps or rejects it.</summary>
        /// <returns>null when it was kept; otherwise why it wasn't.</returns>
        private string Settle(VideoRef video, Candidate candidate, string language, Downloaded file, (SpeechTrack Speech, string Problem)? speech)
        {
            byte[] bytes;
            try
            {
                bytes = file.Bytes ?? (string.IsNullOrEmpty(file.SavedPath) ? null : File.ReadAllBytes(file.SavedPath));
            }
            catch (Exception ex)
            {
                bytes = null;
                _log.Warn($"SubFinder: couldn't read {file.SavedPath}: {ex.Message}");
            }
            if (bytes == null)
            {
                // Emby saved it somewhere it didn't say: it stays, unchecked.
                Totals.Kept++;
                Record(video, candidate, DownloadResults.Kept, "saved by Emby; SubFinder couldn't find the file to check it", null, 0, file.SavedPath);
                _log.Warn($"SubFinder: the {candidate.Describe()} for {video.Path} was saved by Emby, but not where SubFinder could check it");
                return null;
            }

            var srt = SrtAdCleaner.Decode(bytes);
            var hash = DownloadRecord.TextHashOf(srt.Text);
            var isSrt = file.SavedPath == null || string.Equals(Path.GetExtension(file.SavedPath), ".srt", StringComparison.OrdinalIgnoreCase);
            CheckResult check;
            var sameAsBad = _record.WhyBlockedText(video.Path, hash);
            if (sameAsBad != null) check = new CheckResult { Verdict = CheckVerdict.Reject, Reason = sameAsBad };
            else if (!isSrt) check = new CheckResult { Verdict = CheckVerdict.Reject, Reason = $"Emby saved it as {Path.GetExtension(file.SavedPath)}, which can't be checked" };
            else check = SubtitleCheck.Judge(srt.Text, language, candidate.Match == MatchKind.Hash, video.RuntimeMs, speech?.Speech, speech?.Problem, _settings.Checks);

            if (check.Verdict == CheckVerdict.Reject)
            {
                if (!string.IsNullOrEmpty(file.SavedPath)) TryDelete(file.SavedPath);
                Totals.Rejected++;
                Record(video, candidate, DownloadResults.Rejected, check.Reason, hash, 0, null);
                _log.Info($"SubFinder: rejected the {candidate.Describe()} downloaded for {video.Path}: {check.Reason}. It won't be downloaded for this video again.");
                FailureLog?.Write($"REJECTED {video.Path}: {candidate.Describe()}: {check.Reason} [{_logFile}]");
                return $"\"{candidate.ReleaseName}\": {check.Reason}";
            }

            var text = srt.Text;
            if (check.Verdict == CheckVerdict.Shift) text = SrtTimes.Shift(text, check.OffsetMs);
            var adsRemoved = 0;
            if (_settings.AdRules != null)
            {
                try
                {
                    var cleaned = SrtAdCleaner.Clean(text, _settings.AdRules);
                    // A file that would lose a third of its lines isn't ads: left as it is.
                    if (cleaned.Removed.Count > 0 && cleaned.Removed.Count * 3 < Math.Max(1, cleaned.Cues))
                    {
                        text = cleaned.Text;
                        adsRemoved = cleaned.Removed.Count;
                    }
                }
                catch (Exception ex) { _log.Debug($"SubFinder: couldn't take the ads out of the subtitle for {video.Path}: {ex.Message}"); }
            }

            string savedPath;
            try
            {
                savedPath = file.SavedPath ?? SubtitleNeeds.FileNameFor(video.Path, language, candidate.HearingImpaired, File.Exists);
                if (file.SavedPath == null || text != srt.Text)
                {
                    var temp = savedPath + ".subfinder-tmp";
                    File.WriteAllBytes(temp, SrtAdCleaner.Encode(srt, text));
                    if (File.Exists(savedPath)) File.Delete(savedPath);
                    File.Move(temp, savedPath);
                    if (file.SavedPath == null) UnixPermissions.CopyFrom(video.Path, savedPath);
                }
            }
            catch (Exception ex)
            {
                // The file was fine but couldn't be written: not a bad copy, so it isn't blocked.
                Record(video, candidate, DownloadResults.Failed, "couldn't save it: " + ex.Message, hash, 0, null);
                _log.Error($"SubFinder: couldn't save the subtitle for {video.Path}: {ex.Message}");
                return "couldn't save it: " + ex.Message;
            }

            var shifted = check.Verdict == CheckVerdict.Shift;
            if (shifted) Totals.Shifted++; else Totals.Kept++;
            Record(video, candidate, shifted ? DownloadResults.Shifted : DownloadResults.Kept, check.Reason, hash, shifted ? check.OffsetMs : 0, savedPath);
            var notes = check.Reason + (adsRemoved > 0 ? $"; {adsRemoved} ad line{(adsRemoved == 1 ? "" : "s")} removed" : "");
            _log.Info($"SubFinder: kept the {candidate.Describe()} for {video.Path} -> {savedPath} ({notes}; with {Accounts.Label(candidate.Account)})");
            SuccessLog?.Write($"{(shifted ? "SHIFTED " : "KEPT    ")} {savedPath}: {candidate.Describe()}; {notes}; {Accounts.Label(candidate.Account)} [{_logFile}]");
            try { Saved?.Invoke(video, savedPath); } catch (Exception) { }
            return null;
        }

        private void Record(VideoRef video, Candidate c, string result, string reason, string textHash, long offsetMs, string savedPath, bool counted = true)
        {
            try
            {
                _record.Add(new DownloadEntry
                {
                    VideoPath = video.Path,
                    Utc = UtcNow(),
                    Account = c.Account,
                    Provider = c.Provider,
                    SubtitleId = c.SubtitleId,
                    ReleaseName = c.ReleaseName,
                    Language = Languages.Normalize(c.Language),
                    Match = Candidate.MatchWord(c.Match),
                    Sdh = c.HearingImpaired,
                    Score = c.Score,
                    TextHash = textHash,
                    Result = result,
                    Reason = reason,
                    OffsetMs = offsetMs,
                    SavedPath = savedPath,
                    LogFile = _logFile,
                    Counted = counted
                });
            }
            catch (Exception ex)
            {
                _log.Error($"SubFinder: couldn't write the download record ({ex.Message}); this download may be tried again");
            }
        }

        private void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { _log.Warn($"SubFinder: couldn't delete {path}: {ex.Message}"); }
        }

        /// <summary>"3 subtitles kept (1 moved to fit), 2 rejected..." for the log and the Run tab.</summary>
        public static string Describe(RunSummary t)
        {
            var sb = new StringBuilder();
            if (t.TestMode)
                sb.Append($"test mode: {t.WouldDownload} would be downloaded, nothing was");
            else
                sb.Append($"{t.Kept + t.Shifted} subtitle{(t.Kept + t.Shifted == 1 ? "" : "s")} kept" + (t.Shifted > 0 ? $" ({t.Shifted} moved to fit)" : "") + $", {t.Rejected} rejected");
            sb.Append($"; {t.Searched} videos asked about, {t.NothingFound} with nothing on offer");
            if (t.FailedChecks > 0) sb.Append($", {t.FailedChecks} whose downloads all failed the checks");
            if (t.Skipped > 0) sb.Append($", {t.Skipped} skipped (looked at before; Errors tab)");
            sb.Append($". Downloads used: {t.OwnUsed} on SubFinder's own account, {t.EmbyUsed} on Emby's");
            if (t.TestMode) sb.Append(" (would be)");
            sb.Append('.');
            if (!string.IsNullOrEmpty(t.Stopped)) sb.Append(" Stopped early: " + t.Stopped + ".");
            return sb.ToString();
        }
    }
}
