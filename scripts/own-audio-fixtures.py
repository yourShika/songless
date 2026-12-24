#!/usr/bin/env python3
"""Makes the small music files the tests for Your Files read, and what the readers must find in them.

Writes into Tests/SonglessLogicTests/Fixtures:
  own-audio/*        the files: tones, clicks and silence made here, pictures of one color, made-up names. No real music,
                     and the protected ones hold only the boxes that say so, nothing that is protected.
  own-tags.json      the facts and tags in each of them (OwnFacts, OwnTags)
  own-prints.json    where their sound is and its print (OwnPrint)
What is expected comes from what is put into a file, never from a reader. The format of both lists stands in their "about"
texts; docs/own-files.md says what the rules are for. Python's standard library only, and the same bytes on every run.

Usage: scripts/own-audio-fixtures.py            writes them
       scripts/own-audio-fixtures.py --check    writes nothing, fails when one of them would change
       scripts/own-audio-fixtures.py --many DIR N   N short WAV files with tags in DIR, for trying out large folders
"""
import base64
import hashlib
import json
import math
import pathlib
import struct
import sys
import zlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
FIXTURES = ROOT / "Tests" / "SonglessLogicTests" / "Fixtures"
ARTIST, TITLE, ALBUM = "Testkünstler", "Testton 1", "Testalbum"

u16, u32, u64 = (lambda n: struct.pack(">H", n)), (lambda n: struct.pack(">I", n)), (lambda n: struct.pack(">Q", n))
l16, l32, l64 = (lambda n: struct.pack("<H", n)), (lambda n: struct.pack("<I", n)), (lambda n: struct.pack("<Q", n))


# ---- sounds and pictures ----

def tone(seconds, rate=8000, hertz=440, level=0.25):
    """A sine, 16 bit mono, big values first as Python ints. Rounded from whole-number angles, so every machine agrees."""
    return [int(round(level * 32767 * math.sin(2 * math.pi * ((hertz * i) % rate) / rate))) for i in range(int(seconds * rate))]


def clicks(seconds, rate=8000, every=2000):
    return [12000 if i % every < 8 else 0 for i in range(int(seconds * rate))]


def pcm(samples, big=False):
    return struct.pack((">" if big else "<") + f"{len(samples)}h", *samples)


def noise(count, seed):
    """Bytes that look like coded sound: a fixed row of numbers (LCG), the same everywhere."""
    out, x = bytearray(), seed & 0x7FFFFFFF
    for _ in range(count):
        x = (x * 1103515245 + 12345) & 0x7FFFFFFF
        out.append(x >> 16 & 0xFF)
    return bytes(out)


def png(red, green, blue, side=8):
    """A square of one color. Stored, not compressed: zlib versions differ in what they make of the same bytes."""
    def chunk(kind, data):
        return u32(len(data)) + kind + data + u32(zlib.crc32(kind + data))
    raw = (b"\0" + bytes([red, green, blue]) * side) * side
    packed = b"\x78\x01\x01" + l16(len(raw)) + l16(0xFFFF ^ len(raw)) + raw + u32(zlib.adler32(raw))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", u32(side) * 2 + bytes([8, 2, 0, 0, 0])) + chunk(b"IDAT", packed) + chunk(b"IEND", b"")


RED, GREEN, BLUE = png(200, 30, 30), png(30, 160, 60), png(30, 60, 200, 24)

# ---- MP3 and AAC ----

BITRATES = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320]
BITRATES2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]


def mp3_frame(kbps=128, rate=44100, mono=False, fill=0, head=b""):
    """One frame of silence: its side information says that no sound data follows, `fill` changes the unused bytes behind."""
    v1 = rate in (44100, 48000, 32000)
    rates = [44100, 48000, 32000] if v1 else [22050, 24000, 16000]
    table = BITRATES if v1 else BITRATES2
    length = (144 if v1 else 72) * kbps * 1000 // rate
    header = bytes([0xFF, 0xFB if v1 else 0xF3, table.index(kbps) << 4 | rates.index(rate) << 2, 0xC4 if mono else 0x04])
    side = (17 if mono else 32) if v1 else (9 if mono else 17)
    body = bytes(side) + head
    return header + body + bytes([fill]) * (length - 4 - len(body))


def mp3(frames, fill=0, **k):
    return b"".join(mp3_frame(fill=(fill + i) & 0xFF if fill else 0, **k) for i in range(frames))


def xing(kind, frames, size, **k):
    return mp3_frame(head=kind + u32(3) + u32(frames) + u32(size), **k)


def vbri(frames, size, **k):
    # Always 32 bytes behind the header, whatever the side information's size is.
    return mp3_frame(head=b"VBRI" + u16(1) + u16(0) + u16(75) + u32(size) + u32(frames) + bytes(8), **k)


def adts(frames, fill=1):
    out = b""
    for i in range(frames):
        body = bytes.fromhex("211004608c1c") + bytes([(fill + i) & 0xFF]) * 20
        n = len(body) + 7
        out += bytes([0xFF, 0xF1, 1 << 6 | 4 << 2, 2 << 6 | n >> 11, n >> 3 & 0xFF, (n & 7) << 5 | 0x1F, 0xFC]) + body
    return out


# ---- ID3, APE, Lyrics3 ----

def safe(n):
    return bytes([n >> 21 & 0x7F, n >> 14 & 0x7F, n >> 7 & 0x7F, n & 0x7F])


def words(text, code):
    """Text as ID3 has it, with the byte for its encoding."""
    return bytes([code]) + {0: lambda: text.encode("latin-1"), 1: lambda: b"\xff\xfe" + text.encode("utf-16-le"),
                            2: lambda: text.encode("utf-16-be"), 3: lambda: text.encode("utf-8")}[code]()


def frame(name, body, version=3, flags=0, plain=False):
    if version == 2:
        return name.encode() + struct.pack(">I", len(body))[1:] + body
    return name.encode() + (safe(len(body)) if version == 4 and not plain else u32(len(body))) + u16(flags) + body


def id3(frames, version=3, padding=0, flags=0, footer=False, size=None, extended=b""):
    body = extended + b"".join(frames) + bytes(padding)
    n = safe(len(body) if size is None else size)
    flags |= 0x10 if footer else 0
    head = bytes([version, 0, flags]) + n
    return b"ID3" + head + body + (b"3DI" + head if footer else b"")


def unsynced(data):
    out = bytearray()
    for i, b in enumerate(data):
        out.append(b)
        if b == 0xFF and (i + 1 == len(data) or data[i + 1] >= 0xE0 or data[i + 1] == 0):
            out.append(0)
    return bytes(out)


def picture(data, kind=3, version=3, mime="image/png"):
    if version == 2:
        return frame("PIC", b"\0PNG" + bytes([kind]) + b"\0" + data, 2)
    return frame("APIC", b"\0" + mime.encode() + b"\0" + bytes([kind]) + b"\0" + data, version)


def id3v1(title, artist, album, year="", track=None):
    f = lambda t, n: t.encode("latin-1")[:n].ljust(n, b"\0")
    note = bytes(28) + b"\0" + bytes([track]) if track else bytes(30)
    return b"TAG" + f(title, 30) + f(artist, 30) + f(album, 30) + f(year, 4) + note + b"\xff"


def ape(items):
    body = b"".join(l32(len(v.encode())) + l32(0) + k.encode() + b"\0" + v.encode() for k, v in items)
    head = lambda flags: b"APETAGEX" + l32(2000) + l32(len(body) + 32) + l32(len(items)) + l32(flags) + bytes(8)
    return head(0xA0000000) + body + head(0x80000000)


def lyrics3(text):
    body = b"LYRICSBEGIN" + b"LYR" + b"%05d" % len(text) + text.encode("latin-1")
    return body + b"%06d" % len(body) + b"LYRICS200"


# ---- MP4 ----

def box(name, *parts):
    body = b"".join(parts)
    return u32(len(body) + 8) + (name if isinstance(name, bytes) else name.encode("latin-1")) + body


full = lambda version=0, flags=0: bytes([version]) + u32(flags)[1:]


def entry(kind="mp4a", rate=44100, channels=2, inner=b""):
    return box(kind, bytes(6), u16(1), bytes(8), u16(channels), u16(16), bytes(4), u32(rate << 16), inner)


def esds():
    config = bytes([0x05, 2, 0x12, 0x10])
    dec = bytes([0x04, 13 + len(config), 0x40, 0x15]) + bytes(11) + config
    body = b"\0\1\0" + dec + bytes([0x06, 1, 2])
    return box("esds", full(), bytes([0x03, len(body)]), body)


def track(sample, handler=b"soun", fragments=False):
    return box("trak", box("tkhd", full(0, 7), bytes(80)), box("mdia", box("mdhd", full(), bytes(8), u32(44100), u32(0), u32(0)),
               box("hdlr", full(), bytes(4), handler, bytes(12), b"\0"),
               box("minf", box("stbl", box("stsd", full(), u32(1), sample), box("stts", full(), u32(0)), box("stsc", full(), u32(0)),
                                box("stsz", full(), u32(0), u32(0)), box("stco", full(), u32(0))))))


def mvhd(units, scale=44100, version=0):
    times = u64(0) + u64(0) + u32(scale) + u64(units) if version else u32(0) + u32(0) + u32(scale) + u32(units)
    return box("mvhd", full(version), times, bytes(80))


def item(name, *values):
    return box(name, *[box("data", u32(kind), u32(0), data) for kind, data in values])


def ilst(*items):
    return box("udta", box("meta", full(), box("hdlr", full(), bytes(4), b"mdir", b"appl", bytes(8), b"\0"), box("ilst", *items)))


FTYP = box("ftyp", b"M4A ", u32(0), b"M4A mp42isom")
STD_ILST = [item("\xa9nam", (1, TITLE.encode())), item("\xa9ART", (1, ARTIST.encode())), item("aART", (1, "Testorchester".encode())), item("\xa9alb", (1, ALBUM.encode())),
            item("trkn", (0, bytes([0, 0, 0, 3, 0, 12, 0, 0]))), item("disk", (0, bytes([0, 0, 0, 1, 0, 2]))), item("\xa9day", (1, b"2026-03-01T00:00:00Z"))]

# ---- FLAC, Ogg, WAV, AIFF ----


def flac_block(kind, body, last=False):
    return bytes([kind | (0x80 if last else 0)]) + u32(len(body))[1:] + body


def crc(data, poly, bits):
    value, top, mask = 0, 1 << bits - 1, (1 << bits) - 1
    for b in data:
        value ^= b << bits - 8
        for _ in range(8):
            value = (value << 1 ^ poly if value & top else value << 1) & mask
    return value


def flac_frames(samples, block=1000):
    """Uncompressed blocks (verbatim), 8 kHz mono 16 bit."""
    out = b""
    for n in range(0, len(samples), block):
        part = samples[n:n + block]
        head = bytes([0xFF, 0xF8, 0x70 | 4, 0x08, n // block]) + u16(len(part) - 1)
        body = head + bytes([crc(head, 0x07, 8)]) + b"\x02" + pcm(part, True)
        out += body + u16(crc(body, 0x8005, 16))
    return out


def streaminfo(samples, rate=8000, block=1000):
    packed = rate << 44 | 0 << 41 | 15 << 36 | len(samples)
    return u16(block) * 2 + bytes(6) + u64(packed) + hashlib.md5(pcm(samples)).digest()


def comments(items, vendor="Songless Testdatei"):
    out = l32(len(vendor.encode())) + vendor.encode() + l32(len(items))
    for k, v in items:
        one = f"{k}={v}".encode()
        out += l32(len(one)) + one
    return out


def flac_picture(data, kind=3):
    return u32(kind) + u32(9) + b"image/png" + u32(0) + u32(8) + u32(8) + u32(24) + u32(0) + u32(len(data)) + data


def flac(samples, blocks, lead=b""):
    parts = [(0, streaminfo(samples))] + blocks
    return lead + b"fLaC" + b"".join(flac_block(k, b, i == len(parts) - 1) for i, (k, b) in enumerate(parts)), flac_frames(samples)


def ogg(packets, serial=7, most=255):
    """[(packet, granule)] as pages; a packet longer than a page goes on in the next one. `most`: segments a page."""
    pages, number = b"", 0
    for i, (packet, granule) in enumerate(packets):
        sizes = [255] * (len(packet) // 255) + [len(packet) % 255]
        at, first = 0, True
        while sizes:
            now, sizes = sizes[:most], sizes[most:]
            data = packet[at:at + sum(now)]
            at += sum(now)
            flags = (0 if first else 1) | (2 if number == 0 else 0) | (4 if i == len(packets) - 1 and not sizes else 0)
            head = b"OggS\0" + bytes([flags]) + struct.pack("<q", -1 if sizes else granule) + l32(serial) + l32(number)
            rest = bytes([len(now)]) + bytes(now) + data
            pages += head + l32(crc(head + bytes(4) + rest, 0x04C11DB7, 32)) + rest
            first, number = False, number + 1
    return pages


VORBIS_COMMENTS = [("TITLE", TITLE), ("ARTIST", ARTIST), ("ALBUM", ALBUM), ("ALBUMARTIST", "Testorchester"), ("TRACKNUMBER", "3/12"), ("DISCNUMBER", "1"), ("DATE", "2026-03-01"), ("ISRC", "DEXX02600001")]


def vorbis(items, rate=44100, channels=2, granule=22050, fill=1, **k):
    ident = b"\x01vorbis" + l32(0) + bytes([channels]) + l32(rate) + l32(0) + l32(128000) + l32(0) + b"\xb8\x01"
    return ogg([(ident, 0), (b"\x03vorbis" + comments(items) + b"\x01", 0), (b"\x05vorbis" + noise(40, 5), 0), (noise(300, fill), granule)], **k)


def opus(items, granule=24312, skip=312, fill=1, **k):
    head = b"OpusHead\x01\x02" + l16(skip) + l32(44100) + l16(0) + b"\0"
    return ogg([(head, 0), (b"OpusTags" + comments(items), 0), (b"\xfc\xff\xfe", 960), (b"\xfc\xff\xfe" + bytes([fill]), granule)], **k)


def riff(*chunks, form=b"WAVE", big=False, size=None):
    n = u32 if big else l32
    body = form + b"".join(name + n(len(data) if told is None else told) + data + b"\0" * (len(data) & 1) for name, data, told in [(c + (None,))[:3] for c in chunks])
    return (b"FORM" if big else b"RIFF") + n(len(body) if size is None else size) + body


def fmt(rate=8000, channels=1, bits=16, code=1):
    return l16(code) + l16(channels) + l32(rate) + l32(rate * channels * bits // 8) + l16(channels * bits // 8) + l16(bits)


def info(*items):
    return b"INFO" + b"".join(k + l32(len(v) + 1) + v + b"\0" + b"\0" * ((len(v) + 1) & 1) for k, v in items)


def float80(n):
    e = n.bit_length() - 1
    return u16(16383 + e) + u64(n << 63 - e)


def comm(samples, rate=8000, more=b""):
    return u16(1) + u32(samples) + u16(16) + float80(rate) + more


# ---- WMA and WebM ----

def guid(text):
    a, b, c, d, e = text.split("-")
    return bytes.fromhex(a)[::-1] + bytes.fromhex(b)[::-1] + bytes.fromhex(c)[::-1] + bytes.fromhex(d + e)


def asf(objects, data=b"\1\2\3\4" * 50):
    one = lambda g, body: guid(g) + l64(len(body) + 24) + body
    head = b"".join(one(g, b) for g, b in objects)
    return (guid("75B22630-668E-11CF-A6D9-00AA0062CE6C") + l64(len(head) + 30) + l32(len(objects)) + b"\1\2" + head
            + one("75B22636-668E-11CF-A6D9-00AA0062CE6C", bytes(16) + l64(1) + b"\1\1" + data))


z16 = lambda t: t.encode("utf-16-le") + b"\0\0"
ASF_FILE = ("8CABDCA1-A947-11CF-8EE4-00C00C205365", bytes(16) + l64(1000) + l64(0) + l64(1) + l64(20000000 + 30000000) + l64(20000000) + l64(3000) + l32(2) + l32(100) * 2 + l32(64000))
ASF_STREAM = ("B7DC0791-A9B7-11CF-8EE6-00C00C205365", guid("F8699E40-5B4D-11CF-A8FD-00805F5C442B") + guid("20FB5700-5B55-11CF-A8FD-00805F5C442B") + l64(0) + l32(18) + l32(0) + l16(1) + l32(0)
              + l16(0x161) + l16(2) + l32(44100) + l32(8000) + l16(100) + l16(16) + l16(0))


def asf_texts(title, artist):
    t, a = z16(title), z16(artist)
    return "75B22633-668E-11CF-A6D9-00AA0062CE6C", l16(len(t)) + l16(len(a)) + bytes(6) + t + a


def asf_more(items):
    out = l16(len(items))
    for k, v in items:
        out += l16(len(z16(k))) + z16(k) + l16(0) + l16(len(z16(v))) + z16(v)
    return "D2D0A440-E307-11D2-97F0-00A0C95EA850", out


def ebml(name, *parts):
    body = b"".join(parts)
    return bytes.fromhex(name) + (0x10000000 | len(body)).to_bytes(4, "big") + body


def matroska(kind, tracks, milliseconds=1500.0):
    return (ebml("1A45DFA3", ebml("4282", kind)) + ebml("18538067",
            ebml("1549A966", ebml("2AD7B1", (1000000).to_bytes(3, "big")), ebml("4489", struct.pack(">d", milliseconds)), ebml("7BA9", b"Testton 9")),
            ebml("1654AE6B", *tracks), ebml("1F43B675", ebml("E7", b"\0"), ebml("A3", b"\x81\0\0\x80" + noise(60, 3)))))


AUDIO_TRACK = ebml("AE", ebml("D7", b"\1"), ebml("83", b"\2"), ebml("86", b"A_OPUS"), ebml("E1", ebml("B5", struct.pack(">d", 48000.0)), ebml("9F", b"\2")))
VIDEO_TRACK = ebml("AE", ebml("D7", b"\2"), ebml("83", b"\1"), ebml("86", b"V_VP9"))

# ---- the list ----

files, tags, prints, large = {}, [], [], []


def add(name, data, about, format=None, seconds=None, rate=None, channels=None, sound=None, problem=None, said=None, ext=None, **t):
    """`sound`: the pieces (start, length) of `data` that are the sound; None with a problem."""
    if ext is None:
        assert name not in files, name
        files[name] = data
    row = {"file": name, "about": about}
    if ext is not None:
        row["fileExtension"] = ext
    e = {}
    if problem:
        e["problem"] = problem
    if format:
        e["format"] = format
    if seconds is not None:
        length = sum(n for _, n in sound)
        e.update(seconds=round(seconds, 6), kbps=int(length * 8 / seconds / 1000 + 0.5), sampleRate=rate, channels=channels)
    if "picture" in t:
        shown, whole = t["picture"]
        t["picture"] = {"length": len(shown), "sha256": hashlib.sha256(shown).hexdigest()}
        if whole:
            assert data.count(shown) == 1 or whole != True, name
            t["picture"]["offset"] = data.index(shown) if whole is True else whole
    if not problem:
        e["tags"] = t
    row["expect"] = e
    tags.append(row)
    if sound is not None and ext is None:
        prints.append({"file": name, "sound": [list(s) for s in sound], "print": print_of(b"".join(data[a:a + n] for a, n in sound))})


def print_of(sound):
    size = len(sound)
    digest = hashlib.sha256(b"songless-own-1\n" + u64(size))
    if size <= 327680:
        digest.update(sound)
    else:
        for k in range(5):
            start = (size - 65536) * k // 4
            digest.update(sound[start:start + 65536])
    return digest.hexdigest()[:40]


def add_mp3(name, about, lead=b"", tail=b"", audio=None, frames=20, rate=44100, channels=2, spf=1152, **t):
    audio = mp3(frames, 1) if audio is None else audio
    add(name, lead + audio + tail, about, "mp3", frames * spf / rate, rate, channels, [(len(lead), len(audio))], **t)


def build():
    std = dict(title=TITLE, artists=[ARTIST], album=ALBUM, albumArtist="Testorchester", track=3, disc=1, year=2026, isrc="DEXX02600001")

    def four(v, code, **k):
        names = dict(zip(["TIT2", "TPE1", "TALB", "TPE2", "TRCK", "TPOS", "TSRC"], ["TT2", "TP1", "TAL", "TP2", "TRK", "TPA", "TRC"]))
        n = lambda x: names[x] if v == 2 else x
        out = [frame(n(a), words(b, code), v, **k) for a, b in [("TIT2", TITLE), ("TPE1", ARTIST), ("TALB", ALBUM), ("TPE2", "Testorchester"), ("TRCK", "3/12"), ("TPOS", "1/2"), ("TSRC", "DEXX02600001")]]
        return out + [frame({2: "TYE", 3: "TYER", 4: "TDRC"}[v], words("2026-03-01" if v == 4 else "2026", 0), v, **k)]

    # ID3, every version and encoding
    plain = mp3(20, 1)
    add_mp3("plain.mp3", "no tags at all, a steady bitrate")
    add_mp3("id3v22.mp3", "ID3v2.2, Latin-1, a picture", id3(four(2, 0) + [picture(RED, version=2)], 2), picture=(RED, True), **std)
    add_mp3("id3v23-utf16.mp3", "ID3v2.3, UTF-16 with a mark, a picture, padding", id3(four(3, 1) + [picture(RED)], 3, 100), picture=(RED, True), **std)
    add_mp3("id3v24-utf8.mp3", "ID3v2.4, UTF-8, with a footer", id3(four(4, 3), 4, footer=True), **std)
    add_mp3("id3v24-utf16be.mp3", "ID3v2.4, UTF-16 without a mark", id3(four(4, 2), 4), **std)
    add_mp3("id3v23-utf16be-mark.mp3", "UTF-16 whose mark says the high byte comes first", id3([frame("TIT2", b"\1\xfe\xff" + TITLE.encode("utf-16-be"))]), title=TITLE)
    add_mp3("id3-latin1-is-utf8.mp3", "said to be Latin-1, but valid UTF-8", id3([frame("TIT2", b"\0" + "Tön".encode()), frame("TPE1", words("Tön", 0))]), title="Tön", artists=["Tön"])
    add_mp3("id3v24-artists.mp3", "several artists in one field, only with zero bytes; an & stays", id3([frame("TPE1", words("Testkünstler\0Testduo & Gast", 3), 4), frame("TIT2", words("Testton 1 feat. Gast", 3), 4)], 4), title="Testton 1 feat. Gast", artists=[ARTIST, "Testduo & Gast"])
    add_mp3("id3v23-zero-ends.mp3", "before 2.4 a zero byte ends the text", id3([frame("TPE1", words("Testkünstler\0Rest", 0)), frame("TIT2", words("Testton 1\0", 0))]), title=TITLE, artists=[ARTIST])
    add_mp3("id3-title-with-artist.mp3", "'artist - ' in a title that is a tag stays", id3([frame("TIT2", words("Testkünstler - Testton 1", 0)), frame("TPE1", words(ARTIST, 0))]), title="Testkünstler - Testton 1", artists=[ARTIST])
    add_mp3("id3-placeholders.mp3", "tags that say nothing", id3([frame("TIT2", words("Track 01", 0)), frame("TPE1", words("Unknown Artist", 0)), frame("TALB", words("  ", 0))]))
    add_mp3("id3-spaces.mp3", "line breaks become spaces, spaces at both ends go", id3([frame("TIT2", words(" Testton\n1 ", 0))]), title=TITLE)
    add_mp3("id3v23-unsynced.mp3", "ID3v2.3 with unsynchronisation over the whole tag", id3([unsynced(frame("TIT2", b"\1\xff\xfe" + "ÿTon".encode("utf-16-le")) + picture(GREEN + b"\xff\xe0"))], 3, flags=0x80), title="ÿTon", picture=(GREEN + b"\xff\xe0", False))
    sized = lambda body: safe(len(body)) + unsynced(body)
    add_mp3("id3v24-unsynced.mp3", "ID3v2.4, unsynchronisation and the length in front of single frames", id3([frame("TIT2", sized(b"\1\xff\xfe" + "ÿTon".encode("utf-16-le")), 4, 0x0003), frame("TPE1", words(ARTIST, 3), 4)], 4), title="ÿTon", artists=[ARTIST])
    add_mp3("id3v24-packed.mp3", "packed and encrypted frames are left out, the rest is read", id3([frame("TIT2", safe(20) + zlib.compress(words(TITLE, 3), 0), 4, 0x0009), frame("TALB", b"\1" + noise(20, 1), 4, 0x0004), frame("TPE1", words(ARTIST, 3), 4)], 4), artists=[ARTIST])
    add_mp3("id3v24-plain-sizes.mp3", "ID3v2.4 with frame sizes as in 2.3 (an old iTunes): the next frame is found only that way", id3([frame("APIC", picture(RED)[10:], 4, plain=True), frame("TIT2", words(TITLE, 3), 4, plain=True)], 4), title=TITLE, picture=(RED, True))
    add_mp3("id3v23-extended.mp3", "with an extended header", id3([frame("TIT2", words(TITLE, 0))], 3, flags=0x40, extended=u32(6) + bytes(6)), title=TITLE)
    add_mp3("id3-two-blocks.mp3", "two ID3v2 blocks: the first counts, the second fills what it doesn't say", id3([frame("TIT2", words(TITLE, 0))]) + id3([frame("TIT2", words("Testton 2", 0)), frame("TPE1", words(ARTIST, 0))]), title=TITLE, artists=[ARTIST])
    add_mp3("id3-front-cover.mp3", "two pictures: the front cover, not the first", id3([picture(GREEN, 4), picture(RED, 3)]), picture=(RED, True))
    add_mp3("id3-first-picture.mp3", "two pictures, no front cover: the first", id3([picture(GREEN, 4), picture(RED, 0)]), picture=(GREEN, True))
    add_mp3("id3-linked-picture.mp3", "a picture that is only an address isn't one", id3([frame("APIC", b"\0-->\0\3\0http://example.invalid/cover.png"), frame("TIT2", words(TITLE, 0))]), title=TITLE)
    # Lyrics
    add_mp3("id3-lyrics.mp3", "words without times", id3([frame("USLT", b"\0deu\0" + "La la\r\nTon aus".encode("latin-1"))]), text="La la\nTon aus")
    add_mp3("id3-lyrics-lrc.mp3", "words with LRC times where the others stand", id3([frame("USLT", b"\1deu\xff\xfe\0\0\xff\xfe" + "[00:00.10]La la\n[00:00.30]Ton aus".encode("utf-16-le"))]), timedText="[00:00.10]La la\n[00:00.30]Ton aus")
    sylt = b"\0deu\2\1\0" + b"La \0" + u32(100) + b"la\0" + u32(200) + b"\nTon aus\0" + u32(61300)
    add_mp3("id3-sylt.mp3", "words with times: a line begins where a piece starts with a line break", id3([frame("SYLT", sylt), frame("USLT", b"\0deu\0La la")]), text="La la", timedText="[00:00.10]La la\n[01:01.30]Ton aus")
    # ID3v1, APE, Lyrics3
    v1 = id3v1("Testton 1", "Testkünstler", "Testalbum", "2026", 3)
    add_mp3("id3v1.mp3", "ID3v1 alone", tail=v1, title=TITLE, artists=[ARTIST], album=ALBUM, year=2026, track=3)
    add_mp3("id3v1-and-v2.mp3", "ID3v1 counts only without ID3v2, also for what that doesn't say", id3([frame("TIT2", words("Testton 2", 0))]), v1, title="Testton 2")
    add_mp3("ape.mp3", "an APE tag with a header, then ID3v1: neither is sound, APE isn't read", tail=ape([("Title", "Testton 9")]) + v1, title=TITLE, artists=[ARTIST], album=ALBUM, year=2026, track=3)
    add_mp3("lyrics3.mp3", "Lyrics3 between the sound and ID3v1", tail=lyrics3("La la") + v1, title=TITLE, artists=[ARTIST], album=ALBUM, year=2026, track=3)
    add_mp3("all-tags.mp3", "ID3v2 in front, APE, Lyrics3 and ID3v1 behind", id3(four(3, 1)), ape([("Title", "Testton 9")]) + lyrics3("La la") + v1, **std)
    add_mp3("bigger-picture.mp3", "the same sound with another picture and other tags", id3([frame("TIT2", words("Testton 7", 0)), picture(BLUE)], padding=500), title="Testton 7", picture=(BLUE, True))
    add_mp3("other-sound.mp3", "other sound, the same length and tags as id3v23-utf16.mp3", id3(four(3, 1) + [picture(RED)], 3, 100), audio=mp3(20, 90), picture=(RED, True), **std)
    # Length
    vbr = b"".join(mp3_frame(b, fill=i + 1) for i, b in enumerate([128, 64, 192, 320, 32] * 4))
    add_mp3("vbr-xing.mp3", "a changing bitrate with a Xing header", audio=xing(b"Xing", 20, len(vbr)) + vbr)
    add_mp3("vbr-info.mp3", "a steady bitrate with an Info header", audio=xing(b"Info", 20, len(plain)) + plain)
    add_mp3("vbr-vbri.mp3", "a changing bitrate with a VBRI header", audio=vbri(20, len(vbr)) + vbr)
    add_mp3("vbr-no-header.mp3", "a changing bitrate without a header: the frames are counted", audio=vbr)
    add_mp3("xing-more-than-there.mp3", "a header that promises frames: it is believed", audio=xing(b"Xing", 4000, 9999999) + mp3(3, 1), frames=4000)
    add_mp3("mono-22050.mp3", "MPEG 2, mono", audio=mp3(20, 1, kbps=32, rate=22050, mono=True), rate=22050, channels=1, spf=576)
    add_mp3("cut-frame.mp3", "the last frame is cut off: it doesn't count", audio=plain + mp3(1, 1)[:100])
    add_mp3("rubbish-in-front.mp3", "bytes before the first frame, one looks like the start of a frame", audio=b"\0\0\xff\xfb\x90\x04abc" + plain)
    # Broken tags never break a song
    broken = id3([frame("TIT2", words(TITLE, 0))], size=2000000)
    add_mp3("tag-larger-than-file.mp3", "an ID3v2 size beyond the end: no tag, its bytes belong to the sound", audio=broken + plain)
    add_mp3("frame-larger-than-tag.mp3", "a frame's size beyond the tag: what stands before it counts", id3([frame("TIT2", words(TITLE, 0)), b"TPE1" + u32(900000) + b"\0\0\0Test"]), title=TITLE)
    add_mp3("frame-size-zero.mp3", "an empty frame, then one with only its encoding", id3([frame("TPE1", b""), frame("TALB", b"\0"), frame("TIT2", words(TITLE, 0))]), title=TITLE)
    add_mp3("long-title.mp3", "a text of 600 characters is cut to 500", id3([frame("TIT2", words("a" * 600, 0))]), title="a" * 500)
    # AAC
    lead, sound = id3(four(3, 1)), adts(20)
    add("adts.aac", lead + sound, "AAC in ADTS with ID3v2 in front", "aac", 20 * 1024 / 44100, 44100, 2, [(len(lead), len(sound))], **std)

    # MP4
    media = noise(400, 11)

    def m4a(name, about, moov, body=None, front=False, format="m4a", seconds=0.5, rate=44100, channels=2, problem=None, **t):
        body = box("mdat", media) if body is None else body
        data = FTYP + (box("moov", *moov) + body if front else body + box("moov", *moov))
        at = data.index(media)
        add(name, data, about, None if problem else format, None if problem else seconds, rate, channels, None if problem else [(at, len(media))], problem, **t)
    aac = track(entry(inner=esds()))
    texts = {k: v for k, v in std.items() if k != "isrc"}
    m4a("tags.m4a", "AAC with every tag that is read, the picture last", [mvhd(22050), aac, ilst(*STD_ILST, item("covr", (14, RED)))], picture=(RED, True), **texts)
    m4a("front.m4a", "the same sound, the boxes in front of it, no tags", [mvhd(22050), aac], front=True)
    m4a("long-times.m4a", "times in 64 bits, another scale", [mvhd(1500, 1000, 1), aac], seconds=1.5)
    m4a("mdat-64.m4a", "the sound's size in 64 bits", [mvhd(22050), aac], u32(1) + b"mdat" + u64(len(media) + 16) + media)
    m4a("artists.m4a", "several artists as several values, words with times, both pictures: the first", [mvhd(22050), aac, ilst(item("\xa9ART", (1, ARTIST.encode()), (1, b"Testduo")), item("\xa9lyr", (1, b"[00:00.10]La la\n[00:00.30]Ton aus")), item("covr", (14, GREEN), (14, RED)))],
        artists=[ARTIST, "Testduo"], timedText="[00:00.10]La la\n[00:00.30]Ton aus", picture=(GREEN, True))
    m4a("alac.m4a", "ALAC", [mvhd(22050), track(entry("alac", inner=box("alac", full(), bytes(24))))], format="alac")
    m4a("size-beyond.m4a", "a tag box larger than its parent: no tags, the song is whole", [mvhd(22050), aac, box("udta", u32(90000) + b"meta" + bytes(20))])
    end = FTYP + box("moov", mvhd(22050), aac) + u32(0) + b"mdat" + media
    add("mdat-to-end.m4a", end, "the last box has the size 0: it goes to the end of the file", "m4a", 0.5, 44100, 2, [(end.index(media), len(media))])
    half = [media[:150], media[150:]]
    run = lambda count, each: box("moof", box("mfhd", full(), u32(1)), box("traf", box("tfhd", full(0, 0x020000), u32(1)), box("trun", full(0, 0x100), u32(count), *[u32(each)] * count)))
    default = box("moof", box("mfhd", full(), u32(2)), box("traf", box("tfhd", full(0, 0x020008), u32(1), u32(1024)), box("trun", full(), u32(5))))
    frag = FTYP + box("moov", mvhd(0), aac, box("mvex", box("trex", full(), u32(1), u32(1), u32(512), u32(0), u32(0)))) + run(10, 1024) + box("mdat", half[0]) + default + box("mdat", half[1])
    add("fragments.m4a", frag, "in fragments, the length is the sum of theirs (44100 a second)", "m4a", 15 * 1024 / 44100, 44100, 2, [(frag.index(half[0]), 150), (frag.index(half[1]), 250)])
    # Protected: only the boxes that say so
    sinf = box("sinf", box("frma", b"mp4a"), box("schm", full(), b"test", u32(0)))
    for kind in ("drms", "enca"):
        m4a(f"protected-{kind}.m4a", f"the sound's kind is {kind}", [mvhd(22050), track(entry(kind, inner=sinf))], problem="protected")
    m4a("protected-drmi.mp4", "the kind drmi", [mvhd(22050), track(box("drmi", bytes(6), u16(1), bytes(70)), b"vide")], problem="protected")
    m4a("protected-sinf.m4a", "an open kind with a protection box in it", [mvhd(22050), track(entry(inner=esds() + sinf))], problem="protected")
    for ext in ("m4p", "aax", "aa", "M4P"):
        add("front.m4a", files["front.m4a"], f"the ending .{ext} alone is enough", problem="protected", ext=ext)
    m4a("video.mp4", "with a video track", [mvhd(22050), track(box("avc1", bytes(78)), b"vide"), aac], problem="unsupported")

    # FLAC
    beep, tick = tone(0.25), clicks(0.25)
    items = VORBIS_COMMENTS
    head, sound = flac(beep, [(4, comments(items)), (6, flac_picture(GREEN, 4)), (6, flac_picture(RED)), (1, bytes(64))])
    add("tags.flac", head + sound, "a tone, tags, two pictures: the front cover", "flac", 0.25, 8000, 1, [(len(head), len(sound))], picture=(RED, True), **std)
    head, sound = flac(beep, [])
    add("plain.flac", head + sound, "the same tone without tags", "flac", 0.25, 8000, 1, [(len(head), len(sound))])
    head, sound = flac(tick, [(4, comments([("title", TITLE), ("Artist", ARTIST), ("ARTIST", "Testduo"), ("LYRICS", "La la"), ("SYNCEDLYRICS", "[00:00.10]La la")]))], id3([frame("TIT2", words("Testton 9", 0))]))
    add("clicks.flac", head + sound, "clicks, an ID3v2 block in front that isn't read, names in any case, two artists", "flac", 0.25, 8000, 1, [(len(head), len(sound))], title=TITLE, artists=[ARTIST, "Testduo"], text="La la", timedText="[00:00.10]La la")
    head, sound = flac(beep, [(4, l32(0xFFFFFF) + b"abc")])
    add("broken-comments.flac", head + sound, "a text size beyond the block: no tags", "flac", 0.25, 8000, 1, [(len(head), len(sound))])
    add("tags.flac", files["tags.flac"], "FLAC called .mp3: what is inside counts", "flac", 0.25, 8000, 1, next(p["sound"] for p in prints if p["file"] == "tags.flac"), ext="mp3", picture=(RED, True), **std)

    # Ogg
    def whole(name, data, about, *a, **t):
        add(name, data, about, *a, [(0, len(data))], **t)
    whole("tags.ogg", vorbis(items), "Vorbis with tags", "ogg", 0.5, 44100, 2, **std)
    whole("retagged.ogg", vorbis([("TITLE", "Testton 2")]), "the same sound with other tags: another print", "ogg", 0.5, 44100, 2, title="Testton 2")
    shown = base64.b64encode(flac_picture(BLUE)).decode()
    whole("picture.opus", opus([("TITLE", TITLE), ("METADATA_BLOCK_PICTURE", shown)], most=3), "a picture in the text, over several pages", "opus", 0.5, 48000, 2, title=TITLE, picture=(BLUE, False))
    whole("tags.opus", opus(items), "Opus: 48000 a second whatever it was made from, without the 312 skipped at the start", "opus", 0.5, 48000, 2, **std)
    add("flac.oga", ogg([(b"\x7fFLAC\1\0\0\1fLaC" + flac_block(0, streaminfo(beep), True), 0), (noise(20, 2), 2000)]), "Ogg with something other than Vorbis or Opus in it", problem="unsupported")

    # WAV and AIFF
    beeps, id3v2 = pcm(beep), id3(four(3, 1) + [picture(RED)])

    def chunked(name, data, about, body, format, **t):
        add(name, data, about, format, 0.25, 8000, 1, [(data.index(body), len(body))], **t)
    chunked("plain.wav", riff((b"fmt ", fmt()), (b"data", beeps)), "a tone", beeps, "wav")
    chunked("info.wav", riff((b"fmt ", fmt()), (b"LIST", info((b"INAM", TITLE.encode("latin-1")), (b"IART", ARTIST.encode("latin-1")), (b"IPRD", b"Testalbum"), (b"ICRD", b"2026-03-01"), (b"ITRK", b"3"))), (b"data", beeps)), "texts in LIST/INFO", beeps, "wav", title=TITLE, artists=[ARTIST], album=ALBUM, year=2026, track=3)
    chunked("id3.wav", riff((b"fmt ", fmt()), (b"data", beeps), (b"id3 ", id3v2)), "an ID3v2 block in a chunk", beeps, "wav", picture=(RED, True), **std)
    chunked("info-and-id3.wav", riff((b"fmt ", fmt()), (b"LIST", info((b"INAM", b"Testton 2"))), (b"data", beeps), (b"id3 ", id3v2)), "both: LIST/INFO counts, ID3v2 fills what it doesn't say", beeps, "wav", picture=(RED, True), **{**std, "title": "Testton 2"})
    chunked("endless.wav", riff((b"fmt ", fmt()), (b"data", beeps, 0xFFFFFFFF), size=0xFFFFFFFF), "written as it was played: the sound goes to the end of the file", beeps, "wav")
    more = l16(22) + l16(24) + l32(4) + guid("00000001-0000-0010-8000-00AA00389B71")
    deep = b"".join(struct.pack("<i", s << 8)[:3] for s in beep)
    chunked("24bit.wav", riff((b"fmt ", fmt(bits=24, code=0xFFFE) + more), (b"data", deep)), "24 bits, the longer kind of header", deep, "wav")
    big = bytes(8) + pcm(beep, True)
    chunked("tags.aiff", riff((b"COMM", comm(2000)), (b"NAME", TITLE.encode("latin-1")), (b"AUTH", ARTIST.encode("latin-1")), (b"SSND", big), (b"ID3 ", id3([frame("TALB", words(ALBUM, 0))])), form=b"AIFF", big=True), "NAME and AUTH, the album from ID3v2", big, "aiff", title=TITLE, artists=[ARTIST], album=ALBUM)
    turned = bytes(8) + beeps
    chunked("sowt.aifc", riff((b"FVER", u32(0xA2805140)), (b"COMM", comm(2000, more=b"sowt\0\0")), (b"SSND", turned), form=b"AIFC", big=True), "AIFC with the low byte first", turned, "aiff")

    # WMA and WebM
    whole("tags.wma", asf([ASF_FILE, ASF_STREAM, asf_texts(TITLE, ARTIST), asf_more([("WM/AlbumTitle", ALBUM), ("WM/Provider", "x")])]), "title, author and album; 5 s less the 3 s of lead-in", "wma", 2.0, 44100, 2, title=TITLE, artists=[ARTIST], album=ALBUM)
    for name, g in [("content", "2211B3FB-BD23-11D2-B4B7-00A0C955FC6E"), ("extended", "298AE614-2622-4C17-B935-DAE07EE9289C"), ("advanced", "43058533-6981-49E6-9B74-AD12CB86D58C")]:
        add(f"protected-{name}.wma", asf([ASF_FILE, ASF_STREAM, (g, bytes(16))]), f"an empty protection object ({name})", problem="protected")
    whole("sound.webm", matroska(b"webm", [AUDIO_TRACK]), "WebM with Opus; its tags aren't read", "webm", 1.5, 48000, 2)
    whole("sound.mka", matroska(b"matroska", [AUDIO_TRACK]), "Matroska with sound only", "mka", 1.5, 48000, 2)
    add("video.webm", matroska(b"webm", [VIDEO_TRACK, AUDIO_TRACK]), "with a video track", problem="unsupported")

    # Where the readers of the two apps once differed
    add_mp3("odd-texts.mp3", "every kind of space is a plain one except one that holds words together, a line break is one, what isn't shown goes; each artist is decoded by itself and is there once; a code no version has is Latin-1",
            id3([frame("TIT2", words("\u2003Testton\r\n1\x07\u3000\u00a0Live\u200b\t", 3), 4), frame("TPE1", b"\0Test\xfcn\0" + "Testkünstler\0Testün".encode() + b"\0Testk\xfcnstler", 4),
                 frame("TALB", b"\x09Testalb\xfcm", 4), frame("TSRC", words("de-xx0-26-00001ä", 3), 4), frame("USLT", b"\3deu\0" + "La\r\n\u0301la\rla".encode(), 4)], 4),
            title="Testton 1 \u00a0Live\u200b", artists=["Testün", ARTIST], album="Testalbüm", isrc="DEXX02600001", text="La\n\u0301la\nla")
    add_mp3("half-letters.mp3", "half a character and the mark of UTF-16 the wrong way round are the sign for a broken one", id3([frame("TIT2", b"\1\xff\xfeT\0\x3d\xd8n\0"), frame("TALB", b"\1\xff\xfeA\0\xfe\xffB\0")]), title="T\ufffdn", album="A\ufffdB")
    add_mp3("lyrics-parts.mp3", "[Chorus] in front of the times isn't a line without one", id3([frame("USLT", b"\0deu\0[Chorus]\n[#: x]\n[00:01.00]La la")]), timedText="[Chorus]\n[#: x]\n[00:01.00]La la")
    chunked("long-info.wav", riff((b"fmt ", fmt()), (b"LIST", info((b"INAM", b"Testton 1\0\xff\xfe"), (b"IART", b"a" * 3999 + "ü".encode()))), (b"data", beeps)), "what stands behind a zero byte doesn't make a text Latin-1, nor does the place where a long one is cut", beeps, "wav", title=TITLE, artists=["a" * 500])
    packed = l16(0x11) + l16(1) + l32(8000) + l32(4000) + l16(256) + l16(4)
    add_mp3("many-artists.mp3", "of 101 artists the first 100", id3([frame("TPE1", words("\0".join(f"Ton {n}" for n in range(101)), 3), 4)], 4), artists=[f"Ton {n}" for n in range(100)])
    add("packed.wav", riff((b"fmt ", packed), (b"data", beeps)), "a packed kind: the header's bytes a second, not its blocks", "wav", 1, 8000, 1, [(44, len(beeps))])
    add("no-block.wav", riff((b"fmt ", l16(1) + l16(1) + l32(8000) + l32(16000) + l16(0) + l16(16)), (b"data", beeps)), "a block of 0 bytes: the header's bytes a second", "wav", 0.25, 8000, 1, [(44, len(beeps))])
    add("odd-rate.aiff", riff((b"COMM", u16(1) + u32(2000) + u16(16) + u16(16383 + 12) + u64(int(8000.5 * 2 ** 51))), (b"SSND", big), form=b"AIFF", big=True), "half a sample a second", "aiff", 2000 / 8000.5, 8001, 1, [(46, len(big))])
    parts = matroska(b"webm\0", [AUDIO_TRACK, ebml("AE", ebml("83", b"\2"), ebml("E1", ebml("9F", b"\1")))])
    at = parts.index(bytes.fromhex("18538067")) + 4
    whole("unknown-size.webm", parts[:at] + b"\xff" + parts[at + 4:] + b"\0\0\0", "its size wasn't known when it was written, what follows is broken; the first of two sound tracks", "webm", 1.5, 48000, 2)
    one, other = opus([("TITLE", TITLE)]), opus([("TITLE", "Testton 2")], granule=999999, serial=8)
    page = one.index(b"OggS", 4)
    whole("two-streams.opus", one[:page] + other[:other.index(b"OggS", 4)] + one[page:] + other[other.rindex(b"OggS"):], "pages of another stream between its own", "opus", 0.5, 48000, 2, title=TITLE)
    add("short-head.opus", ogg([(b"OpusHead\1\2", 0), (b"OpusTags" + comments([]), 0), (b"\xfc\xff\xfe", 960)]), "cut off in what says that it is Opus", problem="damaged")
    head = b"fLaC" + flac_block(0, b"") + flac_block(0, streaminfo(beep)) + flac_block(6, u32(3) + u32(3) + b"-->" + u32(0) + bytes(16) + u32(9) + b"cover.png", True)
    add("empty-info.flac", head + sound, "an empty block where the length should be, then one with it; a picture that is only an address", "flac", 0.25, 8000, 1, [(len(head), len(sound))])

    # Damaged
    add("empty.mp3", b"", "nothing in it", problem="damaged")
    add("text.mp3", "Das ist kein Ton, nur ein Satz.\n".encode() * 20, "text called .mp3", problem="damaged")
    add("tag-only.mp3", id3(four(3, 1)), "a tag and no sound", problem="damaged")
    add("cut.m4a", files["tags.m4a"][:600], "cut off before the boxes that describe the sound", problem="damaged")
    add("cut.flac", files["plain.flac"][:20], "cut off in the first block", problem="damaged")
    add("silent.wav", riff((b"fmt ", fmt()), (b"data", b"")), "no sound in it: the length is 0", problem="damaged")
    add("no-pages.ogg", vorbis(items)[:60], "cut off in the second page", problem="damaged")
    add("cut.wma", files["tags.wma"][:40], "cut off in the header", problem="damaged")

    # Too much: a small file and what goes into it
    def more_of(about, name, at, pattern, count, sound=None, **e):
        large.append({"about": about, "file": name, "insert": {"at": at, "hex": pattern.hex(), "count": count}, "expect": e} | ({"sound": [sound]} if sound else {}))
    t = frame("TIT2", words(TITLE, 0))
    rest = lambda n, picture_size: t + b"APIC" + u32(picture_size) + b"\0\0" + b"\0image/png\0\3\0" + GREEN
    fits, over = 12 * 1024 * 1024, 12 * 1024 * 1024 + 1
    for name, n, about in [("picture-12mb.mp3", fits, "a picture of exactly 12 MiB is taken"), ("picture-over.mp3", over, "a picture one byte over 12 MiB is left out, the title stays")]:
        zeros = n - len(GREEN)
        body = rest(0, n + 13)
        data = b"ID3\3\0\0" + safe(len(body) + zeros) + body + plain
        files[name] = data
        e = {"title": TITLE}
        if n == fits:
            e["picture"] = {"length": n, "sha256": hashlib.sha256(GREEN + bytes(zeros)).hexdigest(), "offset": 10 + len(body) - len(GREEN)}
        more_of(about, name, 10 + len(body), b"\0", zeros, format="mp3", seconds=round(20 * 1152 / 44100, 6), tags=e)
    limit = 32 * 1024 * 1024
    data = b"ID3\3\0\0" + safe(limit + 1) + t + plain
    files["tag-over.mp3"] = data
    more_of("a tag of more than 32 MiB isn't read, the sound behind it is", "tag-over.mp3", 10 + len(t), b"\0", limit + 1 - len(t), format="mp3", seconds=round(20 * 1152 / 44100, 6), tags={})
    lyric = b"\0deu\0"
    text_limit = 512 * 1024
    data = b"ID3\3\0\0" + safe(len(t) + 10 + 5 + text_limit + 1) + t + b"USLT" + u32(5 + text_limit + 1) + b"\0\0" + lyric + plain
    files["words-over.mp3"] = data
    more_of("words of more than 512 KiB are left out", "words-over.mp3", 10 + len(t) + 15, b"a", text_limit + 1, format="mp3", seconds=round(20 * 1152 / 44100, 6), tags={"title": TITLE})
    m = files["front.m4a"]
    more_of("9000 empty boxes in front: read on", "front.m4a", len(FTYP), box("free"), 9000, format="m4a", seconds=0.5, tags={})
    more_of("more than 10000 boxes: given up", "front.m4a", len(FTYP), box("free"), 10001, problem="damaged")
    n, mp3_facts = len(plain), dict(format="mp3", seconds=round(20 * 1152 / 44100, 6))
    old = dict(title=TITLE, artists=[ARTIST], album=ALBUM, year=2026, track=3)
    end_tag = b"APETAGEX" + l32(2000) + l32(32) + bytes(16)
    more_of("100 tags at the end: none of them is sound", "ape.mp3", n, end_tag, 99, **mp3_facts, tags=old, sound=[0, n])
    # The last frame has something behind it that is none, and doesn't count.
    more_of("101 tags at the end: only 100 are looked at", "ape.mp3", n, end_tag, 100, format="mp3", seconds=round(19 * 1152 / 44100, 6), tags=old, sound=[0, n + 32])
    block = id3([frame("TXXX", b"\0")] * 10)
    more_of("more than 10000 frames in the blocks in front: the tag at the end still is no sound", "ape.mp3", 0, block, 1001, **mp3_facts, tags={}, sound=[1001 * len(block), n])
    more_of("10000 blocks in front: the sound is behind them", "plain.mp3", 0, id3([]), 10000, **mp3_facts, tags={}, sound=[10000 * 10, n])
    more_of("more than 10000 blocks in front: given up", "plain.mp3", 0, id3([]), 10001, problem="damaged")
    deep = box("moov", mvhd(22050), aac)
    nested = b""
    for _ in range(40):
        nested = box("udta", nested)
    add("deep.m4a", FTYP + box("moov", mvhd(22050), aac, nested) + box("mdat", media), "40 boxes in one another: no deeper than 16, the song is whole", "m4a", 0.5, 44100, 2, [(len(FTYP) + len(box("moov", mvhd(22050), aac, nested)) + 8, len(media))])


def made(length):
    """The bytes own-prints.json makes itself."""
    return bytes((i * 7 + (i >> 8) * 13 + (i >> 16) * 31) & 0xFF for i in range(length))


ABOUT_TAGS = ("OwnFacts.read(bytes, fileExtension) for the files in own-audio (docs/own-files.md, 'Reading files'). scripts/own-audio-fixtures.py makes this list and the files; change it there. "
              "'fileExtension' is given only when it isn't the file's own. Expected: 'problem' (none when it is missing; with one nothing else is looked at), 'format', 'seconds' (within 0.001), 'kbps' (bytes of sound * 8 / seconds / 1000, rounded, half up), 'sampleRate', 'channels' and 'tags'. "
              "A tag that isn't in 'tags' must be missing. 'picture' is the picture itself, with 'offset' when it stands in the file in one piece as it is. A picture without an offset must be put together (unsynchronisation, Base64, pages).")
ABOUT_LARGE = ("Files too big to keep: 'file' with the bytes of 'hex', 'count' times in a row, put in at the offset 'at' (not the last bytes but those from there on move back). Made in memory by the test. The kbps, sample rate and channels aren't looked at here. 'sound' says where the sound is, as in own-prints.json, when that is what counts. "
               "The files picture-*.mp3, tag-over.mp3 and words-over.mp3 are only for this list: without the bytes they are broken.")
ABOUT_PRINTS = ("OwnPrint.of for the files in own-audio (docs/own-files.md, 'The id'). scripts/own-audio-fixtures.py makes this list; change it there. 'sound': the pieces of the file that are its sound, [start, length], one after the other. 'print': the first 40 hex digits.")
ABOUT_SAME = "Files with the same sound: the same print. Those in 'different' all have different ones."
ABOUT_MADE = ("Sound made in memory: 'length' bytes, the one at i is (i * 7 + (i >> 8) * 13 + (i >> 16) * 31) & 255, all of them the sound. Up to 327680 bytes all count, above that five pieces of 65536.")


def lists():
    line = lambda x: "    " + json.dumps(x, ensure_ascii=False)
    rows = lambda items: "[\n" + ",\n".join(line(i) for i in items) + "\n  ]"
    say = lambda x: json.dumps(x, ensure_ascii=False)
    by = {}
    for p in prints:
        by.setdefault(p["print"], []).append(p["file"])
    same = [v for v in by.values() if len(v) > 1]
    different = ["tags.ogg", "retagged.ogg", "tags.opus", "picture.opus", "plain.mp3", "other-sound.mp3", "vbr-no-header.mp3", "plain.flac", "clicks.flac", "plain.wav", "tags.aiff", "sowt.aifc", "tags.m4a", "adts.aac"]
    assert len({p["print"] for p in prints if p["file"] in different}) == len(different)
    sizes = [0, 1, 65536, 327679, 327680, 327681, 400003, 1000000]
    makes = [{"length": n, "print": print_of(made(n))} for n in sizes]
    return {
        "own-tags.json": f'{{\n  "about": {say(ABOUT_TAGS)},\n  "files": {rows(tags)},\n  "aboutLarge": {say(ABOUT_LARGE)},\n  "large": {rows(large)}\n}}\n',
        "own-prints.json": f'{{\n  "about": {say(ABOUT_PRINTS)},\n  "files": {rows(prints)},\n  "aboutSame": {say(ABOUT_SAME)},\n  "same": {rows(same)},\n  "different": {say(different)},\n  "aboutMade": {say(ABOUT_MADE)},\n  "made": {rows(makes)}\n}}\n',
    }


def many(folder, count):
    """Short WAV files with different sound and tags, ten an album in a folder of its own."""
    folder = pathlib.Path(folder)
    for n in range(count):
        album = n // 10 + 1
        samples = pcm(tone(1, hertz=200 + n % 50 * 20)[:-1] + [n % 32768])
        texts = info((b"INAM", f"Testton {n + 1}".encode()), (b"IART", f"Testkünstler {album % 40 + 1}".encode()), (b"IPRD", f"Testalbum {album}".encode()), (b"ITRK", str(n % 10 + 1).encode()))
        place = folder / f"Testalbum {album}"
        place.mkdir(parents=True, exist_ok=True)
        # The number in the last sample and in front of the texts makes every file's sound its own.
        (place / f"{n % 10 + 1:02d} Testton {n + 1}.wav").write_bytes(riff((b"fmt ", fmt()), (b"LIST", texts), (b"data", samples + l32(n))))
    print(f"{count} files in {folder}")


def main():
    if sys.argv[1:2] == ["--many"]:
        many(sys.argv[2], int(sys.argv[3]))
        return 0
    check = sys.argv[1:] == ["--check"]
    if sys.argv[1:] and not check:
        print(__doc__)
        return 2
    build()
    want = {f"own-audio/{name}": data for name, data in files.items()}
    want.update({name: text.encode() for name, text in lists().items()})
    here = {f"own-audio/{p.name}" for p in (FIXTURES / "own-audio").glob("[!.]*")} if (FIXTURES / "own-audio").is_dir() else set()
    wrong = sorted(here - want.keys())
    for name, data in want.items():
        path = FIXTURES / name
        # A Windows checkout may have CRLF in the lists.
        have = path.read_bytes() if path.exists() else None
        if have != data and not (name.endswith(".json") and have is not None and have.replace(b"\r\n", b"\n") == data):
            wrong.append(name)
            if not check:
                path.parent.mkdir(exist_ok=True)
                path.write_bytes(data)
    if not check:
        for name in here - want.keys():
            (FIXTURES / name).unlink()
    print(f"{len(files)} files, {sum(map(len, files.values()))} bytes, {len(tags)} readings, {len(prints)} prints; " + (("would change: " if check else "written: ") + ", ".join(wrong) if wrong else "nothing to change"))
    return 1 if check and wrong else 0


if __name__ == "__main__":
    sys.exit(main())
