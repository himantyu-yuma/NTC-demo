"""学習結果 (output/) を Unity プロジェクトの Assets/NeuralTexture/ へコピーする。

Latent と重みは同じ学習で作られた組み合わせでないと復元できないので、必ず一緒にコピーする。
比較用の元画像 (input_images/cropped/。学習の正解データと同じ画像) は Textures/Original/ へ、
家具リスト用のサムネイルは Textures/Thumbnails/ へコピーする。
コピー先にあって今回の学習結果にない PNG は、.meta と一緒に削除する
(古い Latent を新しい重みでデコードすると絵が壊れるため)。

使い方:
    uv run python sync_to_unity.py
"""

from __future__ import annotations

import argparse
import shutil
from pathlib import Path

ROOT = Path(__file__).parent


def sync_pngs(source: Path, destination: Path) -> tuple[int, int]:
    """source の PNG を destination へコピーし、source にない PNG を削除する。戻り値は (コピー数, 削除数)。"""
    destination.mkdir(parents=True, exist_ok=True)
    files = sorted(source.glob("*.png"))
    for file in files:
        shutil.copyfile(file, destination / file.name)  # .meta は残すので、Unity 側の参照は切れない
    names = {file.name for file in files}
    removed = 0
    for old in sorted(destination.glob("*.png")):
        if old.name not in names:
            old.unlink()
            Path(str(old) + ".meta").unlink(missing_ok=True)
            removed += 1
    return len(files), removed


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--output", type=Path, default=ROOT / "output", help="train.py の出力先")
    parser.add_argument("--input", type=Path, default=ROOT / "input_images" / "cropped", help="学習元の画像")
    parser.add_argument("--unity", type=Path, default=ROOT.parent / "Assets" / "NeuralTexture")
    args = parser.parse_args()

    weights = args.output / "NeuralTextureWeights.hlsl"
    if not weights.exists():
        raise SystemExit(f"{weights} がありません。先に train.py を実行してください。")

    latent_names = {f.name[: -len("_hi.png")] for f in (args.output / "latents").glob("*_hi.png")}
    input_names = {f.stem for f in args.input.glob("*.png")}
    if latent_names != input_names:
        raise SystemExit(f"Latent と学習元の画像が一致しません: {sorted(latent_names ^ input_names)}。"
                         "train.py を実行し直してください。")

    shader_dir = args.unity / "Shaders"
    shader_dir.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(weights, shader_dir / weights.name)
    textures = args.unity / "Textures"
    latents = sync_pngs(args.output / "latents", textures / "Latents")
    originals = sync_pngs(args.input, textures / "Original")
    thumbnails = sync_pngs(args.output / "thumbnails", textures / "Thumbnails")
    print(f"copied: {weights.name}, Latent {latents[0]} 枚, 元画像 {originals[0]} 枚, サムネイル {thumbnails[0]} 枚 "
          f"-> {args.unity}")
    print(f"removed: Latent {latents[1]} 枚, 元画像 {originals[1]} 枚, サムネイル {thumbnails[1]} 枚")


if __name__ == "__main__":
    main()
