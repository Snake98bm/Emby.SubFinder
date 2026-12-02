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

        /// <summary>
        /// Once the run has been through every video (it wasn't stopped early), the videos it skipped because their
        /// downloads failed in too many runs are tried again with what is left of the day's downloads.
        /// </summary>
        public bool RetryErrorsWhenDone { get; set; }

        /// <summary>Downloads tried for one of those videos and language.</summary>
        public int RetryErrorDownloads { get; set; } = 2;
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
        internal int SearchFailuresInARow;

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

        // A subtitle that was downloaded and couldn't be written: the video is left for now, and two in a row end the run.
        private bool _stopVideo;
        private int _notSavedInARow;
        private string _endRun;

        // Whether a source was asked about the video in hand: only those count towards the most videos for one run.
        private bool _asked;

        /// <summary>A source's searches, or its downloads, that may fail one after the other before it's left alone for the run.</summary>
        public const int FailuresInARowLimit = 3;

        /// <summary>Downloads in a row that may fail to be saved before the run ends: the media folders can't be written.</summary>
        public const int NotSavedInARowLimit = 2;

        /// <summary>
        /// Why a subtitle can't be written under this name, or null when it can. Asked before a download is spent on a
        /// subtitle SubFinder saves itself.
        /// </summary>
        public Func<string, string> CanSave { get; set; } = SaveCheck.WhyNot;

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

        // Downloads to try for one video and language in the part of the run that is going.
        private int _perVideo;

        public SubtitleFinder(IList<SourceBudget> sources, DownloadRecord record, FinderStateFile state, FinderSettings settings, ILogger log, string logFile)
        {
            _sources = sources;
            _record = record;
            _state = state;
            _settings = settings;
            _log = log;
            _logFile = logFile;
        }

        /// <param name="needs">
        /// The languages a video still needs a subtitle in. Empty: it has what it needs. Null: the video can't be looked
        /// at right now (its file isn't there), so nothing is known and nothing is changed for it.
        /// </param>
        public async Task Run(IList<VideoRef> videos, Func<VideoRef, IList<string>> needs, IProgress<double> progress, CancellationToken ct)
        {
            Totals.TestMode = _settings.TestMode;
            Totals.Videos = videos.Count;
            Totals.LogFile = _logFile;
            _perVideo = _settings.DownloadsPerVideo;
            // Videos skipped because their downloads failed in too many runs. They get another go at the end, when asked for.
            var givenUp = new List<VideoRef>();
            var total = videos.Count;
            var position = 0;
            await Pass(videos, false).ConfigureAwait(false);
            if (_settings.RetryErrorsWhenDone && !_settings.TestMode && Totals.Stopped == null && givenUp.Count > 0)
            {
                _log.Info($"SubFinder: no other video needs a download; trying the {givenUp.Count} skipped video{(givenUp.Count == 1 ? "" : "s")} on the Errors tab again, " +
                          $"up to {_settings.RetryErrorDownloads} download{(_settings.RetryErrorDownloads == 1 ? "" : "s")} each");
                _perVideo = Math.Max(1, _settings.RetryErrorDownloads);
                total += givenUp.Count;
                await Pass(givenUp.ToList(), true).ConfigureAwait(false);
            }

            async Task Pass(IList<VideoRef> list, bool again)
            {
            foreach (var video in list)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(100.0 * position++ / Math.Max(1, total));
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
                if (again)
                {
                    Totals.Skipped--;
                    Totals.TriedAgain++;
                }
                else if (!_settings.TestMode && Failures.ShouldSkip(_state, video.Path, stamp, _settings.MaxFailedRuns, _settings.RetryNothingDays, UtcNow()))
                {
                    // Looked at before with nothing to show for it: no search, so the run gets on to other videos.
                    Totals.Skipped++;
                    if (_state.Failures.TryGetValue(video.Path, out var gaveUp) && gaveUp.Kind != FailureKinds.Nothing) givenUp.Add(video);
                    continue;
                }

                IList<string> languages;
                try { languages = needs(video); }
                catch (Exception ex)
                {
                    _log.Warn($"SubFinder: couldn't tell which subtitles {video.Path} has ({ex.Message}); left for the next run");
                    continue;
                }
                if (languages == null)
                {
                    // Its file isn't there: the share is off, or it was deleted and Emby hasn't noticed yet. That isn't
                    // "has what it needs", so it keeps its place on the Errors tab and its count of failed runs.
                    Totals.NotThere++;
                    _log.Debug($"SubFinder: {video.Path} isn't there right now; left for the next run");
                    continue;
                }
                if (languages.Count == 0)
                {
                    // It has its subtitle now (downloaded by hand, or by an earlier run): off the Errors tab.
                    if (!_settings.TestMode) Failures.Forget(_state, video.Path);
                    continue;
                }

                Totals.Needed++;
                (SpeechTrack Speech, string Problem)? speech = null;
                _stopVideo = false;
                _asked = false;
                foreach (var language in languages)
                {
                    ct.ThrowIfCancellationRequested();
                    speech = await FindOne(video, language, stamp, speech, ct).ConfigureAwait(false);
                    // A download was spent and couldn't be saved: the next language would cost another and end the same way.
                    if (_stopVideo) break;
                }
                if (_endRun != null)
                {
                    Totals.Stopped = _endRun;
                    break;
                }
                if (position % 10 == 0) SaveState?.Invoke();
            }
            }
            foreach (var s in _sources)
            {
                if (s.Source.Account == Accounts.Own) Totals.OwnUsed = s.Used;
                else Totals.EmbyUsed = s.Used;
            }
            if (Totals.NotThere > 0)
                _log.Warn($"SubFinder: {Totals.NotThere} video file{(Totals.NotThere == 1 ? " wasn't" : "s weren't")} there when the run came to " +
                          $"{(Totals.NotThere == 1 ? "it" : "them")} (is the share they are on up?). Nothing was changed for {(Totals.NotThere == 1 ? "it" : "them")}; the next run looks again.");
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
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _log.Debug($"SubFinder: the wider search of {Accounts.Label(budget.Source.Account)} failed for {video.Path}: {Why(ex)}");
                return new List<Candidate>();
            }
        }

        /// <summary>
        /// What went wrong, for the log. A source that gives up waiting for its provider says so with the same error Stop
        /// raises; when Stop wasn't pressed that is a failure like any other, and its own words ("A task was canceled")
        /// would only mislead.
        /// </summary>
        private static string Why(Exception ex) =>
            ex is OperationCanceledException ? "it gave no answer in time" : ex.Message;

        // One video, one language. Returns the video's speech if it was read, for its next language.
        private async Task<(SpeechTrack, string)?> FindOne(VideoRef video, string language, FileStamp stamp, (SpeechTrack Speech, string Problem)? speech, CancellationToken ct)
        {
            var downloads = 0;
            var offered = 0;
            var rejections = new List<string>();
            var leftOutNotes = new List<string>();
            var searchedAny = false;
            var searchFailed = false;
            string cantSave = null;         // why a file can't be written next to the video, once that is known
            string canSaveAs = null;        // the name a file was last found writable under
            var langName = Languages.NameOf(Languages.Normalize(language));

            // A video whose subtitle couldn't be saved before isn't even asked about until a file can be written next to
            // it. Finding that out costs nothing, so it's done in every run and the video carries on by itself once the
            // folder is put right.
            var failedToSave = !_settings.TestMode && _state.Failures.TryGetValue(video.Path, out var earlier) && earlier.Kind == FailureKinds.Save;

            foreach (var budget in _sources)
            {
                if (!budget.Usable) continue;
                if (downloads >= _perVideo) break;

                // A source that hands the file over leaves the saving to SubFinder (Emby's own search saves where Emby
                // is set to, which SubFinder can't know beforehand).
                var savesHere = !_settings.TestMode && !budget.Source.SavesItself;
                if (savesHere && failedToSave && cantSave == null && canSaveAs == null)
                {
                    var name = SubtitleNeeds.FileNameFor(video.Path, language, false, File.Exists);
                    cantSave = WhyNotSaved(name);
                    if (cantSave == null) canSaveAs = name;
                }
                if (savesHere && cantSave != null) continue;

                List<Candidate> found;
                try
                {
                    if (!_asked)
                    {
                        _asked = true;
                        Totals.Searched++;
                    }
                    found = await budget.Source.Search(video, language, ct).ConfigureAwait(false) ?? new List<Candidate>();
                    await Pause(ct).ConfigureAwait(false);
                }
                // Stop only when Stop was pressed. A source's own time limit raises the same error and is a failed search.
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // A search that fails isn't the video's fault: the video waits for the next run. A source that says it
                    // can't be used, or fails three searches in a row, is done for this run; one slow answer isn't.
                    searchFailed = true;
                    var why = Why(ex);
                    if (ex is SourceUnavailableException || ++budget.SearchFailuresInARow >= FailuresInARowLimit)
                    {
                        budget.Finished = "couldn't be searched: " + why;
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} couldn't be searched ({why}); not used again in this run");
                        FailureLog?.Write($"SOURCE   {Accounts.Label(budget.Source.Account)}: {why} [{_logFile}]");
                    }
                    else
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} couldn't be searched for {video.Path} ({why}); the video waits for the next run");
                    continue;
                }

                budget.SearchFailuresInARow = 0;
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
                    if (downloads >= _perVideo || !budget.Usable) break;
                    ct.ThrowIfCancellationRequested();

                    if (savesHere)
                    {
                        // Before a download is spent: can the file be written where it will go? A folder that is
                        // read-only or full would otherwise cost one of the day's downloads for each of its videos.
                        var name = SubtitleNeeds.FileNameFor(video.Path, language, candidate.HearingImpaired, File.Exists);
                        if (name != canSaveAs)
                        {
                            cantSave = WhyNotSaved(name);
                            if (cantSave != null) break;
                            canSaveAs = name;
                        }
                    }

                    Downloaded file;
                    try
                    {
                        file = await budget.Source.Download(video, candidate, ct).ConfigureAwait(false);
                        await Pause(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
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
                        // Also a download the source gave up waiting for: that isn't Stop, and the next one is tried.
                        var failure = Why(ex);
                        _log.Warn($"SubFinder: downloading the {candidate.Describe()} for {video.Path} failed: {failure}");
                        Record(video, candidate, DownloadResults.Failed, failure, null, 0, null, stamp, counted: false);
                        // Three in a row is the source, not the subtitles.
                        if (++budget.FailuresInARow >= FailuresInARowLimit)
                        {
                            budget.Finished = $"failed {FailuresInARowLimit} downloads in a row: " + failure;
                            _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} failed {FailuresInARowLimit} downloads in a row; not used again in this run");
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
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex) { speech = (null, Why(ex)); }
                    }

                    var (outcome, why) = Settle(video, candidate, language, file, speech, stamp);
                    if (outcome == Settled.Kept)
                    {
                        Failures.Forget(_state, video.Path);
                        _notSavedInARow = 0;
                        return speech;
                    }
                    if (outcome == Settled.NotSaved)
                    {
                        // The subtitle was good; it couldn't be written. Another download would end the same way and
                        // cost one more of the day's, so this video is left, and it isn't counted as failing the checks.
                        NotSaved(video, language, langName, stamp, why, spent: true);
                        return speech;
                    }
                    rejections.Add(why);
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
            else if (cantSave != null)
            {
                // Nothing was downloaded for it, because the file couldn't have been written.
                NotSaved(video, language, langName, stamp, cantSave, spent: false);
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

        /// <summary>Why a subtitle can't be written under this name, or null when it can.</summary>
        private string WhyNotSaved(string name)
        {
            try { return CanSave?.Invoke(name); }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>
        /// A subtitle for this video can't be written where it belongs. That isn't a subtitle failing the checks, so it
        /// has its own place on the Errors tab. It only counts as a failed run when a download was spent on it; one that
        /// was held back because the file couldn't have been written costs nothing and is looked at again in every run.
        /// </summary>
        private void NotSaved(VideoRef video, string language, string langName, FileStamp stamp, string why, bool spent)
        {
            Totals.NotSaved++;
            why = (why ?? string.Empty).Trim();
            var reason = spent
                ? $"the {langName} subtitle that passed the checks couldn't be saved: {why}"
                : $"no {langName} subtitle was downloaded, because it couldn't be saved next to the video: {why}";
            var known = _state.Failures.TryGetValue(video.Path, out var earlier) && earlier.Kind == FailureKinds.Save && earlier.LastReason() == reason;
            var record = Failures.Record(_state, video.Path, FailureKinds.Save, language, stamp, reason, _logFile, UtcNow(), counted: spent);
            if (known)
            {
                // Said before, and nothing has changed: once in the logs is enough.
                _log.Debug($"SubFinder: still no subtitle for {video.Path}: {reason}");
            }
            else
            {
                _log.Warn($"SubFinder: no subtitle for {video.Path}: {reason}");
                FailureLog?.Write($"NOT SAVED {video.Path}: {reason}" +
                                  (spent ? $" (run {record.Count}" + (_settings.MaxFailedRuns > 0 ? $" of {_settings.MaxFailedRuns}" : "") + ")" : "") + $" [{_logFile}]");
            }
            if (!spent) return;

            _stopVideo = true;
            if (++_notSavedInARow >= NotSavedInARowLimit)
                _endRun = $"{NotSavedInARowLimit} subtitles in a row were downloaded but couldn't be saved ({why.TrimEnd('.', ' ')}); " +
                          "check that Emby can write to the media folders and that they have room";
        }

        private enum Settled
        {
            /// <summary>Saved (as it was, or moved to fit).</summary>
            Kept,
            /// <summary>Failed a check and was deleted.</summary>
            Rejected,
            /// <summary>Passed the checks but couldn't be written.</summary>
            NotSaved
        }

        /// <summary>Checks one downloaded file and keeps or rejects it.</summary>
        /// <returns>What became of it, and why when it wasn't kept.</returns>
        private (Settled Outcome, string Why) Settle(VideoRef video, Candidate candidate, string language, Downloaded file, (SpeechTrack Speech, string Problem)? speech, FileStamp stamp)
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
                Record(video, candidate, DownloadResults.Kept, "saved by Emby; SubFinder couldn't find the file to check it", null, 0, file.SavedPath, stamp);
                _log.Warn($"SubFinder: the {candidate.Describe()} for {video.Path} was saved by Emby, but not where SubFinder could check it");
                return (Settled.Kept, null);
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
                Record(video, candidate, DownloadResults.Rejected, check.Reason, hash, 0, null, stamp);
                _log.Info($"SubFinder: rejected the {candidate.Describe()} downloaded for {video.Path}: {check.Reason}. It won't be downloaded for this video again.");
                FailureLog?.Write($"REJECTED {video.Path}: {candidate.Describe()}: {check.Reason} [{_logFile}]");
                return (Settled.Rejected, $"\"{candidate.ReleaseName}\": {check.Reason}");
            }

            var shifted = check.Verdict == CheckVerdict.Shift;
            var text = srt.Text;
            if (shifted) text = SrtTimes.Shift(text, check.OffsetMs);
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

            var savedPath = file.SavedPath;
            var adsNote = "";
            try
            {
                if (savedPath == null) savedPath = SubtitleNeeds.FileNameFor(video.Path, language, candidate.HearingImpaired, File.Exists);
                if (file.SavedPath == null || text != srt.Text)
                {
                    SaveCheck.Write(savedPath, SrtAdCleaner.Encode(srt, text));
                    if (file.SavedPath == null) UnixPermissions.CopyFrom(video.Path, savedPath);
                }
            }
            catch (Exception ex)
            {
                _log.Error($"SubFinder: couldn't save the subtitle for {video.Path}: {ex.Message}");
                // A file Emby saved itself that is in sync as it is can stay: only taking the ads out of it failed.
                if (file.SavedPath == null || shifted || !File.Exists(file.SavedPath))
                {
                    // The subtitle was fine but couldn't be written: not a bad copy, so it isn't blocked. What Emby saved
                    // is out of sync and couldn't be put right; left there it would count as the video's subtitle.
                    if (file.SavedPath != null) TryDelete(file.SavedPath);
                    Record(video, candidate, DownloadResults.Failed, "couldn't save it: " + ex.Message, hash, 0, null, stamp);
                    return (Settled.NotSaved, ex.Message);
                }
                adsNote = $"; {adsRemoved} ad line{(adsRemoved == 1 ? "" : "s")} couldn't be taken out ({ex.Message})";
                adsRemoved = 0;
            }

            if (shifted) Totals.Shifted++; else Totals.Kept++;
            Record(video, candidate, shifted ? DownloadResults.Shifted : DownloadResults.Kept, check.Reason, hash, shifted ? check.OffsetMs : 0, savedPath, stamp);
            var notes = check.Reason + (adsRemoved > 0 ? $"; {adsRemoved} ad line{(adsRemoved == 1 ? "" : "s")} removed" : "") + adsNote;
            _log.Info($"SubFinder: kept the {candidate.Describe()} for {video.Path} -> {savedPath} ({notes}; with {Accounts.Label(candidate.Account)})");
            SuccessLog?.Write($"{(shifted ? "SHIFTED " : "KEPT    ")} {savedPath}: {candidate.Describe()}; {notes}; {Accounts.Label(candidate.Account)} [{_logFile}]");
            try { Saved?.Invoke(video, savedPath); } catch (Exception) { }
            return (Settled.Kept, null);
        }

        /// <param name="stamp">The video's size and date, so the entry only follows this same file when the video is moved.</param>
        private void Record(VideoRef video, Candidate c, string result, string reason, string textHash, long offsetMs, string savedPath, FileStamp stamp,
            bool counted = true)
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
                    VideoStamp = stamp,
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
            if (t.NotSaved > 0) sb.Append($", {t.NotSaved} whose subtitle couldn't be saved (Errors tab)");
            if (t.TriedAgain > 0) sb.Append($", {t.TriedAgain} from the Errors tab tried again");
            if (t.Skipped > 0) sb.Append($", {t.Skipped} skipped (looked at before; Errors tab)");
            if (t.NotThere > 0) sb.Append($", {t.NotThere} whose file wasn't there");
            sb.Append($". Downloads used: {t.OwnUsed} on SubFinder's own account, {t.EmbyUsed} on Emby's");
            if (t.TestMode) sb.Append(" (would be)");
            sb.Append('.');
            if (!string.IsNullOrEmpty(t.Stopped)) sb.Append(" Stopped early: " + t.Stopped + ".");
            return sb.ToString();
        }
    }
}
