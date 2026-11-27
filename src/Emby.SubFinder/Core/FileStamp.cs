using System;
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
    }
}
