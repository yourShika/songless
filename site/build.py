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
import pathlib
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
PAGES = {"index": "", "install": "install/", "updates": "updates/"}
ART = ["sp-al2", "yt-al14", "sp-al12", "yt-al16", "yt-al21", "sp-al16", "yt-al5", "sc-al6"]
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


def get(app, label, second=False):
    tag = "ios-v" if app == "ios" else "windows-v"
    return f'<a class="button{" second" if second else ""}" data-app="{app}" href="{REPO}/releases?q={tag}&amp;expanded=true">{e(label)}</a>'


def downloads(t):
    def box(app, words):
        return (f'<div class="rise"><h3>{e(words[0])}</h3><p>{e(words[1])}</p><p class="version" data-app="{app}"></p>'
                f'<div class="go">{get(app, words[2])}</div></div>')
    return f'<div class="get">{box("ios", t["get"]["ios"])}{box("windows", t["get"]["win"])}</div>'


def index(t, up, here):
    full, flow, discover, eq, stats = (t["look"][k] for k in ("full", "flow", "discover", "eq", "stats"))

    def art(name, words, wide=False):
        return (f'<div class="tile art{" wide" if wide else ""} rise" style="background-image:url({up}art/{name}.jpg)">'
                f"<div><h3>{e(words[0])}</h3><p>{e(words[1])}</p></div></div>")
    cards = "".join(
        f'<article class="card"><img src="{up}art/{ART[i]}.jpg" width="640" height="640" alt="" loading="lazy" decoding="async">'
        f"<div><h3>{e(h)}</h3><p>{e(p)}</p></div></article>" for i, (h, p) in enumerate(t["more"]["cards"]))
    facts = "".join(f'<div class="rise"><h3>{e(h)}</h3><p>{e(p)}</p></div>' for h, p in t["private"]["facts"])
    faq = "".join(f"<details><summary>{e(q)}</summary><p>{e(a)}</p></details>" for q, a in t["faq"]["items"])
    return f"""
<section class="hero"><div class="wrap">
<h1>{e(t["hero"]["h"])}</h1><p class="lead">{e(t["hero"]["p"])}</p>
<div class="go">{get("ios", t["hero"]["ios"])}{get("windows", t["hero"]["win"], True)}</div>
<div class="stage"><div class="window">{picture(up, "home", t["hero"]["alt"], "(max-width: 900px) 100vw, 1080px", True)}</div>
<div class="phone">{picture(up, "phone", t["hero"]["phone"], "(max-width: 900px) 34vw, 260px", True)}</div></div>
</div></section>
<section><div class="wrap"><p class="say"><span>{e(t["say"])}</span></p></div></section>
<section id="features" class="next"><div class="wrap">
<h2 class="rise">{e(t["mix"]["h"])}</h2><p class="lead rise">{e(t["mix"]["p"])}</p>
<div class="window gap rise">{picture(up, "mix", t["mix"]["alt"], "(max-width: 1220px) 100vw, 1180px")}</div>
</div></section>
<section class="next"><div class="wrap">
<h2 class="rise">{e(t["look"]["h"])}</h2>
<div class="tiles">
<div class="tile full rise"><div><h3>{e(full[0])}</h3><p>{e(full[1])}</p></div><div class="inside"><div class="window">{picture(up, "full", full[2], "(max-width: 1220px) 100vw, 1120px")}</div></div></div>
{art("yt-al8", flow)}
<div class="tile wide rise"><div><h3>{e(stats[0])}</h3><p>{e(stats[1])}</p></div><div class="corner">{picture(up, "stats", stats[2], "(max-width: 900px) 100vw, 780px")}</div></div>
{art("yt-al6", discover, True)}
{art("sp-al4", eq)}
</div></div></section>
<section class="next"><div class="wrap pair">
<div class="rise"><h2>{e(t["devices"]["h"])}</h2><p class="lead">{e(t["devices"]["p"])}</p></div>
<div class="window rise">{picture(up, "library", t["devices"]["alt"], "(max-width: 900px) 100vw, 640px")}</div>
</div></section>
<section class="next"><div class="wrap"><h2 class="rise">{e(t["more"]["h"])}</h2></div>
<div class="row" tabindex="0" role="region" aria-label="{e(t["more"]["h"])}">{cards}</div>
<div class="wrap arrows" hidden><button type="button" class="back" aria-label="{e(t["more"]["back"])}"></button><button type="button" aria-label="{e(t["more"]["on"])}"></button></div></section>
<section class="next"><div class="wrap"><h2 class="rise">{e(t["private"]["h"])}</h2><div class="facts">{facts}</div></div></section>
<section id="get" class="next"><div class="wrap"><h2 class="rise">{e(t["get"]["h"])}</h2>{downloads(t)}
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
{part("iphone", i["ios"], i["iosp"], steps(i["iossteps"]))}
{part("ipa", i["alt"], i["altp"], f'<div class="go">{get("ios", t["get"]["ios"][2])}</div>')}
{part("windows", i["win"], i["winp"], steps(i["winsteps"]) + f'<div class="go">{get("windows", t["get"]["win"][2])}</div>')}
{part("spotify", i["spotify"], i["spotifyp"], link(REPO + "/blob/main/docs/spotify.md", i["spotifylink"]))}
{part("devices", i["link"], i["linkp"])}
{part("help", i["help"], i["helpp"], link(REPO + "/blob/main/docs/troubleshooting.md", i["helplink"]))}</div>"""


def updates(t, up, here):
    u = t["updates"]
    news = "".join(f'<div class="rise"><h3>{e(h)}</h3><p>{e(p)}</p></div>' for h, p in u["news"])
    return f"""<div class="wrap page"><h1>{e(u["h"])}</h1><p class="lead">{e(u["p"])}</p>
<div class="news">{news}</div>
<h2>{e(u["now"])}</h2>{downloads(t)}
<h2>{e(u["how"])}</h2><p class="lead">{e(u["howp"])}</p>
<h2>{e(u["list"])}</h2><p class="lead">{e(u["listp"])}</p>
<p class="lead"><a href="{REPO}/blob/main/CHANGELOG.md">{e(u["listlink"])}</a></p></div>"""


def page(lang, name, stamp):
    t = json.loads((HERE / "src" / f"{lang}.json").read_text(encoding="utf-8"))
    root = {"en": ""}.get(lang, lang + "/")                       # where this language lives
    path = root + PAGES[name]
    up = "../" * path.count("/") or "./"                          # from this page to the site's root
    here = up + root
    body = {"index": index, "install": install, "updates": updates}[name](t, up, here)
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
<div class="langs">{langs}</div></div></header>
<main id="main">{body}</main>
<footer><div class="wrap"><nav aria-label="Links"><a href="{here}install/">{e(n["install"])}</a><a href="{here}updates/">{e(n["updates"])}</a><a href="{REPO}">{e(f["code"])}</a><a href="{REPO}/blob/main/CHANGELOG.md">{e(f["changelog"])}</a><a href="{REPO}/blob/main/docs/privacy.md">{e(f["privacy"])}</a><a href="{REPO}/issues">{e(f["report"])}</a></nav>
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
