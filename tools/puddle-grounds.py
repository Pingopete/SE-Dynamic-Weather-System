# puddle-grounds.py <folder> [the game's Content folder]: makes pictures of the game's own grounds ready for the check of puddle edges (LightCheck.Edges.cs). Each comes out as one file of plain
# bytes, 1024 by 1024: colour, then normal and gloss, then ao. Needs Pillow. The game's files are only read, and what comes out stays on this PC.
import os, sys
from PIL import Image
out = sys.argv[1]
game = (sys.argv[2] if len(sys.argv) > 2 else "H:/SteamLibrary/steamapps/common/SpaceEngineers/Content") + "/Textures/"
os.makedirs(out, exist_ok=True)
def find(p):
    d = os.path.dirname(game + p)
    for f in os.listdir(d):
        if f.lower() == os.path.basename(p).lower() + ".dds": return d + "/" + f
armor = "Models/Cubes/armor/"
for path, name in [("Voxels/Soil", "soil"), ("Voxels/Grass_02", "grass"), ("Voxels/Rocks_Grass", "rock"), ("Voxels/Sand_02_ForAxisXZ", "sand"), ("Voxels/MarsSoil_01_ForAxisXZ", "mars"), ("Voxels/EarthStone", "stone"), ("Voxels/Pertam/CrackedSoil", "cracked"),
                   (armor + "large_square_plate", "plate"), (armor + "large_heavy_square_plate", "heavy"), (armor + "Skins/Concrete/large_square_plate", "concrete"), ("Models/Cubes/PaintedMetalColorable", "paint")]:
    data = bytearray()
    for part in ("cm", "ng", "add"):
        f = find(path + "_" + part)
        if not f: data += b"\xff" * (1024 * 1024 * 4); continue
        im = Image.open(f).convert("RGBA").crop((0, 0, 2048, 2048))
        # (each channel by itself: the last one is no opacity)
        data += Image.merge("RGBA", [c.resize((1024, 1024), Image.BOX) for c in im.split()]).tobytes()
    open(os.path.join(out, name + ".bin"), "wb").write(data)
    print(name)
# Decks of two blocks by two, 5 m, 2048 by 2048 (say wide=5 land=0): the metals as they lie in the game, so that no block is like the one beside it; and one floor with a tread, 2.5 m.
for path, name, cut, side in [(armor + "large_square_plate", "light5", 4096, 2048), (armor + "large_heavy_square_plate", "heavy5", 4096, 2048), ("Models/Cubes/PaintedMetalColorable", "painted5", 4096, 2048),
                   ("Models/Cubes/PaintedMetalScratchedColorable", "scratched5", 4096, 2048), (armor + "Skins/Battered/large_square_plate", "battered5", 4096, 2048), (armor + "Skins/Concrete/large_square_plate", "concrete5", 4096, 2048), (armor + "InteriorWall", "tread", 1024, 1024)]:
    data = bytearray()
    for part in ("cm", "ng", "add"):
        f = find(path + "_" + part)
        if not f: data += b"\xff" * (side * side * 4); continue
        im = Image.open(f).convert("RGBA")
        by = im.width / Image.open(find(path + "_cm")).width
        im = im.crop((0, 0, round(cut * by), round(cut * by)))
        data += Image.merge("RGBA", [c.resize((side, side), Image.BOX) for c in im.split()]).tobytes()
    open(os.path.join(out, name + ".bin"), "wb").write(data)
    print(name)
