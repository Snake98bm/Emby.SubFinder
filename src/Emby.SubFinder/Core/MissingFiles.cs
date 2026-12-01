using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// Says which of a list's files are no longer there, for as long as a few seconds allow. A share that is slow to
    /// answer, or doesn't answer at all, must not keep the whole list from showing: once the time is used up, the files
    /// left over simply aren't looked for.
    /// </summary>
    public sealed class MissingFiles
    {
        private readonly TimeSpan _budget;
        private readonly Func<string, bool> _exists;
        private readonly Stopwatch _spent = Stopwatch.StartNew();

        /// <param name="budget">The time all the looks together may take.</param>
        /// <param name="exists">Whether a file is there; null for the real thing.</param>
        public MissingFiles(TimeSpan budget, Func<string, bool> exists = null)
        {
            _budget = budget;
            _exists = exists ?? File.Exists;
        }

        /// <summary>The time ran out before every file was looked for.</summary>
        public bool GaveUp { get; private set; }

        /// <returns>True only when the file was looked for and isn't there.</returns>
        public bool IsMissing(string path)
        {
            if (string.IsNullOrEmpty(path) || GaveUp) return false;
            var left = _budget - _spent.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                GaveUp = true;
                return false;
            }
            try
            {
                // On another thread: one look at a share that doesn't answer can take a minute by itself.
                var look = Task.Run(() => _exists(path));
                if (look.Wait(left)) return !look.Result;
                GaveUp = true;
                return false;
            }
            catch (Exception)
            {
                // A file that can't be looked for isn't called missing.
                return false;
            }
        }
    }
}
