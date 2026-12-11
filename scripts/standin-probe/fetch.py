import json, re, sys, urllib.request, urllib.parse, pathlib, time
UA = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Safari/605.1.15"
out = pathlib.Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
def get(url):
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(req, timeout=20) as r: return r.read().decode("utf-8")
home = get("https://soundcloud.com/")
scripts = re.findall(r'<script[^>]+src="(https://a-v2\.sndcdn\.com/assets/[^"]+\.js)"', home)
cid = None
for s in reversed(scripts):
    m = re.search(r'client_id\s*[:=]\s*"?([0-9A-Za-z]{20,40})', get(s))
    if m: cid = m.group(1); break
print("client_id found:", bool(cid))
songs = [("Dante X", "DEAD AS FUCK"), ("cuzy", "Pussy Boy"), ("PAXER", "ONA CHCE (NAJEBAĆ SIĘ)"), ("RAZEGOD", "Goodnight"), ("Econotix", "December")]
for artist, title in songs:
    it = json.loads(get("https://itunes.apple.com/search?" + urllib.parse.urlencode({"term": f"{artist} {title}", "entity": "song", "limit": 10})))
    bare = re.sub(r'\s*[(\[]\s*(feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]', '', title, flags=re.I)
    q = artist + " " + bare
    sc = json.loads(get("https://api-v2.soundcloud.com/search/tracks?" + urllib.parse.urlencode({"q": q, "limit": 50, "client_id": cid})))
    (out / f"{artist}.json").write_text(json.dumps({"artist": artist, "title": title, "query": q, "itunes": it.get("results", []), "sc": sc.get("collection", [])}, ensure_ascii=False), encoding="utf-8")
    print(ascii(artist), ascii(title), "itunes", len(it.get("results", [])), "sc", len(sc.get("collection", [])))
    time.sleep(1)
