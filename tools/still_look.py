# The maps that still-check.ps1 wrote, as pictures and numbers. (Python with Pillow; no numpy on this machine.)
#   still_look.py sheet <out.png> <wide in a row> <run>:<field>[:from:to[:turn]] ...     fields by their names in names.txt, or day0..day6 (one look), hour0..hour7 (a mean by the hour)
# The maps are laid as the satellite's picture of "the other side" has them: -Y up, longitude 180 (the seam of the map) in the middle, 0 to 360 degrees across. turn: columns to turn back by.
import sys, os, array
from PIL import Image, ImageDraw, ImageFont
W, H, N = 512, 256, 512 * 256
def names(run):
    out = {}
    count = {"ground": 0, "mean": 0}
    for line in open(os.path.join(run, "names.txt")):
        k, n = line.split(); out[n] = (k, count[k]); count[k] += 1
    return out
def f32(path, n):
    a = array.array("f")
    with open(path, "rb") as f: f.seek(n * N * 4); a.frombytes(f.read(N * 4))
    return a
def field(run, what):
    if what.startswith("hour"): return f32(os.path.join(run, "hours.f32"), int(what[4:]))
    if what.startswith("look"):
        with open(os.path.join(run, "low.u8"), "rb") as f: f.seek(int(what[4:]) * N); return array.array("f", (v / 255 for v in f.read(N)))
    k, n = names(run)[what]
    return f32(os.path.join(run, k + ".f32"), n)
def turned(a, by):
    if not by: return a
    out = array.array("f")
    for y in range(H):
        r = a[y * W:(y + 1) * W]; out += r[by:] + r[:by]
    return out
def image(a, lo, hi, turn=0):
    a = turned(a, (turn + 256) % W); s = 255 / (hi - lo)
    return Image.frombytes("L", (W, H), bytes(max(0, min(255, int((v - lo) * s))) for v in a)).transpose(Image.FLIP_TOP_BOTTOM)
def sheet(out, across, items, scale=1.4):
    w, h = int(W * scale), int(H * scale); font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 15)
    rows = (len(items) + across - 1) // across; page = Image.new("RGB", (across * (w + 8), rows * (h + 26)), (18, 20, 24)); d = ImageDraw.Draw(page)
    for n, item in enumerate(items):
        p = item.split(":"); run, what = p[0], p[1]; lo, hi = (float(p[2]), float(p[3])) if len(p) > 3 else (0, 1); turn = int(p[4]) if len(p) > 4 else 0
        x, y = n % across * (w + 8), n // across * (h + 26)
        page.paste(image(field(run, what), lo, hi, turn).resize((w, h), Image.BILINEAR).convert("RGB"), (x, y + 22))
        d.text((x + 4, y + 1), f"{p[5] if len(p) > 5 else os.path.basename(run) + '  ' + what}   ({lo:g} black to {hi:g} white)", font=font, fill=(230, 232, 236))
        d.line((x + w / 2, y + 22, x + w / 2, y + 30), fill=(255, 90, 60)); d.line((x, y + 22 + h / 2, x + 8, y + 22 + h / 2), fill=(255, 90, 60))
    page.save(out)
if __name__ == "__main__" and len(sys.argv) > 1 and sys.argv[1] == "sheet": sheet(sys.argv[2], int(sys.argv[3]), sys.argv[4:])
