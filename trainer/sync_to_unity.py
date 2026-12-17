"""学習結果 (output/) を Unity プロジェクトの Assets/NeuralTexture/ へコピーする。

Latent と重みは同じ学習で作られた組み合わせでないと復元できないので、必ず一緒にコピーする。
比較用の元画像 (input_images/) も Textures/Original/ へコピーする。

使い方:
    uv run python sync_to_unity.py
"""

from __future__ import annotations

import argparse
import shutil
from pathlib import Path

ROOT = Path(__file__).parent


def copy_pngs(source: Path, destination: Path) -> int:
    destination.mkdir(parents=True, exist_ok=True)
    files = sorted(source.glob("*.png"))
    for file in files:
        shutil.copyfile(file, destination / file.name)  # .meta は残すので、Unity 側の参照は切れない
    return len(files)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "output", help="train.py の出力先")
    parser.add_argument("--input", type=Path, default=ROOT / "input_images", help="学習元の画像")
    parser.add_argument("--unity", type=Path, default=ROOT.parent / "Assets" / "NeuralTexture")
    args = parser.parse_args()

    weights = args.output / "NeuralTextureWeights.hlsl"
    if not weights.exists():
        raise SystemExit(f"{weights} がありません。先に train.py を実行してください。")

    shader_dir = args.unity / "Shaders"
    shader_dir.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(weights, shader_dir / weights.name)
    latents = copy_pngs(args.output / "latents", args.unity / "Textures" / "Latents")
    originals = copy_pngs(args.input, args.unity / "Textures" / "Original")
    print(f"copied: {weights.name}, Latent {latents} 枚, 元画像 {originals} 枚 -> {args.unity}")


if __name__ == "__main__":
    main()
