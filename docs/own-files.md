# Your Files

Music files of the listener's own (MP3, M4A, FLAC and others) as songs in Songless, next to the services' songs. This page
is the contract for all apps: the core has it twice (`Sources/SonglessLogic/Own/`, `windows/src/OpenMusic.Core/Library/Own/`),
and both read the same cases (`Tests/SonglessLogicTests/Fixtures/own-*.json`, listed [at the end](#the-test-cases)).

What never changes:

- **A file is only read.** Songless never writes to one, renames it or deletes it. The only files it deletes are copies it
  made itself on the iPhone, and it asks before.
- **A path never leaves the device**, and neither does a file: not in a song, a playlist, the hub, a backup or a `.songless`
  file. The log has at most a song's id and its file's ending. Names do in one case: where the tags have no title, artist or
  album, these come [from the file's and the folder's name](#names-from-the-file) and go wherever a song's title goes, to the
  services' search and LRCLIB with Look Up Online, to the hub, into shared playlists.
- **Copy protection is recognized and refused**, never worked around.
- An own song leaves a playlist only when a listener took it out ([below](#playlists-and-older-versions)).

## The song

`provider` is `local` and the id `local:<40 hex digits>`. `ProviderID.allCases` (`ProviderIdExtensions.All` in C#) stays the
three services; `everySource` has `local` too. Code that branches on the service needs a case for `local`: C# doesn't say
when one is missing, and what falls through is called SoundCloud.

- `title`, `artists`, `album` and `duration` come from the file, `duration` always from its sound.
- `artwork` starts with `songless-own://cover/<the 40 digits>`, which each app's picture loader answers from the device, and
  has the match's web picture behind it. Only http and https addresses go to the hub or anywhere else, so each song of
  `local` that comes in gets its own address in front again (`OwnCover.received`).
- `extra["own.link"]` is the match, `<service>:<id>`: what a device that knows nothing else about the song falls back on.

## The id

`OwnPrint.of`: SHA-256 over the text `songless-own-1` and a line feed, the length of the sound as 8 bytes (highest first), and the
sound: all of it up to 327680 bytes, else five pieces of 65536 bytes that start at `(length - 65536) * k / 4` for k from 0
to 4 (whole numbers). The first 40 hex digits, lowercase.

| File | The sound |
| --- | --- |
| MP3, AAC (ADTS) | behind every ID3v2 block at the front; before Lyrics3, APE (with its header) and ID3v1 at the end |
| M4A, MP4 | what is in the `mdat` boxes, one after the other |
| FLAC | behind the last metadata block |
| WAV, AIFF | what is in `data` (`SSND`, with its first 8 bytes) |
| Ogg, Opus, WMA, WebM, MKA | the whole file |

So the id stays when tags are edited or the file is renamed, moved or copied to another device. A size in the file that is
larger than what is left ends at the end of the file. An encoder's own frame at the front (Xing, Info, VBRI) and bytes before
the first frame belong to the sound.

`print` is what the file's sound is now, `id` what it was when the song came in. They differ only after the tags of an Ogg,
WMA or WebM file were edited.

## Reading files

`OwnFacts.read(bytes, fileExtension)`. What is inside decides; the ending counts only for `.m4p`, `.aax` and `.aa` (any case),
which are refused as protected without a look. In this order: protected, damaged or unsupported, then the tags.

| Format | `format` | Tags | Length, rate, channels |
| --- | --- | --- | --- |
| MP3 | `mp3` | ID3v2.2, 2.3, 2.4; ID3v1 only without an ID3v2 | frames times samples a frame: as many as Xing, Info or VBRI say, else counted |
| AAC in ADTS | `aac` | the same | frames of 1024 samples |
| M4A, MP4 | `m4a`, `alac` | `ilst`: `©nam ©ART aART ©alb trkn disk ©day covr ©lyr` | `mvhd`; 0 there: the fragments' samples added up (`trun`, else `tfhd`, else `trex`), by the track's `mdhd` |
| FLAC | `flac` | Vorbis comments, picture blocks. An ID3v2 in front is skipped, not read | `STREAMINFO` |
| Ogg | `ogg`, `opus` | Vorbis comments | the granule of the last page of the first stream; Opus: less the samples skipped at the start, at 48000 whatever the header says |
| WAV | `wav` | `LIST/INFO`, then what `id3 ` has beyond that | `fmt ` and the size of `data`: rate times block, for packed kinds the header's bytes a second |
| AIFF, AIFC | `aiff` | `NAME` and `AUTH`, then what `ID3 ` has beyond that | `COMM` |
| WMA | `wma` | title, author, `WM/AlbumTitle` | the file properties: play time less preroll |
| WebM, Matroska | `webm`, `mka` | none | `Duration` times `TimecodeScale`, the first sound track's rate and channels; a broken element ends its list, all ones is a size that isn't known |

`kbps` is the sound's bytes times 8 by the seconds by 1000, rounded.

- **MP3 frames.** A frame counts when it is whole and either another one follows right behind it or the sound ends there; until the first such
  frame the reader goes on byte by byte. An Xing, Info or VBRI frame isn't counted itself. Its number of frames is believed.
- **ID3v2.** Several blocks at the front: a later one only fills what the earlier don't have. Frames that are compressed or
  encrypted are left out, the ones behind them read; unsynchronisation (whole tag or single frames), an extended header, a footer and a
  data length are understood. Frame sizes in 2.4 are 7 bits a byte; when that doesn't lead to another frame or the tag's end, but plain
  numbers do, they are plain (an old iTunes wrote them so).
- **ID3v1** counts only when no ID3v2 block could be read. APE and Lyrics3 are recognized, so that they aren't sound, and not read.
- **Text.** UTF-8, UTF-16 with a mark (2.4 also without: high byte first), Latin-1; Latin-1 that is valid UTF-8 is UTF-8, each of several values by
  itself. In a name every white space character of Unicode becomes one space (a line break of two too; U+00A0 stays), control characters go, then spaces at both ends;
  at most 500 characters stay. Half a character and U+FFFE become U+FFFD. Names of Vorbis comments count in any case.
- **Artists.** Several only from fields that hold several: ID3v2.4 with zero bytes, several `ARTIST`, several values in `©ART`. "&" and "feat."
  stay as they are. Before 2.4 a zero byte ends the text.
- **Numbers.** `3/12` is 3. The year is the first four digits of the date. An ISRC keeps only the letters and digits of ASCII and is capital.
- **Tags that say nothing** ("Track 01", "Unknown Artist") count as not there; the list is in `own-names.json`, `placeholders`.
- **"Artist - " at the front of a title** that comes from a tag stays (AGENTS.md).
- **Picture**: the front cover, else the first. An address instead of a picture isn't one. `covr`: the first.
- **Lyrics**: `text` without times, `timedText` as LRC. `USLT`, `©lyr`, `LYRICS`, `UNSYNCEDLYRICS` and `SYNCEDLYRICS` are timed when their first line begins with
  `[mm:ss` (lines like `[ar:…]`, `[Chorus]` or `[#…` in front don't count); line ends are `\n`. `SYLT` (only with times in ms) becomes LRC with hundredths: a line begins at the first piece and at each piece that starts with a line break.

**Refused** (`problem`), and never broken by tags:

- `protected`: in an MP4 a sample entry `drms`, `drmi` or `enca`, or a box `sinf`; in a WMA one of the three encryption objects, also an empty one.
- `unsupported`: a format that is recognized but not one of the above, or one with a video track (a cover picture isn't one).
- `damaged`: no sound can be found, its length is 0, or the headers it needs are cut off. The app says `unsupported` too when this device can't
  decode a second of it, and `cloud`, `noAccess` or missing for what it finds out before reading.

**Limits**, so that a broken or hostile file costs nothing: a size is checked against the file (and its parent) before anything is read
or allocated. The tags at most 32 MiB, a picture 12 MiB, lyrics 512 KiB: larger ones are left out, the rest is read. 10,000 boxes, blocks or frames
of a tag (sound frames don't count), then the file is `damaged` when its sound wasn't found by then; 100 tags at the end of an MP3, 100 artists; boxes at most 16 deep, deeper ones are skipped. Broken tags are no tags.

## Names from the file

When the tags don't have a title or an artist, `OwnNames.guess` takes them from the file's name, and the song is `guessed`. The steps are in
`own-names.json`, `aboutGuess`: ending, underscores, a leading number, then "Artist - Title" by the rule playlist files have (`SplitName`).
A number of two digits without a separator only goes when at least two other files in the folder begin the same way. A tag goes before a guess, field by field.

The folder's name is the album only when no file in it has one, and not for the folder the listener chose nor for one called CD 1 or Disc 2.

**Albums** (`OwnShelves`, `own-albums.json`): songs with the same album and album artist. Without an album artist the folder counts too, one called CD 1
being part of the one above: a compilation is one album, and the "Best Of" of two bands are two. When all of them are by one first artist, that is the album
artist. Single files of a PC count as one folder. Android's music list doesn't tell folders in its addresses: the app takes them from the list, else it goes by the artist.

## Checking folders

`OwnScan`, in this order; `own-scan.json` has a case for each line.

1. `plan`: list place, size and time of change of every file, open none. All three the same: unchanged. A folder that can't be reached: none of
   its songs is touched. A file whose content is only in the cloud is never opened, or Windows would download the whole collection.
2. Read what is new or changed, two at a time at most, and `join` each: a print that is known is the same song at one more place. At the same place another print is another
   song, except for Ogg, Opus, WMA, WebM and MKA with the same title in the tags and at most 1 s difference: there the tags were edited, and the id stays.
3. `settled`: places that are gone leave their song; one without any is `missing`, and keeps the last one, so that it comes back by itself.

A place belongs to exactly one song. Hidden songs stay out until the listener shows them again or adds exactly that file. Files refused as `protected`
or `damaged` aren't read again until size or time change; `unsupported`, `noAccess` and `cloud`, and known songs that are `damaged`, are tried again with Check Now and Try Again.

Checks run when the app starts, when it comes to the front (every 10 minutes at most; on the iPhone also when something changed in its visible folder) and with Check Now.

**The iPhone's copies** (`OwnCopies`): two songs never share a name, whatever their endings, since "01.lrc" belongs to both "01.mp3" and "01.m4a"; the second is "01 2".
Choosing a file again that was changed since (its tags, its picture) replaces the copy, and lyrics beside it that are new are copied too.

## own-files.json

What a device knows about its files. Never on the hub, never in a backup. Times are Unix seconds, what isn't there is left out, keys are sorted.
`own-files.json` in the fixtures has the whole file (`golden`) and what is read from broken ones; an entry that can't be read is skipped, the rest counts.

| Key | What |
| --- | --- |
| `version` | 1 |
| `roots` | `{id, kind, name, key?}`: `folder`, `file` (single files), `library` (Android's music list), `copies` and `documents` (iPhone). `key` is the path or the folder's address |
| `songs` | id, print, tags, facts, `state` (`ok`, `missing`, `damaged`, `protected`, `unsupported`; an unknown one is `ok`), `added`, `places` (`{root, path, size, changed}`) |
| … `guessed` | title or artist come from the file's name |
| … `names` | title and artists the listener took from the match; they go first. Without the field the file's count again |
| … `cover`, `text` | the picture's file in `own-covers`; `embedded`, `file`, or where the lyrics came from |
| … `link` | the match: `{song, track, by, at}`, or `{none: true, by: "hand", at}` for "no match, on purpose". `track` in the hub's form (PROTOCOL.md 6) |
| … `looked`, `maybe` | when it was last searched for without a sure answer, and up to five suggestions. Both go when there is a match |
| … `textLooked` | when LRCLIB last had no lyrics |
| `hidden` | ids the listener removed from Songless |
| `refused` | `{root, path, size, changed, why}` |

At most 20,000 songs: beyond that nothing is pushed out, the app says so.

## Matching

Which song of a service a file is: for its picture, lyrics and Canvas, and to play from there on a device that doesn't have the file. `OwnMatching`; cases in `own-matching.json`.

- **Nobody is asked** when files are added or folders checked. A song is looked for when it plays or with Get Covers and Lyrics, only while Look Up Online is on, not in a
  Private Session, and not within 30 days after `looked` (a `looked` in the future doesn't count). Never without an artist.
- **Order**: Spotify (when signed in), YouTube Music, SoundCloud. The first sure answer ends it.
- **Sure**: `SongMatching.rank` is confident, the titles are the same, either both albums say "live" or none, and the lengths are at most 3 s apart; or the ISRC is the same and the lengths are. An unknown length is never sure.
  "ae" counts as "ä" (oe, ue, ss alike). For a `guessed` song "Title - Artist" is tried too, but is never more than unsure.
  **Unsure**: 40 points or more. Nothing is taken; the song stands under To Check with up to five suggestions. **None**: less.
- `looked` is set only when every service that could be asked answered and none was sure. An error or a refusal is no answer.
- A match changes nothing the file says.
- **YouTube**: the kind `ownSongs` in `YouTubeRequests` shares one budget with `canvas`, 12 in ten minutes and 40 in an hour, and takes at most 8 and 25 of it.
  Spotify, SoundCloud and LRCLIB get one request at a time, 2 s apart, and a break when they ask for one.

The match is shared in the collection `own` ([hub/PROTOCOL.md](../hub/PROTOCOL.md) 7a) and also kept in `own-files.json`, because the collection has a cap. A match chosen by hand goes before
a found one, however late that comes; `shared-records.json`, `own`, has the cases.

**Standing in**: `OwnShare.standIn` is the match with the listener's title and cover, for playing where the file is missing. `OwnShare.shared` is the
service's song as it is, for links, `.songless` files, Discord and Overtone. Without a match there is nothing to share.

**Lyrics**, the first there are: what the listener chose, those beside the file (`.lrc`, with times or without), timed ones in it, kept ones and
the other devices', LRCLIB, the match on YouTube Music, plain ones in the file. **Canvas**: a chosen one, else found as for any song, starting from
the match when that is on YouTube Music; never without an artist (`OwnShare.canvas`).

**What may be asked**, for a file and for the song that stands in for it alike:
- **Private Session**, here or on a device that plays in sync: only what is on the device, however old. That holds for a lookup that has begun too: it asks
  again before each request, and nothing is written down. When the session ends, lyrics and Canvas of the song that plays are looked for after all.
- **Look Up Online off**: no Canvas is looked for, and lyrics only on the listener's other devices. What they chose themselves, a Canvas or a version of
  the lyrics, is still fetched when it isn't saved any more.
- What the listener looks for by hand always asks.

**Remove Match** (`none`) takes along what came with the match: names taken from it, looked-up lyrics, the clip found for it. After it only the file's own
lyrics count and there is no Canvas, unless the listener chooses one or has lyrics fetched with Get Covers and Lyrics. Match Automatically starts from the beginning.

## Search

`own-search.json`. Every word must stand in title, artists, album or album artist together; a file's name counts only for `guessed` songs. Songs with every word in the title come first,
then the ones added last. In the results a service's song that is the same recording as a file that is here goes, and the file's row says where else it is.

## Downloads

`own-downloads.json`. Own songs don't count: a playlist of two saved songs and a file says Downloaded, one of files alone has no such row. They never go into the queue,
and neither does a match that stands in for one.

## Playlists and older versions

A Songless from before leaves songs of `local` out of the playlists it reads, and sends the shorter playlist as its own change. So a missing own song says nothing by itself:

1. An own song leaves a playlist only when the version that arrives says so, in `gone`.
2. What goes into `gone` is only what the listener did on that device. It is never worked out by comparing versions.

**`mixes-own.json`**, next to `mixes.json`, for this device only: `{version: 1, mixes: {<playlist>: {songs: [{track, after?}], gone: {<song id>: <Unix seconds>}}}}`. `songs` are the playlist's own songs with
the song before each (`after` missing: the front). It is written before `mixes.json`, where the playlists are saved, by comparing before and after a change made here (`OwnPlaylists.changed`): what is missing goes into
`gone`, what is there leaves it. Loading is never a change. At most 500 a playlist, the oldest go, at the same time the first by id. When the playlist is deleted, its entry
stays as long as the removal is remembered (30 days), because an older version can bring the playlist back without them.

**When the app starts** (`OwnPlaylists.restored`), an own song that is in `songs`, not in `gone` and not in the playlist goes back behind `after` (else to the end), and the playlist counts as changed. That
covers an older version that shortened `mixes.json`, an entry that couldn't be read, and the `.bak`. The same happens to a deleted playlist the listener restores. One that a backup brings back is
as the backup has it: `songs` starts empty there, so that this is no removal.

**When a version arrives**, with `own(x)` the own songs of x and `G` this device's `gone`:

```
missing = own(here)    − songs there − gone there     never got there
back    = own(there)   − songs here  − G              lost here, not removed
```

- *The version would be taken or merged.* `missing` empty: the rule from before decides (`MixMerge.arrival`). Else it is always merged. What the merge counts from is the common version without `missing` and without `back`,
  so the first count as added here and the others as added there. Without a common version there is nothing to count from, and everything of both stays. One case needs more: when the arriving version would simply have been taken (it was made from
  the version here), it is the playlist here without `missing`, so the result is the arriving version plus `missing`.
- *It would not be taken* (as old or older). `back` empty: nothing happens, except when it is this very version and `missing` isn't empty: an older version gave it to a hub that
  started again, and nobody would send it anymore, so the playlist counts as changed and goes to the hub. Else exactly these songs go in, each directly behind the nearest song before it there that is here (none: the front), and the playlist is changed and goes to the hub.
- *The playlist isn't here* (deleted, or `mixes.json` was damaged) and the version is taken: what is in `songs`, not in `gone` and not in `gone` there goes in as when the app starts, and the
  playlist counts as changed.
- Afterwards `G = (G ∪ gone there) − the songs in the result`. A time that is there stays, a new one is the arriving version's.

**When sending**, `gone` is `G` without the songs that are in the playlist, sorted, and left out when empty.

**Reading everything once.** Each device keeps for each hub `own.readTo`, the revision up to which a version that knows own songs has read, written together with the revision. Missing or different: an older version read in between, so it reads from
revision 0 before it sends playlists.

What remains: a song removed on one device can come back when an old device changes the playlist before all the others saw the removal, or after more than 500 removals. None gets lost.

## The test cases

In `Tests/SonglessLogicTests/Fixtures`. Each file's `about…` texts say what its fields mean; expected values were worked out from this page, not from the code.

| File | What |
| --- | --- |
| `own-tags.json`, `own-prints.json`, `own-audio/` | reading files, and the id. Made by `scripts/own-audio-fixtures.py`: change it, not them. The sounds are tones, clicks and silence, the protected files only the boxes that say so |
| `own-names.json`, `own-albums.json`, `own-scan.json` | names from the file, albums, checking folders |
| `own-matching.json`, `own-search.json`, `own-downloads.json` | matching and the limits, search, downloads |
| `own-files.json` | the file, and the songs made from it |
| `own-playlists.json`, `mix-merge.json` (`ownSongs`) | playlists, `mixes-own.json`, and whole stories of old and new devices |
| `main-service.json`, `shared-records.json` (`own`), `songless-file.json` (`ownSongs`) | where it plays, the shared match, the file to give away |

Short ids in them (`local:a`) stand for real ones: nothing may insist on 40 digits. `scripts/own-audio-fixtures.py --many <folder> <number>` makes a large collection for trying out.
