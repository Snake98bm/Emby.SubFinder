using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// What a file or release name says about the copy of the film it is: "Movie.2020.Extended.1080p.BluRay.x264-GROUP".
    /// Subtitles are timed for one copy, so the closer a subtitle's release name is to the video's file name, the more
    /// likely its timing fits.
    /// </summary>
    public sealed class ReleaseName
    {
        /// <summary>"bluray", "web", "hdtv", "dvd", "cam", or null when the name doesn't say.</summary>
        public string Source { get; private set; }

        /// <summary>"2160p", "1080p", "720p", "480p" or null.</summary>
        public string Resolution { get; private set; }

        /// <summary>"h264", "h265", "xvid", "av1" or null.</summary>
        public string Codec { get; private set; }

        /// <summary>The release group ("GROUP"), lower case, or null.</summary>
        public string Group { get; private set; }

        /// <summary>Cuts named in the name: "extended", "directors", "unrated", "theatrical", "remastered", "imax", "uncut".</summary>
        public HashSet<string> Editions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The streaming service a web copy came from ("amzn", "nf"...), or null.</summary>
        public string Service { get; private set; }

        /// <summary>
        /// The name says which copy it is (a source or resolution). A bare title such as "The Martian (2015).mkv" says
        /// nothing about the cut either: it may be the theatrical or the extended one.
        /// </summary>
        public bool NamesTheCopy => Source != null || Resolution != null;

        private static readonly Dictionary<string, string> Sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bluray"] = "bluray", ["blu-ray"] = "bluray", ["bdrip"] = "bluray", ["brrip"] = "bluray", ["bdremux"] = "bluray", ["remux"] = "bluray",
            ["bd"] = "bluray", ["uhd"] = "bluray", ["hddvd"] = "bluray",
            ["webdl"] = "web", ["web-dl"] = "web", ["webrip"] = "web", ["web"] = "web", ["webhd"] = "web", ["hdrip"] = "web",
            ["hdtv"] = "hdtv", ["pdtv"] = "hdtv", ["dsr"] = "hdtv", ["tvrip"] = "hdtv",
            ["dvdrip"] = "dvd", ["dvd"] = "dvd", ["dvdscr"] = "dvd", ["dvdr"] = "dvd", ["ntsc"] = "dvd", ["pal"] = "dvd",
            ["cam"] = "cam", ["hdcam"] = "cam", ["telesync"] = "cam", ["hdts"] = "cam", ["tc"] = "cam", ["telecine"] = "cam"
        };

        private static readonly Dictionary<string, string> Codecs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["x264"] = "h264", ["h264"] = "h264", ["avc"] = "h264", ["x265"] = "h265", ["h265"] = "h265", ["hevc"] = "h265",
            ["xvid"] = "xvid", ["divx"] = "xvid", ["av1"] = "av1"
        };

        private static readonly Dictionary<string, string> EditionWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["extended"] = "extended", ["directors"] = "directors", ["director"] = "directors",
            ["unrated"] = "unrated", ["uncut"] = "uncut", ["theatrical"] = "theatrical", ["remastered"] = "remastered", ["imax"] = "imax",
            ["redux"] = "extended"
        };

        private static readonly HashSet<string> Services = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "amzn", "nf", "dsnp", "hmax", "max", "atvp", "hulu", "pcok", "pmtp", "itunes", "stan", "crav", "ip", "bbc"
        };

        private static readonly HashSet<string> NotGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dl", "ray", "hd", "rip", "sdh", "eng", "en", "english", "forced", "hi", "cc", "subs", "sub", "srt"
        };

        private static readonly Regex ResolutionWord = new Regex(@"^(2160|1080|720|576|480)[pi]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex GroupAtEnd = new Regex(@"-\s*([A-Za-z0-9]{2,20})\s*(?:\[[^\]]*\])?\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex FileExtension = new Regex(@"\.(mkv|mp4|avi|m4v|mov|ts|m2ts|wmv|webm|srt|sub|ass)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static ReleaseName Parse(string name)
        {
            var release = new ReleaseName();
            if (string.IsNullOrWhiteSpace(name)) return release;
            var stem = name.Trim();
            // "Movie.2020.1080p.BluRay.x264-GROUP.mkv", and a subtitle's "….GROUP.eng.srt".
            while (FileExtension.IsMatch(stem)) stem = FileExtension.Replace(stem, "");

            var group = GroupAtEnd.Match(stem);
            if (group.Success && !NotGroups.Contains(group.Groups[1].Value) && !Sources.ContainsKey(group.Groups[1].Value)
                && !Codecs.ContainsKey(group.Groups[1].Value) && !ResolutionWord.IsMatch(group.Groups[1].Value)
                && !group.Groups[1].Value.All(char.IsDigit))
                release.Group = group.Groups[1].Value.ToLowerInvariant();

            // "WEB-DL" and "Blu-ray" are one word each.
            var text = Regex.Replace(stem, @"\b(web|blu)-(dl|ray)\b", "$1$2", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var word in Regex.Split(text, @"[^A-Za-z0-9']+").Where(w => w.Length > 0))
            {
                var w = word.Replace("'s", "").Replace("'", "");
                if (ResolutionWord.IsMatch(w)) release.Resolution = release.Resolution ?? w.ToLowerInvariant().Replace('i', 'p');
                else if (string.Equals(w, "4k", StringComparison.OrdinalIgnoreCase)) release.Resolution = release.Resolution ?? "2160p";
                else if (Sources.TryGetValue(w, out var source)) release.Source = release.Source ?? source;
                else if (Codecs.TryGetValue(w, out var codec)) release.Codec = release.Codec ?? codec;
                else if (EditionWords.TryGetValue(w, out var edition)) release.Editions.Add(edition);
                else if (Services.Contains(w) && word == word.ToUpperInvariant()) release.Service = release.Service ?? w.ToLowerInvariant();
            }
            // A cut is only a cut next to the technical words, never from the title alone ("The Director", "Rogue One"):
            // without a source or resolution the name is just a title.
            if (release.Source == null && release.Resolution == null) release.Editions.Clear();
            return release;
        }

        /// <summary>
        /// How well a subtitle's release fits the video's file, and why. Positive: more likely the same copy. Negative:
        /// probably another cut or another source, where the timing differs.
        /// </summary>
        public static int Fit(ReleaseName video, ReleaseName subtitle, out string why)
        {
            var score = 0;
            var parts = new List<string>();
            void Add(int points, string what)
            {
                score += points;
                parts.Add((points >= 0 ? "+" : "") + points + " " + what);
            }

            if (video.Group != null && subtitle.Group != null && video.Group == subtitle.Group) Add(40, "same group");
            if (video.Source != null && subtitle.Source != null)
            {
                if (video.Source == subtitle.Source) Add(30, "same source");
                else Add(-25, $"{subtitle.Source} subtitle for a {video.Source} video");
            }
            // A cut named on one side only is the usual reason a subtitle drifts. A bare file name doesn't say which cut
            // the video is, so a subtitle that names one is neither better nor worse for it.
            if (video.NamesTheCopy && (video.Editions.Count > 0 || subtitle.Editions.Count > 0))
            {
                if (video.Editions.SetEquals(subtitle.Editions)) Add(20, "same cut");
                else Add(-70, "another cut");
            }
            if (video.Service != null && video.Service == subtitle.Service) Add(8, "same service");
            if (video.Resolution != null && video.Resolution == subtitle.Resolution) Add(5, "same resolution");
            if (video.Codec != null && video.Codec == subtitle.Codec) Add(3, "same codec");

            why = parts.Count == 0 ? "the names say nothing in common" : string.Join(", ", parts);
            return score;
        }
    }
}
