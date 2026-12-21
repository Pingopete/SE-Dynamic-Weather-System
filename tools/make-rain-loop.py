"""Build the embedded loop from Pete's original 48 kHz recording with Python 3.12+."""
from array import array
from math import cos, log10, pi, sin
from pathlib import Path
import sys
import wave

root = Path(__file__).resolve().parents[1]
source = Path(sys.argv[1]) if len(sys.argv) > 1 else root / "Sounds/rain local.wav"
target = root / "Sounds/RainLocal.wav"
rate = 48000
period = 10 * rate
fade = 2 * rate
frames = period + fade
with wave.open(str(source)) as recording:
    if recording.getparams()[:3] != (2, 3, rate):
        raise ValueError("Expected stereo 24-bit PCM at 48 kHz")
    recording.setpos(round(26.6 * rate))
    data = recording.readframes(frames)

take = array("i", (int.from_bytes(data[i:i+3], "little", signed=True)
                   for i in range(0, len(data), 3)))
mean = [sum(take[ch::2]) / frames for ch in range(2)]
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
        pcm.append(round(sample / 128))  # 24 to 16 bits, +6 dB, overflow fails

def level(samples):
    return 10 * log10(sum(v*v for v in samples) / len(samples) / 32768**2)

print("Peak %.2f dBFS, RMS %.2f dBFS" % (20*log10(max(map(abs, pcm))/32768), level(pcm)))
print("Overlap %.2f dBFS, body %.2f dBFS" % (level(pcm[:2*fade]), level(pcm[2*fade:])))
if sys.byteorder == "big":
    pcm.byteswap()
target.parent.mkdir(exist_ok=True)
with wave.open(str(target), "wb") as loop:
    loop.setparams((2, 2, rate, period, "NONE", "not compressed"))
    loop.writeframes(pcm.tobytes())
