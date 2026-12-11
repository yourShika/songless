"""Python copy of SongMatching.score, SongMatching.Upload and SoundCloudStandIn (Sources/SoundCloudKit/Playback/
SoundCloudStandIn.swift), to try the SoundCloud stand-in matching on real search results without an iPhone.

  python -I scripts/standin-probe/fetch.py DIR    # SoundCloud search (signed out) + iTunes lengths, a few requests
  python -I scripts/standin-probe/run.py DIR      # what each song would play from SoundCloud, and why not the rest

Keep it in step with the Swift code when the matching changes.
"""
import json, pathlib, re, sys, unicodedata
sys.stdout.reconfigure(encoding="utf-8")

def fold_case_diac(s):
    d = unicodedata.normalize("NFKD", s)
    return unicodedata.normalize("NFC", "".join(c for c in d if not unicodedata.combining(c))).lower()
def words(t): return "".join(c if c.isalnum() else " " for c in t).split()
VER = {
 "live": ([["live"], ["en", "vivo"], ["ao", "vivo"]], True),
 "remix": ([["remix"], ["rmx"], ["bootleg"], ["vip", "mix"], ["club", "mix"], ["flip"]], False),
 "acoustic": ([["acoustic"], ["unplugged"], ["akustik"], ["akustisch"]], False),
 "spedUp": ([["sped", "up"], ["speed", "up"], ["nightcore"]], False),
 "slowed": ([["slowed"], ["reverb"]], True),
 "instrumental": ([["instrumental"], ["karaoke"], ["off", "vocal"]], False),
 "demo": ([["demo"]], True), "cover": ([["cover"]], True), "extended": ([["extended"]], True), "radioEdit": ([["radio", "edit"]], True),
}
def find(mark, ws):
    if not mark or len(ws) < len(mark): return None
    for i in range(len(ws) - len(mark) + 1):
        if ws[i:i+len(mark)] == mark: return i
    return None
def strip_brackets(s, pairs):
    extras = []
    for o, c in pairs:
        while True:
            a = s.find(o)
            if a < 0: break
            b = s.find(c, a)
            if b < 0: break
            extras.append(s[a+1:b]); s = s[:a] + s[b+1:]
    return s, extras
def normalize(text):
    s = fold_case_diac(text)
    s, _ = strip_brackets(s, [("(", ")"), ("[", "]")])
    for m in [" - official", " feat. ", " feat ", " ft. ", " ft ", " - remaster", " - live"]:
        i = s.find(m)
        if i >= 0: s = s[:i]
    return " ".join(words(s))
def parts(title):
    main, extras = strip_brackets(fold_case_diac(title), [("(", ")"), ("[", "]"), ("{", "}")])
    for dash in [" - ", " – ", " — "]:
        i = main.find(dash)
        if i >= 0: extras.append(main[i+len(dash):]); main = main[:i]
    for m in [" feat. ", " feat ", " ft. ", " ft ", " featuring "]:
        i = main.find(m)
        if i >= 0: main = main[:i]
    ew = [words(e) for e in extras]; mw = words(main); vs = set()
    for v, (marks, needs) in VER.items():
        for mark in marks:
            if any(find(mark, e) is not None for e in ew): vs.add(v)
            if not needs:
                at = find(mark, mw)
                if at is not None and at > 0: vs.add(v); del mw[at:at+len(mark)]
    return " ".join(mw), vs
def song_score(cand, song):
    wb, wv = parts(song["title"]); hb, hv = parts(cand["title"]); value = 0; tm = False
    if wb and hb:
        if wb == hb: value += 45; tm = True
        elif (hb in wb or wb in hb) and min(len(wb), len(hb)) / max(len(wb), len(hb)) >= 0.5: value += 32; tm = True
        else:
            a, b = set(wb.split()), set(hb.split()); j = len(a & b) / max(1, len(a | b))
            if j >= 0.5: value += int(30 * j)
    arts = [x for x in (normalize(a) for a in song["artists"]) if x]
    line = " " + normalize(" ".join(a["name"] for a in cand["artists"]) + " " + cand["title"]) + " "
    sq = line.replace(" ", ""); chans = [normalize(a["name"]).replace(" ", "") for a in cand["artists"]]
    def appears(n):
        g = n.replace(" ", "")
        return f" {n} " in line or (len(g) >= 5 and g in sq) or (len(g) >= 3 and any(c.startswith(g) for c in chans))
    am = False
    if arts and appears(arts[0]): value += 30; am = True
    elif any(appears(a) for a in arts[1:]): value += 18; am = True
    elif not arts: value += 10
    a, b = cand.get("duration"), song.get("duration")
    if a and b:
        d = abs(a - b)
        value += 25 if d <= 2 else 20 if d <= 5 else 12 if d <= 10 else 4 if d <= 20 else -10 if d <= 45 else -25
    else: value += 10
    if not tm: value = min(value, 30)
    if not am and arts: value = min(value, 60)
    vd = wv ^ hv; value -= 35 * min(2, len(vd))
    return max(0, min(100, value)), tm, am, vd
JUNK = [["free","dl"],["free","download"],["out","now"],["official","music","video"],["official","video"],["official","audio"],["music","video"],["lyric","video"],["lyrics"],["visualizer"],["premiere"],["audio"],["hq"],["hd"],["4k"],["prod"],["prod","by"],["clip"],["tiktok"],["version"],["ver"]]
STYLE = set("hardstyle phonk funk brazil brazilian edit mashup mix bass boosted 8d jersey club house techno drill trap lofi super ultra rework remake vip".split())
JOIN = set("feat ft featuring x vs and with by the".split())
def ufold(t): return fold_case_diac(unicodedata.normalize("NFKC", t))
def junkpos(ws):
    out = set()
    for ph in JUNK:
        for i in range(len(ws) - len(ph) + 1):
            if ws[i:i+len(ph)] == ph: out.update(range(i, i+len(ph)))
    return out
def uversions(title):
    vs = set(parts(title)[1]); ws = words(ufold(title))
    for v in ["slowed", "spedUp"]:
        if any(find(m, ws) is not None for m in VER[v][0]): vs.add(v)
    return vs
def usplit(n):
    ps = [n]
    for sep in [",", "&", "/", " x ", " X ", " feat. ", " feat ", " ft. ", " ft ", " and ", " vs. ", " vs "]:
        ps = [q for p in ps for q in p.split(sep)]
    return [p.strip() for p in ps if p.strip()]
def glued(ws):
    n = "".join(ws)
    for suf in ["vevo", "official", "music", "topic"]:
        if n.endswith(suf) and len(n) > len(suf) + 2: n = n[:-len(suf)]
    return n
def vwords(vs): return {w for v in vs for m in VER[v][0] for w in m}
class Upload:
    def __init__(self, t):
        title = unicodedata.normalize("NFKC", t["title"]).replace("|", " - ").replace("_", " ")
        self.versions = uversions(title)
        raw = words(title.lower()); folded = [ufold(w) for w in raw]; j = junkpos(folded)
        kept = [w for i, w in enumerate(folded) if i not in j]; self.titleWords = kept
        self.core = set(kept) - vwords(self.versions) - STYLE - JOIN; self.styles = set(kept) & STYLE
        self.names = [x for x in (words(ufold(p)) for a in t["artists"] for p in usplit(a["name"])) if x]
        self.duration = t.get("duration")
    def score(self, c):
        cv = uversions(c["title"]); cw = words(ufold(c["title"])); cj = junkpos(cw)
        ws = {w for i, w in enumerate(cw) if i not in cj} - vwords(cv | self.versions) - STYLE - JOIN
        arts = [x for x in (words(ufold(p)) for a in c["artists"] for p in usplit(a)) if x]
        named = [a for a in arts if find(a, self.titleWords) is not None or any(find(a, n) is not None for n in self.names)
                 or (len(glued(a)) >= 4 and any(glued(n) == glued(a) for n in self.names))]
        if not named: return None
        aw = {w for a in named for w in a}
        if not (ws - {w for a in arts for w in a}): return None
        known = set(self.titleWords) | {w for n in self.names for w in n}
        if len(ws - known) > (1 if len(ws) >= 4 else 0): return None
        acc = ws | aw; cov = 1 if not self.core else len(self.core & acc) / len(self.core)
        if cov < 0.5: return None
        value = 60 + int(10 * cov); cs = set(cw) & STYLE
        value += 5 * len(self.styles & cs) - 3 * len(cs - self.styles)
        diff = self.versions ^ cv
        if not diff:
            value += 20; a, b = c.get("duration"), self.duration
            if a and b:
                d = abs(a - b); value += 15 if d <= 3 else 8 if d <= 10 else 0 if d <= 30 else -10
        else: value -= 15 * len(diff)
        return value
def bare_title(t):
    t = re.sub(r"\s*[(\[]\s*(feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]", "", t, flags=re.I)
    for m in [" feat. ", " feat ", " ft. ", " ft "]:
        i = t.lower().find(m)
        if i >= 0: t = t[:i]
    return " ".join(t.split())
def sc_track(t):
    up = (t.get("user") or {}).get("username") or "SoundCloud"; pub = ((t.get("publisher_metadata") or {}).get("artist") or "").strip()
    arts = ([{"name": pub, "id": None}] if pub and pub.lower() != up.lower() else []) + [{"name": up, "id": "u"}]
    tr = (t.get("media") or {}).get("transcodings") or []
    playable = [x for x in tr if x["format"]["protocol"] in ("progressive", "hls") and x["format"]["mime_type"].split(";")[0].strip().lower() in ("audio/mpeg", "audio/mp4")]
    prot = not playable and any("encrypted" in x["format"]["protocol"] for x in tr)
    ms = t.get("full_duration") or t.get("duration")
    return {"title": t["title"], "artists": arts, "duration": ms / 1000 if ms else None, "policy": t.get("policy"), "protected": prot,
            "playable": t.get("streamable") is not False and t.get("policy") != "BLOCK", "id": t["id"]}
def unplayable(c):
    if c["policy"] == "SNIP": return "Go+ preview"
    if c["policy"] == "BLOCK": return "blocked here"
    if c["protected"]: return "protected"
    if not c["playable"]: return "not streamable"
def standin_score(c, song):
    why = unplayable(c)
    if why: return None, why
    if c["duration"] and song.get("duration") and abs(c["duration"] - song["duration"]) > 10: return None, "length %+.0f s" % (c["duration"] - song["duration"])
    bare = dict(song, title=bare_title(song["title"]))
    up = Upload(c); bu = Upload({"title": bare["title"], "artists": [{"name": a} for a in bare["artists"]], "duration": bare.get("duration")})
    if up.versions != bu.versions: return None, "versions %s vs %s" % (sorted(up.versions), sorted(bu.versions))
    best = None
    v, tm, am, vd = song_score(c, bare)
    if v >= 80 and tm and am and not vd: best = (v, "fields")
    w = up.score({"title": bare["title"], "artists": bare["artists"], "duration": bare.get("duration")})
    if w is not None and w >= 90 and w > (best[0] if best else 0): best = (w, "upload")
    own = lambda s: "".join(ch for ch in fold_case_diac(s) if ch.isalnum())
    if best and any(own(c["artists"][-1]["name"]) == own(a) for a in song["artists"]): best = (best[0] + 10, best[1] + "+own")
    return best, "fields %d%s%s, upload %s" % (v, "" if tm else " title?", "" if am else " artist?", w)
def best(cands, song):
    scored = []
    for c in cands:
        s, why = standin_score(c, song)
        scored.append((c, s, why))
    ok = [(c, s) for c, s, _ in scored if s]
    gap = lambda c: abs(c["duration"] - song["duration"]) if c["duration"] and song.get("duration") else 10
    pick = max(ok, key=lambda x: (x[1][0], -gap(x[0]))) if ok else None
    return pick, scored
