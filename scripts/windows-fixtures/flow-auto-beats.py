# Writes windows/tests/OpenMusic.Core.Tests/Fixtures/flow-auto-beats.json: Flow's automatic transition length, the cases
# both planners (FlowPlan.swift and FlowPlan.cs) are tested against. Each expected plan was worked out by hand from the
# rules in FlowPlanner.autoBeats; change a rule and the cases it moves here together.
#   python -I scripts/windows-fixtures/flow-auto-beats.py windows/tests/OpenMusic.Core.Tests/Fixtures/flow-auto-beats.json
import json, re, sys

def grid(bpm, first, beats, level=0.5, segments=(), bar=0, conf=0.9):
    e = [level] * beats
    for lo, hi, v in segments:
        for i in range(lo, hi): e[i] = v
    return {"bpm": bpm, "firstBeat": first, "barPhase": bar, "confidence": conf, "energy": e}

def info(intro=None, tail=None, lead=0.0, length=None):
    d = {}
    if intro: d["intro"] = intro
    if tail: d["tail"] = tail
    d["lead"] = lead
    if length is not None: d["length"] = length
    return d

A = info(None, grid(120, 120, 120), 0, 180)
def a_tail(t, length=180): return info(None, t, 0, length)
def b_intro(g): return info(g, None, 0.1, 200)
B = b_intro(grid(124, 0.1, 92))
# Steady but below its loud part: A's last 32 beats at 0.35 (not an outro), B's first 40 at 0.45 (no build-up).
A_steady = a_tail(grid(120, 120, 120, 0.6, [(88, 120, 0.35)]))
def b_steady(bpm, beats=92): return b_intro(grid(bpm, 0.1, beats, 0.6, [(0, 40, 0.45)]))

def plan(style, beats, out_start, out_end, in_start, rate):
    return {"style": style, "beats": beats, "outStart": out_start, "outEnd": out_end, "inStart": in_start, "rate": rate}

cases = [
 ("full into full (drop into drop): 8 beats", A, B, 180, {"style": "blend", "beats": 0},
  plan("blend", 8, 174, 178, 0.1, 120/124)),
 ("both steady, tempo within 2 %: 32 beats", A_steady, b_steady(121), 180, {"style": "blend", "beats": 0},
  plan("blend", 32, 162, 178, 0.1, 120/121)),
 ("both steady, tempo bent 4 %: 16 beats", A_steady, b_steady(125), 180, {"style": "blend", "beats": 0},
  plan("blend", 16, 170, 178, 0.1, 120/125)),
 ("both steady, tempo bent 7 %: 8 beats", A_steady, b_steady(129), 180, {"style": "blend", "beats": 0},
  plan("blend", 8, 174, 178, 0.1, 120/129)),
 ("quiet outro of 27 beats: 16 beats from its start", a_tail(grid(120, 120, 120, 0.5, [(88, 120, 0.05)])), B, 180,
  {"style": "blend", "beats": 0}, plan("blend", 16, 166, 174, 0.1, 120/124)),
 ("quiet outro of 39 beats: 32 beats from its start", a_tail(grid(120, 120, 120, 0.5, [(76, 120, 0.05)])), B, 180,
  {"style": "blend", "beats": 0}, plan("blend", 32, 160, 176, 0.1, 120/124)),
 ("build-up of 16 beats before B's drop: 16 beats, the drop as A leaves", A, b_intro(grid(124, 0.1, 92, 0.6, [(0, 16, 0.1)])), 180,
  {"style": "blend", "beats": 0}, plan("blend", 16, 170, 178, 0.1, 120/124)),
 ("build-up of 32 beats before B's drop: 32 beats", A, b_intro(grid(124, 0.1, 92, 0.6, [(0, 32, 0.1)])), 180,
  {"style": "blend", "beats": 0}, plan("blend", 32, 162, 178, 0.1, 120/124)),
 ("tempos too far apart: a filter sweep of 8 beats", A, b_intro(grid(150, 0.1, 110)), 180, {"style": "filter", "beats": 0},
  plan("filter", 8, 174, 178, 0.1, 1)),
 ("echo picked: 8 beats", A, b_intro(grid(150, 0.1, 110)), 180, {"style": "echo", "beats": 0},
  plan("echo", 8, 174, 178, 0.1, 1)),
 ("echo picked at 75 BPM: 4 beats (8 would be 6.4 s)", a_tail(grid(75, 120, 75)), b_intro(grid(110, 0.1, 80)), 180,
  {"style": "echo", "beats": 0}, plan("echo", 4, 174.4, 177.6, 0.1, 1)),
 ("steady at 72 BPM: 16 beats (32 would be 27 s)", a_tail(grid(72, 120, 72, 0.6, [(40, 72, 0.35)])),
  b_intro(grid(72.5, 0.1, 60, 0.6, [(0, 40, 0.45)])), 180, {"style": "blend", "beats": 0},
  plan("blend", 16, 120 + 52 * 60 / 72, 120 + 68 * 60 / 72, 0.1, 72 / 72.5)),
 ("full into full at 174 BPM: 16 beats (8 would be under 3 s)", a_tail(grid(174, 120, 174)), b_intro(grid(172, 0.1, 128)), 180,
  {"style": "blend", "beats": 0}, plan("blend", 16, 120 + 156 * 60 / 174, 120 + 172 * 60 / 174, 0.1, 174 / 172)),
 ("filter (blend asked, tempos apart) into a steady start: 8 beats", A, b_steady(150), 180, {"style": "blend", "beats": 0},
  plan("filter", 8, 174, 178, 0.1, 1)),
 ("filter full into full: 8 beats", A, b_intro(grid(150, 0.1, 110)), 180, {"style": "filter", "beats": 0},
  plan("filter", 8, 174, 178, 0.1, 1)),
 ("an explicit fade on the beat: 16 beats", A, B, 180, {"style": "fade", "beats": 0},
  plan("fade", 16, 170, 178, 0.1, 1)),
 ("15 s of A measured: 32 doesn't fit, 16", a_tail(grid(120, 165, 30)), b_steady(121), 180, {"style": "blend", "beats": 0},
  plan("blend", 16, 171, 179, 0.1, 120/121)),
 ("6 s of A measured, filter: none of its lengths fit, the longest that does (4)", a_tail(grid(120, 174, 12)), b_intro(grid(150, 0.1, 110)), 180,
  {"style": "blend", "beats": 0}, plan("filter", 4, 176, 178, 0.1, 1)),
 ("no trusted beat at A's end: a fade of 8 s", a_tail(grid(120, 120, 120, conf=0.1)), B, 180, {"style": "fade", "beats": 0},
  plan("fade", 16, 172, 180, 0.1, 1)),
 ("no trusted beat, a quiet ending of 13.5 s: a fade of 16 s", a_tail(grid(120, 120, 120, 0.5, [(88, 120, 0.05)], conf=0.1)), B, 180,
  {"style": "fade", "beats": 0}, plan("fade", 32, 164, 180, 0.1, 1)),
 ("no beat measured, an 80 s song: a fade of 4 s", info(None, None, 0, 80), B, 80, {"style": "fade", "beats": 0},
  plan("fade", 8, 76, 80, 0.1, 1)),
 ("a length picked stays (32)", A, B, 180, {"style": "blend", "beats": 32}, plan("blend", 32, 162, 178, 0.1, 120/124)),
 ("16 picked on purpose stays 16", A, B, 180, {"style": "blend", "beats": 16}, plan("blend", 16, 170, 178, 0.1, 120/124)),
 ("cut: no length", A, B, 180, {"style": "cut", "beats": 0}, plan("cut", 1, 176, 176.03, 0.1, 120/124)),
 ("too little of A measured for any length", a_tail(grid(120, 176, 8)), B, 180, {"style": "blend", "beats": 0}, None),
]

# What was stored, the beats read, what is written again, and which Flow plays it while Flow Experimental is on (a style or
# parts someone picked are Flow Classic's anyway).
choices = [
 ({"style": "auto", "beats": 16}, 0, '{"style":"auto","beats":0}', "experimental"),
 ({"style": "auto", "beats": 16, "fixedLength": True}, 16, '{"style":"auto","beats":16,"fixedLength":true}', "classic"),
 ({"style": "blend", "beats": 16}, 16, '{"style":"blend","beats":16}', "classic"),
 ({"style": "auto", "beats": 16, "outShift": -4}, 16, '{"style":"auto","beats":16,"outShift":-4}', "classic"),
 ({"style": "auto", "beats": 16, "mix": {"volume": "overlap", "eq": "swapEnd", "filter": "none", "effect": "none"}}, 16, None, "classic"),
 ({"style": "auto", "beats": 8}, 8, '{"style":"auto","beats":8}', "classic"),
 ({"style": "auto", "beats": 0}, 0, '{"style":"auto","beats":0}', "experimental"),
 ({"style": "echo", "beats": 0, "inShift": 2}, 0, '{"style":"echo","beats":0,"inShift":2}', "classic"),
 ({"style": "filter", "beats": 16, "fixedLength": False}, 16, '{"style":"filter","beats":16}', "classic"),
 ({"style": "auto", "beats": 0, "outShift": -4, "inShift": 4}, 0, '{"style":"auto","beats":0,"outShift":-4,"inShift":4}', "classic"),
 # Which Flow is written since there are two. An app from before then sees the old default without "fixedLength".
 ({"style": "auto", "beats": 16, "flow": "classic"}, 16, '{"style":"auto","beats":16,"flow":"classic","fixedLength":true}', "classic"),
 ({"style": "auto", "beats": 16, "flow": "classic", "fixedLength": True}, 16, '{"style":"auto","beats":16,"flow":"classic","fixedLength":true}', "classic"),
 ({"style": "auto", "beats": 16, "blend": "silk", "flow": "experimental"}, 16, '{"style":"auto","beats":16,"blend":"silk","flow":"experimental","fixedLength":true}', "experimental"),
 ({"style": "auto", "beats": 0, "flow": "classic"}, 0, '{"style":"auto","beats":0,"flow":"classic"}', "classic"),
 ({"style": "auto", "beats": 0, "outShift": -4, "blend": "silk", "flow": "experimental"}, 0, '{"style":"auto","beats":0,"outShift":-4,"blend":"silk","flow":"experimental"}', "experimental"),
]

doc = {
 "about": "Flow's automatic length (TransitionChoice.beats 0) of a style someone picked. Both planners must give these plans: "
          "Sources/OpenMusicCore/Playback/Flow/FlowPlan.swift (Tests/OpenMusicCoreTests/FlowAutoBeatsTests.swift) and "
          "windows/src/OpenMusic.Core/Playback/Flow/FlowPlan.cs (FlowAutoBeatsTests.cs). 'expect' null: no plan. "
          "'choices': stored choices, the beats read and the JSON written again (null: not compared), "
          "'plays': the Flow that plays it while Flow Experimental is on. "
          "Written by scripts/windows-fixtures/flow-auto-beats.py; times in seconds.",
 "cases": [{"name": n, "a": a, "b": b, "aEnd": end, "choice": c, "effects": True, "expect": e} for n, a, b, end, c, e in cases],
 "choices": [{"json": j, "beats": n, "written": w, "plays": p} for j, n, w, p in choices],
}

out = json.dumps(doc, ensure_ascii=False, indent=1)
# Energy arrays on one line each.
out = re.sub(r'\[\s+([-0-9.,\s]+?)\s+\]', lambda m: '[' + ', '.join(x.strip() for x in m.group(1).split(',')) + ']', out)
open(sys.argv[1], 'w', encoding='utf-8', newline='\n').write(out + '\n')
print(len(cases), 'cases', len(choices), 'choices')
