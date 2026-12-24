# folio

A terminal ebook reader with a library and reading tracking, on .NET 10.
It is a replacement for the `epy` + `epyl` pair: the same keys and the same interface, but
one application. The library and the reader run in one process, without curses or Python.

```
folio                 library
folio PATH            read a book (it is added to the library), then the library
folio URL             read a web page
folio 3               book no. 3 from the reading history (folio -r)
folio chapaev         the book from the history that best matches the pattern
folio --add D:\Books  watch a folder (recursively)
folio --folders       list of folders
folio -r              reading history
folio -d PATH         print the text of a book
folio --tracker       print the reading tracker
folio --export FILE   write all reading sessions to a CSV file
folio --config        list the configuration files
folio --import-epy    bring over the progress from epy / epyl again
```

Formats: EPUB (2 and 3), FB2, FB2.ZIP, MOBI, AZW, AZW3 (KF8), PDF, DOCX, DOC, Markdown, TXT, URL.

* **PDF**: folio puts the text into paragraphs that fit the window, joins split words, and removes page numbers and
  running titles. Columns, headings and lists are a guess, so a complex layout or a table can look wrong. The table of
  contents is the outline of the PDF. A scan has no text, so folio shows its pages as images.
* **DOCX**: headings, lists, tables (one line per row), bold / italic / underline, footnotes and images.
* **DOC** (Word 97-2003): the text, the headings and the tables. Save the file as DOCX to get the rest.
* **Markdown**: also tables, task lists and images from the same folder. Folio does not load images from the web.
* **TXT**: UTF-8, UTF-16, Western European and Cyrillic (Windows-1251, KOI8-R, DOS 866). Lines cut at a fixed width
  become paragraphs again, and lines such as "Chapter 1", "Kapitel 1" or "Глава 1" become headings.

A scan of the watched folders skips Markdown and TXT, because most of these files are not books. Open one by its
path (`folio notes.md`) and it goes into the library, or change `ScanIgnore` in `config.json`.

PDF uses the PdfPig library and Markdown uses Markdig. Folio parses everything else
with its own code: EPUB/FB2 — zip + XML, HTML — its own error-tolerant parser,
MOBI/AZW3 — its own PalmDOC/HUFF-CDIC decoder and KF8 assembly (without KindleUnpack).
Books with DRM do not open.

From a web page, folio shows only the article: no menus, cookie banners, share buttons, related links,
comments or footers (a small version of the scoring in Mozilla Readability). If it finds no article, it
shows the whole page. It does not run JavaScript, so a page that loads its text by script stays empty.

## Installation

```
cd src\Folio
dotnet pack -c Release -o ..\..\nupkg
dotnet tool install -g Folio.Reader --add-source ..\..\nupkg
folio
```

Update: `dotnet tool update -g Folio.Reader --add-source ..\..\nupkg` (after you
increase `<Version>` in `Folio.csproj`). Uninstall: `dotnet tool uninstall -g Folio.Reader`.

Or a self-contained exe that does not need .NET installed:
`dotnet publish src\Folio -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`.

## Moving from epy / epyl

On the first start, folio automatically takes the following from `~/.epy`:

* from `states.db` (epy) — history, progress, positions in books and bookmarks;
* from `library.db` (epyl) — folders, read/unread marks, hidden books and reading sessions;
* from `configuration.json` — settings and key bindings.

Folio only reads the epy files, and epy continues to work as before. Positions are transferred
in relative form (percentage of the chapter), because the text wraps into lines
a little differently than in epy.

## Library (`?` inside)

| Keys | Action |
| --- | --- |
| `j` `k` (with a count, `5j`) | down / up |
| `gg` `G` `12G` | first / last / book 12 |
| `Ctrl-d` `Ctrl-u` `Ctrl-f` `Ctrl-b` | half a page / a page |
| `H` `M` `L` | top / middle / bottom of the screen |
| `l` `o` `Enter` | open |
| `/` `n` `N` `Esc` | live search, next, previous, clear |
| `f` / `Tab` | filter: all → reading → unread → finished |
| `s` / `S` | sort (recent, title, author, progress, added) / reverse order |
| `i` | details panel |
| `c` | covers on / off |
| `t` | reading tracker: goal, streak, calendar, totals |
| `m` / `U` | finished / unread |
| `r` | set the total progress back to the current position |
| `R` | reset progress (with confirmation; bookmarks and sessions stay) |
| `dd` / `u` | remove from the list (progress is kept) / restore |
| `D` | delete the book: file to the Recycle Bin, progress and bookmarks deleted (with confirmation; sessions stay) |
| `a` / `Ctrl-r` | add a folder / rescan |
| `:` | `:q` `:add DIR` `:rmdir DIR` `:folders` `:rescan` `:sort NAME` `:filter NAME` `:N` `:import` `:export FILE` |
| `q` `ZZ` | quit |

## Reader (`?` inside)

The keys are the same as in epy: `j`/`k` line, `h`/`l`/space/arrows page, `Ctrl-d`/`Ctrl-u`
half a screen, `H`/`L` previous/next chapter, `g`/`G` start/end of the chapter, `t`
table of contents, `/` regular expression search (`n`/`N` continue through the book), `b`/`B`
bookmarks, `m`+digit / `` ` ``+digit set a mark / jump to it, `+`/`-`/`=` text width
(`60=` — exactly 60), `D` two columns, `c` color theme (`0c` `1c` `2c`, see `theme.json`), `s` progress on / off,
`o` open an image, `d` dictionary (sdcv/dict/wkdict), `!` read aloud, `M` metadata,
`q`/`Esc` back to the library. You can put a count before a command (`5j`, `3l`).

The top right corner shows two values. `total` is the furthest point that you reached, and it does not go down
when you go back. `now` is the current page. `r` sets the total to the current position, for example after a jump
with `G`. `R` resets both and goes to the start of the book (with confirmation; bookmarks and sessions stay).
The library and the tracker show the total. If the margin is too narrow, only the numbers are visible.

Commands are bound to physical keys, so they also work with a Russian or Belarusian keyboard layout.

Folio saves the position while you read, so a closed window or a crash does not lose it.
A book opens at its `total`. A finished book opens at the last position, so you can read it again.

## Covers

The details panel shows the cover with `▀` half blocks in 24-bit color (two pixels
per character), so no graphics protocols are necessary: it works in Windows Terminal,
conhost, Alacritty, and inside tmux/psmux. Folio extracts covers from the file in the background
and caches them in `~/.folio/covers`. Books without a cover get a "cloth binding" with the title.
To turn covers off: `"Covers": false` in `config.json` or `FOLIO_COVERS=0`. For 256 colors instead of
truecolor: `"Colors256": true` or `FOLIO_COLORS=256`.

## Languages

* Letters stored in two parts (`у` + breve, `u` + diaeresis) are joined, so Belarusian `ў`, `ё`, `й`
  and German `ü`, `ö`, `ä` display correctly and a search finds them.
* Soft hyphens are invisible. Where a word is split at one, folio shows a `-`, and a search still
  finds the whole word.
* `!` (read aloud, Windows) uses a voice for the language of the book if one is installed. Cyrillic text
  without such a voice gets a Russian voice.
* Characters typed with AltGr on a German keyboard work in searches and commands.

## Reading tracking

`t` in the library (or `folio --tracker`) shows today's reading against the daily goal, the streak,
totals for the week, month and year, a calendar, and the books in progress. The library header shows
today and the streak. A day counts for the streak when it reaches the goal, and today does not break
the streak until it is over. `folio --export FILE` writes all sessions as CSV for a spreadsheet.

* Everything is stored in `~/.folio/folio.db` (SQLite): books, positions, bookmarks, sessions, folders.
* A session is one opening of a book. A session shorter than 5 seconds (`MinSessionSeconds`) does not count.
* Time is counted by activity: a pause without key presses longer than `IdleMinutes` (10 minutes)
  does not count, so a book that you forgot to close does not add hours. Reading aloud always counts.
* A book is "finished" from 99 % (`FinishedThreshold`) or after `m`.
* "Time left" is the length of the remaining text divided by your reading speed: on this book after 10 minutes
  of reading, otherwise on all books, otherwise 200 words per minute. A jump, or a page that stays open for
  a long time, does not change the speed. The time appears after you open the book for the first time.

## Settings

Each topic has its own file in `~/.folio` (the `FOLIO_HOME` variable changes the path;
`folio --config` lists the files). Folio creates the files on the first start with all settings in
them, and reads them at the start of the program. If a file has an error, folio names the file
and stops. It does not overwrite that file.

A `config.json` from an older version is split into the new files automatically. The old file is kept as
`config.old.json`.

The reader settings of an older `config.json` move to `reader.json` automatically.

### `reader.json`: the reader

| Setting | Default | |
| --- | --- | --- |
| `DefaultTextWidth` | 80 | text width for a new book, and for the `=` key |
| `ParagraphGap` | true | an empty line between paragraphs |
| `ParagraphIndent` | 0 | spaces before the first line of a paragraph |
| `HeadingAlign` | Center | `Center` or `Left` |
| `ImagesInText` | true | images inside the text: sharp in WezTerm, half blocks elsewhere; off shows only `[IMAGE]` |
| `ChapterEnd` | `***` | text at the end of a chapter, `""` — nothing |
| `StartWithDoubleSpread` | false | start with two columns |
| `SpreadMargin` / `SpreadGap` | 10 / 7 | empty columns at the edges / between the two columns |
| `SeamlessBetweenChapters` | true | scroll through the whole book as one text; false stops at the end of each chapter |
| `PageOverlap` | 0 | lines of the old page that stay visible after a page turn |
| `ShowProgressIndicator` | true | total and current progress in the reader |
| `AutosaveSeconds` | 30 | how often the position is saved while you read |
| `DefaultViewer`, `DictionaryClient` | auto | programs for images and the dictionary |
| `PreferredTTSEngine`, `TTSEngineArgs` | | `sapi` (Windows), `espeak-ng`, `espeak`, `mimic`, `pico2wave` |

For a page like in a printed book, set `"ParagraphGap": false` and `"ParagraphIndent": 3`.

### `config.json`: library and terminal

| Setting | Default | |
| --- | --- | --- |
| `LibraryFilter` | all | `all`, `reading`, `unread`, `finished` |
| `LibrarySort` / `LibraryReverseSort` | recent / false | `recent`, `title`, `author`, `progress`, `added` |
| `ShowDetails` / `DetailsWidth` | true / 42 | the details panel |
| `Covers` / `CoverHeight` | true / 16 | covers in the details panel |
| `RescanOnStart` | true | look for new books in the watched folders |
| `ScanIgnore` | txt, md, markdown | file types that a scan of the folders skips |
| `Colors256` | false | 256 colors instead of truecolor |

### `theme.json`: colors

A color is `"default"` (from the terminal), a number from 0 to 255 (xterm palette) or `"#rrggbb"`.
`Reader` is a list of themes, and `c` cycles through them. You can change them and add new ones.
`Start` is the name of the theme to start with. `Library` has the colors of the library.

| Reader color | |
| --- | --- |
| `Foreground`, `Background`, `Heading` | the text |
| `SelectionForeground` / `SelectionBackground` | the selected row of a list, the current search result |
| `StatusForeground` / `StatusBackground` | messages and prompts in the bottom row |
| `CodeForeground`, `CodeBackground`, `CodeComment`, `CodeString`, `CodeKeyword` | code |

`Library` also has `SelectionForeground` / `SelectionBackground`. If both colors of a selection or a status are
`"default"`, folio reverses the colors of the text.

Folio fills the `Code` colors that you do not set, and writes them into the file. The background is a little lighter
than `Background` for a dark theme and a little darker for a light one, and the text colors are readable on it. If you
change `Background` later, remove the `Code` lines to get new ones. The `default` theme cannot know the background of
the terminal, so its code is light text on dark gray (`"#3b3b3b"`), which is also readable on a light terminal.
A `CodeBackground` of `"default"` shows code without its own background.

```json
{
  "Start": "sepia",
  "Reader": [
    { "Name": "default" },
    { "Name": "sepia", "Foreground": "#5b4636", "Background": "#f4ecd8", "Heading": "#8b2500", "CodeBackground": "#e6dcc3" }
  ]
}
```

### `keys.json`: key bindings

The file lists every action of folio with all its keys. To add a key, write it after the others, separated by a space:

```json
{
  "Reader": { "ScrollDown": "j <Down> <C-n>", "BeginningOfCh": "gg <Home>" },
  "Library": { "Sort": "s gs" }
}
```

| Section | Where |
| --- | --- |
| `Reader` | an open book; the names are the same as in `Keymap` in epy |
| `Library` | the list of books |
| `Windows` | delete in the bookmarks, and yes / no in questions |
| `Prompt` | the line where you type a search or a name |

* A key is a character (`j`), a name (`<Space>`, `<Enter>`, `<Esc>`, `<Tab>`, `<S-Tab>`, `<BS>`, `<Del>`, `<Ins>`, `<Up>`,
  `<Down>`, `<Left>`, `<Right>`, `<PgUp>`, `<PgDn>`, `<Home>`, `<End>`, `<F1>` to `<F12>`) or Ctrl with a letter (`<C-d>`).
* `gg` is two keys, one after the other. This works in `Reader` and `Library`.
* Your key wins if it is also a default key of another action. `""` switches an action off.
* A binding cannot start with a digit, because digits are counts (`5j`).
* You can always leave: without a key, `Quit` and `Cancel` use `<C-c>`, and `Accept` uses `<Enter>`.
* If a key name is wrong, folio names it and stops.

A file from an older version gets the missing actions and keys at the next start. Your own keys stay.

### `tracker.json`: goals and time tracking

| Setting | Default | |
| --- | --- | --- |
| `DailyGoalMinutes` | 20 | 0 — no goal, any reading keeps the streak |
| `YearlyGoalBooks` | 0 | books to finish per year, 0 — no goal |
| `WeekStart` | Monday | first day of the week |
| `CalendarWeeks` | 26 | length of the calendar, up to 53 |
| `IdleMinutes` | 10 | idle threshold for time tracking |
| `MinSessionSeconds` | 5 | shorter sessions are not recorded |
| `FinishedThreshold` | 0.99 | progress from which a book is finished |

## Differences from epy

* There is no mouse support (`MouseSupport`) and no page turn animation (`PageScrollAnimation`;
  epy on Windows also turns it off).
* `R` in the reader resets the progress. `q` returns to the full library, not to a small history list.
* Empty lines between paragraphs are not duplicated, `<br>` inside a paragraph is a line break
  without an empty line, FB2 poems are shown in stanzas, `x²`/`H₂O` use Unicode superscripts and subscripts.
* If a search finds nothing up to the end of the book, the position returns to where the search started.

## Structure

```
src/Folio/
  Program.cs            CLI and the library ↔ reader loop
  Tui/                  terminal (VT, alt screen, input), screen buffer with frame diff, input line
  Text/                 HTML tokenizer, document model, line wrapping, character width
  Formats/              EPUB, FB2, URL, MOBI/AZW/AZW3 (Formats/Mobi)
  Reading/              reader, windows (contents, bookmarks, help), dictionary / images / TTS
  Browser/              library, covers, tracker window
  Data/                 SQLite storage, config files, tracker, import from epy
```
