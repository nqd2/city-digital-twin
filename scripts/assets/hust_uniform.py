"""Make the print atlas with system Python and Pillow. Coordinates are in pixels, top down."""

import os
from pathlib import Path

PALETTE = {
    "Jersey": "8c1324",
    "Rib": "5c0d1a",
    "Thread": "aa2335",
    "Track": "1b263d",
    "Cuff": "121b2e",
    "Tape": "f1efeb",
    "Skin": "cf9470",
    "Ear": "aa6e52",
    "Lips": "b66b5e",
    "Hair": "161518",
    "Lock": "222025",
    "Ink": "1d1715",
    "Iris": "422616",
    "Ivory": "f5efe9",
    "Glint": "ffffff",
    "Trainer": "f2f0ec",
    "Outsole": "303642",
    "Foam": "d7dae0",
    "Suede": "bcc1c8",
    "Lace": "f7f5f2",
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
        d.text((x, y), text, fill="#fffaf5", font=font, anchor="mm")

    print_line("TRƯỜNG ĐẠI HỌC", 720, 1024, 340, "arialbd.ttf")
    print_line("BÁCH KHOA HÀ NỘI", 820, 1024, 424, "arialbd.ttf")
    print_line("HANOI UNIVERSITY OF", 620, 1024, 496, "arialbd.ttf")
    print_line("SCIENCE AND TECHNOLOGY", 760, 1024, 548, "arialbd.ttf")
    print_line("HUST", 310, 1345, 1235, "arialbi.ttf")
    target.parent.mkdir(parents=True, exist_ok=True)
    im.save(target)


if __name__ == "__main__":
    import sys

    draw_atlas(Path(sys.argv[1]) / TEXTURE)
