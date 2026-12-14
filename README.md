# Emby.SubFinder

> **SubFinder now continues in [SubTools](https://github.com/Snake98bm/Emby.Subremover)** (formerly SubRemover), as its **Find subtitles** page, from SubTools 1.3.0. SubTools reads SubFinder's settings, OpenSubtitles account, download record and Errors list, so nothing needs setting up again. SubFinder 1.1.0 steps aside by itself once SubTools 1.3.0 or later is installed: it stops starting runs, and you can uninstall it. New work happens in SubTools.

An Emby Server plugin that finds a matching **.srt subtitle file** for each movie and episode that has no text subtitle in the languages you pick. It works within the subtitle provider's daily download limit, checks every download against the video before keeping it, and never changes a video file.

It's a companion to [SubRemover](https://github.com/Snake98bm/Emby.Subremover) and [AudioRemover](https://github.com/Snake98bm/Emby.AudioRemover) and reuses SubRemover's subtitle checks.

## Features

- **Runs once a day, just before the limit resets.** OpenSubtitles gives an account a number of downloads a day (20 on a free account) and resets the count at midnight UTC. SubFinder starts 60 minutes before that (you can change it) and uses whatever Emby and your other plugins left over. The time is kept in UTC, so it doesn't move when the clocks change.
- **Test mode (on by default).** Searches as usual and logs which subtitle it *would* download for each video and why. Searching is free, so nothing comes off the limit.
- **Its own account first, Emby's as the fallback.** Optionally give SubFinder its own OpenSubtitles account (API key, username and password). It uses that account's downloads first and, when they run out, carries on with Emby's subtitle search and the logins Emby has, in the middle of a run if need be. Each account's downloads are tracked on their own.
- **Picks the best candidate before spending a download.** A hash match (made for the exact file) goes first; then the release name closest to the video's file name (same group, source and cut; a file named only by its title doesn't count the cut either way) and a running time in the uploader's notes that matches the video's; then downloads and rating. Subtitles named for another title, year or episode are left out.
- **Checks every download**, the way SubRemover checks subtitle files:
  - *Language*: the text must read as the language asked for (and an English one mustn't be garbled machine translation).
  - *Length*: the last line mustn't come well after the end of the video, or stop before half of it.
  - *Timing*: the lines must fall on the speech in the video's audio. A subtitle off by the same amount all the way through is moved and kept. One that drifts (another cut or frame rate) is rejected.
- **Never downloads a bad copy twice.** Every download is written to `SubFinder.downloads.json` with its result. A rejected subtitle is left out of every later search for that video, by its number or its release name, and the same file under another name is recognised by its text.
- **Processing order.** Movies first, TV first, mixed, or library by library; newest added, oldest added, newest release or A to Z. Optionally the next episodes of shows somebody is watching go first.
- **Successes tab.** Every subtitle kept: how it matched, which account, what the timing check found. Tick some and click **Remove and try another** to delete them and block them.
- **Errors tab.** Videos whose downloads all failed the checks (skipped after 2 failed runs, until you retry them or the file changes), videos a subtitle couldn't be saved next to (see below) and videos with nothing on offer (asked about again after 30 days). **Retry now** or **Retry on next run**. From 1.0.5, optionally: once a run has been through every video and still has downloads left, the skipped videos get another set number of downloads each (never a subtitle already rejected for them). From 1.0.8, the first run after SubFinder updates itself tries every video on the Errors tab again (on by default; never a subtitle already rejected for them).
- **Doesn't spend a download it can't save.** Before SubFinder downloads with its own account it makes sure a file can be written next to the video. If the folder is read-only or full, nothing is downloaded, the video is listed on the Errors tab under *Couldn't be saved*, and it's picked up again by itself once the folder can be written.
- **A slow provider doesn't end a run.** When OpenSubtitles doesn't answer in time or can't be reached, the video waits for the next run. An account is only left alone for the rest of a run after three failures in a row, or when its key or sign-in is turned down.
- **Updates itself** (from 1.0.2): once a day it checks this repository's [Releases](../../releases) for a newer version, downloads the DLL, checks its size, SHA-256, name and version, and puts it in place of the old one in Emby's `plugins` folder. It starts working when Emby restarts; turn on *restart Emby to finish an update when nothing is playing* to have SubFinder restart Emby once nobody is watching and no task is running. The **Updates** part of the **Run** tab shows the status and has **Check for updates now** and **Install now**. Turn *Install updates automatically* off to only be told about new versions. Versions before 1.0.2 don't have this: install the newest release by hand once.
- **Logs.** One `subfinder-….txt` per run (kept for 30 days, the newest 30 always; setting **Keep run logs for (days)**), plus `subfinder-successes.log` and `subfinder-failures.log` across runs.
- Its own settings page with tabs (**Run**, **Account**, **Matching**, **Order and quota**, **Successes**, **Errors**, **Logs**), each explaining its settings at the bottom, and an entry in the server sidebar.

## Install

1. Download `Emby.SubFinder.dll` from the [Releases](../../releases) page, or build it yourself (below).
2. Stop Emby Server and copy the DLL into Emby's `plugins` folder:

   | System | Plugins folder |
   |---|---|
   | Windows | `%AppData%\Emby-Server\programdata\plugins` |
   | Linux | `/var/lib/emby/plugins` |
   | Docker (emby/embyserver, linuxserver/emby) | `/config/plugins` inside the container |

3. Start Emby and press **Ctrl+F5** in your browser so the menus reload.
4. Go to **Settings → Plugins → SubFinder** (or **SubFinder** in the **Server** section of the sidebar). On the **Run** tab pick your libraries and leave **Test mode** on; on the **Matching** tab pick your languages. Click **Save**.
5. Click **Run now** and read the log on the **Logs** tab.
6. When the log looks right, turn Test mode off. The next run downloads within today's limit.

You need a subtitle downloader set up in Emby (the built-in Open Subtitles plugin with your login), or SubFinder's own account on the **Account** tab, or both.

## The own account

The API key comes from opensubtitles.com: your profile → API consumers. The key, username and password are saved in `SubFinder.json` in Emby's plugin settings folder, the way Emby's own Open Subtitles plugin saves its login. They're never written to a log and never sent back to the settings page.

The daily limit belongs to the account, so the own account only adds downloads if it's a different account from the one Emby signs in with. Check OpenSubtitles' terms about having a second account.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Then, in PowerShell from this folder:

```powershell
.\build.ps1            # build + run tests + make artifacts\Emby.SubFinder-<version>.zip
.\build.ps1 test       # just run the tests
```

A version tag (`v1.0.0`) pushed to GitHub builds the DLL and publishes it as a release.
