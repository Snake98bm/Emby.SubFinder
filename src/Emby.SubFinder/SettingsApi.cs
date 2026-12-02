using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emby.SubFinder.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace Emby.SubFinder
{
    // ------------------------------------------------------------------------------------
    // Administrator-only endpoints for the settings page (Configuration/settings.html).
    // ------------------------------------------------------------------------------------

    [Route("/SubFinder/Page", "GET", Summary = "Everything the settings page shows", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetSettingsPage : IReturn<PageDto>
    {
    }

    [Route("/SubFinder/Settings", "POST", Summary = "Saves the settings page", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class SaveSettings : IReturn<SaveResultDto>
    {
        /// <summary>The settings as a JSON object of name → value text.</summary>
        public string Json { get; set; }
    }

    [Route("/SubFinder/Run", "POST", Summary = "Starts a run", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class StartRun : IReturn<RunStatusDto>
    {
    }

    [Route("/SubFinder/Stop", "POST", Summary = "Stops the run", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class StopRun : IReturn<RunStatusDto>
    {
    }

    [Route("/SubFinder/Status", "GET", Summary = "The run status and today's downloads", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetRunStatus : IReturn<RunStatusDto>
    {
    }

    [Route("/SubFinder/Account/Test", "POST", Summary = "Signs in to the own OpenSubtitles account and asks what's left", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class TestSignIn : IReturn<StatusDto>
    {
    }

    [Route("/SubFinder/Account/Forget", "POST", Summary = "Forgets the saved API key, username and password", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class ForgetSignIn : IReturn<SaveResultDto>
    {
    }

    [Route("/SubFinder/Successes", "GET", Summary = "Subtitles kept, for the Successes tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetSuccesses : IReturn<SuccessListDto>
    {
    }

    [Route("/SubFinder/Successes/Remove", "POST", Summary = "Deletes the ticked subtitles and blocks them", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class RemoveSuccesses : IReturn<StatusDto>
    {
        /// <summary>The ticked rows' ids, one per line, as GetSuccesses listed them.</summary>
        public string Ids { get; set; }
    }

    [Route("/SubFinder/Failures", "GET", Summary = "Videos with no usable subtitle, for the Errors tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetFailures : IReturn<FailureListDto>
    {
        /// <summary>"checks" (default), "save", "nothing" or "all".</summary>
        public string Show { get; set; }
    }

    [Route("/SubFinder/Failures/Retry", "POST", Summary = "Forgets the failures of the ticked videos and, if asked, retries them now", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class RetryFailures : IReturn<StatusDto>
    {
        /// <summary>The ticked videos' paths, one per line, as GetFailures listed them.</summary>
        public string Paths { get; set; }
        public bool Now { get; set; }
    }

    [Route("/SubFinder/Counts", "GET", Summary = "Videos still needing a subtitle, subtitles found, and errors, for the top of the page", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetCounts : IReturn<CountsDto>
    {
    }

    [Route("/SubFinder/LogView", "GET", Summary = "One run log, for the Logs tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetLogView : IReturn<LogViewDto>
    {
        public string Name { get; set; }

        /// <summary>"all" (default) or "problems".</summary>
        public string Show { get; set; }
        public bool HideDetails { get; set; }
    }

    public class PageDto
    {
        public string Title { get; set; }
        public string Description { get; set; }
        public List<TabDto> Tabs { get; set; }
        public Dictionary<string, string> Values { get; set; }

        /// <summary>The secret settings that have a saved value (which is never sent).</summary>
        public List<string> SavedSecrets { get; set; }
        public List<OptionDto> Libraries { get; set; }
        public List<OptionDto> Languages { get; set; }
        public StatusDto Status { get; set; }
        public StatusDto Quota { get; set; }
        public UpdateStatusDto UpdateStatus { get; set; }
        public List<string> Logs { get; set; }
    }

    public class SaveResultDto
    {
        public bool Ok { get; set; }
        public string Message { get; set; }
        public Dictionary<string, string> Values { get; set; }
        public List<string> SavedSecrets { get; set; }
    }

    public class StatusDto
    {
        public string Caption { get; set; }
        public string Text { get; set; }

        /// <summary>None, InProgress, Succeeded, Failed, Warning, Unknown.</summary>
        public string State { get; set; }
    }

    [Route("/SubFinder/Update", "POST", Summary = "Checks GitHub for a newer SubFinder release, or installs it", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class StartUpdate : IReturn<UpdateStatusDto>
    {
        /// <summary>Install the newest release even when installing automatically is off; otherwise only check.</summary>
        public bool Install { get; set; }
    }

    [Route("/SubFinder/Update/Status", "GET", Summary = "The update status line", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class GetUpdateStatus : IReturn<UpdateStatusDto>
    {
    }

    public class UpdateStatusDto
    {
        public StatusDto Status { get; set; }

        /// <summary>The newer version Install now would install; null when there's none.</summary>
        public string Available { get; set; }

        /// <summary>The newest release's page on GitHub.</summary>
        public string ReleaseUrl { get; set; }

        internal static UpdateStatusDto Current(Plugin plugin)
        {
            var (status, available, url) = plugin.UpdateStatus();
            return new UpdateStatusDto { Status = status, Available = available, ReleaseUrl = url };
        }
    }

    public class CountsDto
    {
        /// <summary>Videos of the chosen libraries with no subtitle in a wanted language; null until counted (or nothing chosen).</summary>
        public int? StillNeeded { get; set; }

        /// <summary>When it was counted, or that it is being counted.</summary>
        public string StillNeededNote { get; set; }
        public bool Counting { get; set; }

        /// <summary>Subtitles downloaded and kept (the Successes tab).</summary>
        public int Found { get; set; }

        /// <summary>Videos on the Errors tab.</summary>
        public int Errors { get; set; }
        public string Problem { get; set; }
    }

    public class RunStatusDto
    {
        public StatusDto Status { get; set; }
        public StatusDto Quota { get; set; }
    }

    public class SuccessListDto
    {
        public int Total { get; set; }
        public List<SuccessRowDto> Items { get; set; }

        /// <summary>Something to say after the count, or null.</summary>
        public string Note { get; set; }
        public string LogText { get; set; }
        public string LogOpenUrl { get; set; }
        public string LogDownloadUrl { get; set; }
    }

    public class SuccessRowDto
    {
        public string Id { get; set; }
        public string File { get; set; }
        public string Folder { get; set; }
        public string Video { get; set; }
        public string When { get; set; }
        public string Language { get; set; }
        public string Match { get; set; }
        public string Account { get; set; }
        public string Release { get; set; }
        public string Timing { get; set; }
        public bool Shifted { get; set; }
        public bool Missing { get; set; }
        public string LogName { get; set; }
        public string LogUrl { get; set; }
    }

    public class FailureListDto
    {
        public int MaxRuns { get; set; }
        public int RetryDays { get; set; }
        public int Checks { get; set; }

        /// <summary>Videos whose subtitle couldn't be saved next to them.</summary>
        public int NotSaved { get; set; }
        public int Nothing { get; set; }
        public int Total { get; set; }
        public List<FailureRowDto> Items { get; set; }
        public string LogText { get; set; }
        public string LogOpenUrl { get; set; }
        public string LogDownloadUrl { get; set; }
    }

    public class FailureRowDto
    {
        public string Path { get; set; }
        public string File { get; set; }
        public string Folder { get; set; }
        public string Kind { get; set; }
        public int Count { get; set; }
        public bool Skipped { get; set; }
        public string LastFailed { get; set; }
        public string TriedAgain { get; set; }
        public string LastReason { get; set; }
        public List<FailureAttemptDto> Attempts { get; set; }
    }

    public class FailureAttemptDto
    {
        public string When { get; set; }
        public string Reason { get; set; }
        public string LogName { get; set; }
        public string LogUrl { get; set; }
    }

    public class LogViewDto
    {
        public string Name { get; set; }
        public string Text { get; set; }
        public string OpenUrl { get; set; }
        public string DownloadUrl { get; set; }
    }

    public class SettingsApi : IService
    {
        private readonly IJsonSerializer _json;
        private readonly string _logDirectory;

        // What the Successes tab may spend finding out which of its files are gone.
        private static readonly TimeSpan MissingFilesTime = TimeSpan.FromSeconds(3);

        public SettingsApi(IJsonSerializer json, IApplicationPaths appPaths)
        {
            _json = json;
            _logDirectory = appPaths.LogDirectoryPath;
        }

        private static Plugin Plugin => Plugin.Instance ?? throw new InvalidOperationException("SubFinder isn't loaded.");

        public object Get(GetSettingsPage request)
        {
            var plugin = Plugin;
            var options = plugin.OptionsForEditing();
            return new PageDto
            {
                Title = "SubFinder v" + Plugin.VersionText + (Plugin.IsBeta ? " (beta)" : ""),
                Description = PluginOptions.PageDescription,
                Tabs = SettingsLayout.Page(),
                Values = SettingsLayout.Values(options),
                SavedSecrets = SettingsLayout.SavedSecrets(options),
                Libraries = plugin.LibraryChoices(),
                Languages = Plugin.LanguageChoicesFor(options.WantedLanguages),
                Status = plugin.CurrentStatus(),
                Quota = plugin.QuotaStatus(),
                UpdateStatus = UpdateStatusDto.Current(plugin),
                Logs = SafeLogList()
            };
        }

        public object Post(SaveSettings request)
        {
            var plugin = Plugin;
            Dictionary<string, string> values;
            try
            {
                values = string.IsNullOrEmpty(request.Json) ? new Dictionary<string, string>() : _json.DeserializeFromString<Dictionary<string, string>>(request.Json);
            }
            catch (Exception ex)
            {
                return new SaveResultDto { Ok = false, Message = "Couldn't read the settings: " + ex.Message };
            }

            var options = plugin.OptionsForEditing();
            var problem = SettingsLayout.Apply(options, values);
            if (problem != null) return new SaveResultDto { Ok = false, Message = "Not saved: " + problem };

            plugin.Save(options);
            var saved = plugin.OptionsForEditing();
            return new SaveResultDto { Ok = true, Message = "Saved.", Values = SettingsLayout.Values(saved), SavedSecrets = SettingsLayout.SavedSecrets(saved) };
        }

        public object Post(StartUpdate request)
        {
            var started = Plugin.StartUpdate(request.Install);
            var dto = UpdateStatusDto.Current(Plugin);
            dto.Status = started;
            return dto;
        }

        public object Get(GetUpdateStatus request) => UpdateStatusDto.Current(Plugin);

        public object Post(StartRun request)
        {
            var status = Plugin.RunNow();
            return new RunStatusDto { Status = status, Quota = Plugin.QuotaStatus() };
        }

        public object Post(StopRun request)
        {
            var status = Plugin.Stop();
            return new RunStatusDto { Status = status, Quota = Plugin.QuotaStatus() };
        }

        public object Get(GetCounts request) => Plugin.Counts();

        public object Get(GetRunStatus request) => new RunStatusDto { Status = Plugin.CurrentStatus(), Quota = Plugin.QuotaStatus() };

        public async Task<object> Post(TestSignIn request)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                return await Plugin.TestSignIn(timeout.Token).ConfigureAwait(false);
        }

        public object Post(ForgetSignIn request)
        {
            var status = Plugin.ForgetSignIn();
            var saved = Plugin.OptionsForEditing();
            return new SaveResultDto { Ok = true, Message = status.Text, Values = SettingsLayout.Values(saved), SavedSecrets = SettingsLayout.SavedSecrets(saved) };
        }

        public object Get(GetSuccesses request)
        {
            var plugin = Plugin;
            var key = plugin.LogLinkKey.Current(DateTime.UtcNow);
            var logs = new HashSet<string>(SafeLogList());
            var all = plugin.Successes();
            // "The file is no longer there" is looked up for as many rows as a few seconds allow, so a share that is slow
            // to answer doesn't keep the list from showing.
            var missing = new MissingFiles(MissingFilesTime);
            return new SuccessListDto
            {
                Total = all.Count,
                Items = all.Take(Plugin.ListLimit).Select(e => new SuccessRowDto
                {
                    Id = e.Id,
                    File = Path.GetFileName(e.SavedPath ?? ""),
                    Folder = Path.GetDirectoryName(e.SavedPath ?? e.VideoPath ?? ""),
                    Video = Path.GetFileName(e.VideoPath ?? ""),
                    When = Plugin.When(e.Utc),
                    Language = Languages.NameOf(e.Language),
                    Match = e.Match,
                    Account = Accounts.Label(e.Account),
                    Release = (e.Provider ?? "") + ": " + (string.IsNullOrWhiteSpace(e.ReleaseName) ? "(no name)" : e.ReleaseName) + (e.Sdh ? " (SDH)" : ""),
                    Timing = Failures.Shorten(e.Reason, 300),
                    Shifted = e.Result == DownloadResults.Shifted,
                    Missing = missing.IsMissing(e.SavedPath),
                    LogName = e.LogFile,
                    LogUrl = e.LogFile != null && logs.Contains(e.LogFile) ? GetSubFinderLog.Link(e.LogFile, key, download: false) : null
                }).ToList(),
                // Set after the rows above were made: only then is it known whether the time ran out.
                Note = missing.GaveUp ? "The media folders were slow to answer, so not every file was looked for." : null,
                LogText = plugin.SuccessLog.ReadNewestFirst(),
                LogOpenUrl = GetSubFinderLog.Link(EventLog.SuccessesName, key, download: false),
                LogDownloadUrl = GetSubFinderLog.Link(EventLog.SuccessesName, key, download: true)
            };
        }

        public object Post(RemoveSuccesses request) =>
            Plugin.RemoveSuccesses((request.Ids ?? "").Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));

        public object Get(GetFailures request)
        {
            var plugin = Plugin;
            var options = plugin.Options;
            var key = plugin.LogLinkKey.Current(DateTime.UtcNow);
            var logs = new HashSet<string>(SafeLogList());
            var all = plugin.FailedVideoList();
            var show = (request.Show ?? "").ToLowerInvariant();
            var kind = show == FailureKinds.Nothing || show == FailureKinds.Save ? show : FailureKinds.Checks;
            var listed = show == "all" ? all : all.Where(kv => kv.Value.Kind == kind).ToList();
            return new FailureListDto
            {
                MaxRuns = options.MaxFailedRuns,
                RetryDays = options.RetryNothingDays,
                Checks = all.Count(kv => kv.Value.Kind == FailureKinds.Checks),
                NotSaved = all.Count(kv => kv.Value.Kind == FailureKinds.Save),
                Nothing = all.Count(kv => kv.Value.Kind == FailureKinds.Nothing),
                Total = listed.Count,
                Items = listed.Take(Plugin.ListLimit).Select(kv => new FailureRowDto
                {
                    Path = kv.Key,
                    File = Path.GetFileName(kv.Key),
                    Folder = Path.GetDirectoryName(kv.Key),
                    Kind = kv.Value.Kind,
                    Count = kv.Value.Count,
                    // Counted in runs: failed checks, and downloads that were spent and couldn't be saved.
                    Skipped = kv.Value.Kind != FailureKinds.Nothing && options.MaxFailedRuns > 0 && kv.Value.Count >= options.MaxFailedRuns,
                    LastFailed = Plugin.When(kv.Value.LastUtc),
                    TriedAgain = TriedAgain(kv.Value, options),
                    LastReason = Failures.Shorten(kv.Value.LastReason()),
                    Attempts = (kv.Value.Attempts ?? new List<FailedAttempt>()).AsEnumerable().Reverse().Select(a => new FailureAttemptDto
                    {
                        When = Plugin.When(a.Utc),
                        Reason = Failures.Shorten(a.Reason, 4000),
                        LogName = a.LogFile,
                        // Older run logs are deleted (30 kept); no link to one that's gone.
                        LogUrl = a.LogFile != null && logs.Contains(a.LogFile) ? GetSubFinderLog.Link(a.LogFile, key, download: false) : null
                    }).ToList()
                }).ToList(),
                LogText = plugin.FailureLog.ReadNewestFirst(),
                LogOpenUrl = GetSubFinderLog.Link(EventLog.FailuresName, key, download: false),
                LogDownloadUrl = GetSubFinderLog.Link(EventLog.FailuresName, key, download: true)
            };
        }

        /// <summary>When a video on the Errors tab gets its next turn, where that isn't a count of runs.</summary>
        internal static string TriedAgain(FailedVideo failed, PluginOptions options)
        {
            if (failed.Kind == FailureKinds.Nothing)
                return options.RetryNothingDays <= 0 ? "not asked again until you retry it"
                    : "asked again after " + failed.LastUtc.AddDays(options.RetryNothingDays).ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture);
            // Held back before anything was downloaded: every run looks again, and that costs nothing.
            if (failed.Kind == FailureKinds.Save && failed.Count == 0)
                return "no download was used; tried again by itself once a file can be saved there";
            return null;
        }

        public object Post(RetryFailures request) =>
            Plugin.RetryFailed((request.Paths ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries), request.Now);

        public object Get(GetLogView request)
        {
            var logs = SafeLogList();
            var name = logs.Contains(request.Name) ? request.Name : logs.FirstOrDefault();
            if (name == null) return new LogViewDto { Text = "No runs yet." };

            var key = Plugin.LogLinkKey.Current(DateTime.UtcNow);
            string text;
            try
            {
                text = RunLog.CutForDisplay(FilterLog(RunLog.ReadAll(_logDirectory, name), request.Show, request.HideDetails));
            }
            catch (Exception ex) { text = "Couldn't read the run log: " + ex.Message; }
            return new LogViewDto
            {
                Name = name,
                Text = text,
                OpenUrl = GetSubFinderLog.Link(name, key, download: false),
                DownloadUrl = GetSubFinderLog.Link(name, key, download: true)
            };
        }

        private static readonly Regex EntryStart = new Regex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} (\w+)", RegexOptions.CultureInvariant);

        /// <summary>The log with only its warnings and errors, and/or without its Debug lines. A line that doesn't start
        /// with a time belongs to the entry before it.</summary>
        internal static string FilterLog(string log, string show, bool hideDetails)
        {
            var problemsOnly = string.Equals(show, "problems", StringComparison.OrdinalIgnoreCase);
            if (!problemsOnly && !hideDetails) return log;
            var kept = new List<string>();
            var keeping = true;
            foreach (var line in (log ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
            {
                var m = EntryStart.Match(line);
                if (m.Success)
                {
                    var level = m.Groups[1].Value;
                    keeping = !(hideDetails && level == "Debug") && (!problemsOnly || level == "Warn" || level == "Error" || level == "Fatal");
                }
                if (keeping) kept.Add(line);
            }
            return kept.Count == 0 ? "Nothing to show with this filter." : string.Join(Environment.NewLine, kept);
        }

        private List<string> SafeLogList()
        {
            try { return RunLog.ListFiles(_logDirectory).ToList(); }
            catch { return new List<string>(); }
        }
    }
}
