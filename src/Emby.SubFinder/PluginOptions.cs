using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Emby.SubFinder.Core;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.SubFinder
{
    /// <summary>A setting that is never sent back to the settings page once saved (a password, an API key).</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class SecretAttribute : Attribute
    {
    }

    /// <summary>
    /// Every setting. Each one's label, one-line description, limits and when it shows are written here once; the
    /// settings page is drawn from them (see <see cref="SettingsLayout"/>).
    /// </summary>
    public class PluginOptions : EditableOptionsBase
    {
        public const string PageDescription =
            "Finds a matching .srt subtitle file for each movie and episode that has no text subtitle in the languages you pick. " +
            "It runs once a day, shortly before the subtitle provider's daily download limit resets, and uses what's left of it. " +
            "Every download is checked against the video's speech before it's kept. No video file is ever changed.";

        public override string EditorTitle => "SubFinder";

        public override string EditorDescription => PageDescription;

        public int OptionsVersion { get; set; } = 1;

        // ---- Run

        [DisplayName("Test mode (nothing is downloaded)")]
        [Description("Each run only writes to its log which subtitle it WOULD download for each video. Searching is free, so nothing comes off the daily limit.")]
        public bool TestMode { get; set; } = true;

        [DisplayName("Libraries to search")]
        [Description("Only videos in the ticked libraries get subtitles.")]
        [EditMultilSelect]
        [SelectItemsSource("Libraries")]
        public string Libraries { get; set; } = string.Empty;

        [DisplayName("Only videos whose path contains")]
        [Description("Empty = everything. Several texts: separate them with ';', e.g. 'My Movie (2020); My Show'.")]
        public string OnlyPathContains { get; set; } = string.Empty;

        [DisplayName("Start by itself every day")]
        [Description("Starts a run shortly before the daily limit resets (see the Order and quota tab), so whatever is left of the day's downloads gets used.")]
        public bool AutoStart { get; set; } = true;

        [DisplayName("Install updates automatically")]
        [Description("Once a day, checks GitHub for a newer SubFinder release and installs it. It starts working when Emby restarts.")]
        public bool AutoUpdate { get; set; } = true;

        [DisplayName("...restart Emby to finish an update when nothing is playing")]
        [Description("Off: the update starts working the next time Emby restarts; the dashboard says a restart is needed.")]
        [VisibleCondition(nameof(AutoUpdate), SimpleCondition.IsTrue)]
        public bool RestartForUpdate { get; set; }

        [DisplayName("Update to beta versions")]
        [Description("Off: only normal releases are installed, and betas are skipped. On: the newest version is installed, beta or not. Turning it off later doesn't go back; the next normal release replaces the beta.")]
        public bool UpdateToBeta { get; set; }

        [DisplayName("Videos to ask about per run")]
        [Description("A run stops after asking the provider about this many videos, even with downloads left. 0 = no limit.")]
        [MinValue(0)]
        [MaxValue(100000)]
        public int SearchesPerRun { get; set; } = 200;

        [DisplayName("Keep run logs for (days)")]
        [Description("Older run logs are deleted when a run starts. The newest 30 are always kept, and never more than 2000.")]
        [MinValue(1)]
        [MaxValue(365)]
        public int KeepLogDays { get; set; } = 30;

        [DisplayName("Show in the server sidebar menu")]
        [Description("Adds SubFinder to the Server section of the sidebar. Takes effect after an Emby restart and Ctrl+F5.")]
        public bool ShowInSidebar { get; set; } = true;

        // ---- Account

        [DisplayName("Use SubFinder's own OpenSubtitles account")]
        [Description("Downloads with the account below first, and only uses Emby's account once this one has none left.")]
        public bool UseOwnAccount { get; set; }

        [DisplayName("OpenSubtitles API key")]
        [Description("From www.opensubtitles.com/en/consumers (the .com site; opensubtitles.org has no API keys): sign in, New consumer, copy its key. Saved on this server; never shown again or written to a log.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [Secret]
        public string OwnApiKey { get; set; } = string.Empty;

        [DisplayName("OpenSubtitles username")]
        [Description("Your opensubtitles.com username. Use an account other than the one Emby signs in with: the daily limit belongs to the account.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        public string OwnUserName { get; set; } = string.Empty;

        [DisplayName("OpenSubtitles password")]
        [Description("Saved on this server; never shown again or written to a log. Leave empty to keep the saved one.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [Secret]
        public string OwnPassword { get; set; } = string.Empty;

        [DisplayName("Daily limit of the own account, when it doesn't say")]
        [Description("OpenSubtitles normally says how many downloads are left; this is only used when it doesn't. 0 = no limit.")]
        [VisibleCondition(nameof(UseOwnAccount), SimpleCondition.IsTrue)]
        [MinValue(0)]
        [MaxValue(10000)]
        public int OwnDailyLimit { get; set; } = 20;

        [DisplayName("Fall back to Emby's subtitle search")]
        [Description("When the own account has no downloads left (or isn't set up), carry on with Emby's subtitle downloaders and the logins Emby has.")]
        public bool UseEmbyAccount { get; set; } = true;

        // ---- Matching

        [DisplayName("Languages to find")]
        [Description("A video gets a subtitle in each ticked language it has no text subtitle in.")]
        [EditMultilSelect]
        [SelectItemsSource("Languages")]
        public string WantedLanguages { get; set; } = "eng";

        [DisplayName("A text subtitle with no language counts for every language")]
        [Description("Such a subtitle is nearly always the film's own language, so the video is left alone.")]
        public bool UntaggedCounts { get; set; } = true;

        [DisplayName("A picture subtitle (PGS, DVD) counts too")]
        [Description("Off: a video with only a picture subtitle in the language still gets a text one.")]
        public bool PictureSubtitlesCount { get; set; }

        [DisplayName("Hash matches only")]
        [Description("Only download subtitles made for the exact file. Off: also ones found by IMDB/TMDB id and release name, checked against the speech.")]
        public bool HashOnly { get; set; }

        [DisplayName("Allow SDH subtitles")]
        [Description("Subtitles for the deaf and hard of hearing are taken when there is no regular one as good.")]
        public bool AllowHearingImpaired { get; set; } = true;

        [DisplayName("Allow machine-translated subtitles")]
        [Description("Off: subtitles marked as machine- or AI-translated are never downloaded.")]
        public bool AllowMachineTranslated { get; set; }

        [DisplayName("Downloads to try per video in one run")]
        [Description("When a download fails the checks, the next best is tried, up to this many. Each one comes off the daily limit.")]
        [MinValue(1)]
        [MaxValue(10)]
        public int DownloadsPerVideo { get; set; } = 10;

        [DisplayName("Check the timing against the video's speech")]
        [Description("Reads the video's audio (a minute or two per video) and checks the lines fall on speech. Off: only the language and length are checked.")]
        public bool CheckTiming { get; set; } = true;

        [DisplayName("Timing tolerance (milliseconds)")]
        [Description("A subtitle off by less than this is kept as it is; one off by more, by the same amount all the way through, is moved.")]
        [VisibleCondition(nameof(CheckTiming), SimpleCondition.IsTrue)]
        [MinValue(100)]
        [MaxValue(2000)]
        public int TimingToleranceMs { get; set; } = 300;

        [DisplayName("When the timing can't be measured")]
        [Description("Music, very little speech or too few lines give no clear answer.")]
        [VisibleCondition(nameof(CheckTiming), SimpleCondition.IsTrue)]
        public UnsureTiming UnsureTiming { get; set; } = UnsureTiming.KeepHashMatches;

        [DisplayName("Remove ads from downloaded subtitles")]
        [Description("Takes lines like \"Support us and become VIP member\" out before a subtitle is saved.")]
        public bool RemoveAds { get; set; } = true;

        // ---- Order and quota

        [DisplayName("Which first")]
        [Description("With about 20 downloads a day, the order decides which videos get a subtitle first.")]
        public OrderGroup OrderGroup { get; set; } = OrderGroup.Mixed;

        [DisplayName("In this order")]
        [Description("Within movies, within TV, or within each library.")]
        public OrderWithin OrderWithin { get; set; } = OrderWithin.NewestAdded;

        [DisplayName("Next episodes of shows being watched go first")]
        [Description("The 3 episodes after the last one somebody watched in the past 30 days, in each show.")]
        public bool NextUpFirst { get; set; }

        [DisplayName("Daily limit of Emby's account")]
        [Description("OpenSubtitles gives a free account 20 downloads a day. SubRemover's and AudioRemover's hash downloads count towards it. 0 = no limit.")]
        [MinValue(0)]
        [MaxValue(10000)]
        public int EmbyDailyLimit { get; set; } = 20;

        [DisplayName("Downloads to leave unused on Emby's account")]
        [Description("Kept back for subtitles you search for by hand in Emby.")]
        [MinValue(0)]
        [MaxValue(10000)]
        public int EmbyLeaveUnused { get; set; }

        [DisplayName("Start this many minutes before the limit resets")]
        [Description("The limit resets at midnight UTC. 60 = the run starts at 23:00 UTC.")]
        [VisibleCondition(nameof(AutoStart), SimpleCondition.IsTrue)]
        [MinValue(5)]
        [MaxValue(720)]
        public int MinutesBeforeReset { get; set; } = 60;

        [DisplayName("Time the start by the own account's reset instead")]
        [Description("Only matters if OpenSubtitles reports a reset time for the own account other than midnight UTC.")]
        [VisibleCondition(nameof(AutoStart), SimpleCondition.IsTrue)]
        public bool FollowOwnReset { get; set; }

        // ---- Errors

        [DisplayName("Stop trying a video after this many failed runs")]
        [Description("A video whose downloads all failed the checks (or were downloaded and couldn't be saved) this many runs in a row is skipped until you retry it or its file changes. 0 = never stop.")]
        [MinValue(0)]
        [MaxValue(100)]
        public int MaxFailedRuns { get; set; } = 2;

        [DisplayName("Try skipped videos again when no other video needs a download")]
        [Description("When a run has been through every video and still has downloads left for the day, it tries the videos skipped below again. A subtitle that failed the checks before is never downloaded again, so each try uses ones not tried yet.")]
        public bool RetryErrorsWhenDone { get; set; }

        [DisplayName("...downloads to try for each of them")]
        [Description("Each one comes off the daily limit.")]
        [VisibleCondition(nameof(RetryErrorsWhenDone), SimpleCondition.IsTrue)]
        [MinValue(1)]
        [MaxValue(10)]
        public int RetryErrorDownloads { get; set; } = 2;

        [DisplayName("Try every video on this list again after SubFinder updates")]
        [Description("The first run on a new SubFinder version forgets the list below, since the new version may choose or check subtitles better. A subtitle that failed the checks before is never downloaded again.")]
        public bool RetryAfterUpdate { get; set; } = true;

        [DisplayName("Ask again after this many days when nothing was on offer")]
        [Description("New subtitles get uploaded all the time. 0 = never ask again (until you retry it).")]
        [MinValue(0)]
        [MaxValue(3650)]
        public int RetryNothingDays { get; set; } = 30;

        public IEnumerable<string> WantedLanguageList() =>
            (WantedLanguages ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Languages.Normalize(l.Trim())).Where(l => l != "und").Distinct();

        public bool OwnAccountReady => UseOwnAccount && OpenSubtitlesSource.IsSetUp(OwnApiKey, OwnUserName, OwnPassword);
    }
}
