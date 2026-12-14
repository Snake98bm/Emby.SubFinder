using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// The hash OpenSubtitles uses for a "perfect match": the file size plus every 8-byte number in its first and last
    /// 64 KB. (The same as SubRemover's.)
    /// </summary>
    public static class OpenSubtitlesHash
    {
        private const int Chunk = 64 * 1024;

        public static string Compute(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.SequentialScan))
                return Compute(stream);
        }

        public static string Compute(Stream stream)
        {
            var size = stream.Length;
            ulong hash = (ulong)size;
            hash += SumOf(stream, 0, (int)Math.Min(Chunk, size));
            hash += SumOf(stream, Math.Max(0, size - Chunk), (int)Math.Min(Chunk, size));
            return hash.ToString("x16");
        }

        private static ulong SumOf(Stream stream, long offset, int length)
        {
            var buffer = new byte[length];
            stream.Position = offset;
            var read = 0;
            while (read < length)
            {
                var n = stream.Read(buffer, read, length - read);
                if (n <= 0) break;
                read += n;
            }
            ulong sum = 0;
            for (var i = 0; i + 8 <= read; i += 8) sum += BitConverter.ToUInt64(buffer, i);
            return sum;
        }
    }

    /// <summary>
    /// SubFinder's own OpenSubtitles account, over OpenSubtitles' REST API (api.opensubtitles.com). Unlike Emby's
    /// subtitle search it says how many downloads are left and when they reset.
    /// </summary>
    public sealed class OpenSubtitlesSource : ISubtitleSource
    {
        public const string DefaultHost = "api.opensubtitles.com";
        public const string ProviderName = "OpenSubtitles";

        private readonly HttpClient _http;
        private readonly string _apiKey;
        private readonly string _user;
        private readonly string _password;
        private readonly string _userAgent;
        private readonly ILogger _log;
        private readonly Func<string, string> _hashOf;
        private readonly Func<TimeSpan, CancellationToken, Task> _wait;
        private string _token;
        private string _host = DefaultHost;

        /// <param name="handler">How requests are sent; null for the real thing.</param>
        /// <param name="hashOf">A video's OpenSubtitles hash from its path, or null when it can't be read.</param>
        public OpenSubtitlesSource(string apiKey, string user, string password, string userAgent, ILogger log,
            Func<string, string> hashOf = null, HttpMessageHandler handler = null, Func<TimeSpan, CancellationToken, Task> wait = null)
        {
            _apiKey = (apiKey ?? string.Empty).Trim();
            _user = (user ?? string.Empty).Trim();
            _password = password ?? string.Empty;
            _userAgent = userAgent;
            _log = log;
            _hashOf = hashOf;
            _wait = wait ?? ((time, ct) => Task.Delay(time, ct));
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(60);
            // A subtitle is a few hundred KB and a page of search results not much more: nothing bigger is read into memory.
            _http.MaxResponseContentBufferSize = 10_000_000;
        }

        public string Account => Accounts.Own;

        // The file comes back as bytes; SubFinder saves it next to the video.
        public bool SavesItself => false;

        /// <summary>Whether the three settings are filled in.</summary>
        public static bool IsSetUp(string apiKey, string user, string password) =>
            !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(user) && !string.IsNullOrEmpty(password);

        /// <summary>Signs in and asks what's left of the day's downloads.</summary>
        public async Task<QuotaInfo> GetQuota(CancellationToken ct)
        {
            await SignIn(ct).ConfigureAwait(false);
            var reply = await Send(HttpMethod.Get, "/infos/user", null, true, ct).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized)
            {
                _token = null;
                await SignIn(ct).ConfigureAwait(false);
                reply = await Send(HttpMethod.Get, "/infos/user", null, true, ct).ConfigureAwait(false);
            }
            if (!reply.Ok) throw new SourceUnavailableException($"OpenSubtitles didn't say what's left ({reply.Describe()})");
            var data = reply.Json["data"];
            return new QuotaInfo
            {
                Remaining = (int?)data["remaining_downloads"].Whole,
                Allowed = (int?)data["allowed_downloads"].Whole,
                ResetUtc = ParseUtc(data["reset_time_utc"].Text)
            };
        }

        public Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct) => Search(video, language, false, ct);

        public Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct)
        {
            if (video.IsEpisode || string.IsNullOrWhiteSpace(video.Name)) return Task.FromResult(new List<Candidate>());
            return Search(video, language, true, ct);
        }

        private async Task<List<Candidate>> Search(VideoRef video, string language, bool wider, CancellationToken ct)
        {
            var query = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["languages"] = ApiLanguages(language) };
            var byIds = !wider && AddIds(query, video);
            if (wider) query["query"] = video.Name;     // no ids, no year: the release-name check and the timing check sort it out
            else if (!byIds)
            {
                // No ids: by title, which finds other films of the same name too; the release-name check sorts those out.
                query["query"] = (video.IsEpisode ? video.SeriesName : video.Name) ?? string.Empty;
                if (video.IsEpisode)
                {
                    if (video.Season.HasValue) query["season_number"] = video.Season.Value.ToString(CultureInfo.InvariantCulture);
                    if (video.Episode.HasValue) query["episode_number"] = video.Episode.Value.ToString(CultureInfo.InvariantCulture);
                }
                else if (video.Year.HasValue) query["year"] = video.Year.Value.ToString(CultureInfo.InvariantCulture);
            }
            string hash = null;
            try { hash = _hashOf?.Invoke(video.Path); }
            catch (Exception ex) { _log.Debug($"SubFinder: couldn't read {video.Path} for its hash: {ex.Message}"); }
            if (!string.IsNullOrEmpty(hash)) query["moviehash"] = hash;

            // OpenSubtitles asks for the parameters in alphabetical order and lower case; anything else is redirected.
            var path = "/subtitles?" + string.Join("&", query.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value.ToLowerInvariant()).Replace("%20", "+")));
            // Only a key that is turned down ends the account's part of the run at once. A server that can't be reached,
            // is slow or answers with an error is a failed search: the video waits, and the run decides after a few in a row.
            Reply reply;
            try { reply = await Send(HttpMethod.Get, path, null, false, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) { throw new IOException("OpenSubtitles couldn't be reached: " + ex.Message, ex); }
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"OpenSubtitles turned the API key down ({reply.Describe()})");
            if (!reply.Ok) throw new IOException($"the OpenSubtitles search failed ({reply.Describe()})");

            var wanted = Languages.Normalize(language);
            var found = new List<Candidate>();
            foreach (var item in reply.Json["data"].Items)
            {
                var a = item["attributes"];
                // The wider search finds every film whose name has the word in it ("Multiverse" brings "Doctor Strange in
                // the Multiverse of Madness"): only the film OpenSubtitles lists under the same title, two years either way.
                if (wider && !SameFilm(a["feature_details"]["title"].Text, a["feature_details"]["year"].Whole, video)) continue;
                var files = a["files"].Items.ToList();
                // Two files are a film split over two discs: not one subtitle for one video.
                if (files.Count != 1 || !files[0]["file_id"].Whole.HasValue) continue;
                found.Add(new Candidate
                {
                    Account = Accounts.Own,
                    Provider = ProviderName,
                    DownloadId = files[0]["file_id"].Whole.Value.ToString(CultureInfo.InvariantCulture),
                    SubtitleId = a["subtitle_id"].Text ?? item["id"].Text,
                    ReleaseName = a["release"].Text ?? files[0]["file_name"].Text,
                    Notes = a["comments"].Text,
                    Language = wanted,
                    Match = a["moviehash_match"].Flag ? MatchKind.Hash : byIds ? MatchKind.Ids : MatchKind.Name,
                    HearingImpaired = a["hearing_impaired"].Flag,
                    Forced = a["foreign_parts_only"].Flag,
                    MachineTranslated = a["machine_translated"].Flag || a["ai_translated"].Flag,
                    Downloads = (int)(a["download_count"].Whole ?? 0),
                    Rating = a["ratings"].Number ?? 0,
                    Trusted = a["from_trusted"].Flag,
                    Format = "srt",
                    WiderSearch = wider
                });
            }
            return found;
        }

        /// <summary>The wider search's film is the video's: the same title (case, "the", apostrophes and punctuation aside) and year two either way.</summary>
        internal static bool SameFilm(string title, long? year, VideoRef video)
        {
            if (string.IsNullOrWhiteSpace(title) || TitleKey(title) != TitleKey(video.Name)) return false;
            return !year.HasValue || !video.Year.HasValue || Math.Abs(year.Value - video.Year.Value) <= 2;
        }

        private static string TitleKey(string title)
        {
            var t = System.Text.RegularExpressions.Regex.Replace((title ?? "").ToLowerInvariant(), "['\u2018\u2019`]", "");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N}]+", " ").Trim();
            return t.StartsWith("the ") ? t.Substring(4) : t;
        }

        public async Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct)
        {
            await SignIn(ct).ConfigureAwait(false);
            if (!long.TryParse(candidate.DownloadId, NumberStyles.None, CultureInfo.InvariantCulture, out var fileId))
                throw new InvalidOperationException("Not an OpenSubtitles file number: " + candidate.DownloadId);
            var body = Json.Write(("file_id", fileId), ("sub_format", "srt"));
            // Asked once: OpenSubtitles may have counted a request it was slow to answer, and asking again could cost a
            // second of the day's downloads.
            var reply = await Send(HttpMethod.Post, "/download", body, true, ct, askAgain: false).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized)
            {
                // The sign-in ran out (they last a day): once more with a new one.
                _token = null;
                await SignIn(ct).ConfigureAwait(false);
                reply = await Send(HttpMethod.Post, "/download", body, true, ct, askAgain: false).ConfigureAwait(false);
            }

            var quota = new QuotaInfo { Remaining = (int?)reply.Json["remaining"].Whole, ResetUtc = ParseUtc(reply.Json["reset_time_utc"].Text) };
            // 406 is OpenSubtitles' "you have downloaded your allowed subtitles"; a reply with nothing left and no link says the same.
            if ((int)reply.Status == 406 || (!reply.Ok && quota.Remaining.HasValue && quota.Remaining.Value <= 0))
                throw new QuotaUsedUpException("OpenSubtitles says the day's downloads are used up" + (reply.Message != null ? $" (\"{reply.Message}\")" : ""), quota.ResetUtc);
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"OpenSubtitles refused the download ({reply.Describe()})");
            var link = reply.Json["link"].Text;
            if (!reply.Ok || string.IsNullOrEmpty(link)) throw new IOException($"OpenSubtitles gave no download link ({reply.Describe()})");

            // The link is a plain file address; the account's key and sign-in aren't sent to it.
            if (!Uri.TryCreate(link, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
                throw new IOException("OpenSubtitles gave a download link that isn't https");
            // Fetching the file uses nothing more of the allowance, so a slow answer is asked for once more.
            using (var response = await SendOnce(() =>
                   {
                       var request = new HttpRequestMessage(HttpMethod.Get, address);
                       request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                       return request;
                   }, "the subtitle file's server", true, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) throw new IOException($"the subtitle file couldn't be fetched (HTTP {(int)response.StatusCode})");
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes.Length > 5_000_000) throw new IOException("the file is over 5 MB, so it isn't a subtitle");
                return new Downloaded { Bytes = bytes, Quota = quota };
            }
        }

        /// <summary>For the Test sign-in button: "Signed in. 18 of 20 downloads left today; they reset 23:59 UTC."</summary>
        public async Task<string> Describe(CancellationToken ct)
        {
            var quota = await GetQuota(ct).ConfigureAwait(false);
            return "Signed in. " + DescribeQuota(quota);
        }

        public static string DescribeQuota(QuotaInfo quota)
        {
            var left = quota.Remaining.HasValue
                ? $"{quota.Remaining} {(quota.Allowed.HasValue ? $"of {quota.Allowed} " : "")}downloads left"
                : "OpenSubtitles didn't say how many downloads are left";
            return left + (quota.ResetUtc.HasValue ? $"; they reset {quota.ResetUtc.Value.ToLocalTime():d MMM HH:mm} ({quota.ResetUtc.Value:HH:mm} UTC)." : ".");
        }

        // ---------------------------------------------------------------- plumbing

        private async Task SignIn(CancellationToken ct)
        {
            if (_token != null) return;
            Reply reply;
            try
            {
                reply = await Send(HttpMethod.Post, "/login", Json.Write(("username", _user), ("password", _password)), false, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                // Not the account's fault, and maybe over in a minute: a failure like any other, not the end of the account's run.
                throw new IOException("OpenSubtitles couldn't be reached: " + ex.Message, ex);
            }
            var token = reply.Json["token"].Text;
            if (!reply.Ok || string.IsNullOrEmpty(token))
                throw new SourceUnavailableException($"the OpenSubtitles sign-in failed ({reply.Describe()}); check the API key, username and password on the Account tab");
            _token = token;
            // VIP accounts are sent to their own server. Only an opensubtitles.com name is ever used.
            var host = reply.Json["base_url"].Text;
            if (!string.IsNullOrEmpty(host) && (host == "opensubtitles.com" || host.EndsWith(".opensubtitles.com", StringComparison.OrdinalIgnoreCase))
                && Uri.CheckHostName(host) == UriHostNameType.Dns)
                _host = host;
        }

        private sealed class Reply
        {
            public HttpStatusCode Status;
            public Json Json = Json.Missing;
            public bool Ok => (int)Status >= 200 && (int)Status < 300;
            public string Message => Json["message"].Text ?? Json["error"].Text ?? Json["errors"][0].Text;
            public string Describe() => $"HTTP {(int)Status}" + (Message != null ? $": {Message}" : "");
        }

        /// <param name="askAgain">Whether a request that got no answer in time is sent once more.</param>
        private async Task<Reply> Send(HttpMethod method, string path, string body, bool signedIn, CancellationToken ct, bool askAgain = true)
        {
            for (var attempt = 1; ; attempt++)
            {
                using (var response = await SendOnce(() =>
                       {
                           var request = new HttpRequestMessage(method, "https://" + _host + "/api/v1" + path);
                           request.Headers.TryAddWithoutValidation("Api-Key", _apiKey);
                           request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                           request.Headers.TryAddWithoutValidation("Accept", "application/json");
                           if (signedIn && _token != null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _token);
                           if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                           return request;
                       }, "OpenSubtitles", askAgain, ct).ConfigureAwait(false))
                {
                    // Asked too fast: OpenSubtitles allows a few requests a second. Wait and ask again.
                    if ((int)response.StatusCode == 429 && attempt < 4)
                    {
                        await _wait(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
                        continue;
                    }
                    var text = response.Content == null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return new Reply { Status = response.StatusCode, Json = Json.ParseOrMissing(text) };
                }
            }
        }

        /// <summary>
        /// Sends one request. When no answer comes within the time limit, the client raises the same error as when Stop is
        /// pressed. That must never end a run by itself: unless Stop really was pressed, the request is sent once more if
        /// that's safe, and what comes out in the end is a <see cref="TimeoutException"/>, a failure like any other.
        /// </summary>
        /// <param name="build">Makes the request; a request can be sent only once, so the second try gets a new one.</param>
        private async Task<HttpResponseMessage> SendOnce(Func<HttpRequestMessage> build, string who, bool askAgain, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                using (var request = build())
                {
                    try
                    {
                        return await _http.SendAsync(request, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        if (askAgain && attempt == 1)
                        {
                            _log.Debug($"SubFinder: {who} didn't answer within {(int)_http.Timeout.TotalSeconds} seconds; asking once more");
                            continue;
                        }
                        throw new TimeoutException($"{who} didn't answer within {(int)_http.Timeout.TotalSeconds} seconds" + (askAgain ? ", twice" : ""));
                    }
                }
            }
        }

        private static bool AddIds(IDictionary<string, string> query, VideoRef video)
        {
            if (video.IsEpisode)
            {
                // The episode's own id finds exactly it; otherwise the show's id with season and episode.
                var own = ImdbNumber(video.ImdbId);
                if (own != null) { query["imdb_id"] = own; return true; }
                if (!video.Season.HasValue || !video.Episode.HasValue) return false;
                var show = ImdbNumber(video.SeriesImdbId);
                if (show != null) query["parent_imdb_id"] = show;
                else if (IsNumber(video.SeriesTmdbId)) query["parent_tmdb_id"] = video.SeriesTmdbId.Trim();
                else return false;
                query["season_number"] = video.Season.Value.ToString(CultureInfo.InvariantCulture);
                query["episode_number"] = video.Episode.Value.ToString(CultureInfo.InvariantCulture);
                return true;
            }
            var imdb = ImdbNumber(video.ImdbId);
            if (imdb != null) { query["imdb_id"] = imdb; return true; }
            if (IsNumber(video.TmdbId)) { query["tmdb_id"] = video.TmdbId.Trim(); return true; }
            return false;
        }

        /// <summary>"tt0133093" → "133093": OpenSubtitles wants the number alone, without leading zeros.</summary>
        internal static string ImdbNumber(string imdbId)
        {
            var digits = new string((imdbId ?? string.Empty).Where(char.IsDigit).ToArray()).TrimStart('0');
            return digits.Length == 0 ? null : digits;
        }

        private static bool IsNumber(string text) => !string.IsNullOrWhiteSpace(text) && text.Trim().All(char.IsDigit);

        /// <summary>"eng" → "en"; Portuguese and Chinese are asked for in both their forms.</summary>
        internal static string ApiLanguages(string language)
        {
            var code = Languages.Normalize(language);
            if (code == "por") return "pt-br,pt-pt";
            if (code == "chi") return "zh-cn,zh-tw";
            var two = Languages.All.FirstOrDefault(l => l.Code == code)?.Aliases.FirstOrDefault(a => a.Length == 2);
            return two ?? code;
        }

        internal static DateTime? ParseUtc(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc) ? utc : (DateTime?)null;
        }
    }
}
