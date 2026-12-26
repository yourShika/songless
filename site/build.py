#!/usr/bin/env python3
"""Builds the website (GitHub Pages) into build/site: English at the root, German in de/, Polish in pl/.

  python -I site/build.py             build
  python -I site/build.py --serve     build and show it on http://127.0.0.1:8123/songless/
Texts: site/src/<language>.json. Pictures: site/img. No packages needed. The pages load nothing from other sites but the
list of releases from GitHub. Publishing: docs/maintainers.md#the-website.
"""
import functools
import hashlib
import html
import http.server
import json
import math
import pathlib
import random
import shutil
import sys

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE.parent / "build" / "site"
BASE = "https://yourshika.github.io/songless/"
REPO = "https://github.com/yourShika/songless"
SOURCE = "https://raw.githubusercontent.com/yourShika/songless/main/sidestore/source.json"
# AltStore's own page for a source: on the iPhone it opens AltStore, elsewhere it shows the app.
ALTSTORE = "https://altstore.io/source/" + SOURCE.removeprefix("https://") + "?app=dev.openmusic.OpenMusicMobile"
LANGS = {"en": "English", "de": "Deutsch", "pl": "Polski"}
PAGES = {"index": "", "install": "install/", "updates": "updates/", "privacy": "privacy/", "terms": "terms/"}
ART = ["sc-al15", "sp-al2", "yt-al14", "sp-al12", "yt-al16", "yt-al21", "sp-al16", "yt-al5", "sc-al6"]
e = functools.partial(html.escape, quote=True)


def size(path):
    """Width and height of a WebP, from its header (extended, lossless or lossy)."""
    b = path.read_bytes()[:32]
    if b[12:16] == b"VP8X":
        return 1 + int.from_bytes(b[24:27], "little"), 1 + int.from_bytes(b[27:30], "little")
    if b[12:16] == b"VP8L":
        n = int.from_bytes(b[21:25], "little")
        return (n & 0x3FFF) + 1, (n >> 14 & 0x3FFF) + 1
    return int.from_bytes(b[26:28], "little") & 0x3FFF, int.from_bytes(b[28:30], "little") & 0x3FFF


def picture(up, name, alt, sizes, first=False):
    """The picture with its small version, and the light one when there is one."""
    def srcset(n):
        small = HERE / "img" / f"{n}-s.webp"
        return (f"{up}img/{n}-s.webp {size(small)[0]}w, " if small.exists() else "") + f"{up}img/{n}.webp {size(HERE / 'img' / f'{n}.webp')[0]}w"
    w, h = size(HERE / "img" / f"{name}.webp")
    light = (f'<source media="(prefers-color-scheme: light)" srcset="{srcset(name + "-light")}" sizes="{sizes}">'
             if (HERE / "img" / f"{name}-light.webp").exists() else "")
    load = 'fetchpriority="high"' if first else 'loading="lazy" decoding="async"'
    return (f'<picture>{light}<img src="{up}img/{name}.webp" srcset="{srcset(name)}" sizes="{sizes}" '
            f'width="{w}" height="{h}" alt="{e(alt)}" {load}></picture>')


TAGS = {"ios": "ios-v", "windows": "windows-v", "android": "android-v"}


def get(app, label, second=False):
    return (f'<a class="button{" second" if second else ""}" data-app="{app}" '
            f'href="{REPO}/releases?q={TAGS[app]}&amp;expanded=true">{e(label)}</a>')


def downloads(t, here):
    def box(app, words):
        return (f'<div class="rise"><h3>{e(words[0])}</h3><p>{e(words[1])}</p><p class="version" data-app="{app}"></p>'
                f'<div class="go">{get(app, words[2])}</div></div>')
    g = t["get"]
    return f'<div class="get">{box("ios", g["ios"])}{box("windows", g["win"])}{box("android", g["android"])}</div><p class="fine"><a href="{here}terms/">{e(g["terms"])}</a></p>'


# The scene "One playlist. Three services.": nine covers fly to the places they have in the two captures of the playlist.
# Everything is measured in hundredths of the picture's width (cqw).
COVERS = [("yt-al0", 0), ("sp-al1", 1), ("sc-al4", 2), ("yt-al6", 0), ("sp-al7", 1), ("sc-al21", 2), ("yt-al9", 0), ("sc-al1", 2), ("sp-al4", 1)]
SERVICES = ["YouTube Music", "Spotify", "SoundCloud"]


def covers(up):
    """Where each cover starts (a fan per service; a row per service on a phone) and lands."""
    out, slots, count = "", "", [0, 0, 0]
    for i, (name, service) in enumerate(COVERS):
        n = count[service]
        count[service] += 1
        fan = [(-9, 2, -10), (9, 2.6, 9), (0, -1.6, -2)][n]
        start = (-2 + 52 * service + fan[0], 29 + fan[1])
        small = (6 + 44 * n, 24 + 62 * service)
        if i < 4:                                                                            # the playlist's own cover: 2 × 2
            end, size = (297 + 58 + 116 * (i % 2), 77 + 58 + 116 * (i // 2)), 116
            small_end, small_size = (178 + 168.75 + 337.5 * (i % 2), 275 + 168.75 + 337.5 * (i // 2)), 337.5
        else:                                                                                # the songs' rows
            end, size = (317, 429 + 56 * i), 40
            small_end, small_size = (515, 612), 160
        values = {"x0": start[0], "y0": start[1], "x1": end[0] / 14.4, "y1": end[1] / 14.4, "k": size / 14.4 / 22,
                  "mx0": small[0], "my0": small[1], "mx1": small_end[0] / 10.3, "my1": small_end[1] / 10.3, "mk": small_size / 10.3 / 38}
        style = ";".join(f"--{k}:{v:.4g}" for k, v in values.items())
        # An empty place over the capture until the cover lands on it.
        slots += (f'<i class="slot{"" if i < 4 else " row-song"}" style="--i:{i};--sx:{(end[0] - size / 2) / 14.4:.4g};--sy:{(end[1] - size / 2) / 14.4:.4g};--sw:{size / 14.4:.4g};'
                  f'--mx:{(small_end[0] - small_size / 2) / 10.3:.4g};--my:{(small_end[1] - small_size / 2) / 10.3:.4g};--mw:{small_size / 10.3:.4g}"></i>')
        out += (f'<img class="fly{"" if i < 4 else " row-song"}" style="--i:{i};--r:{fan[2]}deg;{style}" src="{up}art/{name}.jpg" '
                f'width="640" height="640" alt="" loading="lazy" decoding="async">')
    labels = "".join(f'<span class="service" style="--s:{i}">{name}</span>' for i, name in enumerate(SERVICES))
    return f'<div class="slots" aria-hidden="true">{slots}</div></div><div class="covers" aria-hidden="true">{out}{labels}</div>'


def film(up, name, alt, small=False):
    """Four lines of the lyrics in a row: the captured background, and the lines as layers that move up as in the app."""
    w, h = size(HERE / "img" / f"{name}.webp")
    lines = "".join(f'<img class="line" style="--n:{i}" src="{up}img/{name}-{i}.webp" alt="" loading="lazy" decoding="async">' for i in range(4))
    return (f'<div class="film{" tall" if small else ""}"><img src="{up}img/{name}.webp" width="{w}" height="{h}" alt="{e(alt)}" loading="lazy" decoding="async">'
            f"{lines}</div>")


def wave(seed, n=64):
    """Bars of a made-up song as one SVG path."""
    r, bars = random.Random(seed), ""
    for i in range(n):
        body = .34 + .3 * math.sin(i / n * math.pi * 3.2 + seed) ** 2
        v = max(.08, min(1, body + r.uniform(-.2, .26) + (.22 if i % 4 == 0 else 0)))
        bars += f"M{i * 10 + 5} {50 - 46 * v:.1f}v{92 * v:.1f}"
    return f'<svg viewBox="0 0 {n * 10} 100" preserveAspectRatio="none" aria-hidden="true"><path d="{bars}"/></svg>'


PRESETS = {"flat": [0] * 10, "bass": [6, 5.5, 4.5, 2.5, 1, 0, 0, 0, 0, 0], "vocal": [-2, -2, -1, .5, 2, 3.5, 3.5, 2, .5, -1],
           "electronic": [5, 4.5, 2, 0, -1.5, 1, .5, 1.5, 4, 4.5]}                                   # as in the app (Equalizer.cs)
BANDS = ["32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"]


def index(t, up, here):
    full, flow, discover, eq, stats = (t["look"][k] for k in ("full", "flow", "discover", "eq", "stats"))
    hero, dev, droid = t["hero"], t["devices"], t["android"]
    lines = "".join(f'<span class="up"><span style="--i:{i}">{e(x.rstrip("."))}.</span></span> ' for i, x in enumerate(hero["h"].split(". ")))
    sentences = " ".join(f"<span>{e(x.rstrip('.'))}.</span>" for x in dev["h"].split(". "))
    words = " ".join(f'<span style="--i:{i}">{e(w)}</span>' for i, w in enumerate(t["say"].split()))
    cards = "".join(
        f'<article class="card"><div class="frame"><img src="{up}art/{ART[i]}.jpg" width="640" height="640" alt="" loading="lazy" decoding="async"></div>'
        f'<div class="words"><h3>{e(h)}</h3><p>{e(p)}</p></div></article>' for i, (h, p) in enumerate(t["more"]["cards"]))
    facts = "".join(f'<div class="rise"><h3>{e(h)}</h3><p>{e(p)}</p></div>' for h, p in t["private"]["facts"])
    faq = "".join(f"<details><summary>{e(q)}</summary><p>{e(a)}</p></details>" for q, a in t["faq"]["items"])
    bands = "".join(f'<span class="band" style="--b:{i};--g:{g / 7:.3g}"><i></i><b></b><small>{BANDS[i]}</small></span>' for i, g in enumerate(PRESETS["bass"]))
    chips = "".join(f'<button type="button" data-gains="{" ".join(map(str, PRESETS[k]))}" aria-pressed="{"true" if k == "bass" else "false"}">{e(name)}</button>'
                    for k, name in zip(PRESETS, eq[2]))

    def cover(name, extra=""):
        return f'<img{extra} src="{up}art/{name}.jpg" width="640" height="640" alt="" loading="lazy" decoding="async">'
    return f"""
<section class="hero"><img class="glow" src="{up}img/glow.webp" width="192" height="96" alt=""><div class="wrap">
<h1>{lines}</h1><p class="lead">{e(hero["p"])}</p>
<div class="go"><a class="button" data-here data-ios="{e(hero["ios"])}" data-windows="{e(hero["win"])}" data-android="{e(hero["android"])}" data-ios-href="{here}install/#iphone" href="#get">{e(hero["get"])}</a><a class="button second" href="{here}install/">{e(hero["how"])}</a></div>
<div class="stage"><div class="drift mid"><div class="window">{picture(up, "home", hero["alt"], "(max-width: 900px) 100vw, 900px", True)}</div></div>
<div class="drift left"><div class="phone">{picture(up, "android-player", hero["droid"], "(max-width: 900px) 40vw, 240px", True)}</div></div>
<div class="drift right"><div class="phone">{picture(up, "phone", hero["phone"], "(max-width: 900px) 40vw, 240px", True)}</div></div></div>
</div></section>
<section class="statement"><div class="wrap"><p class="say">{words}</p></div></section>
<section id="features" class="scene merge"><div class="pin"><div class="wrap">
<h2>{e(t["mix"]["h"])}</h2><p class="lead">{e(t["mix"]["p"])}</p>
<div class="box"><div class="arrive"><div class="window only-wide">{picture(up, "mix", t["mix"]["alt"], "(max-width: 1220px) 100vw, 1000px")}</div>
<div class="phone only-small">{picture(up, "android-mix", t["mix"]["small"], "75vw")}</div>{covers(up)}</div>
</div></div></section>
<section class="scene lyrics"><div class="pin"><div class="wrap">
<h2>{e(t["look"]["h"])}</h2><p class="lead">{e(full[1])}</p>
<div class="grow"><div class="only-wide">{film(up, "film", full[2])}</div><div class="only-small">{film(up, "android-film", full[2], True)}</div></div>
</div></div></section>
<section class="next"><div class="wrap"><div class="tiles">
<div class="tile wide rise flow"><div class="words"><h3>{e(flow[0])}</h3><p>{e(flow[1])}</p></div>
<div class="mixing" aria-hidden="true">{cover("sp-al11", ' class="out"')}<div class="waves"><div class="roll"><div class="a">{wave(3)}</div><div class="b">{wave(8)}</div></div></div>{cover("sp-al21", ' class="on"')}</div></div>
<div class="tile rise eq"><div class="words"><h3>{e(eq[0])}</h3><p>{e(eq[1])}</p></div>
<div class="bands" aria-hidden="true">{bands}</div><div class="chips" role="group" aria-label="{e(eq[0])}">{chips}</div></div>
<div class="tile rise discover"><div class="words"><h3>{e(discover[0])}</h3><p>{e(discover[1])}</p></div>
<div class="line-up" aria-hidden="true">{cover("yt-al12")}{cover("sc-al2")}{cover("sc-al12", ' class="new"')}{cover("sp-al14", ' class="after"')}{cover("yt-al24", ' class="after"')}</div></div>
<div class="tile wide rise"><div class="words"><h3>{e(stats[0])}</h3><p>{e(stats[1])}</p></div><div class="corner">{picture(up, "stats", stats[2], "(max-width: 900px) 100vw, 780px")}</div></div>
</div></div></section>
<section class="scene handoff"><div class="pin"><div class="wrap">
<h2>{sentences}</h2><p class="lead">{e(dev["p"])}</p>
<div class="box"><div class="window">{picture(up, "np", dev["alt"], "(max-width: 900px) 100vw, 800px")}<picture class="away from"><source media="(prefers-color-scheme: light)" srcset="{up}img/np-light-away.webp"><img src="{up}img/np-away.webp" width="360" height="248" alt="" loading="lazy"></picture></div>
<div class="phone">{picture(up, "phone", hero["phone"], "(max-width: 900px) 46vw, 240px")}<picture class="away to"><img src="{up}img/phone-away.webp" width="360" height="783" alt="" loading="lazy"></picture></div>
<div class="song" aria-hidden="true"><div><img src="{up}img/song.webp" width="577" height="577" alt="" loading="lazy"></div></div>
<p class="where"><span class="first" aria-hidden="true">{e(dev["first"])}</span><span class="then">{e(dev["then"])}</span></p></div>
</div></div></section>
<section class="droid"><div class="wrap pair">
<div class="phones rise"><div class="phone back">{picture(up, "android-home", droid["home"], "(max-width: 900px) 44vw, 270px")}</div><div class="phone front">{picture(up, "android-queue", droid["queue"], "(max-width: 900px) 44vw, 270px")}</div></div>
<div class="rise"><h2>{e(droid["h"])}</h2><p class="lead">{e(droid["p"])}</p><p class="lead">{e(droid["also"])}</p><div class="go">{get("android", hero["android"])}</div></div>
</div></section>
<section class="next"><div class="wrap"><h2 class="rise">{e(t["more"]["h"])}</h2></div>
<div class="row" tabindex="0" role="region" aria-label="{e(t["more"]["h"])}">{cards}</div>
<div class="wrap arrows" hidden><button type="button" class="back" aria-label="{e(t["more"]["back"])}"></button><button type="button" aria-label="{e(t["more"]["on"])}"></button></div></section>
<section class="next"><div class="wrap"><h2 class="rise">{e(t["private"]["h"])}</h2><div class="facts">{facts}</div></div></section>
<section id="get" class="next"><div class="wrap"><h2 class="rise">{e(t["get"]["h"])}</h2>{downloads(t, here)}
<p class="lead"><a href="{here}install/">{e(t["get"]["how"])}</a></p></div></section>
<section class="next"><div class="wrap"><h2>{e(t["faq"]["h"])}</h2><div class="faq">{faq}</div></div></section>"""


def install(t, up, here):
    i = t["install"]

    def steps(items):
        out = ""
        for step in items:
            more = step[2] if len(step) > 2 else None
            extra = ""
            if more == "source":
                extra = (f'<div class="copy"><code>{SOURCE}</code></div><div class="copy">'
                         f'<button type="button" class="button small" data-copy="{SOURCE}" data-done="{e(i["done"])}">{e(i["copy"])}</button>'
                         f'<a class="button second small" href="sidestore://source?url={SOURCE}">{e(i["add"])}</a>'
                         f'<a class="button second small" href="{ALTSTORE}">{e(i["addalt"])}</a></div>')
            elif more:
                extra = '<div class="copy">' + "".join(f'<a href="{u}">{e(label)}</a>' for u, label in step[2:]) + "</div>"
            out += f"<li><h3>{e(step[0])}</h3><p>{e(step[1])}</p>{extra}</li>"
        return f'<ol class="steps">{out}</ol>'

    def part(anchor, head, body, after=""):
        return f'<h2 id="{anchor}">{e(head)}</h2><p class="lead">{e(body)}</p>{after}'

    def link(url, label):
        return f'<p class="lead"><a href="{url}">{e(label)}</a></p>'
    return f"""<div class="wrap page"><h1>{e(i["h"])}</h1><p class="lead">{e(i["p"])}</p>
<div class="go"><a class="button second small" href="#iphone">{e(t["get"]["ios"][0])}</a><a class="button second small" href="#windows">{e(i["win"])}</a><a class="button second small" href="#android">{e(i["droid"])}</a></div>
{part("iphone", i["ios"], i["iosp"], steps(i["iossteps"]))}
{part("ipa", i["alt"], i["altp"], f'<div class="go">{get("ios", t["get"]["ios"][2])}</div>')}
{part("windows", i["win"], i["winp"], steps(i["winsteps"]) + f'<div class="go">{get("windows", t["get"]["win"][2])}</div>')}
{part("android", i["droid"], i["droidp"], steps(i["droidsteps"]) + f'<div class="go">{get("android", t["get"]["android"][2])}</div>')}
{part("spotify", i["spotify"], i["spotifyp"], link(REPO + "/blob/main/docs/spotify.md", i["spotifylink"]))}
{part("devices", i["link"], i["linkp"])}
{part("server", i["server"], i["serverp"], link(REPO + "/blob/main/hub/server/ANLEITUNG.md", i["serverlink"]))}
{part("help", i["help"], i["helpp"], link(REPO + "/blob/main/docs/troubleshooting.md", i["helplink"]))}</div>"""


def updates(t, up, here):
    u = t["updates"]
    news = "".join(f'<div class="rise"><h3>{e(h)}</h3><p>{e(p)}</p></div>' for h, p in u["news"])
    return f"""<div class="wrap page"><h1>{e(u["h"])}</h1><p class="lead">{e(u["p"])}</p>
<div class="news">{news}</div>
<h2>{e(u["now"])}</h2>{downloads(t, here)}
<h2>{e(u["how"])}</h2><p class="lead">{e(u["howp"])}</p>
<h2>{e(u["list"])}</h2><p class="lead">{e(u["listp"])}</p>
<p class="lead"><a href="{REPO}/blob/main/CHANGELOG.md">{e(u["listlink"])}</a></p></div>"""


def legal(t, up, here, name):
    """Privacy and terms: parts of paragraphs; a list among them is a row of links."""
    def body(x):
        if isinstance(x, str):
            return f"<p>{e(x)}</p>"
        return '<p class="links">' + "".join(f'<a href="{e(url)}">{e(label)}</a>' for url, label in x) + "</p>"
    parts = "".join(f'<h2>{e(h)}</h2>{"".join(map(body, items))}' for h, items in t[name]["parts"])
    return f'<div class="wrap page legal"><h1>{e(t[name]["h"])}</h1><p class="lead">{e(t[name]["p"])}</p>{parts}</div>'


def page(lang, name, stamp):
    t = json.loads((HERE / "src" / f"{lang}.json").read_text(encoding="utf-8"))
    root = {"en": ""}.get(lang, lang + "/")                       # where this language lives
    path = root + PAGES[name]
    up = "../" * path.count("/") or "./"                          # from this page to the site's root
    here = up + root
    body = legal(t, up, here, name) if name in ("privacy", "terms") else {"index": index, "install": install, "updates": updates}[name](t, up, here)
    title = t["title"] if name == "index" else t[name]["title"]
    f, n = t["footer"], t["nav"]

    def place(lang):
        return ("" if lang == "en" else lang + "/") + PAGES[name]
    alternates = "".join(f'<link rel="alternate" hreflang="{l}" href="{BASE}{place(l)}">' for l in LANGS)
    langs = "".join(f'<a lang="{l}" hreflang="{l}" aria-label="{label}"{" aria-current=true" if l == lang else ""} '
                    f'href="{up}{place(l)}">{l.upper()}</a>' for l, label in LANGS.items())

    def current(x):
        return ' aria-current="page"' if x == name else ""
    return f"""<!doctype html>
<html lang="{lang}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>{e(title)}</title><meta name="description" content="{e(t["description"])}">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src https://api.github.com; base-uri 'none'; form-action 'none'">
<meta name="referrer" content="no-referrer"><meta name="color-scheme" content="light dark">
<link rel="canonical" href="{BASE}{path}">{alternates}<link rel="icon" type="image/png" href="{up}img/icon.png"><link rel="apple-touch-icon" href="{up}img/icon.png">
<meta property="og:title" content="{e(title)}"><meta property="og:description" content="{e(t["description"])}"><meta property="og:type" content="website">
<meta property="og:url" content="{BASE}{path}"><meta property="og:image" content="{BASE}img/social.jpg"><meta name="twitter:card" content="summary_large_image">
<link rel="stylesheet" href="{up}site.css?{stamp}"><script type="module" src="{up}site.js?{stamp}"></script></head>
<body><a class="skip" href="#main">{e(t["skip"])}</a>
<header class="bar"><div class="wrap"><a class="brand" href="{here}"><img src="{up}img/icon.png" width="26" height="26" alt="">Songless</a>
<nav aria-label="Songless"><a href="{here}#features">{e(n["features"])}</a><a href="{here}install/"{current("install")}>{e(n["install"])}</a><a href="{here}updates/"{current("updates")}>{e(n["updates"])}</a><a class="keep" href="{here}#get">{e(n["get"])}</a></nav>
<div class="langs">{langs}</div></div><span class="played" aria-hidden="true"></span></header>
<main id="main">{body}</main>
<footer><div class="wrap"><nav aria-label="Links"><a href="{here}install/">{e(n["install"])}</a><a href="{here}updates/">{e(n["updates"])}</a><a href="{REPO}">{e(f["code"])}</a><a href="{REPO}/blob/main/CHANGELOG.md">{e(f["changelog"])}</a><a href="{here}privacy/"{current("privacy")}>{e(f["privacy"])}</a><a href="{here}terms/"{current("terms")}>{e(f["terms"])}</a><a href="{REPO}/issues">{e(f["report"])}</a></nav>
<p>{e(f["note"])}</p></div></footer></body></html>
"""


def shape(x):
    """The keys of a text file without the texts, to compare the languages."""
    if isinstance(x, dict):
        return {k: shape(v) for k, v in x.items()}
    return [shape(v) for v in x] if isinstance(x, list) else 0


def build():
    texts = {l: shape(json.loads((HERE / "src" / f"{l}.json").read_text(encoding="utf-8"))) for l in LANGS}
    assert texts["de"] == texts["en"] == texts["pl"], "the text files don't have the same keys"
    shutil.rmtree(OUT, ignore_errors=True)
    OUT.mkdir(parents=True)
    shutil.copytree(HERE / "img", OUT / "img")
    (OUT / "art").mkdir()
    used = set()
    stamp = hashlib.sha256((HERE / "src/site.css").read_bytes() + (HERE / "src/site.js").read_bytes()).hexdigest()[:10]
    for name in ("site.css", "site.js"):
        shutil.copy(HERE / "src" / name, OUT / name)
    for lang in LANGS:
        for name in PAGES:
            text = page(lang, name, stamp)
            used |= {part.split(".jpg")[0] for part in text.split("art/")[1:]}
            folder = OUT / ("" if lang == "en" else lang) / PAGES[name]
            folder.mkdir(parents=True, exist_ok=True)
            (folder / "index.html").write_text(text, encoding="utf-8", newline="\n")
    for name in used:
        shutil.copy(HERE / "art" / f"{name}.jpg", OUT / "art" / f"{name}.jpg")
    (OUT / ".nojekyll").touch()
    (OUT / "robots.txt").write_text(f"User-agent: *\nAllow: /\nSitemap: {BASE}sitemap.xml\n", newline="\n")
    urls = "".join(f"<url><loc>{BASE}{'' if l == 'en' else l + '/'}{p}</loc></url>" for l in LANGS for p in PAGES.values())
    (OUT / "sitemap.xml").write_text('<?xml version="1.0" encoding="UTF-8"?>\n'
                                     f'<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">{urls}</urlset>\n', newline="\n")
    print(f"{OUT}: {sum(f.stat().st_size for f in OUT.rglob('*') if f.is_file()) // 1024} KB")


if __name__ == "__main__":
    build()
    if "--serve" in sys.argv:
        class Handler(http.server.SimpleHTTPRequestHandler):
            def translate_path(self, path):
                return super().translate_path(path.removeprefix("/songless"))
        http.server.ThreadingHTTPServer(("127.0.0.1", 8123), functools.partial(Handler, directory=OUT)).serve_forever()
