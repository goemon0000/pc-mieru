"""Small line drawings on a 24-unit square."""
from functools import lru_cache

from PIL import Image, ImageDraw


@lru_cache(maxsize=96)
def mark(name, size):
    # Draw larger so that the diagonals also look smooth on a small screen.
    image = Image.new("L", (72, 72))
    pen = ImageDraw.Draw(image)

    def line(*points):
        pen.line(tuple(v * 3 for v in points), 255, 5, joint="curve")

    def box(l, t, r, b, radius=1):
        pen.rounded_rectangle((l*3, t*3, r*3, b*3), radius*3, outline=255, width=5)

    def ring(x, y, r):
        pen.ellipse(((x-r)*3, (y-r)*3, (x+r)*3, (y+r)*3), outline=255, width=5)

    if name in ("measure", "screen", "logo"):
        box(1, 2, 23, 18, 2)
        line(12, 18, 12, 21)
        line(6, 21, 18, 21)
        if name != "screen":
            line(5, 11, 9, 11, 11, 7, 14, 13, 16, 10, 19, 10)
    elif name == "cpu":
        box(4, 4, 20, 20, 2)
        box(8, 8, 16, 16)
        for k in (8, 12, 16):
            for a, b in ((1, 5), (19, 23)):
                line(a, k, b, k)
                line(k, a, k, b)
    elif name == "memory":
        box(1, 5, 23, 18)
        for x in (5, 9, 13, 17):
            line(x+1, 9, x+1, 13)
            line(x+1, 18, x+1, 21)
    elif name == "drives":
        box(2, 12, 22, 20, 2)
        line(3, 13, 6, 5, 18, 5, 21, 13)
        line(6, 16, 9, 16)
        line(16, 16, 18, 16)
    elif name == "faults":
        line(12, 2, 23, 21, 1, 21, 12, 2)
        line(12, 9, 12, 14)
        line(12, 16, 12, 18)
    elif name in ("windows", "qr"):
        for x in (2, 13):
            for y in (2, 13):
                if name == "qr" and x == y == 13:
                    line(14, 13, 14, 17, 21, 17, 21, 22)
                    line(13, 21, 17, 21)
                else:
                    box(x, y, x+9, y+9)
                    if name == "qr":
                        line(x+4, y+3, x+4, y+6)
    elif name == "keyboard":
        box(1, 4, 23, 20, 2)
        for y in (8, 12):
            for x in range(5, 20, 4):
                line(x, y, x+2, y)
        line(8, 16, 16, 16)
    elif name == "pointer":
        box(5, 1, 19, 23, 7)
        line(12, 5, 12, 10)
    elif name == "gamepad":
        line(2, 18, 4, 7, 7, 5, 17, 5, 20, 7, 22, 18, 19, 20, 15, 15, 9, 15, 5, 20, 2, 18)
        line(6, 10, 11, 10)
        line(8, 8, 8, 13)
        line(14, 11, 16, 11)
        line(17, 9, 19, 9)
    elif name == "link":
        ring(12, 5, 4)
        for x in (5, 19):
            ring(x, 18, 4)
            line(12, 9, x, 14)
    elif name == "boot":
        line(3, 15, 3, 21, 21, 21, 21, 15)
        line(12, 16, 12, 3)
        line(5, 10, 12, 3, 19, 10)
    elif name in ("listing", "results"):
        box(4, 1, 20, 23, 2)
        for y in (7, 12, 17):
            line(8, y, 16 if y < 17 else 13, y)
    elif name in ("looks", "analysis"):
        ring(10, 10, 8)
        line(16, 16, 22, 22)
        if name == "analysis":
            line(7, 10, 10, 13, 14, 7)
    elif name == "camera":
        box(1, 5, 23, 21, 3)
        ring(12, 13, 5)
        line(8, 5, 9, 2, 15, 2, 16, 5)
    elif name == "sound":
        line(3, 9, 7, 9, 13, 4, 13, 20, 7, 15, 3, 15, 3, 9)
        for r in (6, 10):
            pen.arc(((12-r)*3, (12-r)*3, (12+r)*3, (12+r)*3), -40, 40, 255, 5)
    elif name == "ports":
        box(6, 2, 18, 11)
        box(4, 10, 20, 18, 2)
        line(12, 18, 12, 23)
        for x in (10, 14):
            line(x, 5, x, 7)
    elif name == "battery":
        box(1, 6, 21, 18, 2)
        line(22, 10, 22, 14)
        for x in (5, 9, 13):
            line(x, 9, x, 15)
    elif name == "hand":
        line(6, 12, 6, 5, 8, 4, 10, 5, 10, 11)
        line(10, 5, 10, 2, 12, 1, 14, 2, 14, 11)
        line(14, 5, 16, 4, 18, 5, 18, 12)
        line(18, 8, 20, 7, 22, 8, 22, 16, 18, 22, 10, 22, 1, 13, 3, 11, 7, 14)
    elif name == "save":
        line(3, 15, 3, 21, 21, 21, 21, 15)
        line(12, 2, 12, 16)
        line(6, 10, 12, 16, 18, 10)
    elif name == "all":
        line(6, 3, 21, 12, 6, 21, 6, 3)
    elif name == "next":
        line(9, 5, 16, 12, 9, 19)
    else:
        box(2, 2, 22, 22, 5)
        ring(12, 12, 4)
    return image.resize((size, size), Image.Resampling.LANCZOS)


def icon(ui, name, x, y, size, ink):
    ui.canvas.paste(ink, (x - size // 2, y - size // 2), mark(name, size))
