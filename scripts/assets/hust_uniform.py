"""Make the print atlas with system Python and Pillow. Coordinates are in pixels, top down."""

import os
from pathlib import Path

PALETTE = {
    "Jersey": "960f23",
    "Rib": "731024",
    "Thread": "bb2633",
    "Track": "18233c",
    "Cuff": "101a30",
    "Tape": "f4f3ef",
    "Skin": "c98b63",
    "Ear": "a45841",
    "Lips": "8d4540",
    "Hair": "13141b",
    "Lock": "212127",
    "Ink": "161317",
    "Iris": "533121",
    "Ivory": "f6ede3",
    "Glint": "ffffff",
    "Trainer": "faf9f5",
    "Outsole": "343946",
    "Foam": "d8dbe0",
    "Suede": "bac2ca",
    "Lace": "ffffff",
}
SIZE = 2048
BACK = "TRƯỜNG ĐẠI HỌC BÁCH KHOA HÀ NỘI"
TEXTURE = "Char_Protagonist_HUST.png"


def swatch(name):
    i = list(PALETTE).index(name)
    return 100 + 200 * (i % 10), 1760 + (i // 10) * 180


def draw_atlas(target):
    from PIL import Image, ImageDraw, ImageFont

    fonts = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"
    im = Image.new("RGB", (SIZE, SIZE), "#" + PALETTE["Jersey"])
    d = ImageDraw.Draw(im)
    for name, rgb in PALETTE.items():
        x, y = swatch(name)
        d.rectangle((x - 88, y - 80, x + 88, y + 80), "#" + rgb)

    def print_line(text, width, x, y, filename):
        path = os.environ.get("HUST_BOLD" if "i." not in filename else "HUST_ITALIC", str(fonts / filename))
        font = ImageFont.truetype(path, 96)
        font = font.font_variant(size=round(96 * width / font.getlength(text)))
        d.text((x, y), text, fill="#fffaf4", font=font, anchor="mm")

    print_line(BACK, 1160, 1024, 406, "arialbd.ttf")
    print_line("HANOI UNIVERSITY OF SCIENCE AND TECHNOLOGY", 1020, 1024, 472, "arialbd.ttf")
    print_line("HUST", 366, 1350, 1240, "arialbi.ttf")
    target.parent.mkdir(parents=True, exist_ok=True)
    im.save(target)


if __name__ == "__main__":
    import sys

    draw_atlas(Path(sys.argv[1]) / TEXTURE)
