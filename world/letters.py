"""Draws the lettering atlas: every printable ASCII glyph of the balloon typeface as a
signed distance field, in a 10 x 10 grid, with the advance of each glyph beside it.

    pip install pillow scipy numpy
    python world/letters.py

The lettering shader reads the two files it writes, so a balloon's text is one draw call
of quads and stays sharp at any distance.
"""
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.ndimage import distance_transform_edt

FONTS = Path(__file__).parent / "Assets/Huci/Fonts"
CELL, EM, BASELINE, RANGE, OVER, GRID = 64, 40, 0.70, 8, 8, 10


def main():
    font = ImageFont.truetype(str(FONTS / "ComicNeue-Bold.ttf"), EM * OVER)
    atlas = np.zeros((CELL * GRID, CELL * GRID), np.uint8)
    advances = []
    for index in range(95):
        glyph = chr(32 + index)
        advance = font.getlength(glyph)
        advances.append(advance / (EM * OVER))
        big = Image.new("L", (CELL * OVER, CELL * OVER), 0)
        ImageDraw.Draw(big).text(((CELL * OVER - advance) / 2, CELL * OVER * BASELINE), glyph, font=font, fill=255, anchor="ls")
        inside = np.asarray(big) > 127
        distance = distance_transform_edt(inside) - distance_transform_edt(~inside)
        small = distance.reshape(CELL, OVER, CELL, OVER).mean((1, 3)) / OVER
        cell = np.clip(0.5 + small / (2 * RANGE), 0, 1)
        assert cell[0].max() < 0.5 and cell[-1].max() < 0.5 and cell[:, 0].max() < 0.5 and cell[:, -1].max() < 0.5, glyph
        row, column = divmod(index, GRID)
        atlas[row * CELL:(row + 1) * CELL, column * CELL:(column + 1) * CELL] = np.round(cell * 255)
    Image.fromarray(atlas, "L").save(FONTS / "letters.png", optimize=True)
    # cell and em in pixels, the baseline as a part of the cell, the range of the field in pixels, then the advances in ems
    (FONTS / "letters.txt").write_text(f"{CELL} {EM} {BASELINE} {RANGE}\n" + " ".join(f"{a:.4f}" for a in advances) + "\n")
    print("letters.png", atlas.shape, "advances", min(advances), max(advances))


if __name__ == "__main__":
    main()
