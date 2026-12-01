using System;
using System.Collections.Generic;
using System.IO;

namespace Emby.SubFinder.Core
{
    /// <summary>A file's size and date: enough to tell that it was replaced, without reading it.</summary>
    public class FileStamp
    {
        public long Size { get; set; }
        public long LastWriteTicksUtc { get; set; }

        public static FileStamp Of(string path)
        {
            var info = new FileInfo(path);
            return new FileStamp { Size = info.Length, LastWriteTicksUtc = info.LastWriteTimeUtc.Ticks };
        }

        /// <summary>The file's size and date, or null when it can't be read: it then just isn't matched.</summary>
        public static FileStamp OrNull(string path)
        {
            try
            {
                return File.Exists(path) ? Of(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool Matches(FileStamp other) =>
            other != null && other.Size == Size && other.LastWriteTicksUtc == LastWriteTicksUtc;

        /// <summary>
        /// The same file somewhere else: the same size to the byte, and the same date give or take two seconds (a move to
        /// another disk or share can round the date).
        /// </summary>
        public bool SameFileAs(FileStamp other) =>
            other != null && other.Size == Size && Math.Abs(other.LastWriteTicksUtc - LastWriteTicksUtc) <= TimeSpan.FromSeconds(2).Ticks;
    }

    /// <summary>
    /// Where a video went when it was moved or renamed on the share. The same file name isn't enough to say so (another
    /// video can have it, or a new copy can take its place): it must be the same file by size and date.
    /// </summary>
    internal static class MovedVideo
    {
        /// <param name="was">The video's size and date when it was last looked at; null finds nothing.</param>
        /// <param name="sameName">The videos Emby lists now under the same file name.</param>
        /// <returns>Its path now, or null when none or more than one fits.</returns>
        internal static string Find(FileStamp was, IEnumerable<string> sameName, Func<string, FileStamp> stampOf)
        {
            if (was == null) return null;
            string found = null;
            foreach (var path in sameName)
            {
                if (!was.SameFileAs(stampOf(path))) continue;
                if (found != null) return null;     // two copies of the same file: nothing is guessed
                found = path;
            }
            return found;
        }
    }
}
