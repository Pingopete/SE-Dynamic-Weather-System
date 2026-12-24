# What goes back and forth from frame to frame in the data file of `/ws test` (WeatherSurfaces\tests\test-*.tsv.gz) or in an older recording made to show it (perf\flight-*.tsv), and what goes back and forth along with it.
#   python -I tools/flash-report.py <data file>
# For each of the 16 x 9 parts of the sky picture: how much its light goes one way and straight back (the least of two steps in opposite ways, in % of its mean light), frame by frame. Then the other
# recorded values that go back and forth in the same frames, by how closely they follow the worst part; and the light folded over 2, 4 and 8 frames.
import sys, math, gzip
rows = {}
light = {}
for line in (gzip.open if sys.argv[1].endswith('.gz') else open)(sys.argv[1], 'rt', encoding='utf-8', errors='replace').read().split('\n')[1:]:
    p = line.split('\t')
    if len(p) < 11 or not p[1]:
        continue
    f = int(float(p[1])); v = [float(x) if x else None for x in p[5:11]]
    if p[3] == 'flash':
        first = int(p[4].split()[-1])
        for n in range(6):
            light.setdefault(first + n, {})[f] = v[n]
    elif p[3] not in ('start', 'end', 'mark', 'memory', 'missing', 'say', 'trial', 'setting', 'setting_was', 'test'):
        for name, x in zip(p[4].split(',') + ['b', 'c', 'd', 'e', 'f'], v):
            if x is not None:
                # (The marks of the six shadow maps are one bit each: as one number, two maps that fall out on different frames hide each other.)
                if p[3] == 'shadow_maps' and name in ('good_by_game', 'good'):
                    for n in range(6):
                        rows.setdefault('shadow_maps %s map %d' % (name, n), {})[f] = int(x) >> n & 1
                    continue
                key = p[3] + ' ' + name if len(p[4].split(',')) > 1 or v[1] is None else p[3] + ' ' + p[4] + ' ' + name
                rows.setdefault(key, {})[f] = rows.setdefault(key, {}).get(f, 0) + x
if not light:
    sys.exit('no picture in this recording: make it with /ws test')

def back(s, f):
    """How far a value goes one way and straight back at frame f; with its sign."""
    if f - 1 not in s or f not in s or f + 1 not in s:
        return None
    a, b = s[f] - s[f - 1], s[f] - s[f + 1]
    return math.copysign(min(abs(a), abs(b)), a) if a * b > 0 else 0.0

frames = sorted(light[0])
print('%d frames of the picture, %d to %d' % (len(frames), frames[0], frames[-1]))
worth = []
for part, s in light.items():
    mean = sum(s.values()) / len(s)
    b = [x for x in (back(s, f) for f in frames) if x is not None]
    if mean > 1e-4 and b:
        worth.append((100 * sum(abs(x) for x in b) / len(b) / mean, 100 * max(abs(x) for x in b) / mean, sum(abs(x) > 0.02 * mean for x in b) / len(b), part, mean))
worth.sort(reverse=True)
print('parts of the picture, worst first: back and forth a frame (mean, most; % of the light), share of frames over 2 %, column and row of 16 x 9, light x1000')
for w in worth[:8]:
    print('  %7.2f %7.2f   %4.0f %%   (%2d,%d)  %.2f' % (w[0], w[1], 100 * w[2], w[3] % 16, w[3] // 16, w[4]))
print('parts that go back and forth by over 2 %% in more than a tenth of the frames: %d of 144' % sum(w[2] > 0.1 for w in worth))
s = light[worth[0][3]]
for n in (2, 4, 8):
    print('the worst part folded over %d frames: %s' % (n, ' '.join('%.2f' % (sum(x) / len(x)) if x else '-' for x in ([s[f] for f in frames if f % n == k] for k in range(n)))))
mine = {f: back(s, f) for f in frames}
found = []
for key, other in rows.items():
    pairs = [(mine[f], back(other, f)) for f in frames if mine[f] is not None and back(other, f) is not None]
    if len(pairs) < 30:
        continue
    aa, bb, ab = sum(a * a for a, b in pairs), sum(b * b for a, b in pairs), sum(a * b for a, b in pairs)
    if aa > 0 and bb > 0:
        found.append((abs(ab) / math.sqrt(aa * bb), ab > 0, key, len(pairs)))
found.sort(reverse=True)
for name, means in (('good_by_game', 'as the game marks them'), ('good', 'as they are handed on')):
    fell = [(n, sum(1 for f in s if back(s, f))) for n, s in ((n, rows.get('shadow_maps %s map %d' % (name, n), {})) for n in range(6))]
    print('sun shadow maps that go bad or good for one frame alone, %s: %s' % (means, ', '.join('map %d in %d frames' % x for x in fell if x[1]) or 'none'))
print('recorded values that go back and forth in the same frames (1: always together)')
for x in found[:15]:
    print('  %.2f %s %s' % (x[0], 'with   ' if x[1] else 'against', x[2]))
