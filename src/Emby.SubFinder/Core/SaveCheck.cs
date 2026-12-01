using System;
using System.IO;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// Whether a subtitle can be written where it would be saved. Asked before a download is spent on it: a folder that
    /// is read-only or full would otherwise cost one of the day's downloads for every video in it, in every run.
    /// </summary>
    public static class SaveCheck
    {
        /// <summary>What the files a subtitle is first written as are called, for looking for leftovers.</summary>
        public const string TempPattern = ".subfinder-*.tmp";

        // About the size of a subtitle file, so a folder with no room left is found out here and not after the download.
        private static readonly byte[] Trial = new byte[64 * 1024];

        /// <summary>
        /// The name a subtitle is written under before it takes its own, so a half-written file is never read as a
        /// subtitle. In the same folder; short whatever the subtitle is called, so a long video name can't make it too
        /// long to write; and the same every time, so a leftover is written over by the next try.
        /// </summary>
        public static string TempFor(string subtitlePath)
        {
            var name = (Path.GetFileName(subtitlePath) ?? string.Empty).ToLowerInvariant();
            uint hash = 2166136261;
            unchecked
            {
                foreach (var c in name)
                {
                    hash ^= c;
                    hash *= 16777619;
                }
            }
            return Path.Combine(Path.GetDirectoryName(subtitlePath) ?? string.Empty, ".subfinder-" + hash.ToString("x8") + ".tmp");
        }

        /// <param name="subtitlePath">The name the subtitle would be saved under.</param>
        /// <returns>null when a file can be written there; otherwise why not.</returns>
        public static string WhyNot(string subtitlePath)
        {
            var temp = TempFor(subtitlePath);
            try
            {
                File.WriteAllBytes(temp, Trial);
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                return ex.Message;
            }
            // It could be written. If it can't be deleted this moment (something else is looking at it), the subtitle's
            // own save writes over it.
            TryDelete(temp);
            return null;
        }

        /// <summary>Writes a subtitle under its name: first next to it under another name, then into place.</summary>
        public static void Write(string subtitlePath, byte[] bytes)
        {
            var temp = TempFor(subtitlePath);
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(subtitlePath)) File.Delete(subtitlePath);
                File.Move(temp, subtitlePath);
            }
            catch (Exception)
            {
                TryDelete(temp);
                throw;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // Nothing more can be done about a file that can be neither written nor deleted.
            }
        }
    }
}
