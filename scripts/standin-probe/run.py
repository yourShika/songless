import json, pathlib, sys
sys.path.insert(0, str(pathlib.Path(sys.argv[0]).resolve().parent))
from match import *
cases = [
 ("Dante X", {"title": "DEAD AS FUCK", "artists": ["Dante X"], "duration": 200}),
 ("Dante X", {"title": "DEAD AS FUCK", "artists": ["Dante X", "Rollie X"], "duration": None}),
 ("cuzy", {"title": "Pussy Boy", "artists": ["cuzy"], "duration": 176.6}),
 ("PAXER", {"title": "ONA CHCE (NAJEBAĆ SIĘ)", "artists": ["PAXER", "Kaczy", "Wavyzien"], "duration": 156}),
 ("PAXER", {"title": "ONA CHCE (NAJEBAĆ SIĘ) (feat. Kaczy & Wavyzien)", "artists": ["PAXER", "Kaczy", "Wavyzien"], "duration": 156}),
 ("RAZEGOD", {"title": "Goodnight", "artists": ["Razegod"], "duration": 127}),
 ("RAZEGOD", {"title": "Goodnight (Lo-Fi/Acoustic Version)", "artists": ["Razegod"], "duration": 146}),
 ("Econotix", {"title": "December", "artists": ["Econotix"], "duration": 122}),
 ("Econotix", {"title": "December", "artists": ["Econotix"], "duration": 150}),
]
for f, song in cases:
    d = json.loads((pathlib.Path(sys.argv[1]) / f"{f}.json").read_text(encoding="utf-8"))
    cands = [sc_track(t) for t in d["sc"]]
    pick, scored = best(cands, song)
    print("==", song["artists"], "|", song["title"], "|", song["duration"], "→", (f'{pick[0]["title"]} / {pick[0]["artists"][-1]["name"]} ({pick[1][0]} by {pick[1][1]})' if pick else "NONE"))
    for c, s, why in scored[:8]:
        print("     ", "OK " if s else "   ", c["title"][:60], "/", c["artists"][-1]["name"], "|", why)
