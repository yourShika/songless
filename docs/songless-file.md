# The .songless file

A Songless playlist to give away: name, description, cover, songs, and the transitions made for them. The apps write and
read it (`Sources/SonglessLogic/SharedPlaylist.swift`, `windows/src/OpenMusic.Core/Library/SharedPlaylist.cs`), and both
test suites read the same example (`Tests/SonglessLogicTests/Fixtures/songless-file.json`).

It holds no music and nothing about the person who made it: the songs play through the receiver's own services.

## Format

UTF-8 JSON, one object:

| Key | Value |
| --- | --- |
| `songless` | always `"playlist"` |
| `version` | `1`. A reader refuses a higher one ("made with a newer Songless"). New optional keys don't raise it. |
| `id` | The playlist's UUID where it was made. Opening the file again finds the same playlist. |
| `created` | When the file was made, ISO 8601. |
| `title`, `about` | Name and description (`about` is optional). |
| `cover` | Optional: the chosen cover, JPEG or PNG in Base64. |
| `flow` | `true` when the playlist plays with Flow. |
| `tracks` | The songs, in the same form as in a backup (`docs/backup.md`). |
| `transitions` | `{"<song id>><song id>": transition}` for pairs of its songs. A transition set for one song only is written for the pair it forms with the next song, so it changes nothing for that song in other playlists. In the form of a backup, with the places (`outAt`, `inAt`), the `exactBeats`, the `recipe` and the next song's tempo (`tempoMatch`, `tempoRate`) a pair may have. |

File type: extension `.songless`, MIME type `application/x-songless-playlist`, on iPhone the type
`dev.openmusic.songless-playlist` (`iOS/project.yml`), on Windows the ProgID `Songless.Playlist` for the signed-in user
(`Services/SonglessFiles.cs`; the installer removes it again).

Songs from the listener's own files ([own-files.md](own-files.md)) are never in it: the matched song of a service stands in, with the listener's title and cover. One without a match is left
out, and the app says how many. Transitions with an own song are left out too, also when a match stands in: their places belong to another recording.

## Reading a file from somebody else

- At most 24 MB, 10,000 songs and a 3 MB cover. Names are cut at 500 characters, the description at 5,000.
- Songs of `local` (somebody's own file) or an unknown service, without a name or with an id that isn't one are left out and counted; the rest is used.
- Cover addresses are kept only when they lead to the music services, and of a song's extra values only its web page.
- Transitions are kept only for songs that are in the file and with numbers the editor allows, at most 5,000: first the
  ones between neighbours. A place, exact length or way that can't be is left out, the rest of the transition stays. Adding them never pushes out one of the receiver's own.
- Both apps show the playlist first. One with the same id is never replaced without asking; the replaced version stays in
  Earlier Versions for 30 days. The receiver's own transitions for the same two songs stay, unless the playlist is replaced.
- The cover is drawn anew, so only its pixels are kept.

## M3U8 and CSV

For other programs, both apps also write and read M3U8 (an `#EXTINF` line and the web link per song) and CSV (title, artist,
album, duration, service, link): `PlaylistFiles.swift`, `PlaylistFiles.cs`, `Fixtures/playlist-files.json`. Their songs are
looked up on the services again.
