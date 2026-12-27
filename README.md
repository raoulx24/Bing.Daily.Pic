# Bing Daily

Bing shows a lovely picture every day. Then tomorrow comes and it's gone.
This little Windows app lets you keep the ones you like.

It also knows that different countries often get different pictures, so you can peek at what Japan or Brazil got while you were looking at a reindeer.

## What it does

- **Daily**: see what each country showed on each of the last 15 days (older ones are in the Archive). Save the good ones (`S`), reject the others (`R`).
- **Download many**: an overview of how much is missing in each month since 2010. Select some months, a year or everything, and look at the missing pictures first or download them right away. There's an undo, which sends the last download to the recycle bin.
- **Archive**: browse a country by month. There is a dot for each different picture of a day: filled if you have it, hollow if not, crossed if rejected, and with a line below for the chosen country. Point at the day to see them all.
- **Collection**: everything you've saved (or rejected).
- **Names**: give pictures with foreign captions an English name. It first looks for Bing's own English title, and can use Azure Translator for the rest (optional, bring your own key).

It tries hard not to save the same photo twice, even when it shows up in another country or cropped differently. When it isn't sure, it asks you.

## Shortcuts

| Keys | Does |
| --- | --- |
| `Ctrl+1` … `Ctrl+4` | Daily, Archive, Collection, Names |
| `Left` / `Right` | Older / newer day |
| `Page Down` / `Page Up` | Older / newer month |
| `S` | Save |
| `R` | Reject (or undo that) |
| `Ctrl+F` | Search |
| `F5` | Reload |
| `Esc` | Back or close |

## Running it

You need Windows 10 (version 2004) or newer, on x64, and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/BingDaily.App
```

And the tests:

```powershell
dotnet test src/BingDaily.Core.Tests
```

## Where things live

| What | Where |
| --- | --- |
| Your pictures | `Pictures\Bing.Daily` |
| Backups of the history | `%USERPROFILE%\Bing.Daily.Backup` |
| History, settings, cache | `%LOCALAPPDATA%\Bing.Daily` |

Files are named like `2026.12.25 GB.Reindeer in Lapland, Finland.jpg`, so they still make sense without the app.

The database stays out of the pictures folder on purpose: syncing a live database is a good way to break it.

Want to try things without touching your real history? Point the `BING_DAILY_DATA` environment variable somewhere else. It moves the history, settings and cache.

## What's in the box

- `src/BingDaily.App`: the app (WinUI 3)
- `src/BingDaily.Core`: everything that isn't a button
- `src/BingDaily.Core.Tests`: the tests
- the other folders: the old WinForms app, where this all started

## Thanks, and the small print

Recent pictures come from Bing's own (unofficial) feed, which only goes back about two weeks. Older ones come from the [Bing Wallpaper Archive](https://bing.npanuhin.me), and those of other countries from before April 2024 from [Peapix](https://peapix.com). Not every country goes back to 2010: France starts in 2011, India in 2018, Spain in 2019, Italy and Brazil in 2022, and the global picture in 2024. Pictures from before 2017 are small, because Bing's were.

This is a personal project, not affiliated with Microsoft. The pictures belong to their photographers, agencies and owners, so enjoy them on your desktop, not in your ad campaign.
