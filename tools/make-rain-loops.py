"""The two loops of the rain heard from inside (Sounds/RainInsideDry.wav, RainInsideWet.wav) from the owner's recordings.

python -I make-rain-loops.py <folder with "Rain Inside Dry.wav" and "Rain Inside Wet.wav"> <Sounds folder> [start length]

Both are cut at the same places and treated alike, so that one can be changed for the other at the same place of the loop.
The slow drift in how loud the recording is (over 5 s and more) is taken out for the most part, as the gusts of the weather
do that in the game (LocalWeatherSound); the quick ups and downs stay. The end is blended into what comes before the start
over 3 s, at equal power. Needs ffmpeg.
"""
import sys, os, math, array, wave, random, subprocess
RATE, BLEND, KEEP = 48000, 3.0, 0.25            # KEEP: the share of the slow drift that stays
LOUD = -29.8                                    # LUFS: as the loop these two take the place of
src, into = sys.argv[1], sys.argv[2]
start, length = (float(sys.argv[3]), float(sys.argv[4])) if len(sys.argv) > 4 else (47.3, 59.2)

def read(name):
    raw = subprocess.run(['ffmpeg', '-v', 'error', '-i', os.path.join(src, name), '-af', 'aresample=48000:filter_size=128:cutoff=0.95', '-ac', '2', '-f', 'f32le', '-'], stdout=subprocess.PIPE, check=True).stdout
    a = array.array('f'); a.frombytes(raw)
    return a

def loudness(a):
    out = subprocess.run(['ffmpeg', '-hide_banner', '-nostats', '-f', 'f32le', '-ar', '48000', '-ac', '2', '-i', '-', '-af', 'ebur128', '-f', 'null', '-'], input=a.tobytes(), stderr=subprocess.PIPE).stderr.decode()
    return float([l for l in out.splitlines() if l.strip().startswith('I:')][-1].split()[1])

dry, wet = read('Rain Inside Dry.wav'), read('Rain Inside Wet.wav')
s, n, x = round(start * RATE), round(length * RATE), round(BLEND * RATE)
# How loud the dry one is over 5 s, every tenth of a second: one curve for both.
step = RATE // 10
power = [sum(v * v for v in dry[2 * k * step:2 * (k + 1) * step]) for k in range(len(dry) // 2 // step)]
def slow(k):
    a, b = max(k - 25, 0), min(k + 25, len(power))
    return 10 * math.log10(sum(power[a:b]) / (b - a))
first, last = (s - x) // step, (s + n) // step + 1
curve = {k: slow(k) for k in range(first - 1, last + 2)}
mean = sum(curve.values()) / len(curve)
gain = {k: 10 ** ((mean - v) * (1 - KEEP) / 20) for k, v in curve.items()}

for name, a in (('RainInsideDry.wav', dry), ('RainInsideWet.wav', wet)):
    def at(i, c):
        q = i / step - 0.5; k = math.floor(q); f = q - k
        return a[2 * i + c] * (gain[k] * (1 - f) + gain[k + 1] * f)
    out = array.array('f', bytes(8 * n))
    for i in range(n):
        for c in (0, 1):
            v = at(s + i, c)
            if i >= n - x:
                t = (i - (n - x) + 0.5) / x * math.pi / 2
                v = v * math.cos(t) + at(s + i - n, c) * math.sin(t)
            out[2 * i + c] = v
    by = 10 ** ((LOUD - loudness(out)) / 20)
    dice = random.Random(1)
    pcm = array.array('h', (max(-32768, min(32767, round(v * by * 32767 + dice.random() - dice.random()))) for v in out))
    with wave.open(os.path.join(into, name), 'wb') as w:
        w.setnchannels(2); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(pcm.tobytes())
    peaks = sorted((abs(v) for v in pcm), reverse=True)
    print(name, '%.2f s, gain %.3f, LUFS %.1f, level (1 in 10,000) %.3f, peak %.3f' % (n / RATE, by, loudness(array.array('f', (v / 32768 for v in pcm))), peaks[len(peaks) // 10000] / 32768, peaks[0] / 32768))
print('slow drift taken out: %.1f to %.1f dB' % (min(20 * math.log10(g) for g in gain.values()), max(20 * math.log10(g) for g in gain.values())))
