"""背景を透過した家具画像を、学習と Unity の比較表示で共通に使う正方形の画像へ切り出すスクリプト。

使い方:
    uv run python prepare_images.py
    uv run python prepare_images.py --size 512 --padding 0.05

処理:
    1. アルファのバウンディングボックスを求め、その長辺を一辺とする正方形を、
       バウンディングボックスの中心に合わせて切り出す (アスペクト比は変えない)。
    2. 正方形の上下左右に --padding (一辺に対する割合) の透明な余白が残るように、一辺を広げる。
       元画像の外にはみ出す部分は透明で埋める。
    3. Linear 色空間の Premultiplied Alpha で --size x --size へ縮小し、
       sRGB の通常の (Straight) アルファへ戻して保存する。

出力:
    input_images/cropped/{name}.png    切り出した画像。train.py の入力と、Unity の Original (ASTC) に使う
    input_images/cropped/crops.json    切り出した正方形の位置 (元画像の画素座標)。Unity での配置に使う
    output/thumbnails/{name}.png       家具リスト用のサムネイル
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F
from PIL import Image

from train import linear_to_srgb, srgb_to_linear

ROOT = Path(__file__).parent
ALPHA_THRESHOLD = 8  # これ以下のアルファ (0-255) は、バウンディングボックスの計算で透明として扱う


def load_linear_premultiplied(path: Path) -> torch.Tensor:
    """PNG を Linear の Premultiplied Alpha で読む。戻り値は [4,H,W]。"""
    rgba = torch.from_numpy(np.asarray(Image.open(path).convert("RGBA"), dtype=np.float32) / 255.0)
    rgb = srgb_to_linear(rgba[..., :3]) * rgba[..., 3:4]
    return torch.cat([rgb, rgba[..., 3:4]], dim=-1).permute(2, 0, 1)


def to_straight_srgb(premultiplied: torch.Tensor) -> Image.Image:
    """Linear, Premultiplied の [4,H,W] を、sRGB の通常アルファの画像にする。"""
    rgba = premultiplied.clamp(0, 1).permute(1, 2, 0)
    alpha = rgba[..., 3:4]
    rgb = torch.where(alpha > 1e-4, rgba[..., :3] / alpha.clamp(min=1e-4), torch.zeros_like(rgba[..., :3]))
    out = torch.cat([linear_to_srgb(rgb.clamp(0, 1)), alpha], dim=-1).numpy()
    return Image.fromarray(np.round(out * 255.0).astype(np.uint8), "RGBA")


def crop_square(image: torch.Tensor, padding: float) -> tuple[torch.Tensor, dict]:
    """バウンディングボックスを囲む正方形を切り出す。戻り値は (切り出した [4,S,S], 位置の情報)。"""
    alpha = image[3].numpy()
    ys, xs = np.nonzero(alpha > ALPHA_THRESHOLD / 255.0)
    if len(xs) == 0:
        raise ValueError("不透明な画素がありません")
    x0, x1, y0, y1 = int(xs.min()), int(xs.max()) + 1, int(ys.min()), int(ys.max()) + 1
    side = int(np.ceil(max(x1 - x0, y1 - y0) / (1.0 - 2.0 * padding)))
    left = int(round((x0 + x1) / 2.0 - side / 2.0))
    top = int(round((y0 + y1) / 2.0 - side / 2.0))

    height, width = alpha.shape
    canvas = torch.zeros(4, side, side)
    sx0, sy0 = max(left, 0), max(top, 0)
    sx1, sy1 = min(left + side, width), min(top + side, height)
    canvas[:, sy0 - top : sy1 - top, sx0 - left : sx1 - left] = image[:, sy0:sy1, sx0:sx1]
    info = {"x": left, "y": top, "side": side, "source_width": width, "source_height": height,
            "bbox": [x0, y0, x1, y1]}
    return canvas, info


def resize(image: torch.Tensor, size: int) -> torch.Tensor:
    return F.interpolate(image.unsqueeze(0), size=(size, size), mode="bilinear", antialias=True,
                         align_corners=False).squeeze(0).clamp(0, 1)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--input", type=Path, default=ROOT / "input_images" / "processed")
    parser.add_argument("--output", type=Path, default=ROOT / "input_images" / "cropped")
    parser.add_argument("--thumbnails", type=Path, default=ROOT / "output" / "thumbnails")
    parser.add_argument("--size", type=int, default=512, help="切り出した画像の一辺 (px)")
    parser.add_argument("--thumbnail-size", type=int, default=128)
    parser.add_argument("--padding", type=float, default=0.05, help="上下左右に残す透明な余白 (一辺に対する割合)")
    args = parser.parse_args()

    paths = sorted(args.input.glob("*.png"))
    if not paths:
        raise SystemExit(f"{args.input} に PNG がありません。")
    args.output.mkdir(parents=True, exist_ok=True)
    args.thumbnails.mkdir(parents=True, exist_ok=True)

    crops = {}
    for path in paths:
        square, info = crop_square(load_linear_premultiplied(path), args.padding)
        to_straight_srgb(resize(square, args.size)).save(args.output / path.name)
        to_straight_srgb(resize(square, args.thumbnail_size)).save(args.thumbnails / path.name)
        crops[path.stem] = info
        print(f"{path.stem:<22} bbox {info['bbox']}  ->  正方形 x={info['x']} y={info['y']} 一辺={info['side']}")

    (args.output / "crops.json").write_text(json.dumps(crops, indent=2) + "\n", encoding="utf-8")
    print(f"\n{len(paths)} 枚を {args.output} に書き出しました ({args.size}x{args.size})。")


if __name__ == "__main__":
    main()
