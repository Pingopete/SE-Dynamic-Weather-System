"""Sounds/RainInsideDry2.wav from the owner's second dry recording, which is two takes with silence between them.

python -I make-rain-loop-of-takes.py <recording> <output wav> <start end> <start end> ...      (seconds, one pair a take)
The one in Sounds: 0.25 29.05 64.80 94.00 (both takes end in a surge of 3 to 5 dB, which would be known again each minute).

As make-rain-loops.py treats the other two: the slow drift in how loud it is is taken out for the most part, the quick ups
and downs stay, and it is brought to the same loudness. Each take is blended into the next over 3 s at equal power, the last
into the first, so that the loop has no seam. Needs ffmpeg.
"""
import sys, math, array, wave, random, subprocess
RATE, BLEND, KEEP, LOUD = 48000, 3.0, 0.25, -29.8
src, into = sys.argv[1], sys.argv[2]
v = [float(a) for a in sys.argv[3:]]
takes = list(zip(v[::2], v[1::2]))

raw = subprocess.run(['ffmpeg', '-v', 'error', '-i', src, '-af', 'aresample=48000:filter_size=128:cutoff=0.95', '-ac', '2', '-f', 'f32le', '-'], stdout=subprocess.PIPE, check=True).stdout
rec = array.array('f'); rec.frombytes(raw)

def loudness(a):
    out = subprocess.run(['ffmpeg', '-hide_banner', '-nostats', '-f', 'f32le', '-ar', '48000', '-ac', '2', '-i', '-', '-af', 'ebur128', '-f', 'null', '-'], input=a.tobytes(), stderr=subprocess.PIPE).stderr.decode()
    return float([l for l in out.splitlines() if l.strip().startswith('I:')][-1].split()[1])

step, x = RATE // 10, round(BLEND * RATE)
made, means = [], []
for a, b in takes:
    s, n = round(a * RATE), round((b - a) * RATE)
    power = [sum(q * q for q in rec[2 * (s + k * step):2 * (s + min((k + 1) * step, n))]) / (2 * step) for k in range(n // step)]
    slow = [10 * math.log10(sum(power[max(k - 25, 0):k + 25]) / len(power[max(k - 25, 0):k + 25])) for k in range(len(power))]
    mean = 10 * math.log10(sum(power) / len(power)); means.append(mean)
    # (Every take to one level, and three quarters of its own slow drift out.)
    gain = [10 ** ((-26.0 - mean + (mean - q) * (1 - KEEP)) / 20) for q in slow]
    out = array.array('f', bytes(8 * n))
    for i in range(n):
        q = min(max(i / step - 0.5, 0.0), len(gain) - 1.001); k = int(q); f = q - k
        g = gain[k] * (1 - f) + gain[k + 1] * f
        out[2 * i] = rec[2 * (s + i)] * g; out[2 * i + 1] = rec[2 * (s + i) + 1] * g
    made.append(out)

loop = array.array('f')
for j, take in enumerate(made):
    before = made[j - 1]; n = len(take) // 2; m = len(before) // 2
    for i in range(n - x):              # (its last three seconds go into the beginning of the next)
        for c in (0, 1):
            q = take[2 * i + c]
            if i < x:
                t = (i + 0.5) / x * math.pi / 2
                q = q * math.sin(t) + before[2 * (m - x + i) + c] * math.cos(t)
            loop.append(q)
by = 10 ** ((LOUD - loudness(loop)) / 20)
dice = random.Random(1)
pcm = array.array('h', (max(-32768, min(32767, round(q * by * 32767 + dice.random() - dice.random()))) for q in loop))
with wave.open(into, 'wb') as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(pcm.tobytes())
peaks = sorted((abs(q) for q in pcm), reverse=True)
print('%.2f s of %d takes (%s dB as recorded), LUFS %.1f, level (1 in 10,000) %.3f, peak %.3f' % (len(pcm) / 2 / RATE, len(takes), ', '.join('%.1f' % m for m in means), loudness(array.array('f', (q / 32768 for q in pcm))), peaks[len(peaks) // 10000] / 32768, peaks[0] / 32768))
