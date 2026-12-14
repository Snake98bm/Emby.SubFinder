using System;
using System.Threading;
using Emby.SubFinder.Core;
using Emby.SubFinder.ScheduledTasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.SubFinder
{
    /// <summary>
    /// "Start by itself every day": looks at the clock once a minute and starts the run when it's the set number of
    /// minutes before the daily limit resets. Kept here rather than as an Emby task trigger because the reset is at
    /// midnight UTC and a trigger's time is local, so it would be an hour off for half the year.
    /// </summary>
    public class AutoStart : IServerEntryPoint, IDisposable
    {
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

        private readonly ITaskManager _taskManager;
        private readonly ILogger _log;
        private readonly FinderStateStore _store;
        private Timer _timer;
        private DateTime _saidUnreadableUtc;

        public AutoStart(ITaskManager taskManager, ILogManager logManager, IApplicationPaths appPaths, IJsonSerializer json)
        {
            _taskManager = taskManager;
            _log = logManager.GetLogger("SubFinder");
            _store = new FinderStateStore(appPaths.PluginConfigurationsPath, json);
        }

        public void Run()
        {
            // Emby is busy for its first minutes; the first look comes after that.
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(3), Every);
        }

        private void Tick()
        {
            try
            {
                var options = Plugin.Instance?.Options;
                if (options == null || !options.AutoStart) return;
                // Moved into SubTools, which starts the daily run itself.
                if (Plugin.Instance.SteppedAside() != null) return;
                var now = DateTime.UtcNow;
                var state = _store.Load();
                var reset = RunSchedule.ResetFor(now, options.FollowOwnReset, state.OwnQuota?.ResetUtc);
                if (!RunSchedule.IsDue(now, reset, options.MinutesBeforeReset, state.StartedForResetUtc)) return;

                // Noted first, so a run that fails at once isn't started again every minute until the reset.
                _store.Change(s => s.StartedForResetUtc = reset);
                _log.Info("SubFinder: starting the daily run, {0:0} minutes before the download limit resets at {1:HH:mm} UTC",
                    (reset - now).TotalMinutes, reset);
                _taskManager.QueueIfNotRunning<FindSubtitlesTask>();
            }
            catch (StoreUnreadableException ex)
            {
                // The run isn't started on a state that can't be read. Said once an hour, not once a minute.
                var now = DateTime.UtcNow;
                if (now - _saidUnreadableUtc < TimeSpan.FromHours(1)) return;
                _saidUnreadableUtc = now;
                _log.Error("SubFinder: the daily run isn't started: " + ex.Message);
            }
            catch (Exception ex)
            {
                _log.ErrorException("SubFinder: the daily start failed", ex);
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
