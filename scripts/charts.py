#!/usr/bin/env python3
"""Writes docs/latency-light.svg and docs/latency-dark.svg: release → text per model.

Numbers come from bench/bench.py (short clip) and `Murmur --selftest` (50 s dictation with
pause-chunking), measured on an Apple M5 / 16 GB with one model loaded at a time.
Palette validated with the dataviz validator (blue/orange, light and dark).
"""
import sys

DATA = [  # model, short clip ms, 50 s dictation ms
    ("Cohere Transcribe 2 Nano", 39, 111),
    ("NVIDIA Parakeet TDT v2", 45, 101),
    ("Cohere Transcribe 2", 96, 182),
    ("Whisper large-v3-turbo", 386, 503),
]
SERIES = [("1.7 s phrase", 1), ("50 s dictation", 2)]
THEMES = {
    "light": dict(bg="#ffffff", text="#191919", sub="#666666", grid="#e6e6e6", c=["#257de0", "#f47230"]),
    "dark": dict(bg="#0d1117", text="#efefef", sub="#9c9c9c", grid="#2a2f36", c=["#338ced", "#e76624"]),
}


def svg(theme):
    t = THEMES[theme]
    W, left, right, top = 880, 230, 70, 124
    row, bar, gap = 66, 18, 2
    H = top + row * len(DATA) + 44
    vmax = 600
    x = lambda v: left + (W - left - right) * v / vmax
    o = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}" '
         f'font-family="-apple-system,BlinkMacSystemFont,Segoe UI,Helvetica,Arial,sans-serif" role="img" '
         f'aria-label="Release to text latency per model">',
         f'<rect width="{W}" height="{H}" rx="14" fill="{t["bg"]}"/>',
         f'<text x="28" y="40" font-size="20" font-weight="700" fill="{t["text"]}">Release → text, in milliseconds</text>',
         f'<text x="28" y="64" font-size="13" fill="{t["sub"]}">Lower is better. Apple M5, 16 GB, one model loaded. Long dictation uses pause-chunking.</text>']
    # legend
    lx = 28
    for i, (name, _) in enumerate(SERIES):
        o.append(f'<rect x="{lx + i * 140}" y="84" width="12" height="12" rx="3" fill="{t["c"][i]}"/>')
        o.append(f'<text x="{lx + i * 140 + 18}" y="95" font-size="13" fill="{t["text"]}">{name}</text>')
    # grid
    for v in range(0, vmax + 1, 100):
        o.append(f'<line x1="{x(v):.1f}" y1="{top - 8}" x2="{x(v):.1f}" y2="{H - 36}" stroke="{t["grid"]}" stroke-width="1"/>')
        o.append(f'<text x="{x(v):.1f}" y="{H - 16}" font-size="11" fill="{t["sub"]}" text-anchor="middle">{v}</text>')
    for r, (model, *vals) in enumerate(DATA):
        y0 = top + r * row
        o.append(f'<text x="{left - 14}" y="{y0 + bar + 4}" font-size="14" fill="{t["text"]}" text-anchor="end">{model}</text>')
        for i, v in enumerate(vals):
            y = y0 + i * (bar + gap)
            w = max(4.0, x(v) - left)
            # rounded data end, square at the baseline
            o.append(f'<path d="M{left},{y} h{w - 4:.1f} a4,4 0 0 1 4,4 v{bar - 8} a4,4 0 0 1 -4,4 h-{w - 4:.1f} z" fill="{t["c"][i]}">'
                     f'<title>{model}, {SERIES[i][0]}: {v} ms</title></path>')
            o.append(f'<text x="{left + w + 8:.1f}" y="{y + bar - 4}" font-size="12" font-weight="600" fill="{t["text"]}">{v} ms</text>')
    o.append(f'<line x1="{left}" y1="{top - 8}" x2="{left}" y2="{H - 36}" stroke="{t["sub"]}" stroke-width="1"/>')
    o.append("</svg>")
    return "\n".join(o)


if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "docs"
    for th in THEMES:
        open(f"{out}/latency-{th}.svg", "w").write(svg(th))
    print("charts written")
