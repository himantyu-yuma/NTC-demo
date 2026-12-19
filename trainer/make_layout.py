"""部屋の背景に対する家具の配置を決め、Unity 用の JSON と確認用の合成画像を書き出すスクリプト。

使い方:
    uv run python make_layout.py
    uv run python make_layout.py --room bed_type_c sofa_type_b   # プレビューに置く家具を変える

配置の決め方:
    - 種類ごとに「置き場所」(SLOTS) を 1 つ持つ。座標は背景画像に対する割合 (x は幅、y は高さ。左上が原点)。
    - 置き場所は、家具の不透明な範囲 (バウンディングボックス) の下端中央の位置と、type a の表示幅で指定する。
      ラグだけは床に敷くので、バウンディングボックスの中心で合わせる。
    - type b〜d は type a と同じ縮尺で、下端中央を同じ位置に合わせる。大きさを変えたい家具は ITEM_SCALE で調整する。

出力:
    ../Assets/NeuralTexture/Data/furniture_layout.json   Quad の中心と一辺 (背景に対する割合) と重なり順
    output/layout_preview.png                            背景に家具を合成した確認用の画像
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).parent

# 種類ごとの置き場所。anchor は背景に対する割合、width は type a のバウンディングボックスの表示幅 (背景の幅に対する割合)。
# order は重なり順で、大きいほど手前に描く (奥にある家具ほど小さい)。
SLOTS = {
    "rug": {"anchor": (0.505, 0.598), "width": 0.390, "align": "center", "order": 0},
    "bed": {"anchor": (0.576, 0.441), "width": 0.359, "align": "bottom", "order": 1},
    "bookshelf": {"anchor": (0.883, 0.470), "width": 0.179, "align": "bottom", "order": 2},
    "sofa": {"anchor": (0.330, 0.578), "width": 0.307, "align": "bottom", "order": 3},
    "low_table": {"anchor": (0.505, 0.633), "width": 0.252, "align": "bottom", "order": 4},
    "stool": {"anchor": (0.821, 0.664), "width": 0.083, "align": "bottom", "order": 5},
}

# 家具ごとの大きさの補正 (同じ種類の type a の縮尺に対する倍率)
ITEM_SCALE: dict[str, float] = {
    "low_table_type_b": 0.9,
    "low_table_type_d": 0.78,
    "stool_type_b": 0.72,
    "stool_type_c": 0.85,
    "stool_type_d": 0.75,
}

# リファレンス画像と同じ初期配置
DEFAULT_ROOM = ["rug_type_a", "bed_type_a", "bookshelf_type_a", "sofa_type_a", "low_table_type_a", "stool_type_a"]


def kind_of(name: str) -> str:
    return name.rsplit("_type_", 1)[0]


def build_layout(crops: dict, background_size: tuple[int, int]) -> list[dict]:
    bg_width, bg_height = background_size
    items = []
    for name in sorted(crops):
        kind = kind_of(name)
        slot = SLOTS[kind]
        base = crops[f"{kind}_type_a"]["bbox"]
        # 元画像の 1px が背景の何 px になるか
        scale = slot["width"] * bg_width / (base[2] - base[0]) * ITEM_SCALE.get(name, 1.0)

        crop = crops[name]
        x0, y0, x1, y1 = crop["bbox"]
        anchor_x = (x0 + x1) / 2.0
        anchor_y = (y0 + y1) / 2.0 if slot["align"] == "center" else y1
        # 切り出した正方形の中心が、背景のどこに来るか (px)
        square_cx = crop["x"] + crop["side"] / 2.0
        square_cy = crop["y"] + crop["side"] / 2.0
        center_x = slot["anchor"][0] * bg_width + (square_cx - anchor_x) * scale
        center_y = slot["anchor"][1] * bg_height + (square_cy - anchor_y) * scale
        items.append({
            "name": name,
            "kind": kind,
            "centerX": round(center_x / bg_width, 5),
            "centerY": round(center_y / bg_height, 5),  # 上端が 0
            "size": round(crop["side"] * scale / bg_width, 5),  # 背景の幅に対する割合
            "order": slot["order"],
        })
    return items


def render_preview(background: Image.Image, items: list[dict], room: list[str], cropped_dir: Path) -> Image.Image:
    canvas = background.convert("RGBA")
    by_name = {item["name"]: item for item in items}
    for name in sorted(room, key=lambda n: by_name[n]["order"]):
        item = by_name[name]
        side = round(item["size"] * canvas.width)
        sprite = Image.open(cropped_dir / f"{name}.png").convert("RGBA").resize((side, side), Image.LANCZOS)
        left = round(item["centerX"] * canvas.width - side / 2)
        top = round(item["centerY"] * canvas.height - side / 2)
        canvas.alpha_composite(sprite, (left, top)) if left >= 0 and top >= 0 else canvas.paste(sprite, (left, top), sprite)
    return canvas.convert("RGB")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cropped", type=Path, default=ROOT / "input_images" / "cropped")
    parser.add_argument("--background", type=Path,
                        default=ROOT.parent / "Assets" / "NeuralTexture" / "Textures" / "Background" / "room_background.jpeg")
    parser.add_argument("--json", type=Path,
                        default=ROOT.parent / "Assets" / "NeuralTexture" / "Data" / "furniture_layout.json")
    parser.add_argument("--preview", type=Path, default=ROOT / "output" / "layout_preview.png")
    parser.add_argument("--room", nargs="*", default=DEFAULT_ROOM, help="プレビューに置く家具の名前")
    args = parser.parse_args()

    crops = json.loads((args.cropped / "crops.json").read_text(encoding="utf-8"))
    background = Image.open(args.background)
    items = build_layout(crops, background.size)

    args.json.parent.mkdir(parents=True, exist_ok=True)
    layout = {
        "backgroundWidth": background.width,
        "backgroundHeight": background.height,
        "defaultRoom": DEFAULT_ROOM,
        "items": items,
    }
    args.json.write_text(json.dumps(layout, indent=2) + "\n", encoding="utf-8")

    args.preview.parent.mkdir(parents=True, exist_ok=True)
    render_preview(background, items, args.room, args.cropped).save(args.preview)
    print(f"家具 {len(items)} 個の配置を {args.json} に、プレビューを {args.preview} に書き出しました。")


if __name__ == "__main__":
    main()
