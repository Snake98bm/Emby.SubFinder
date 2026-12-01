using System;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.SubFinder.Core
{
    /// <summary>What <see cref="BackgroundCount"/> knows right now.</summary>
    public class CountSnapshot
    {
        /// <summary>The last count, or null when there is none yet (or nothing can be counted).</summary>
        public int? Value { get; set; }
        public DateTime? CountedUtc { get; set; }
        public bool Counting { get; set; }

        /// <summary>Why the last count failed, or null.</summary>
        public string Problem { get; set; }
    }

    /// <summary>
    /// A count that takes a while (every video of the chosen libraries), made in the background and kept until it is
    /// too old or something changed, so the settings page opens at once and shows the last number while a new one is made.
    /// </summary>
    public sealed class BackgroundCount
    {
        private readonly Func<CancellationToken, int?> _count;
        private readonly object _lock = new object();
        private Task _task;
        private int? _value;
        private DateTime? _countedUtc;
        private DateTime? _startedUtc;
        private string _problem;
        private DateTime _changedUtc = DateTime.MinValue;

        /// <param name="count">Makes the count; null when there is nothing to count (no libraries or languages chosen).</param>
        public BackgroundCount(Func<CancellationToken, int?> count)
        {
            _count = count ?? throw new ArgumentNullException(nameof(count));
        }

        /// <summary>Something changed at <paramref name="utc"/> (settings saved, a run ended): the next look counts again.</summary>
        public void Changed(DateTime utc)
        {
            lock (_lock) { if (utc > _changedUtc) _changedUtc = utc; }
        }

        /// <summary>
        /// The last count, starting a new one in the background when it is older than <paramref name="maxAge"/>, older
        /// than the last change, or missing, and <paramref name="mayStart"/> allows it.
        /// </summary>
        public CountSnapshot Get(DateTime nowUtc, TimeSpan maxAge, bool mayStart)
        {
            lock (_lock)
            {
                var counting = _task != null && !_task.IsCompleted;
                // A count made from before the last change (or started before it) is out of date.
                var basis = _startedUtc;
                var stale = basis == null || basis.Value < _changedUtc || nowUtc - basis.Value > maxAge;
                if (stale && !counting && mayStart)
                {
                    _startedUtc = nowUtc;
                    _task = Task.Run(() => CountNow());
                    counting = true;
                }
                return new CountSnapshot { Value = _value, CountedUtc = _countedUtc, Counting = counting, Problem = _problem };
            }
        }

        /// <summary>Waits for a count that is going (tests).</summary>
        internal void Wait()
        {
            Task task;
            lock (_lock) task = _task;
            task?.Wait();
        }

        private void CountNow()
        {
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                {
                    var value = _count(timeout.Token);
                    lock (_lock)
                    {
                        _value = value;
                        _countedUtc = DateTime.UtcNow;
                        _problem = null;
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _problem = ex is OperationCanceledException ? "counting took too long" : ex.Message;
                    // Tried again on the next look after the usual wait, not on every poll.
                }
            }
        }
    }
}
