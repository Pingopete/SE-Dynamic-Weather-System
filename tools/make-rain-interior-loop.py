"""Build the embedded interior rain loop from Pete's 48 kHz recording with Python 3.12+.

    python tools/make-rain-interior-loop.py <RainInterior.wav> [target.wav [gain dB]]

The recording is only read. The loop is a stretch of it with the 1.5 s that
follows the stretch laid over its first 1.5 s at equal power, so the last
sample of the loop is followed, in the recording itself, by its first.
"""
from array import array
from math import cos, log10, pi, sin
from pathlib import Path
import random
import sys
import wave

root = Path(__file__).resolve().parents[1]
source = Path(sys.argv[1]) if len(sys.argv) > 1 else root / "Sounds/RainInterior.wav"
target = Path(sys.argv[2]) if len(sys.argv) > 2 else root / "Sounds/RainInteriorLoop.wav"
rate = 48000
START = 12.5          # seconds into the recording: the even stretch, before it grows louder and brighter from 40 s on
SECONDS = 26
FADE = 1.5
# The recording is far hotter than the local rain loop (-17.8 against -26.5 LUFS). At -12 dB the loop has
# about the local loop's RMS (-31.5 against -30.8 dBFS) and sounds 3 LU quieter (-29.8 LUFS): rain on the
# roof a little under rain on the helmet, with the same gain law in LocalWeatherSound for both.
GAIN_DB = float(sys.argv[3]) if len(sys.argv) > 3 else -12.0
period = SECONDS * rate
fade = round(FADE * rate)
frames = period + fade
with wave.open(str(source)) as recording:
    if recording.getparams()[:3] != (2, 3, rate):
        raise ValueError("Expected stereo 24-bit PCM at 48 kHz")
    recording.setpos(round(START * rate))
    data = recording.readframes(frames)
if len(data) != frames * 6:
    raise ValueError("Recording too short")

take = array("i", (int.from_bytes(data[i:i+3], "little", signed=True)
                   for i in range(0, len(data), 3)))
mean = [sum(take[ch::2]) / frames for ch in range(2)]
gain = 10 ** (GAIN_DB / 20) / 256          # 24 to 16 bits
dither = random.Random(26015)
pcm = array("h")
for frame in range(period):
    # Equal power through the overlap. At the wrap, consecutive original
    # samples meet at full gain, with the incoming take still at zero.
    theta = min(frame / (fade - 1), 1) * pi / 2
    for ch in range(2):
        i = 2 * frame + ch
        sample = take[i] - mean[ch]
        if frame < fade:
            tail = take[i + 2 * period] - mean[ch]
            sample = tail * cos(theta) + sample * sin(theta)
        # Triangular dither of one step either way; overflow fails.
        pcm.append(round(sample * gain + dither.random() - dither.random()))

def level(samples):
    return 10 * log10(sum(v*v for v in samples) / len(samples) / 32768**2)

print("Take %.2f to %.2f s, loop %d s, overlap %.1f s, gain %.1f dB" % (START, START + SECONDS + FADE, SECONDS, FADE, GAIN_DB))
print("Peak %.2f dBFS, RMS %.2f dBFS" % (20*log10(max(map(abs, pcm))/32768), level(pcm)))
print("Overlap %.2f dBFS, body %.2f dBFS" % (level(pcm[:2*fade]), level(pcm[2*fade:])))
if sys.byteorder == "big":
    pcm.byteswap()
target.parent.mkdir(exist_ok=True)
with wave.open(str(target), "wb") as loop:
    loop.setparams((2, 2, rate, period, "NONE", "not compressed"))
    loop.writeframes(pcm.tobytes())
