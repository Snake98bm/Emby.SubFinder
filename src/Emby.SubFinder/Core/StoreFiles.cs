using System;
using System.IO;
using System.Threading;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// One of SubFinder's own files is there but can't be read. It is kept as it is: an empty start would be saved over
    /// everything the file holds.
    /// </summary>
    public sealed class StoreUnreadableException : IOException
    {
        public StoreUnreadableException(string what, string path, Exception inner)
            : base($"SubFinder's {what} couldn't be read ({inner?.Message}). The file is kept as it is: {path}. " +
                   "If it stays unreadable, move it somewhere else and SubFinder starts a new one.", inner)
        {
            FilePath = path;
        }

        public string FilePath { get; }
    }

    /// <summary>
    /// Reads SubFinder's own files (the state and the download record). No file, or an empty one, is a new start. A file
    /// that is there and can't be read is an error, never a new start.
    /// </summary>
    internal static class StoreFiles
    {
        internal const int Attempts = 3;
        internal static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

        /// <returns>What the file holds, or null when there is nothing to read yet.</returns>
        /// <exception cref="StoreUnreadableException">The file is there and couldn't be read, three times over.</exception>
        internal static T Read<T>(string path, string what, Func<string, T> read) where T : class
        {
            Exception last = null;
            for (var attempt = 1; attempt <= Attempts; attempt++)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length == 0) return null;
                    return read(path);
                }
                catch (Exception ex)
                {
                    // Another program can have it open for a moment (a backup, a virus scanner): looked at again shortly.
                    last = ex;
                    if (attempt < Attempts) Thread.Sleep(RetryPause);
                }
            }
            throw new StoreUnreadableException(what, path, last);
        }
    }
}
