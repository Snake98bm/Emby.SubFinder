using System.Net;
using System.Text;
using Emby.SubFinder.Core;
using Xunit;

namespace Emby.SubFinder.Tests;

/// <summary>Stands in for api.opensubtitles.com: answers each request from a script and keeps what was asked.</summary>
internal sealed class FakeOpenSubtitles : HttpMessageHandler
{
    public List<(string Method, string Url, string Body, string Auth, string ApiKey, string Agent)> Requests { get; } = new();
    public Func<HttpRequestMessage, string, HttpResponseMessage> Answer { get; set; }

    public static HttpResponseMessage Json(string json, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method.Method, request.RequestUri.ToString(), body,
            request.Headers.TryGetValues("Authorization", out var a) ? a.First() : null,
            request.Headers.TryGetValues("Api-Key", out var k) ? k.First() : null,
            request.Headers.TryGetValues("User-Agent", out var u) ? string.Join(" ", u) : null));
        return Answer(request, body);
    }
}

public class OpenSubtitlesSourceTests
{
    private const string Login = "{\"user\":{\"allowed_downloads\":20},\"base_url\":\"api.opensubtitles.com\",\"token\":\"TOKEN\",\"status\":200}";

    private static (OpenSubtitlesSource Source, FakeOpenSubtitles Http) Make(Func<HttpRequestMessage, string, HttpResponseMessage> answer)
    {
        var http = new FakeOpenSubtitles { Answer = answer };
        var source = new OpenSubtitlesSource("KEY", "user", "pass word", "EmbySubFinder v1.0.1", new ListLogger(), _ => "8e245d9679d31e12", http, (_, _) => Task.CompletedTask);
        return (source, http);
    }

    private static VideoRef Movie() => new() { Path = "/m/The Matrix (1999).mkv", Name = "The Matrix", Year = 1999, ImdbId = "tt0133093" };

    [Fact]
    public async Task Searches_a_movie_by_id_and_hash_with_sorted_lower_case_parameters()
    {
        var (source, http) = Make((r, _) => FakeOpenSubtitles.Json(
            "{\"data\":[" +
            "{\"id\":\"1\",\"attributes\":{\"subtitle_id\":\"s1\",\"release\":\"The.Matrix.1999.1080p.BluRay\",\"download_count\":5000,\"hearing_impaired\":true,\"moviehash_match\":true,\"ratings\":8.0,\"from_trusted\":true,\"files\":[{\"file_id\":111,\"file_name\":\"a.srt\"}]}}," +
            "{\"id\":\"2\",\"attributes\":{\"subtitle_id\":\"s2\",\"release\":\"The.Matrix.1999.DVDRip\",\"ai_translated\":true,\"foreign_parts_only\":true,\"files\":[{\"file_id\":222}]}}," +
            "{\"id\":\"3\",\"attributes\":{\"release\":\"Two discs\",\"files\":[{\"file_id\":1},{\"file_id\":2}]}}]}"));
        var found = await source.Search(Movie(), "eng", TestContext.Current.CancellationToken);

        var request = http.Requests.Single();
        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?imdb_id=133093&languages=en&moviehash=8e245d9679d31e12", request.Url);
        Assert.Equal("KEY", request.ApiKey);
        Assert.Equal("EmbySubFinder v1.0.1", request.Agent);
        Assert.Null(request.Auth);                      // searching needs no sign-in

        Assert.Equal(2, found.Count);                   // the two-disc one is left out
        Assert.Equal("111", found[0].DownloadId);
        Assert.Equal("s1", found[0].SubtitleId);
        Assert.Equal(MatchKind.Hash, found[0].Match);
        Assert.True(found[0].HearingImpaired);
        Assert.True(found[0].Trusted);
        Assert.Equal(5000, found[0].Downloads);
        Assert.Equal(MatchKind.Ids, found[1].Match);
        Assert.True(found[1].MachineTranslated);
        Assert.True(found[1].Forced);
        Assert.All(found, c => Assert.Equal(Accounts.Own, c.Account));
    }

    [Fact]
    public async Task Searches_an_episode_by_the_shows_id_season_and_episode_and_a_video_without_ids_by_title()
    {
        var (source, http) = Make((_, _) => FakeOpenSubtitles.Json("{\"data\":[]}"));
        await source.Search(new VideoRef { Path = "/tv/e.mkv", IsEpisode = true, SeriesName = "Some Show", Season = 2, Episode = 5, SeriesImdbId = "tt0944947" }, "fre", TestContext.Current.CancellationToken);
        await source.Search(new VideoRef { Path = "/m/x.mkv", Name = "Rain, Wind & Coffee", Year = 2011 }, "por", TestContext.Current.CancellationToken);

        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?episode_number=5&languages=fr&moviehash=8e245d9679d31e12&parent_imdb_id=944947&season_number=2", http.Requests[0].Url);
        Assert.Equal("https://api.opensubtitles.com/api/v1/subtitles?languages=pt-br%2Cpt-pt&moviehash=8e245d9679d31e12&query=rain%2C+wind+%26+coffee&year=2011", http.Requests[1].Url);
    }

    [Fact]
    public async Task Downloads_by_signing_in_asking_for_a_link_and_fetching_it_without_the_key()
    {
        var srt = Film.Srt(Film.Cues(30, 1));
        var (source, http) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login)
            : r.RequestUri.AbsolutePath.EndsWith("/download") ? FakeOpenSubtitles.Json("{\"link\":\"https://www.opensubtitles.com/download/abc/file.srt\",\"remaining\":17,\"reset_time_utc\":\"2026-11-27T23:59:59.000Z\"}")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Film.Bytes(srt)) });
        var file = await source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken);

        Assert.Equal(srt, Encoding.UTF8.GetString(file.Bytes));
        Assert.Equal(17, file.Quota.Remaining);
        Assert.Equal(new DateTime(2026, 11, 27, 23, 59, 59, DateTimeKind.Utc), file.Quota.ResetUtc);
        Assert.Equal("{\"username\":\"user\",\"password\":\"pass word\"}", http.Requests[0].Body);
        Assert.Equal("{\"file_id\":111,\"sub_format\":\"srt\"}", http.Requests[1].Body);
        Assert.Equal("Bearer TOKEN", http.Requests[1].Auth);
        // The file's address gets neither the API key nor the sign-in.
        Assert.Null(http.Requests[2].Auth);
        Assert.Null(http.Requests[2].ApiKey);
    }

    [Fact]
    public async Task A_406_means_the_days_downloads_are_used_up()
    {
        var (source, _) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login)
            : FakeOpenSubtitles.Json("{\"message\":\"You have downloaded your allowed 20 subtitles for 24h.\",\"remaining\":0,\"reset_time_utc\":\"2026-11-28T00:00:00Z\"}", 406));
        var ex = await Assert.ThrowsAsync<QuotaUsedUpException>(() => source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken));
        Assert.Equal(new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc), ex.ResetUtc);
    }

    [Fact]
    public async Task A_failed_sign_in_makes_the_source_unavailable_without_naming_the_password()
    {
        var (source, _) = Make((_, _) => FakeOpenSubtitles.Json("{\"message\":\"Error, invalid username/password\",\"status\":401}", 401));
        var ex = await Assert.ThrowsAsync<SourceUnavailableException>(() => source.GetQuota(TestContext.Current.CancellationToken));
        Assert.Contains("sign-in failed", ex.Message);
        Assert.DoesNotContain("pass word", ex.Message);
        Assert.DoesNotContain("KEY", ex.Message);
    }

    [Fact]
    public async Task Asks_what_is_left_and_signs_in_again_when_the_sign_in_ran_out()
    {
        var infos = 0;
        var (source, http) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login)
            : ++infos == 1 ? FakeOpenSubtitles.Json("{\"message\":\"expired\"}", 401)
            : FakeOpenSubtitles.Json("{\"data\":{\"allowed_downloads\":20,\"remaining_downloads\":13}}"));
        var quota = await source.GetQuota(TestContext.Current.CancellationToken);
        Assert.Equal(13, quota.Remaining);
        Assert.Equal(20, quota.Allowed);
        Assert.Equal(2, http.Requests.Count(r => r.Url.EndsWith("/login")));
        Assert.StartsWith("13 of 20 downloads left", OpenSubtitlesSource.DescribeQuota(quota));
    }

    [Fact]
    public async Task Asked_too_fast_it_waits_and_asks_again()
    {
        var calls = 0;
        var (source, _) = Make((_, _) => ++calls < 3 ? FakeOpenSubtitles.Json("{}", 429) : FakeOpenSubtitles.Json("{\"data\":[]}"));
        Assert.Empty(await source.Search(Movie(), "eng", TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task A_link_that_is_not_https_or_a_host_that_is_not_opensubtitles_is_never_used()
    {
        var (source, http) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login.Replace("api.opensubtitles.com", "evil.example.com"))
            : FakeOpenSubtitles.Json("{\"link\":\"http://example.com/file.srt\",\"remaining\":5}"));
        await Assert.ThrowsAsync<IOException>(() => source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken));
        Assert.All(http.Requests, r => Assert.StartsWith("https://api.opensubtitles.com/", r.Url));
    }

    // ---- a provider that is slow or down (found in the code review)

    // What the HTTP client raises when no answer came within its time limit: the same error as when Stop is pressed.
    private static HttpResponseMessage NoAnswerInTime() =>
        throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.");

    [Fact]
    public async Task A_search_that_gets_no_answer_in_time_is_asked_once_more_and_then_fails_as_a_timeout_not_as_Stop()
    {
        var (source, http) = Make((_, _) => NoAnswerInTime());
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => source.Search(Movie(), "eng", TestContext.Current.CancellationToken));
        Assert.Equal("OpenSubtitles didn't answer within 60 seconds, twice", ex.Message);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task A_second_try_that_answers_is_used()
    {
        var calls = 0;
        var (source, http) = Make((_, _) => ++calls == 1 ? NoAnswerInTime() : FakeOpenSubtitles.Json(
            "{\"data\":[{\"id\":\"1\",\"attributes\":{\"subtitle_id\":\"s1\",\"release\":\"The.Matrix.1999.1080p.BluRay\",\"files\":[{\"file_id\":111}]}}]}"));
        var found = await source.Search(Movie(), "eng", TestContext.Current.CancellationToken);
        Assert.Equal("111", Assert.Single(found).DownloadId);
        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(http.Requests[0].Url, http.Requests[1].Url);
    }

    [Fact]
    public async Task Stop_is_passed_on_as_Stop_and_nothing_is_asked_again()
    {
        using var stop = new CancellationTokenSource();
        var (source, http) = Make((_, _) =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.Search(Movie(), "eng", stop.Token));
        Assert.IsNotType<TimeoutException>(ex);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task A_download_request_that_gets_no_answer_is_not_sent_again_because_it_may_have_been_counted()
    {
        var (source, http) = Make((r, _) => r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login) : NoAnswerInTime());
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken));
        Assert.Equal("OpenSubtitles didn't answer within 60 seconds", ex.Message);
        Assert.Single(http.Requests, r => r.Url.EndsWith("/download"));
    }

    [Fact]
    public async Task Fetching_the_file_costs_nothing_so_a_slow_answer_is_asked_for_once_more()
    {
        var srt = Film.Srt(Film.Cues(30, 1));
        var fetches = 0;
        var (source, http) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login)
            : r.RequestUri.AbsolutePath.EndsWith("/download") ? FakeOpenSubtitles.Json("{\"link\":\"https://www.opensubtitles.com/download/abc/file.srt\",\"remaining\":17}")
            : ++fetches == 1 ? NoAnswerInTime()
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Film.Bytes(srt)) });
        var file = await source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken);

        Assert.Equal(srt, Encoding.UTF8.GetString(file.Bytes));
        Assert.Equal(2, fetches);
        Assert.Single(http.Requests, r => r.Url.EndsWith("/download"));     // the day's allowance was asked of once
    }

    [Fact]
    public async Task A_file_that_never_comes_is_a_timeout_that_names_the_files_server()
    {
        var (source, http) = Make((r, _) =>
            r.RequestUri.AbsolutePath.EndsWith("/login") ? FakeOpenSubtitles.Json(Login)
            : r.RequestUri.AbsolutePath.EndsWith("/download") ? FakeOpenSubtitles.Json("{\"link\":\"https://www.opensubtitles.com/download/abc/file.srt\",\"remaining\":17}")
            : NoAnswerInTime());
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => source.Download(Movie(), new Candidate { DownloadId = "111" }, TestContext.Current.CancellationToken));
        Assert.Equal("the subtitle file's server didn't answer within 60 seconds, twice", ex.Message);
        Assert.Equal(4, http.Requests.Count);       // sign-in, the link, and the file twice
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_or_answers_with_an_error_is_a_failed_search_and_only_a_refused_key_ends_the_account()
    {
        // Not reachable, or in trouble: the video waits, and the run decides after a few in a row.
        var (down, _) = Make((_, _) => throw new HttpRequestException("No such host is known."));
        var unreachable = await Assert.ThrowsAsync<IOException>(() => down.Search(Movie(), "eng", TestContext.Current.CancellationToken));
        Assert.Equal("OpenSubtitles couldn't be reached: No such host is known.", unreachable.Message);

        var (busy, _) = Make((_, _) => FakeOpenSubtitles.Json("{\"message\":\"Service Unavailable\"}", 503));
        var failed = await Assert.ThrowsAsync<IOException>(() => busy.Search(Movie(), "eng", TestContext.Current.CancellationToken));
        Assert.Equal("the OpenSubtitles search failed (HTTP 503: Service Unavailable)", failed.Message);

        // The key turned down: asking again for the next video can't help.
        foreach (var status in new[] { 401, 403 })
        {
            var (refused, _) = Make((_, _) => FakeOpenSubtitles.Json("{\"message\":\"You cannot consume this service\"}", status));
            var ex = await Assert.ThrowsAsync<SourceUnavailableException>(() => refused.Search(Movie(), "eng", TestContext.Current.CancellationToken));
            Assert.Contains("turned the API key down", ex.Message);
            Assert.DoesNotContain("KEY", ex.Message.Replace("API key", ""));
        }
    }

    [Fact]
    public async Task A_sign_in_that_cannot_reach_the_server_is_not_a_wrong_password()
    {
        var (source, _) = Make((_, _) => throw new HttpRequestException("Connection refused"));
        var ex = await Assert.ThrowsAsync<IOException>(() => source.GetQuota(TestContext.Current.CancellationToken));
        Assert.Equal("OpenSubtitles couldn't be reached: Connection refused", ex.Message);
        Assert.DoesNotContain("pass word", ex.Message);
    }

    [Theory]
    [InlineData("tt0133093", "133093")]
    [InlineData("tt12345678", "12345678")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Imdb_ids_lose_their_letters_and_leading_zeros(string id, string expected) => Assert.Equal(expected, OpenSubtitlesSource.ImdbNumber(id));

    [Fact]
    public void The_hash_is_the_size_plus_the_first_and_last_64_kb()
    {
        var bytes = new byte[200_000];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 31);
        using var stream = new MemoryStream(bytes);
        var hash = OpenSubtitlesHash.Compute(stream);
        Assert.Equal(16, hash.Length);
        bytes[100_000] ^= 0xFF;     // the middle doesn't count
        Assert.Equal(hash, OpenSubtitlesHash.Compute(new MemoryStream(bytes)));
        bytes[10] ^= 0xFF;
        Assert.NotEqual(hash, OpenSubtitlesHash.Compute(new MemoryStream(bytes)));
    }
}

public class SettingsTests
{
    [Fact]
    public void Every_setting_on_the_page_exists_and_has_a_label_and_description()
    {
        foreach (var name in SettingsLayout.FieldNames)
        {
            var field = SettingsLayout.Describe(name);
            Assert.False(string.IsNullOrWhiteSpace(field.Label), name);
            Assert.False(string.IsNullOrWhiteSpace(field.Description), name);
            Assert.NotEqual(name, field.Label);
        }
        Assert.Equal(SettingsLayout.FieldNames.Count(), SettingsLayout.FieldNames.Distinct().Count());
        Assert.Equal(new[] { "Run", "Account", "Matching", "Order and quota", "Successes", "Errors", "Logs" }, SettingsLayout.Page().Select(t => t.Name));
    }

    [Fact]
    public void Every_tab_explains_itself_and_every_dependent_setting_names_a_real_one()
    {
        Assert.All(SettingsLayout.Page(), tab => Assert.NotEmpty(tab.Help));
        foreach (var field in SettingsLayout.FieldNames.Select(SettingsLayout.Describe).Where(f => f.VisibleIf != null))
            Assert.Contains(field.VisibleIf.Field, SettingsLayout.FieldNames);
    }

    [Fact]
    public void A_saved_password_and_api_key_are_never_sent_to_the_page()
    {
        var options = new PluginOptions { OwnApiKey = "SECRET-KEY", OwnPassword = "hunter2", OwnUserName = "someone" };
        var values = SettingsLayout.Values(options);
        Assert.Equal("", values[nameof(PluginOptions.OwnApiKey)]);
        Assert.Equal("", values[nameof(PluginOptions.OwnPassword)]);
        Assert.Equal("someone", values[nameof(PluginOptions.OwnUserName)]);
        Assert.DoesNotContain(values.Values, v => v.Contains("SECRET-KEY") || v.Contains("hunter2"));
        Assert.Equal(new[] { nameof(PluginOptions.OwnApiKey), nameof(PluginOptions.OwnPassword) }, SettingsLayout.SavedSecrets(options));
        Assert.Equal("secret", SettingsLayout.Describe(nameof(PluginOptions.OwnPassword)).Kind);
    }

    [Fact]
    public void An_empty_secret_box_keeps_what_is_saved_and_a_filled_one_replaces_it()
    {
        var options = new PluginOptions { OwnApiKey = "OLD-KEY", OwnPassword = "old" };
        // What the page sends back after showing empty boxes.
        Assert.Null(SettingsLayout.Apply(options, SettingsLayout.Values(options)));
        Assert.Equal("OLD-KEY", options.OwnApiKey);
        Assert.Equal("old", options.OwnPassword);

        Assert.Null(SettingsLayout.Apply(options, new Dictionary<string, string> { [nameof(PluginOptions.OwnPassword)] = " new pass " }));
        Assert.Equal(" new pass ", options.OwnPassword);     // a password's spaces are its own
        Assert.Equal("OLD-KEY", options.OwnApiKey);
    }

    [Fact]
    public void Values_round_trip_and_bad_ones_are_refused_with_the_settings_name()
    {
        var options = new PluginOptions();
        var values = SettingsLayout.Values(options);
        values[nameof(PluginOptions.OrderGroup)] = "TvFirst";
        values[nameof(PluginOptions.OrderWithin)] = "OldestAdded";
        values[nameof(PluginOptions.MinutesBeforeReset)] = "90";
        values[nameof(PluginOptions.TestMode)] = "false";
        values[nameof(PluginOptions.WantedLanguages)] = "eng,fre";
        Assert.Null(SettingsLayout.Apply(options, values));
        Assert.Equal(Core.OrderGroup.TvFirst, options.OrderGroup);
        Assert.Equal(Core.OrderWithin.OldestAdded, options.OrderWithin);
        Assert.Equal(90, options.MinutesBeforeReset);
        Assert.False(options.TestMode);
        Assert.Equal(new[] { "eng", "fre" }, options.WantedLanguageList());

        Assert.Contains("between 5 and 720", SettingsLayout.Apply(options, new Dictionary<string, string> { [nameof(PluginOptions.MinutesBeforeReset)] = "2" }));
        Assert.Contains("no choice", SettingsLayout.Apply(options, new Dictionary<string, string> { [nameof(PluginOptions.OrderGroup)] = "Sideways" }));
        Assert.Null(SettingsLayout.Apply(options, new Dictionary<string, string> { ["NotASetting"] = "x" }));
    }

    [Fact]
    public void The_defaults_are_the_safe_ones()
    {
        var options = new PluginOptions();
        Assert.True(options.TestMode);
        Assert.True(options.AutoStart);
        Assert.Equal(60, options.MinutesBeforeReset);
        Assert.Equal(20, options.EmbyDailyLimit);
        Assert.False(options.UseOwnAccount);
        Assert.False(options.OwnAccountReady);
        Assert.True(options.UseEmbyAccount);
        Assert.False(options.AllowMachineTranslated);
        Assert.Equal(Core.UnsureTiming.KeepHashMatches, options.UnsureTiming);
    }

    [Fact]
    public void Settings_survive_a_save_with_their_secrets()
    {
        using var dir = new TempFolder();
        var store = new OptionsStore(dir.Path, "SubFinder", new TestJsonSerializer(), new ListLogger());
        var options = store.GetCopy();
        options.OwnApiKey = "KEY";
        options.OwnPassword = "pw";
        options.UseOwnAccount = true;
        options.OwnUserName = "me";
        store.Save(options);

        var loaded = new OptionsStore(dir.Path, "SubFinder", new TestJsonSerializer(), new ListLogger()).Get();
        Assert.True(loaded.OwnAccountReady);
        Assert.Equal("pw", loaded.OwnPassword);
    }

    [Fact]
    public void The_log_view_can_show_only_problems_or_hide_details()
    {
        var log = "2026-11-27 23:00:00.000 Info  SubFinder: kept a subtitle\r\n" +
                  "2026-11-27 23:00:01.000 Debug SubFinder: not taking one\r\n   because of this\r\n" +
                  "2026-11-27 23:00:02.000 Warn  SubFinder: a download failed\r\n   second line\r\n" +
                  "2026-11-27 23:00:03.000 Error SubFinder: couldn't save\r\n";
        Assert.Equal(log, SettingsApi.FilterLog(log, "all", false));
        var noDetails = SettingsApi.FilterLog(log, "all", true);
        Assert.DoesNotContain("not taking one", noDetails);
        Assert.DoesNotContain("because of this", noDetails);
        Assert.Contains("kept a subtitle", noDetails);
        var problems = SettingsApi.FilterLog(log, "problems", false);
        Assert.DoesNotContain("kept a subtitle", problems);
        Assert.Contains("second line", problems);
        Assert.Contains("couldn't save", problems);
    }

    [Fact]
    public void The_Errors_tab_says_when_a_video_gets_its_next_turn_where_that_is_not_a_count_of_runs()
    {
        var options = new PluginOptions { RetryNothingDays = 30, MaxFailedRuns = 2 };
        var utc = new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

        // Held back before anything was downloaded: looked at again in every run.
        Assert.Equal("no download was used; tried again by itself once a file can be saved there",
            SettingsApi.TriedAgain(new FailedVideo { Kind = FailureKinds.Save, Count = 0, LastUtc = utc }, options));
        // A download was spent on it: counted in runs, like a failed check.
        Assert.Null(SettingsApi.TriedAgain(new FailedVideo { Kind = FailureKinds.Save, Count = 1, LastUtc = utc }, options));
        Assert.Null(SettingsApi.TriedAgain(new FailedVideo { Kind = FailureKinds.Checks, Count = 1, LastUtc = utc }, options));

        Assert.StartsWith("asked again after ", SettingsApi.TriedAgain(new FailedVideo { Kind = FailureKinds.Nothing, LastUtc = utc }, options));
        Assert.Equal("not asked again until you retry it",
            SettingsApi.TriedAgain(new FailedVideo { Kind = FailureKinds.Nothing, LastUtc = utc }, new PluginOptions { RetryNothingDays = 0 }));
    }

    [Fact]
    public void The_Successes_tab_looks_for_its_files_only_as_long_as_a_few_seconds_allow()
    {
        using var dir = new TempFolder();
        var there = dir.File("Movie.eng.srt");
        var files = new MissingFiles(TimeSpan.FromSeconds(30));
        Assert.False(files.IsMissing(there));
        Assert.True(files.IsMissing(Path.Combine(dir.Path, "Gone.eng.srt")));
        Assert.False(files.IsMissing(null));                // a subtitle Emby saved without saying where
        Assert.False(files.GaveUp);

        // A share that doesn't answer: the look is given up, and so are the ones after it. Nothing is called missing
        // that wasn't looked for, and the list shows after the time allowed, not after one long wait per row.
        var looks = 0;
        var answer = new ManualResetEventSlim();        // set at the end: the share "answers" long after the list was shown
        var slow = new MissingFiles(TimeSpan.FromMilliseconds(150), _ =>
        {
            Interlocked.Increment(ref looks);
            answer.Wait(TimeSpan.FromSeconds(20));
            return false;
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var row = 0; row < 300; row++) Assert.False(slow.IsMissing("/share/Film" + row + ".eng.srt"));
        Assert.True(slow.GaveUp);
        Assert.InRange(Volatile.Read(ref looks), 0, 1);     // one look at most, not one per row
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
        answer.Set();

        // One that can't be looked for isn't called missing either.
        Assert.False(new MissingFiles(TimeSpan.FromSeconds(30), _ => throw new IOException("no")).IsMissing("/x.srt"));
    }

    [Fact]
    public void The_shared_hash_record_counts_the_other_plugins_downloads_and_gives_original_hashes()
    {
        using var dir = new TempFolder();
        dir.File(SharedHashStore.FileName,
            "{\"/m/a.mkv\":{\"Hash\":\"aaaa\",\"CheckedUtc\":\"2026-11-27T09:00:00Z\",\"Downloaded\":[\"/m/a.eng.srt\"],\"Rejected\":1,\"CheckedBy\":\"SubRemover\",\"Size\":5}," +
            "\"/m/b.mkv\":{\"Hash\":\"bbbb\",\"CheckedUtc\":\"2026-11-26T09:00:00Z\",\"Downloaded\":[\"/m/b.eng.srt\"],\"Rejected\":0}}");
        var shared = new SharedHashStore(dir.Path, new TestJsonSerializer());
        Assert.Equal(2, shared.DownloadsSince(new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("aaaa", shared.OriginalHashOf("/M/A.mkv"));
        Assert.Null(shared.OriginalHashOf("/m/zzz.mkv"));

        using var empty = new TempFolder();
        Assert.Equal(0, new SharedHashStore(empty.Path, new TestJsonSerializer()).DownloadsSince(DateTime.MinValue));
    }
}
