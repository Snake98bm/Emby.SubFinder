using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.SubFinder.Core
{
    /// <summary>One subtitle a video already has: a track inside it, or a file next to it.</summary>
    public sealed class SubtitleTrack
    {
        public string Language { get; set; }

        /// <summary>Text (SRT, ASS...) rather than pictures (PGS, DVD).</summary>
        public bool IsText { get; set; }
        public bool IsForced { get; set; }
        public bool IsExternal { get; set; }
    }

    /// <summary>Which languages a video still needs a subtitle file for.</summary>
    public static class SubtitleNeeds
    {
        private static readonly HashSet<string> SubtitleExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".srt", ".ass", ".ssa", ".vtt", ".smi", ".sub"
        };

        private static readonly HashSet<string> ForcedWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "forced", "foreign", "signs", "songs" };

        /// <summary>
        /// The wanted languages the video has no full text subtitle in. A forced track (only the foreign parts) doesn't
        /// count as having one. A text subtitle with no language set counts for every language, unless
        /// <paramref name="untaggedCounts"/> is off: it is nearly always the film's own.
        /// </summary>
        /// <param name="pictureCounts">A picture subtitle (PGS, DVD) in the language counts as having one too.</param>
        public static List<string> Missing(IEnumerable<string> wanted, IEnumerable<SubtitleTrack> has, bool untaggedCounts = true, bool pictureCounts = false)
        {
            var want = (wanted ?? Enumerable.Empty<string>())
                .Select(Languages.Normalize).Where(l => l != "und").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var full = (has ?? Enumerable.Empty<SubtitleTrack>()).Where(t => !t.IsForced && (t.IsText || pictureCounts)).ToList();
            if (untaggedCounts && full.Any(t => t.IsText && Languages.Normalize(t.Language) == "und")) return new List<string>();
            var have = new HashSet<string>(full.Select(t => Languages.Normalize(t.Language)), StringComparer.OrdinalIgnoreCase);
            return want.Where(l => !have.Contains(l)).ToList();
        }

        /// <summary>
        /// The subtitle files next to a video right now ("Movie.eng.srt", "Movie.en.forced.srt"), for a file Emby hasn't
        /// noticed yet. A file with no language in its name is untagged.
        /// </summary>
        public static List<SubtitleTrack> FilesNextTo(string videoPath)
        {
            var found = new List<SubtitleTrack>();
            try
            {
                var dir = Path.GetDirectoryName(videoPath);
                var name = Path.GetFileNameWithoutExtension(videoPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return found;
                // Every file, filtered here: a search pattern is case-sensitive on Linux.
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    if (!SubtitleExtensions.Contains(Path.GetExtension(file))) continue;
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (!stem.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (stem.Length > name.Length && stem[name.Length] != '.') continue;
                    found.Add(FromFileName(stem.Substring(name.Length)));
                }
            }
            catch (Exception)
            {
                // A folder that can't be listed: Emby's own list of the video's subtitles is used alone.
            }
            return found;
        }

        /// <param name="suffix">What follows the video's name: ".eng", ".en.forced", "".</param>
        internal static SubtitleTrack FromFileName(string suffix)
        {
            var tokens = (suffix ?? string.Empty).Split(new[] { '.', ' ', '_', '-', '[', ']', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            var language = tokens.Where(t => !ForcedWords.Contains(t)).Select(LanguageOf).FirstOrDefault(l => l != null);
            return new SubtitleTrack
            {
                Language = language ?? "und",
                IsText = true,
                IsExternal = true,
                IsForced = tokens.Any(ForcedWords.Contains)
            };
        }

        // "en", "eng" and "English" alike; null for anything else.
        private static string LanguageOf(string token)
        {
            if (Languages.IsKnown(token)) return Languages.Normalize(token);
            return Languages.All.FirstOrDefault(l => string.Equals(l.Name, token, StringComparison.OrdinalIgnoreCase))?.Code;
        }

        /// <summary>
        /// The name a downloaded subtitle is saved under, the way Emby names its own: "Movie.eng.srt", or
        /// "Movie.eng.sdh.srt" for an SDH one. A name already taken gets a number: "Movie.eng.2.srt".
        /// </summary>
        public static string FileNameFor(string videoPath, string language, bool hearingImpaired, Func<string, bool> exists)
        {
            var dir = Path.GetDirectoryName(videoPath) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(videoPath) + "." + Languages.Normalize(language);
            var tail = (hearingImpaired ? ".sdh" : "") + ".srt";
            var path = Path.Combine(dir, stem + tail);
            for (var n = 2; exists(path) && n < 100; n++) path = Path.Combine(dir, stem + "." + n + tail);
            return path;
        }
    }
}
