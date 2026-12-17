"""学習の動作確認用に、家具風のダミー RGBA PNG を input_images/ へ生成する。

4 倍の解像度で描いてから縮小するので、輪郭は半透明のアンチエイリアスになる。
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

SS = 4  # スーパーサンプリング倍率


def _wood(size: int, base: tuple[int, int, int], seed: int) -> Image.Image:
    """木目風の模様を持つ不透明な RGB 画像を作る。"""
    rng = np.random.default_rng(seed)
    y, x = np.mgrid[0:size, 0:size].astype(np.float32) / size
    grain = np.sin((x * 3.0 + np.sin(y * 9.0 + seed) * 0.15) * 40.0) * 0.5 + 0.5
    noise = rng.random((size, size), dtype=np.float32)
    shade = 0.75 + 0.2 * grain + 0.1 * noise - 0.25 * y
    rgb = np.clip(np.array(base, dtype=np.float32)[None, None, :] * shade[..., None], 0, 255)
    return Image.fromarray(rgb.astype(np.uint8), "RGB")


def _fabric(size: int, base: tuple[int, int, int], seed: int) -> Image.Image:
    """布地風の細かい格子模様を持つ不透明な RGB 画像を作る。"""
    rng = np.random.default_rng(seed)
    y, x = np.mgrid[0:size, 0:size].astype(np.float32)
    weave = (np.sin(x * 0.35) * np.sin(y * 0.35)) * 0.5 + 0.5
    noise = rng.random((size, size), dtype=np.float32)
    shade = 0.8 + 0.15 * weave + 0.08 * noise - 0.2 * (y / size)
    rgb = np.clip(np.array(base, dtype=np.float32)[None, None, :] * shade[..., None], 0, 255)
    return Image.fromarray(rgb.astype(np.uint8), "RGB")


class Canvas:
    def __init__(self, size: int):
        self.out_size = size
        self.size = size * SS
        self.image = Image.new("RGBA", (self.size, self.size), (0, 0, 0, 0))

    def _s(self, box):
        return [int(v * self.size) for v in box]

    def shadow(self, box, alpha: int = 90):
        """床に落ちる半透明のぼかした影を描く。"""
        layer = Image.new("L", (self.size, self.size), 0)
        ImageDraw.Draw(layer).ellipse(self._s(box), fill=alpha)
        layer = layer.filter(ImageFilter.GaussianBlur(self.size * 0.015))
        black = Image.new("RGBA", (self.size, self.size), (20, 15, 30, 255))
        black.putalpha(layer)
        self.image = Image.alpha_composite(self.image, black)

    def shape(self, texture: Image.Image, kind: str, box, radius: float = 0.0, alpha: int = 255):
        """texture を kind の形で切り抜いて重ねる。"""
        mask = Image.new("L", (self.size, self.size), 0)
        draw = ImageDraw.Draw(mask)
        if kind == "rect":
            draw.rounded_rectangle(self._s(box), radius=int(radius * self.size), fill=alpha)
        elif kind == "ellipse":
            draw.ellipse(self._s(box), fill=alpha)
        elif kind == "poly":
            draw.polygon([(int(px * self.size), int(py * self.size)) for px, py in box], fill=alpha)
        layer = texture.resize((self.size, self.size)).convert("RGBA")
        layer.putalpha(mask)
        self.image = Image.alpha_composite(self.image, layer)

    def save(self, path: Path):
        self.image.resize((self.out_size, self.out_size), Image.LANCZOS).save(path)


def chair(size: int) -> Canvas:
    c = Canvas(size)
    wood = _wood(c.size, (150, 100, 60), 1)
    seat = _fabric(c.size, (190, 70, 60), 2)
    c.shadow((0.2, 0.82, 0.8, 0.95))
    for x in (0.27, 0.67):
        c.shape(wood, "rect", (x, 0.5, x + 0.06, 0.9), 0.01)
    c.shape(wood, "rect", (0.27, 0.1, 0.33, 0.55), 0.01)
    c.shape(wood, "rect", (0.67, 0.1, 0.73, 0.55), 0.01)
    for y in (0.14, 0.26, 0.38):
        c.shape(wood, "rect", (0.3, y, 0.7, y + 0.06), 0.01)
    c.shape(seat, "rect", (0.22, 0.5, 0.78, 0.62), 0.04)
    return c


def table(size: int) -> Canvas:
    c = Canvas(size)
    wood = _wood(c.size, (120, 80, 50), 3)
    top = _wood(c.size, (180, 135, 85), 4)
    c.shadow((0.08, 0.8, 0.92, 0.96))
    for x in (0.14, 0.8):
        c.shape(wood, "poly", [(x, 0.42), (x + 0.06, 0.42), (x + 0.04, 0.9), (x + 0.02, 0.9)])
    c.shape(wood, "rect", (0.16, 0.45, 0.84, 0.5))
    c.shape(top, "rect", (0.06, 0.34, 0.94, 0.44), 0.02)
    return c


def lamp(size: int) -> Canvas:
    c = Canvas(size)
    metal = _fabric(c.size, (90, 95, 110), 5)
    shade = _fabric(c.size, (245, 220, 150), 6)
    glow = Image.new("RGB", (c.size, c.size), (255, 240, 180))
    c.shadow((0.3, 0.86, 0.7, 0.96))
    c.shape(glow, "ellipse", (0.15, 0.02, 0.85, 0.6), alpha=60)  # 半透明の光
    c.shape(metal, "ellipse", (0.34, 0.86, 0.66, 0.93))
    c.shape(metal, "rect", (0.485, 0.38, 0.515, 0.9))
    c.shape(shade, "poly", [(0.38, 0.1), (0.62, 0.1), (0.74, 0.42), (0.26, 0.42)])
    return c


def shelf(size: int) -> Canvas:
    c = Canvas(size)
    wood = _wood(c.size, (200, 170, 130), 7)
    back = _wood(c.size, (110, 85, 65), 8)
    c.shadow((0.15, 0.86, 0.85, 0.97))
    c.shape(back, "rect", (0.2, 0.08, 0.8, 0.92))
    c.shape(wood, "rect", (0.18, 0.06, 0.24, 0.94))
    c.shape(wood, "rect", (0.76, 0.06, 0.82, 0.94))
    for y in (0.06, 0.34, 0.62, 0.89):
        c.shape(wood, "rect", (0.18, y, 0.82, y + 0.05))
    colors = [(200, 60, 60), (60, 120, 200), (70, 160, 90), (220, 180, 60), (150, 80, 170), (230, 120, 50)]
    rng = np.random.default_rng(9)
    for row_y in (0.34, 0.62, 0.89):
        x = 0.26
        while x < 0.7:
            w = float(rng.uniform(0.025, 0.05))
            h = float(rng.uniform(0.14, 0.21))
            color = colors[int(rng.integers(len(colors)))]
            book = Image.new("RGB", (c.size, c.size), color)
            c.shape(book, "rect", (x, row_y - h, x + w, row_y))
            x += w + 0.006
    return c


def sofa(size: int) -> Canvas:
    c = Canvas(size)
    body = _fabric(c.size, (70, 110, 150), 10)
    cushion = _fabric(c.size, (95, 140, 180), 11)
    pillow = _fabric(c.size, (235, 200, 90), 12)
    wood = _wood(c.size, (90, 60, 40), 13)
    c.shadow((0.05, 0.8, 0.95, 0.95))
    for x in (0.14, 0.82):
        c.shape(wood, "rect", (x, 0.8, x + 0.04, 0.9))
    c.shape(body, "rect", (0.12, 0.28, 0.88, 0.7), 0.08)
    c.shape(body, "rect", (0.04, 0.44, 0.2, 0.84), 0.07)
    c.shape(body, "rect", (0.8, 0.44, 0.96, 0.84), 0.07)
    c.shape(cushion, "rect", (0.19, 0.58, 0.5, 0.8), 0.04)
    c.shape(cushion, "rect", (0.5, 0.58, 0.81, 0.8), 0.04)
    c.shape(pillow, "ellipse", (0.56, 0.42, 0.76, 0.62))
    return c


FURNITURE = {"chair": chair, "table": table, "lamp": lamp, "shelf": shelf, "sofa": sofa}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).parent / "input_images")
    parser.add_argument("--size", type=int, default=512)
    args = parser.parse_args()

    args.output.mkdir(parents=True, exist_ok=True)
    for name, draw in FURNITURE.items():
        path = args.output / f"dummy_{name}.png"
        draw(args.size).save(path)
        print(f"wrote {path}")


if __name__ == "__main__":
    main()
