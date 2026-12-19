"""単色背景の JPEG を、外周からのフラッドフィルで背景を透過した PNG に変換するスクリプト。

使い方:
    uv run python remove_background.py
    uv run python remove_background.py --tolerance 32 --feather 2

処理:
    1. 画像の外周ピクセルの中央値を背景色とする。
    2. 背景色との差 (チャンネルごとの差の最大値) が --tolerance 以下のピクセルのうち、
       外周とつながっている領域を背景として透過する。物体に囲まれた背景 (取っ手の内側など) は残る。
    3. FILL_ENCLOSED に名前があるファイルだけ、外周とつながっていない背景色の領域のうち
       面積が --min-hole-area 以上のものも透明にする (脚の間など、家具に囲まれた背景)。
       白い家具やハイライトまで消さないよう、必要なファイルだけに適用する。
    4. 背景に接する --feather ピクセル幅の縁は、背景色との差に応じて半透明にし、
       背景色が混ざった分を色から取り除く (白いフチが残るのを防ぐ)。

一部のファイルだけ作り直すときは --only を使う:
    uv run python remove_background.py --only stool_type_a bookshelf_type_d

学習で使うには `uv run python train.py --input input_images/processed` を実行する。
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).parent
EXTENSIONS = {".jpg", ".jpeg", ".png"}

# 家具に囲まれた背景も透明にするファイル (拡張子なしのファイル名)
FILL_ENCLOSED = {
    "stool_type_a",
    "stool_type_c",
    "bookshelf_type_d",
}


def estimate_background(rgb: np.ndarray) -> np.ndarray:
    border = np.concatenate([rgb[0], rgb[-1], rgb[:, 0], rgb[:, -1]])
    return np.median(border, axis=0)


def flood_fill_from_border(candidate: np.ndarray) -> np.ndarray:
    """candidate (bool[H,W]) のうち、画像の外周とつながっている領域を返す。"""
    # 周囲に 1px の候補ピクセルを足すと、外周全体が (0,0) とつながり、1 回の塗りつぶしで済む
    padded = np.pad(candidate, 1, constant_values=True).astype(np.uint8) * 255
    # fromarray の画像は配列とメモリを共有し、floodfill の書き込みが反映されないため copy する
    mask = Image.fromarray(padded, "L").copy()
    ImageDraw.floodfill(mask, (0, 0), 128)
    return (np.array(mask) == 128)[1:-1, 1:-1]


def large_regions(candidate: np.ndarray, min_area: int) -> np.ndarray:
    """candidate (bool[H,W]) の 4 近傍の連結領域のうち、面積が min_area 以上のものを返す。"""
    # 0: 対象外, 255: 未処理の候補, 1: 処理済みの小さい領域, 2: 処理済みの大きい領域
    view = candidate.astype(np.uint8) * 255
    while True:
        ys, xs = np.nonzero(view == 255)
        if len(ys) == 0:
            break
        # 1 領域ずつ 128 で塗り、面積を数えて 1 か 2 に置き換える
        mask = Image.fromarray(view, "L").copy()
        ImageDraw.floodfill(mask, (int(xs[0]), int(ys[0])), 128)
        view = np.array(mask)
        region = view == 128
        view[region] = 2 if region.sum() >= min_area else 1
    return view == 2


def dilate(mask: np.ndarray, radius: int) -> np.ndarray:
    """8 近傍で radius 回膨張する。"""
    out = mask.copy()
    for _ in range(radius):
        p = np.pad(out, 1)
        out = (
            p[:-2, :-2] | p[:-2, 1:-1] | p[:-2, 2:]
            | p[1:-1, :-2] | p[1:-1, 1:-1] | p[1:-1, 2:]
            | p[2:, :-2] | p[2:, 1:-1] | p[2:, 2:]
        )
    return out


def remove_background(
    rgb_u8: np.ndarray, tolerance: float, feather: int, soft_range: float, min_hole_area: int | None
) -> np.ndarray:
    """min_hole_area を指定すると、外周とつながっていない背景のうち、その面積以上の領域も透明にする。"""
    rgb = rgb_u8.astype(np.float32)
    bg = estimate_background(rgb)
    diff = np.abs(rgb - bg).max(axis=2)

    background = flood_fill_from_border(diff <= tolerance)
    if min_hole_area is not None:
        background |= large_regions((diff <= tolerance) & ~background, min_hole_area)

    alpha = np.ones(diff.shape, np.float32)
    alpha[background] = 0.0

    if feather > 0:
        edge = dilate(background, feather) & ~background
        alpha[edge] = np.clip((diff[edge] - tolerance) / soft_range, 0.0, 1.0)
        # 合成式 I = a*F + (1-a)*BG を F について解き、背景色の混ざりを取り除く
        a = np.maximum(alpha[edge], 1e-3)[:, None]
        rgb[edge] = (rgb[edge] - (1.0 - a) * bg) / a

    rgb = np.clip(rgb, 0, 255)
    rgb[alpha == 0] = 0  # 完全透明のピクセルの色は使われないので 0 にそろえる
    rgba = np.dstack([rgb, alpha * 255.0])
    return np.round(rgba).astype(np.uint8)


def main() -> None:
    parser = argparse.ArgumentParser(description="外周フラッドフィルで背景を透過した PNG を作る")
    parser.add_argument("--input", type=Path, default=ROOT / "input_images" / "gemini")
    parser.add_argument("--output", type=Path, default=ROOT / "input_images" / "processed")
    parser.add_argument("--tolerance", type=float, default=24,
                        help="背景とみなす背景色との差 (0-255)。JPEG ノイズで背景が残るなら大きくする")
    parser.add_argument("--feather", type=int, default=2, help="半透明にする縁の幅 (px)。0 で無効")
    parser.add_argument("--soft-range", type=float, default=96,
                        help="縁で、背景色との差が tolerance からこの値だけ大きくなると不透明になる")
    parser.add_argument("--min-hole-area", type=int, default=1000,
                        help="FILL_ENCLOSED のファイルで透明にする、囲まれた背景の最小面積 (px)")
    parser.add_argument("--only", nargs="+", metavar="NAME",
                        help="処理するファイル名 (拡張子なし)。省略するとすべて処理する")
    args = parser.parse_args()

    paths = sorted(p for p in args.input.iterdir() if p.suffix.lower() in EXTENSIONS)
    if args.only:
        missing = set(args.only) - {p.stem for p in paths}
        if missing:
            raise SystemExit(f"{args.input} に見つからないファイル: {', '.join(sorted(missing))}")
        paths = [p for p in paths if p.stem in args.only]
    if not paths:
        raise SystemExit(f"{args.input} に画像がありません")
    args.output.mkdir(parents=True, exist_ok=True)

    for path in paths:
        rgb = np.asarray(Image.open(path).convert("RGB"))
        fill = path.stem in FILL_ENCLOSED
        rgba = remove_background(rgb, args.tolerance, args.feather, args.soft_range,
                                 args.min_hole_area if fill else None)
        out_path = args.output / f"{path.stem}.png"
        Image.fromarray(rgba, "RGBA").save(out_path, optimize=True)
        transparent = (rgba[..., 3] == 0).mean() * 100
        note = "  囲まれた背景も透明化" if fill else ""
        print(f"{path.name} -> {out_path.relative_to(ROOT)}  (透明 {transparent:.1f}%){note}")


if __name__ == "__main__":
    main()
