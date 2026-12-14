using System.Collections.Generic;
using System.Linq;

namespace Emby.SubFinder
{
    /// <summary>
    /// The Help at the bottom of each settings tab: the full explanation of each setting on that tab, in tab order. The
    /// settings themselves only carry a one-line description.
    /// </summary>
    internal static class SettingsHelp
    {
        internal static readonly (SettingsTabId Tab, string Setting, string Text)[] Entries =
        {
            (SettingsTabId.Run, "Run now",
                "Saves your settings and starts a run. It follows the same daily budget as the run that starts by itself: it downloads " +
                "only what's left of today's limit. The status under the button shows progress, and the log appears on the Logs tab."),
            (SettingsTabId.Run, "Test mode (nothing is downloaded)",
                "Each run searches as usual and writes to its log which subtitle it would download for each video, and why that one. " +
                "Searching is free, so nothing comes off the daily limit and nothing is saved or recorded. Leave it on for your first " +
                "run and turn it off when the log looks right."),
            (SettingsTabId.Run, "Libraries to search",
                "Only videos in the ticked libraries get subtitles."),
            (SettingsTabId.Run, "Only videos whose path contains",
                "Only videos whose full path contains this text are looked at; capitals don't matter. For several, separate them with " +
                "';' (not commas, titles contain those): 'My Movie (2020); My Show'. Leave empty for everything."),
            (SettingsTabId.Run, "Start by itself every day",
                "OpenSubtitles gives each account a number of downloads a day and resets the count at midnight UTC. SubFinder starts " +
                "shortly before that (60 minutes, unless you change it on the Order and quota tab), so it uses what Emby and your other " +
                "plugins left over that day and wastes nothing. The time is kept in UTC, so it doesn't move when the clocks change. " +
                "If Emby was off at the start time, the run starts when Emby is back, as long as that's before the reset."),
            (SettingsTabId.Run, "Check for updates now",
                "Asks GitHub for SubFinder's newest release. If it's newer and 'Install updates automatically' is on, it's installed. " +
                "Install now installs it either way. The check also runs by itself once a day at 4:30 AM; to change the time, go to " +
                "Scheduled Tasks > SubFinder > Check for SubFinder updates."),
            (SettingsTabId.Run, "Install updates automatically",
                "Once a day SubFinder asks GitHub (github.com/" + Core.GitHubReleaseSource.Repository + ") for its newest release. " +
                "If that's newer than the one running, its DLL is downloaded and checked: the size and SHA-256 GitHub lists, and " +
                "that it really is SubFinder with that version. Then it takes the place of the current DLL in Emby's plugins " +
                "folder. Emby only loads plugins when it starts, so the new version starts working at the next restart, and the " +
                "dashboard says a restart is needed. A copy of the DLL it replaced is kept in the plugins' configuration folder, " +
                "under subfinder-update/previous. Off: the daily check only says here that a new version is out."),
            (SettingsTabId.Run, "...restart Emby to finish an update when nothing is playing",
                "After installing an update, restarts Emby once nobody is watching, no SubFinder run or other scheduled task is " +
                "going and no Live TV recording is in progress. It waits up to 4 hours, otherwise the update waits for the next " +
                "restart. Emby is restarted only once for each release. Some setups (some Linux services and Docker) can't restart " +
                "Emby from inside; restart it yourself there."),
            (SettingsTabId.Run, "Update to beta versions",
                "Beta versions carry the newest changes before they are a normal release. On GitHub they are marked Pre-release, " +
                "and their version has -beta (1.1.0-beta.1); a running beta says (beta) after its version at the top of this page. " +
                "Off (the default): the daily check and Install now only look at normal releases, so a beta is never installed. " +
                "On: the newest version is installed, beta or not; when the normal release of that version comes out, it replaces " +
                "the beta. Turning it off doesn't go back to an older version: the beta stays until a newer normal release."),
            (SettingsTabId.Run, "Videos to ask about per run",
                "Searching costs nothing, but providers turn away programs that ask too much. A run stops after asking about this many " +
                "videos; the next run carries on with the ones after them, because a video with nothing on offer isn't asked about " +
                "again for a while (Errors tab)."),

            (SettingsTabId.Account, "Use SubFinder's own OpenSubtitles account",
                "With this on, SubFinder talks to OpenSubtitles itself, with the account below, and uses that account's downloads " +
                "first. When they're gone it carries on with Emby's subtitle search, in the middle of a run if need be. The daily limit " +
                "belongs to the account, so use an account other than the one Emby signs in with; the same account on both sides would " +
                "share one limit. Check OpenSubtitles' terms about having a second account."),
            (SettingsTabId.Account, "API key, username and password",
                "The API key comes from opensubtitles.com, not the older opensubtitles.org, which has no API keys: sign in at " +
                "www.opensubtitles.com, open www.opensubtitles.com/en/consumers (your profile, API consumers) and create a new consumer " +
                "with any name. The username and password are the ones for that .com site. You type all three in here " +
                "yourself. They're saved in SubFinder.json in Emby's plugin settings folder on this server, the way Emby's own " +
                "OpenSubtitles plugin saves its login. They're never written to a log and never sent back to this page: the boxes show " +
                "'saved' instead. Leave a box empty to keep what's saved."),
            (SettingsTabId.Account, "Test sign-in",
                "Saves the settings, signs in and shows how many downloads the account has left today and when they reset. Uses no download."),
            (SettingsTabId.Account, "Fall back to Emby's subtitle search",
                "Emby's subtitle search uses the downloaders installed in Emby (Open Subtitles and any others) with the logins Emby has. " +
                "Emby doesn't say how many downloads are left, so SubFinder counts its own, adds SubRemover's and AudioRemover's hash " +
                "downloads, and stops at the provider's first refusal. Turn this off to use only the own account."),

            (SettingsTabId.Matching, "Languages to find",
                "A video gets a search when it has no text subtitle, inside the video or as a file next to it, in a ticked language. " +
                "A forced subtitle (only the foreign parts) doesn't count as having one."),
            (SettingsTabId.Matching, "How a subtitle is chosen",
                "Searching is free and only a download uses the limit, so everything on offer is put in order first. A hash match (made " +
                "for this exact file) always goes first. Then the subtitle whose release name is closest to the video's file name: the " +
                "same release group, the same source (Blu-ray, WEB, HDTV) and the same cut (extended, director's, unrated) count for a " +
                "lot, another source or cut counts against (a file name that is just the title doesn't say which cut it is, so the cut " +
                "doesn't count either way). When the uploader's notes give the running time of their copy, the same running time as the " +
                "video counts for a lot and a quite different one counts against. Then how often it was downloaded and how it was rated. Subtitles named for " +
                "another title, year or episode are left out, and so are forced ones. The run log gives each choice's score and what it's made of."),
            (SettingsTabId.Matching, "Checks on each download",
                "Every download is checked before it stays, the way SubRemover checks subtitle files. Language: the text must read as " +
                "the language asked for, and an English one mustn't be garbled machine translation. Length: its last line mustn't come " +
                "well after the end of the video, or stop before half of it. Timing: the lines must fall on the speech in the video's " +
                "audio. A subtitle that is off by the same amount all the way through is moved and kept. One whose start, middle and end " +
                "are off by different amounts was made for another cut or frame rate and is rejected."),
            (SettingsTabId.Matching, "Rejected downloads are never downloaded again",
                "Every download is written to SubFinder.downloads.json with its result. A subtitle rejected for a video (or removed on " +
                "the Successes tab) is left out of every later search for that video, under the same number or the same release name. " +
                "If the same file turns up again under another name, it's recognised by its text after one download and blocked too."),
            (SettingsTabId.Matching, "When the timing can't be measured",
                "A video with little speech, loud music or very few subtitle lines gives no clear answer. A hash match was made for " +
                "this file, so it's safe to keep; anything else is a guess. Recommended keeps hash matches and rejects the rest."),

            (SettingsTabId.Order, "Processing order",
                "The run goes through the videos in this order and stops when the day's downloads are used up, so with about 20 " +
                "downloads a day the order decides which videos get a subtitle this month. 'Which first' puts movies or TV first, or " +
                "goes library by library in the order the libraries are listed on the Run tab. 'In this order' sorts inside each of " +
                "those. Videos already looked at with nothing to show for it are skipped for a while, so each run gets further down the list."),
            (SettingsTabId.Order, "Next episodes of shows being watched go first",
                "Looks at the episodes anybody watched in the past 30 days and puts the next 3 episodes of each of those shows at the " +
                "front, before everything else."),
            (SettingsTabId.Order, "Daily quota",
                "Each account has its own limit and is tracked on its own. The own account is asked what it has left before each run " +
                "and after each download. Emby's account is counted: its daily limit, less what SubFinder, SubRemover and AudioRemover " +
                "downloaded since midnight UTC, less the downloads to leave unused. Downloads Emby makes by itself aren't counted " +
                "anywhere, so the provider's first refusal ends that account's part of the run and the videos left wait for the next day."),

            (SettingsTabId.Successes, "Successes",
                "Every subtitle SubFinder kept: the video, the language, how it was matched (hash, ID or name), which account " +
                "downloaded it, what the timing check found and whether it was moved to fit. 'Remove and try another' deletes the " +
                "ticked subtitle files and marks them as bad, so the next run downloads a different one for those videos."),

            (SettingsTabId.Errors, "Errors",
                "Videos that still have no subtitle after SubFinder tried. 'Downloads failed the checks': every download for it was " +
                "rejected; after the number of runs you set, it's skipped until you retry it or its file changes. 'Couldn't be saved': " +
                "a subtitle can't be written next to the video, because the folder is read-only or full. SubFinder finds that out " +
                "before it downloads, so no download is used, and it carries on by itself once a file can be saved there. " +
                "'Nothing on offer': no source had a usable subtitle; it's asked about again after the number of days you set. " +
                "'Try skipped videos again when no other video needs a download': once a run has been through every video and " +
                "still has downloads left, the videos skipped for failing the checks get that many more downloads each. A subtitle " +
                "rejected for a video before is never downloaded for it again, so each try is a new one. " +
                "'Try every video on this list again after SubFinder updates' (on by default): the first run on a new version " +
                "forgets the whole list, the way Retry on next run does, so a better way of choosing or checking gets a go at them. " +
                "Retry now runs just the ticked videos, within today's budget. Retry on next run only forgets their failures."),

            (SettingsTabId.Logs, "Logs",
                "Each run writes its own subfinder-….txt log in Emby's log folder; logs are kept for the days set in 'Keep run logs for (days)' (30), and the newest 30 always. subfinder-successes.log and " +
                "subfinder-failures.log (on the Successes and Errors tabs) run across all runs.")
        };

        internal static IEnumerable<(string Setting, string Text)> For(SettingsTabId tab) =>
            Entries.Where(e => e.Tab == tab).Select(e => (e.Setting, e.Text));
    }
}
