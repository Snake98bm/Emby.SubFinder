using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.SubFinder.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.SubFinder.ScheduledTasks
{
    /// <summary>
    /// "Find subtitles": goes through the chosen libraries in the chosen order and downloads a checked .srt file for each
    /// video that needs one, until the day's downloads are used up. Started by SubFinder's own timer shortly before the
    /// daily limit resets, by Run now, or by a schedule you add under Scheduled Tasks.
    /// </summary>
    public class FindSubtitlesTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _embyLog;
        private readonly string _logDirectory;
        private readonly string _configFolder;
        private readonly ISubtitleManager _subtitles;
        private readonly IFfmpegManager _ffmpeg;
        private readonly IJsonSerializer _json;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly IUserManager _users;
        private readonly IUserDataManager _userData;

        public FindSubtitlesTask(ILibraryManager libraryManager, ILogManager logManager, IFfmpegManager ffmpegManager, IJsonSerializer json,
            IApplicationPaths appPaths, ISubtitleManager subtitleManager, IProviderManager providerManager, IFileSystem fileSystem,
            IUserManager users, IUserDataManager userData)
        {
            _libraryManager = libraryManager;
            _embyLog = logManager.GetLogger("SubFinder");
            _logDirectory = appPaths.LogDirectoryPath;
            _configFolder = appPaths.PluginConfigurationsPath;
            _subtitles = subtitleManager;
            _ffmpeg = ffmpegManager;
            _json = json;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _users = users;
            _userData = userData;
        }

        public string Name => "Find subtitles";
        public string Key => "SubFinderFindSubtitles";
        public string Description =>
            "Downloads a matching, checked .srt subtitle for videos that have none, within the daily download limit. " +
            "SubFinder starts it by itself shortly before the limit resets. Configure under Plugins → SubFinder.";
        public string Category => "SubFinder";

        // No trigger of its own: SubFinder's timer starts it by UTC time, which an Emby trigger (local time) can't follow.
        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var plugin = Plugin.Instance;
            var aside = plugin.SteppedAside();
            if (aside != null)
            {
                // Nothing is written: SubTools uses the same state and record files now.
                _embyLog.Info("SubFinder: not running: " + aside);
                return;
            }
            var options = plugin.Options;
            var retry = plugin.TakeRetryPaths();
            var store = new FinderStateStore(_configFolder, _json);
            using (var log = new RunLog(_logDirectory, RunLog.RunLogPrefix, _embyLog))
            {
                log.Summary("SubFinder {0}: {1}{2}. Details: {3}", Plugin.VersionText,
                    options.TestMode ? "test run (nothing is downloaded)" : "finding subtitles",
                    retry != null ? $", retrying {retry.Count} video{(retry.Count == 1 ? "" : "s")} from the Errors tab" : "", log.FileName);
                FinderStateFile state;
                try
                {
                    state = store.Load();
                }
                catch (Exception ex)
                {
                    // Not a run on an empty state: saving that would write over the Errors list, and videos that kept
                    // failing would use downloads again. Nothing is saved; Emby shows the task as failed with this reason.
                    log.Error("SubFinder didn't run: " + ex.Message);
                    throw;
                }
                // A retry from the Errors tab and a test run leave the list and the version alone.
                if (retry == null && !options.TestMode)
                {
                    var forgotten = Failures.ForgetAfterUpdate(state, Plugin.VersionText, options.RetryAfterUpdate);
                    if (forgotten.Count > 0)
                    {
                        log.Summary("SubFinder was updated to {0}: trying the {1} video{2} on the Errors tab again.", Plugin.VersionText,
                            forgotten.Count, forgotten.Count == 1 ? "" : "s");
                        var failureLog = plugin.FailureLog;
                        foreach (var p in forgotten) failureLog.Write("FORGOTTEN " + p + ": SubFinder was updated to " + Plugin.VersionText + ", so this run tries it again");
                    }
                }
                RunSummary summary;
                try
                {
                    summary = await Run(log, options, state, store, retry, cancellationToken, progress).ConfigureAwait(false);
                }
                // Only Stop ends a run this way. The same error from something that gave up waiting is a failure.
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    store.Save(state);
                    log.Summary("SubFinder: stopped. What it had done is kept.");
                    throw;
                }
                catch (Exception ex)
                {
                    log.ErrorException("SubFinder: the run failed", ex);
                    var problem = ex is OperationCanceledException ? "something it was waiting for gave no answer in time" : ex.Message;
                    summary = new RunSummary { Problem = problem, LogFile = log.FileName, TestMode = options.TestMode };
                }
                summary.FinishedUtc = DateTime.UtcNow;
                summary.LogFile = log.FileName;
                state.LastRun = summary;
                store.Save(state);
                log.Summary("SubFinder finished: {0}", summary.Problem != null ? "didn't run: " + summary.Problem : SubtitleFinder.Describe(summary));
            }
        }

        private async Task<RunSummary> Run(RunLog log, PluginOptions options, FinderStateFile state, FinderStateStore store, ISet<string> retry,
            CancellationToken ct, IProgress<double> progress)
        {
            var languages = options.WantedLanguageList().ToList();
            if (string.IsNullOrWhiteSpace(options.Libraries) || languages.Count == 0)
                return new RunSummary { Problem = "choose libraries (Run tab) and languages to find (Matching tab) first", TestMode = options.TestMode };

            var record = new DownloadRecord(_configFolder, _json);
            // Read now: a record that can't be read stops the run here, before anything is asked for or downloaded.
            record.Open();
            var shared = new SharedHashStore(_configFolder, _json);
            var nowUtc = DateTime.UtcNow;
            var dayStart = RunSchedule.LastMidnightUtc(nowUtc);

            // ---- the sources, own account first, each with what it may download in this run
            var sources = new List<SourceBudget>();
            string ownProblem = null;
            if (options.UseOwnAccount)
            {
                if (!options.OwnAccountReady)
                {
                    log.Warn("SubFinder: the own OpenSubtitles account is switched on but its API key, username or password is missing (Account tab); not used");
                    state.OwnQuota = new QuotaSnapshot { CheckedUtc = nowUtc, Problem = "the API key, username or password is missing" };
                }
                else
                {
                    var own = new OpenSubtitlesSource(options.OwnApiKey, options.OwnUserName, options.OwnPassword, Plugin.UserAgent, log,
                        path => shared.OriginalHashOf(path) ?? OpenSubtitlesHash.Compute(path));
                    try
                    {
                        var quota = await own.GetQuota(ct).ConfigureAwait(false);
                        state.OwnQuota = new QuotaSnapshot { Remaining = quota.Remaining, Allowed = quota.Allowed, ResetUtc = quota.ResetUtc, CheckedUtc = nowUtc };
                        var left = Budget.ForOwn(quota.Remaining, options.OwnDailyLimit, record.CountSince(Accounts.Own, dayStart));
                        log.Info($"SubFinder's own account: {OpenSubtitlesSource.DescribeQuota(quota)} This run may use {Show(left)}.");
                        sources.Add(new SourceBudget(own, left));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // Logged once, shown on the Run tab, and the run carries on with Emby's account.
                        ownProblem = ex is OperationCanceledException ? "OpenSubtitles gave no answer in time" : ex.Message;
                        state.OwnQuota = new QuotaSnapshot { CheckedUtc = nowUtc, Problem = ownProblem };
                        log.Warn($"SubFinder: the own OpenSubtitles account can't be used: {ownProblem}" +
                                 (options.UseEmbyAccount ? ". Carrying on with Emby's account." : ""));
                        FailureLogFile().Write($"SOURCE   {Accounts.Label(Accounts.Own)}: {ownProblem} [{log.FileName}]");
                    }
                }
            }
            if (options.UseEmbyAccount)
            {
                var usedHere = record.CountSince(Accounts.Emby, dayStart);
                var usedElsewhere = shared.DownloadsSince(dayStart);
                var left = Budget.ForEmby(options.EmbyDailyLimit, options.EmbyLeaveUnused, usedHere, usedElsewhere);
                log.Info($"Emby's account: daily limit {(options.EmbyDailyLimit <= 0 ? "none" : options.EmbyDailyLimit.ToString())}; since midnight UTC SubFinder used {usedHere} " +
                         $"and SubRemover/AudioRemover {usedElsewhere}; {options.EmbyLeaveUnused} left unused on purpose. This run may use {Show(left)}.");
                sources.Add(new SourceBudget(new EmbySubtitleSource(_subtitles, log), left));
            }
            if (sources.Count == 0)
                return new RunSummary
                {
                    Problem = ownProblem != null
                        ? $"the own OpenSubtitles account couldn't be used ({ownProblem.TrimEnd('.', ' ')}) and Emby's subtitle search is off (Account tab)"
                        : "there's no account to download with: set up the own account or turn on Emby's subtitle search (Account tab)",
                    TestMode = options.TestMode
                };

            // ---- the videos, in the chosen order
            var videos = VideoList.Find(_libraryManager, options, retry, log);
            var paths = videos.Select(v => v.Path).ToList();
            if (!options.TestMode && retry == null)
            {
                var followed = record.FollowMoves(paths, File.Exists) + Failures.FollowMoves(state, paths, File.Exists);
                if (followed > 0) log.Info($"SubFinder: {followed} moved or renamed video{(followed == 1 ? "" : "s")} kept their download record");
            }
            if (options.NextUpFirst)
            {
                var marked = ProcessingOrder.MarkNextUp(videos, VideoList.WatchedLately(_libraryManager, _users, _userData, 30, log));
                log.Info($"SubFinder: {marked} next episode{(marked == 1 ? "" : "s")} of shows being watched go first");
            }
            videos = ProcessingOrder.Sort(videos, options.OrderGroup, options.OrderWithin, options.NextUpFirst);
            log.Info($"SubFinder: {videos.Count} movies and episodes; order: {SettingsLayout.Describe(nameof(PluginOptions.OrderGroup)).Options.First(o => o.Value == options.OrderGroup.ToString()).Name}, " +
                     $"{SettingsLayout.Describe(nameof(PluginOptions.OrderWithin)).Options.First(o => o.Value == options.OrderWithin.ToString()).Name}; " +
                     $"languages: {string.Join(", ", languages)}");

            var settings = new FinderSettings
            {
                TestMode = options.TestMode,
                DownloadsPerVideo = options.DownloadsPerVideo,
                // A retry from the Errors tab does the ticked videos, however many.
                SearchesPerRun = retry != null ? 0 : options.SearchesPerRun,
                MaxFailedRuns = retry != null ? 0 : options.MaxFailedRuns,
                RetryNothingDays = options.RetryNothingDays,
                // A retry from the Errors tab already does the ticked videos.
                RetryErrorsWhenDone = retry == null && options.RetryErrorsWhenDone,
                RetryErrorDownloads = options.RetryErrorDownloads,
                Matching = new MatchingRules { HashOnly = options.HashOnly, AllowHearingImpaired = options.AllowHearingImpaired, AllowMachineTranslated = options.AllowMachineTranslated },
                Checks = new CheckSettings { ToleranceMs = options.TimingToleranceMs, Unsure = options.UnsureTiming, CheckTiming = options.CheckTiming },
                AdRules = options.RemoveAds ? new SubtitleAdRules(SubtitleAdRules.DefaultList) : null
            };

            var speech = new SpeechReader(FfmpegRunner.FromEmby(_ffmpeg));
            var finder = new SubtitleFinder(sources, record, state, settings, log, log.FileName)
            {
                ReadSpeech = (video, token) => speech.Read(video.Path, token),
                FailureLog = FailureLogFile(),
                SuccessLog = new EventLog(_logDirectory, EventLog.SuccessesName),
                SaveState = () => store.Save(state),
                Saved = (video, path) =>
                {
                    // So Emby lists the new subtitle without waiting for a library scan.
                    if (video.Item is BaseItem item)
                        _providerManager.QueueRefresh(item.InternalId, new MetadataRefreshOptions(_fileSystem)
                        {
                            MetadataRefreshMode = MetadataRefreshMode.Default,
                            ReplaceAllMetadata = false
                        }, RefreshPriority.Normal);
                }
            };

            IList<string> Needs(VideoRef video)
            {
                // Not "needs nothing": that would take it off the Errors tab and start its count of failed runs again.
                if (!File.Exists(video.Path)) return null;
                return SubtitleNeeds.Missing(languages, VideoList.TracksOf(video), options.UntaggedCounts, options.PictureSubtitlesCount);
            }

            try
            {
                await finder.Run(videos, Needs, progress, ct).ConfigureAwait(false);
            }
            finally
            {
                // Also when the run was stopped: what the accounts said last is what the Run tab shows.
                foreach (var s in sources)
                {
                    if (s.Source.Account == Accounts.Own && s.LastQuota != null && state.OwnQuota != null)
                    {
                        state.OwnQuota.Remaining = s.LastQuota.Remaining ?? state.OwnQuota.Remaining;
                        state.OwnQuota.ResetUtc = s.LastQuota.ResetUtc ?? state.OwnQuota.ResetUtc;
                        state.OwnQuota.CheckedUtc = DateTime.UtcNow;
                    }
                    if (s.Source.Account == Accounts.Emby && s.Refused) state.EmbyRefusedUtc = DateTime.UtcNow;
                }
            }
            return finder.Totals;
        }

        private EventLog FailureLogFile() => new EventLog(_logDirectory, EventLog.FailuresName);

        private static string Show(int downloads) => downloads >= Budget.NoLimit ? "any number of downloads" : downloads + (downloads == 1 ? " download" : " downloads");
    }
}
