"""透過 PNG の確認用に、マゼンタ背景の一覧画像を作り、不透明のまま残った白のピクセル数を出力する。

使い方:
    trainer/.venv/bin/python .claude/skills/remove-background/scripts/check_processed.py \
        --input trainer/input_images/processed --sheet $TMPDIR/sheet.png [--only NAME ...]
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
from PIL import Image

MAGENTA = (255, 0, 255, 255)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--sheet", type=Path, required=True, help="一覧画像の出力先")
    parser.add_argument("--only", nargs="+", metavar="NAME", help="対象のファイル名 (拡張子なし)")
    parser.add_argument("--cell", type=int, default=320, help="一覧画像の 1 枚あたりの大きさ (px)")
    parser.add_argument("--columns", type=int, default=4)
    parser.add_argument("--crop", action="store_true", help="不透明部分で切り抜いてから並べる (細部の確認用)")
    args = parser.parse_args()

    paths = sorted(args.input.glob("*.png"))
    if args.only:
        paths = [p for p in paths if p.stem in args.only]
    if not paths:
        raise SystemExit(f"{args.input} に対象の PNG がありません")

    rows = (len(paths) + args.columns - 1) // args.columns
    sheet = Image.new("RGBA", (args.cell * args.columns, args.cell * rows), MAGENTA)
    print("file\t残った白 (px)")
    for i, path in enumerate(paths):
        image = Image.open(path).convert("RGBA")
        rgba = np.asarray(image).astype(int)
        white = (rgba[..., 3] == 255) & ((255 - rgba[..., :3]).max(axis=2) <= 8)
        print(f"{path.stem}\t{white.sum()}")

        if args.crop and image.getbbox():
            image = image.crop(image.getbbox())
        image.thumbnail((args.cell, args.cell))
        sheet.alpha_composite(image, ((i % args.columns) * args.cell, (i // args.columns) * args.cell))

    args.sheet.parent.mkdir(parents=True, exist_ok=True)
    sheet.convert("RGB").save(args.sheet)
    print(f"一覧画像: {args.sheet}")


if __name__ == "__main__":
    main()
