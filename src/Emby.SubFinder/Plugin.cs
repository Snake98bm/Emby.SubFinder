using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.SubFinder.Core;
using Emby.SubFinder.ScheduledTasks;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.SubFinder
{
    public class Plugin : BasePlugin, IHasWebPages, IHasThumbImage
    {
        private readonly IApplicationHost _applicationHost;
        private readonly ILibraryManager _libraryManager;
        private readonly OptionsStore _store;
        private readonly string _logDirectory;
        private readonly string _configFolder;
        private readonly IJsonSerializer _json;

        public Plugin(IApplicationHost applicationHost, ILibraryManager libraryManager)
        {
            _applicationHost = applicationHost;
            _libraryManager = libraryManager;
            var paths = applicationHost.Resolve<IApplicationPaths>();
            _json = applicationHost.Resolve<IJsonSerializer>();
            _configFolder = paths.PluginConfigurationsPath;
            _logDirectory = paths.LogDirectoryPath;
            _store = new OptionsStore(_configFolder, "SubFinder", _json, applicationHost.Resolve<ILogManager>().GetLogger(Name));
            _stillNeeded = new BackgroundCount(ct => VideoList.CountStillNeeded(_libraryManager, Options, ct));
            Instance = this;
            RunLog.KeepDays = () => Options.KeepLogDays;
        }

        public static Plugin Instance { get; private set; }

        /// <summary>"1.0.0", or "1.0.0-alpha.3" for a local build.</summary>
        public static string VersionText
        {
            get
            {
                var informational = typeof(Plugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrEmpty(informational)) return informational.Split('+')[0];
                var v = typeof(Plugin).Assembly.GetName().Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        /// <summary>What SubFinder calls itself to OpenSubtitles, which asks every program for a name and version. Not
        /// "SubFinder" alone: OpenSubtitles turns that name away (HTTP 403 "kong-user-agent-block"), as it does "curl".</summary>
        public static string UserAgent => "EmbySubFinder v" + VersionText.Split('-')[0];

        public override string Name => "SubFinder";

        public override string Description => "Finds matching .srt subtitles for movies and episodes, within the provider's daily download limit. Now continued in SubTools (from 1.3.0), which takes over by itself." + (IsBeta ? " This is a beta version." : "");

        /// <summary>A beta build: its version has "-beta" (1.1.0-beta.1), and it came from a GitHub pre-release.</summary>
        public static bool IsBeta => VersionText.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0;

        public override Guid Id => new Guid("6d0b2a4e-9c1f-4f0e-8a57-3b6f1c2d9e84");

        /// <summary>SubTools (formerly SubRemover), which took SubFinder over in 1.3.0.</summary>
        internal static readonly Guid SubToolsId = new Guid("82033f83-61d4-48e1-b20a-831041323b14");

        internal static readonly Version SubToolsWithFinder = new Version(1, 3, 0);

        /// <summary>
        /// SubFinder has moved into SubTools: once SubTools 1.3.0 or later is installed, SubFinder stops running by itself
        /// and SubTools carries on with the same settings, record and Errors list. Null while SubFinder still does the work.
        /// </summary>
        internal string SteppedAside()
        {
            try
            {
                var tools = _applicationHost.Plugins?.FirstOrDefault(p => p.Id == SubToolsId);
                if (tools == null || tools.Version < SubToolsWithFinder) return null;
                return $"SubFinder has moved into SubTools ({tools.Version.ToString(3)}), which now finds subtitles with these same " +
                       "settings: see Plugins → SubTools: Find subtitles. You can uninstall SubFinder.";
            }
            catch (Exception)
            {
                return null;
            }
        }

        public ImageFormat ThumbImageFormat => ImageFormat.Png;

        public Stream GetThumbImage() => GetType().Assembly.GetManifestResourceStream("Emby.SubFinder.thumb.png");

        internal const string PageName = "SubFinderSettings";

        public IEnumerable<PluginPageInfo> GetPages() => new[]
        {
            new PluginPageInfo
            {
                Name = PageName,
                DisplayName = Name,
                EmbeddedResourcePath = "Emby.SubFinder.Configuration.settings.html",
                IsMainConfigPage = true,
                EnableInMainMenu = Options.ShowInSidebar,
                MenuSection = "server",
                MenuIcon = "subtitles"
            },
            new PluginPageInfo
            {
                Name = PageName + "Js",
                EmbeddedResourcePath = "Emby.SubFinder.Configuration.settings.js"
            }
        };

        public PluginOptions Options => _store.Get();

        internal PluginOptions OptionsForEditing() => _store.GetCopy();

        public void Save(PluginOptions options)
        {
            _store.Save(options);
            // Other libraries or languages: what "Still needed" counted no longer holds.
            _stillNeeded?.Changed(DateTime.UtcNow);
        }

        public override PluginInfo GetPluginInfo()
        {
            var info = base.GetPluginInfo();
            info.ConfigurationFileName = _store.FilePath;
            return info;
        }

        internal FinderStateStore StateStore => new FinderStateStore(_configFolder, _json);
        internal DownloadRecord Record => new DownloadRecord(_configFolder, _json);
        internal EventLog FailureLog => new EventLog(_logDirectory, EventLog.FailuresName);
        internal EventLog SuccessLog => new EventLog(_logDirectory, EventLog.SuccessesName);

        /// <summary>The secret in the log links on the settings page.</summary>
        internal LogLinkKey LogLinkKey { get; } = new LogLinkKey();

        // The task manager is looked up when needed rather than at startup, when not every service is ready yet.
        private IScheduledTaskWorker Worker() =>
            _applicationHost.Resolve<ITaskManager>().ScheduledTasks.FirstOrDefault(w => w.ScheduledTask is FindSubtitlesTask);

        internal bool IsRunning
        {
            get
            {
                var worker = Worker();
                return worker != null && worker.State != TaskState.Idle;
            }
        }

        // ---- Updates from GitHub releases

        internal UpdateStateStore UpdateStore => new UpdateStateStore(_configFolder, _json);

        /// <summary>
        /// The DLL Emby loaded SubFinder from, which an update replaces: the file of that name in the plugins folder (where
        /// Emby looks at startup), else the file it was loaded from.
        /// </summary>
        internal string PluginFile()
        {
            var pluginsPath = _applicationHost.Resolve<IApplicationPaths>().PluginsPath;
            var location = typeof(Plugin).Assembly.Location;
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(location)) candidates.Add(Path.Combine(pluginsPath, Path.GetFileName(location)));
            candidates.Add(Path.Combine(pluginsPath, Updater.AssetName));
            if (!string.IsNullOrEmpty(location)) candidates.Add(location);
            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }

        internal Updater CreateUpdater() => new Updater(
            new GitHubReleaseSource(_json),
            UpdateStore,
            PluginVersion.Parse(VersionText),
            PluginFile(),
            Path.Combine(_configFolder, "subfinder-update"))
        { Beta = Options.UpdateToBeta };

        // Set by "Install now": the next update run installs even when installing automatically is off.
        private int _updateInstallClick;

        internal bool TakeUpdateInstallClick() => Interlocked.Exchange(ref _updateInstallClick, 0) == 1;

        private IScheduledTaskWorker UpdateTaskWorker() =>
            _applicationHost.Resolve<ITaskManager>().ScheduledTasks.FirstOrDefault(w => w.ScheduledTask is UpdateTask);

        /// <summary>"Check for updates now" (install = false) or "Install now".</summary>
        internal StatusDto StartUpdate(bool install)
        {
            var worker = UpdateTaskWorker();
            if (worker != null && worker.State != TaskState.Idle) return UpdateStatus().Status;
            if (install) Interlocked.Exchange(ref _updateInstallClick, 1);
            _applicationHost.Resolve<ITaskManager>().QueueIfNotRunning<UpdateTask>();
            return Status(Updater.Caption, install ? "Installing the newest release…" : "Checking GitHub for a newer release…", "InProgress");
        }

        /// <summary>The update status line, the version an Install now button would install (or null), and the release's page.</summary>
        internal (StatusDto Status, string Available, string ReleaseUrl) UpdateStatus()
        {
            try
            {
                var state = UpdateStore.Load();
                var worker = UpdateTaskWorker();
                if (worker != null && worker.State != TaskState.Idle)
                    return (Status(Updater.Caption, UpdateTask.Live ?? "Checking for updates…", "InProgress"), null, state.ReleaseUrl);
                var (text, status, available) = Updater.Describe(state, PluginVersion.Parse(VersionText), Options.AutoUpdate);
                return (Status(Updater.Caption, text, status), available, state.ReleaseUrl);
            }
            catch (Exception ex)
            {
                return (Status(Updater.Caption, "Update status unavailable: " + ex.Message, "Unknown"), null, null);
            }
        }

        // ---- Run tab

        internal StatusDto RunNow()
        {
            if (IsRunning) return CurrentStatus();
            var aside = SteppedAside();
            if (aside != null) return Status("Status", "Not started: " + aside, "Warning");
            Interlocked.Exchange(ref _retryPaths, null);
            _applicationHost.Resolve<ITaskManager>().QueueIfNotRunning<FindSubtitlesTask>();
            return Status("Status", $"Started at {DateTime.Now:HH:mm}.", "InProgress");
        }

        internal StatusDto Stop()
        {
            var worker = Worker();
            if (worker == null || worker.State == TaskState.Idle) return CurrentStatus();
            _applicationHost.Resolve<ITaskManager>().Cancel(worker);
            return Status("Status", "Stopping…", "Warning");
        }

        internal StatusDto CurrentStatus()
        {
            try
            {
                var aside = SteppedAside();
                if (aside != null) return Status("Status", aside, "Warning");
                var worker = Worker();
                if (worker?.State == TaskState.Running)
                    return Status("Status", worker.CurrentProgress.HasValue ? $"Running – {Math.Round(worker.CurrentProgress.Value)}% of the list looked at" : "Running", "InProgress");
                if (worker?.State == TaskState.Cancelling) return Status("Status", "Stopping…", "Warning");

                var last = StateStore.Load().LastRun;
                var result = worker?.LastExecutionResult;
                // Emby records stopped and crashed runs; our own summary is only written when a run ends by itself.
                if (result != null && result.Status != TaskCompletionStatus.Completed
                    && (last == null || result.EndTimeUtc.UtcDateTime > last.FinishedUtc.AddSeconds(5)))
                    return Status("Status", $"Last run {(result.Status == TaskCompletionStatus.Cancelled ? "was stopped" : "failed")} at {When(result.EndTimeUtc.UtcDateTime)}" +
                                            (string.IsNullOrEmpty(result.ErrorMessage) ? "" : ": " + result.ErrorMessage), "Warning");
                if (last == null) return Status("Status", "Not run yet.", "None");
                if (last.Problem != null) return Status("Status", $"Didn't run at {When(last.FinishedUtc)}: {last.Problem}", "Failed");
                return Status("Status", $"Last run {When(last.FinishedUtc)}: {SubtitleFinder.Describe(last)} Log: {last.LogFile}",
                    last.FailedChecks > 0 || last.NotSaved > 0 ? "Warning" : "Succeeded");
            }
            catch (Exception ex)
            {
                return Status("Status", "Status unavailable: " + ex.Message, "Unknown");
            }
        }

        /// <summary>Each account's downloads used and left today, and when the next run starts by itself.</summary>
        internal StatusDto QuotaStatus()
        {
            try
            {
                var options = Options;
                var state = StateStore.Load();
                var record = Record;
                var now = DateTime.UtcNow;
                var dayStart = RunSchedule.LastMidnightUtc(now);
                var lines = new List<string>();
                var warn = false;

                if (options.UseOwnAccount)
                {
                    var used = record.CountSince(Accounts.Own, dayStart);
                    var q = state.OwnQuota;
                    if (!options.OwnAccountReady) { lines.Add("Own account: not set up yet (Account tab)."); warn = true; }
                    else if (q == null) lines.Add($"Own account: {used} used today by SubFinder; not asked yet what's left (Test sign-in on the Account tab asks).");
                    else if (q.Problem != null) { lines.Add($"Own account: couldn't be used at {When(q.CheckedUtc)}: {q.Problem}"); warn = true; }
                    else
                        lines.Add($"Own account: {used} used today by SubFinder; " +
                                  (q.Remaining.HasValue ? $"{q.Remaining}{(q.Allowed.HasValue ? " of " + q.Allowed : "")} left" : "it didn't say how many are left") +
                                  $" when asked at {When(q.CheckedUtc)}" + (q.ResetUtc.HasValue ? $"; resets {When(q.ResetUtc.Value)} ({q.ResetUtc.Value:HH:mm} UTC)." : "."));
                }
                else lines.Add("Own account: off.");

                if (options.UseEmbyAccount)
                {
                    var usedHere = record.CountSince(Accounts.Emby, dayStart);
                    var usedElsewhere = new SharedHashStore(_configFolder, _json).DownloadsSince(dayStart);
                    var left = Budget.ForEmby(options.EmbyDailyLimit, options.EmbyLeaveUnused, usedHere, usedElsewhere);
                    var refused = state.EmbyRefusedUtc.HasValue && state.EmbyRefusedUtc.Value >= dayStart;
                    lines.Add($"Emby's account: {usedHere} used today by SubFinder, {usedElsewhere} by SubRemover/AudioRemover; " +
                              (refused ? $"the provider refused a download at {When(state.EmbyRefusedUtc.Value)}, so none are left until the reset"
                                  : left >= Budget.NoLimit ? "no limit set" : $"{left} left of {options.EmbyDailyLimit}" + (options.EmbyLeaveUnused > 0 ? $" (keeping {options.EmbyLeaveUnused} unused)" : "")) +
                              $"; resets {When(RunSchedule.NextMidnightUtc(now))} (00:00 UTC).");
                }
                else lines.Add("Emby's account: off.");

                if (options.AutoStart)
                {
                    var next = RunSchedule.NextStartUtc(now, options.MinutesBeforeReset, options.FollowOwnReset, state.OwnQuota?.ResetUtc, state.StartedForResetUtc);
                    lines.Add(next <= now ? "Next run: starting within a few minutes." : $"Next run starts by itself {When(next)} ({next:HH:mm} UTC).");
                }
                else lines.Add("Next run: only when you click Run now (Start by itself is off).");

                return Status("Today's downloads", string.Join("\n", lines), warn ? "Warning" : "None");
            }
            catch (Exception ex)
            {
                return Status("Today's downloads", "Unavailable: " + ex.Message, "Unknown");
            }
        }

        // ---- Account tab

        /// <summary>Signs in to the own account and asks what's left. Uses no download.</summary>
        internal async Task<StatusDto> TestSignIn(CancellationToken ct)
        {
            const string caption = "Sign-in";
            var options = Options;
            if (!OpenSubtitlesSource.IsSetUp(options.OwnApiKey, options.OwnUserName, options.OwnPassword))
                return Status(caption, "Fill in the API key, username and password first, then click Test sign-in again.", "Warning");
            try
            {
                var source = new OpenSubtitlesSource(options.OwnApiKey, options.OwnUserName, options.OwnPassword, UserAgent,
                    _applicationHost.Resolve<ILogManager>().GetLogger(Name));
                var quota = await source.GetQuota(ct).ConfigureAwait(false);
                var signedIn = "Signed in. " + OpenSubtitlesSource.DescribeQuota(quota);
                try
                {
                    StateStore.Change(s => s.OwnQuota = new QuotaSnapshot { Remaining = quota.Remaining, Allowed = quota.Allowed, ResetUtc = quota.ResetUtc, CheckedUtc = DateTime.UtcNow });
                }
                catch (Exception ex)
                {
                    // The sign-in worked; only the note of it for the Run tab couldn't be kept.
                    return Status(caption, signedIn + " This couldn't be noted for the Run tab: " + ex.Message, "Warning");
                }
                return Status(caption, signedIn, "Succeeded");
            }
            catch (OperationCanceledException)
            {
                return Status(caption, "Sign-in failed: OpenSubtitles gave no answer in time. Try again in a minute.", "Failed");
            }
            catch (Exception ex)
            {
                return Status(caption, "Sign-in failed: " + ex.Message, "Failed");
            }
        }

        /// <summary>Forgets the saved API key, username and password.</summary>
        internal StatusDto ForgetSignIn()
        {
            var options = OptionsForEditing();
            options.OwnApiKey = string.Empty;
            options.OwnUserName = string.Empty;
            options.OwnPassword = string.Empty;
            Save(options);
            try
            {
                StateStore.Change(s => s.OwnQuota = null);
            }
            catch (Exception)
            {
                // The sign-in is forgotten all the same; the Run tab's line about the account goes with the next run.
            }
            return Status("Sign-in", "The saved API key, username and password are forgotten.", "Succeeded");
        }

        // ---- the counts above the tabs

        // "Still needed" goes through every video of the chosen libraries, so it is made in the background and kept a while.
        private readonly BackgroundCount _stillNeeded;
        private static readonly TimeSpan StillNeededMaxAge = TimeSpan.FromMinutes(30);

        /// <summary>Videos still needing a subtitle, subtitles found, and videos on the Errors tab.</summary>
        internal CountsDto Counts()
        {
            var dto = new CountsDto();
            var running = IsRunning;
            try
            {
                var state = StateStore.Load();
                dto.Errors = state.Failures.Count;
                // A run that ended since the last count changed what's needed.
                if (state.LastRun != null) _stillNeeded.Changed(state.LastRun.FinishedUtc);
            }
            catch (Exception ex) { dto.Problem = "The Errors list couldn't be read: " + ex.Message; }
            try { dto.Found = Successes().Count; }
            catch (Exception ex) { dto.Problem = (dto.Problem == null ? "" : dto.Problem + " ") + "The list of subtitles found couldn't be read: " + ex.Message; }

            // Not counted while a run is going: the number changes with every subtitle it saves. Counted again after.
            var still = _stillNeeded.Get(DateTime.UtcNow, StillNeededMaxAge, mayStart: !running);
            dto.StillNeeded = still.Value;
            dto.Counting = still.Counting;
            dto.StillNeededNote = still.Counting ? (still.Value.HasValue ? "counting again…" : "counting…")
                : still.Problem != null ? "couldn't count: " + still.Problem
                : !still.CountedUtc.HasValue ? (running ? "counted after this run" : "")
                : still.Value == null ? "choose libraries and languages first"
                : "counted " + When(still.CountedUtc.Value) + (running ? ", before this run" : "");
            return dto;
        }

        // ---- Successes tab

        public const int ListLimit = 300;

        /// <summary>Every subtitle kept, newest first.</summary>
        internal List<DownloadEntry> Successes() =>
            Record.All().Where(e => DownloadResults.IsSuccess(e.Result)).OrderByDescending(e => e.Utc).ToList();

        /// <summary>
        /// "Remove and try another": deletes the ticked subtitle files and marks them bad in the download record, so the
        /// next run picks a different one for those videos.
        /// </summary>
        internal StatusDto RemoveSuccesses(IEnumerable<string> ids)
        {
            const string caption = "Successes";
            if (IsRunning) return Status(caption, "Nothing removed: a run is going. Try again when it has finished.", "Warning");

            // Both files are read before anything is deleted: with one of them unreadable, nothing is.
            var store = StateStore;
            FinderStateFile state;
            RemovalResult result;
            try
            {
                state = store.Load();
                result = SuccessRemoval.Remove(Record, state, ids, SuccessLog);
            }
            catch (Exception ex)
            {
                return Status(caption, "Nothing removed: " + ex.Message, "Failed");
            }
            if (result.Removed > 0) _stillNeeded.Changed(DateTime.UtcNow);
            if (result.Chosen == 0) return Status(caption, "Nothing removed: none of the ticked subtitles are on the list any more. Click Refresh.", "Warning");

            var text = result.Describe();
            try
            {
                store.Save(state);
            }
            catch (Exception ex)
            {
                return Status(caption, text + " The Errors tab couldn't be brought up to date: " + ex.Message, "Warning");
            }
            return Status(caption, text, result.Failed > 0 ? "Warning" : "Succeeded");
        }

        // ---- Errors tab

        // Set by "Retry now": the next run does only these videos.
        private HashSet<string> _retryPaths;

        internal ISet<string> TakeRetryPaths() => Interlocked.Exchange(ref _retryPaths, null);

        internal List<KeyValuePair<string, FailedVideo>> FailedVideoList() =>
            StateStore.Load().Failures.OrderByDescending(kv => kv.Value.LastUtc).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();

        internal StatusDto RetryFailed(IEnumerable<string> paths, bool runNow)
        {
            const string caption = "Errors";
            // A running task holds the state in memory and would write the failures back when it saves.
            if (IsRunning) return Status(caption, "Nothing changed: a run is going. Try again when it has finished.", "Warning");
            var store = StateStore;
            List<string> chosen;
            try
            {
                var state = store.Load();
                chosen = (paths ?? Enumerable.Empty<string>())
                    .Select(p => state.Failures.Keys.FirstOrDefault(k => string.Equals(k, p?.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (chosen.Count == 0) return Status(caption, "Nothing changed: none of the ticked videos are on the list any more. Click Refresh.", "Warning");
                foreach (var p in chosen) Failures.Forget(state, p);
                store.Save(state);
            }
            catch (Exception ex)
            {
                return Status(caption, "Nothing changed: " + ex.Message, "Failed");
            }

            var log = FailureLog;
            foreach (var p in chosen) log.Write((runNow ? "RETRY    " : "FORGOTTEN ") + p + (runNow ? ": retry started from the Errors tab" : ": the next run tries it again"));
            var what = chosen.Count == 1 ? "1 video" : chosen.Count + " videos";
            if (!runNow) return Status(caption, $"The next run tries {what} again.", "Succeeded");

            Interlocked.Exchange(ref _retryPaths, new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase));
            _applicationHost.Resolve<ITaskManager>().QueueIfNotRunning<FindSubtitlesTask>();
            return Status(caption, $"Retrying {what}, started at {DateTime.Now:HH:mm}, within today's downloads. Click Refresh when it's done; its log is on the Logs tab.", "InProgress");
        }

        // ---- lists for the page

        /// <summary>The libraries that can be picked: everything but music, books and photos.</summary>
        internal List<OptionDto> LibraryChoices() =>
            _libraryManager.GetVirtualFolders()
                .Where(f => f.CollectionType != "music" && f.CollectionType != "books" && f.CollectionType != "photos")
                .Select(f => new OptionDto { Value = f.ItemId, Name = f.Name })
                .ToList();

        // Codes saved earlier that aren't in the standard list stay selectable, so saving never drops them.
        internal static List<OptionDto> LanguageChoicesFor(string selected)
        {
            var standard = Languages.All.Select(l => new OptionDto { Value = l.Code, Name = $"{l.Name} ({l.Code})" });
            var extra = (selected ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim())
                .Where(code => code.Length > 0 && Languages.All.All(l => l.Code != code))
                .Select(code => new OptionDto { Value = code, Name = code });
            return standard.Concat(extra).ToList();
        }

        internal static StatusDto Status(string caption, string text, string state) => new StatusDto { Caption = caption, Text = text, State = state };

        internal static string When(DateTime utc) => utc.ToLocalTime().ToString("d MMM HH:mm");
    }
}
