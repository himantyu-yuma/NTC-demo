"""複数画像でデコーダー (MLP) を共有する Neural Texture の学習・書き出しスクリプト。

使い方:
    uv run python train.py
    uv run python train.py --hidden-dim 24 --steps 6000

出力 (output/):
    latents/{name}_hi.png, {name}_lo.png   画像ごとの Latent (8bit RGBA)
    preview/{name}_recon.png               書き出したファイルから復元した画像
    NeuralTextureWeights.hlsl              共有 MLP の重み (static const half 配列)

Unity 側のシェーダーと一致させるための前提:
    - 正解データは Linear 色空間の Premultiplied Alpha。sRGB の PNG を Linear へ変換してから
      アルファを乗算する。MLP の出力も Linear の Premultiplied で、シェーダーはそのまま返す
      (Unity プロジェクトの色空間が Linear のため)。
    - Loss は RGB を sRGB エンコードした値で計算する。Linear のまま MSE を取ると、暗い色の誤差が
      小さく評価されて暗部の精度が落ちるため。アルファは変換しない。
    - 出力層の値はシェーダーで [-10, 10] に clamp する (half の exp が inf になるのを防ぐ)。
      書き出したファイルの検証でも同じ clamp を適用する。
    - Latent は 8bit に量子化したテクセルをバイリニア補間する (量子化 -> 補間の順)。
    - MLP の入力は [hi.rgba, lo.rgba] の 8 要素。値は [0,1] のまま加工しない。
    - 重み配列は行優先で、W[out * IN + in] の並び。
"""

from __future__ import annotations

import argparse
import math
import re
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from PIL import Image

ROOT = Path(__file__).parent
INPUT_DIM = 8
OUTPUT_DIM = 4


SIGMOID_INPUT_CLAMP = 10.0  # シェーダーが出力層の値を [-10, 10] に clamp する


# ---------------------------------------------------------------------------
# 色空間
# ---------------------------------------------------------------------------
def srgb_to_linear(x: torch.Tensor) -> torch.Tensor:
    """sRGB エンコード値 [0,1] を Linear へ変換する (IEC 61966-2-1)。"""
    return torch.where(x <= 0.04045, x / 12.92, ((x.clamp(min=0.04045) + 0.055) / 1.055) ** 2.4)


def linear_to_srgb(x: torch.Tensor) -> torch.Tensor:
    """Linear [0,1] を sRGB エンコード値へ変換する。0 付近は傾き 12.92 の直線なので勾配が発散しない。"""
    return torch.where(x <= 0.0031308, x * 12.92, 1.055 * x.clamp(min=0.0031308) ** (1.0 / 2.4) - 0.055)


def to_perceptual(x: torch.Tensor, channel_dim: int) -> torch.Tensor:
    """Loss と PSNR 用に、RGB だけ sRGB エンコードする。アルファはそのまま。"""
    rgb, alpha = torch.split(x, [3, 1], dim=channel_dim)
    return torch.cat([linear_to_srgb(rgb), alpha], dim=channel_dim)


# ---------------------------------------------------------------------------
# データ読み込み
# ---------------------------------------------------------------------------
def load_premultiplied(path: Path, size: int) -> torch.Tensor:
    """PNG を読み、Linear の Premultiplied Alpha にしてから size x size へ縮小する。戻り値は [4,H,W]。"""
    rgba = torch.from_numpy(np.asarray(Image.open(path).convert("RGBA"), dtype=np.float32) / 255.0)
    rgb = srgb_to_linear(rgba[..., :3])
    # 縮小の前に Linear で乗算し、透明部分の色が輪郭へ混ざらないようにする
    rgba = torch.cat([rgb * rgba[..., 3:4], rgba[..., 3:4]], dim=-1).numpy()
    tensor = torch.from_numpy(rgba).permute(2, 0, 1).unsqueeze(0)
    if tensor.shape[-2:] != (size, size):
        tensor = F.interpolate(tensor, size=(size, size), mode="bilinear", antialias=True, align_corners=False)
    return tensor.squeeze(0).clamp(0.0, 1.0)


# ---------------------------------------------------------------------------
# モデル
# ---------------------------------------------------------------------------
def fake_quantize_8bit(x: torch.Tensor) -> torch.Tensor:
    """8bit に丸めた値を forward で使い、backward では勾配をそのまま通す (STE)。"""
    quantized = torch.round(x * 255.0) / 255.0
    return x + (quantized - x).detach()


def sample_latent(latent: torch.Tensor, grid: torch.Tensor) -> torch.Tensor:
    """Unity の Bilinear + Clamp と同じ条件でサンプリングする。"""
    return F.grid_sample(latent, grid, mode="bilinear", padding_mode="border", align_corners=False)


class SharedDecoder(nn.Module):
    """全画像で共有する MLP。"""

    def __init__(self, hidden_dim: int):
        super().__init__()
        self.fc1 = nn.Linear(INPUT_DIM, hidden_dim)
        self.fc2 = nn.Linear(hidden_dim, hidden_dim)
        self.fc3 = nn.Linear(hidden_dim, OUTPUT_DIM)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        x = F.relu(self.fc1(x))
        x = F.relu(self.fc2(x))
        return torch.sigmoid(self.fc3(x))


class NeuralTextureSet(nn.Module):
    """画像ごとの Latent (hi / lo) と共有 MLP。"""

    def __init__(self, num_images: int, hidden_dim: int, hi_res: int, lo_res: int):
        super().__init__()
        self.latent_hi = nn.Parameter(torch.rand(num_images, 4, hi_res, hi_res) * 0.2 + 0.4)
        self.latent_lo = nn.Parameter(torch.rand(num_images, 4, lo_res, lo_res) * 0.2 + 0.4)
        self.decoder = SharedDecoder(hidden_dim)

    def forward(self, grid: torch.Tensor) -> torch.Tensor:
        """grid: [N,1,P,2] ([-1,1] の正規化座標)。戻り値は [N,P,4]。"""
        hi = sample_latent(fake_quantize_8bit(self.latent_hi), grid)  # [N,4,1,P]
        lo = sample_latent(fake_quantize_8bit(self.latent_lo), grid)
        features = torch.cat([hi, lo], dim=1).squeeze(2).permute(0, 2, 1)  # [N,P,8]
        return self.decoder(features)

    @torch.no_grad()
    def clamp_latents(self):
        self.latent_hi.clamp_(0.0, 1.0)
        self.latent_lo.clamp_(0.0, 1.0)


def full_grid(size: int, device: torch.device | str = "cpu") -> torch.Tensor:
    """size x size の全ピクセル中心を指す grid [1,size,size,2] を返す。"""
    coords = (torch.arange(size, device=device, dtype=torch.float32) + 0.5) / size * 2.0 - 1.0
    gy, gx = torch.meshgrid(coords, coords, indexing="ij")
    return torch.stack([gx, gy], dim=-1).unsqueeze(0)


def psnr(a: torch.Tensor, b: torch.Tensor) -> float:
    mse = F.mse_loss(a, b).item()
    return float("inf") if mse == 0 else 10.0 * math.log10(1.0 / mse)


# ---------------------------------------------------------------------------
# 学習
# ---------------------------------------------------------------------------
def train(model: NeuralTextureSet, targets: torch.Tensor, args: argparse.Namespace, device: torch.device):
    """targets: [N,4,S,S] (Linear, Premultiplied)。"""
    num_images, _, size, _ = targets.shape
    # Loss は知覚空間で取るので、正解データは先に変換しておく
    flat_targets = to_perceptual(targets, 1).permute(0, 2, 3, 1).reshape(num_images, size * size, 4)

    optimizer = torch.optim.Adam(
        [
            {"params": [model.latent_hi, model.latent_lo], "lr": args.lr_latent},
            {"params": model.decoder.parameters(), "lr": args.lr_mlp},
        ]
    )
    base_lrs = [group["lr"] for group in optimizer.param_groups]

    start = time.time()
    for step in range(1, args.steps + 1):
        # 画像ごとにランダムなピクセルを選ぶ
        index = torch.randint(0, size * size, (num_images, args.batch_pixels), device=device)
        px = (index % size).float()
        py = (index // size).float()
        grid = torch.stack([(px + 0.5) / size * 2.0 - 1.0, (py + 0.5) / size * 2.0 - 1.0], dim=-1).unsqueeze(1)
        target = torch.gather(flat_targets, 1, index.unsqueeze(-1).expand(-1, -1, 4))

        loss = F.mse_loss(to_perceptual(model(grid), -1), target)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
        model.clamp_latents()

        # コサイン減衰 (最小は初期値の 1%)
        factor = 0.01 + 0.99 * 0.5 * (1.0 + math.cos(math.pi * step / args.steps))
        for group, base in zip(optimizer.param_groups, base_lrs):
            group["lr"] = base * factor

        if step % args.log_every == 0 or step == 1 or step == args.steps:
            batch_psnr = 10.0 * math.log10(1.0 / max(loss.item(), 1e-12))
            print(f"step {step:6d}/{args.steps}  loss {loss.item():.6f}  batch PSNR {batch_psnr:5.2f} dB  "
                  f"({time.time() - start:.0f}s)")


@torch.no_grad()
def reconstruct_in_memory(model: NeuralTextureSet, size: int, device: torch.device) -> torch.Tensor:
    """学習直後のモデルで全ピクセルを復元する。戻り値は [N,4,S,S] (CPU)。"""
    grid = full_grid(size, device)
    outputs = []
    for i in range(model.latent_hi.shape[0]):
        hi = sample_latent(fake_quantize_8bit(model.latent_hi[i : i + 1]), grid)
        lo = sample_latent(fake_quantize_8bit(model.latent_lo[i : i + 1]), grid)
        features = torch.cat([hi, lo], dim=1).permute(0, 2, 3, 1)
        outputs.append(model.decoder(features).permute(0, 3, 1, 2).cpu())
    return torch.cat(outputs, dim=0)


# ---------------------------------------------------------------------------
# 書き出し
# ---------------------------------------------------------------------------
def save_latent_png(latent: torch.Tensor, path: Path):
    """[4,H,W] の Latent を 8bit RGBA PNG として保存する。"""
    array = torch.round(latent.detach().cpu().clamp(0, 1) * 255.0).to(torch.uint8).permute(1, 2, 0).numpy()
    Image.fromarray(array, "RGBA").save(path, optimize=True)


def _format_array(name: str, values: np.ndarray, per_line: int) -> str:
    flat = values.reshape(-1)
    lines = []
    for i in range(0, len(flat), per_line):
        lines.append("    " + ", ".join(f"{v:.6f}" for v in flat[i : i + per_line]))
    body = ",\n".join(lines)
    return f"static const half {name}[{len(flat)}] = {{\n{body}\n}};\n"


def export_hlsl(decoder: SharedDecoder, hidden_dim: int, path: Path):
    """MLP の重みとバイアスを HLSL の定数配列として書き出す。"""
    state = {k: v.detach().cpu().numpy().astype(np.float32) for k, v in decoder.state_dict().items()}
    parts = [
        "// このファイルは trainer/train.py が生成する。手で編集しない。\n",
        "// 共有 MLP: Linear(8, H) -> ReLU -> Linear(H, H) -> ReLU -> Linear(H, 4) -> Sigmoid\n",
        "// 入力の並び: [hi.r, hi.g, hi.b, hi.a, lo.r, lo.g, lo.b, lo.a] (値は [0,1] のまま)\n",
        "// 出力: Linear 色空間の Premultiplied Alpha (RGBA)\n",
        f"// Sigmoid の前に、出力層の値を [-{SIGMOID_INPUT_CLAMP:g}, {SIGMOID_INPUT_CLAMP:g}] に clamp する\n",
        "// 重みの並び: 行優先。W[out * IN + in]\n",
        "#ifndef NEURAL_TEXTURE_WEIGHTS_INCLUDED\n",
        "#define NEURAL_TEXTURE_WEIGHTS_INCLUDED\n\n",
        f"#define NT_INPUT_DIM {INPUT_DIM}\n",
        f"#define NT_HIDDEN_DIM {hidden_dim}\n",
        f"#define NT_OUTPUT_DIM {OUTPUT_DIM}\n\n",
        _format_array("NT_W1", state["fc1.weight"], INPUT_DIM),
        _format_array("NT_B1", state["fc1.bias"], 8),
        _format_array("NT_W2", state["fc2.weight"], hidden_dim),
        _format_array("NT_B2", state["fc2.bias"], 8),
        _format_array("NT_W3", state["fc3.weight"], hidden_dim),
        _format_array("NT_B3", state["fc3.bias"], 8),
        "\n#endif // NEURAL_TEXTURE_WEIGHTS_INCLUDED\n",
    ]
    path.write_text("".join(parts), encoding="utf-8")


# ---------------------------------------------------------------------------
# 書き出したファイルだけを使う検証 (Unity のシェーダーと同じ計算を half 精度で行う)
# ---------------------------------------------------------------------------
def parse_hlsl(path: Path) -> dict[str, np.ndarray | int]:
    text = path.read_text(encoding="utf-8")
    result: dict[str, np.ndarray | int] = {}
    for name, value in re.findall(r"#define (NT_\w+_DIM) (\d+)", text):
        result[name] = int(value)
    for name, body in re.findall(r"static const half (\w+)\[\d+\] = \{(.*?)\};", text, flags=re.S):
        result[name] = np.array([float(v) for v in body.replace("\n", " ").split(",")], dtype=np.float16)
    return result


def reconstruct_from_files(hi_path: Path, lo_path: Path, weights: dict, size: int) -> torch.Tensor:
    """Latent PNG と HLSL の重みから復元する。MLP は float16 で計算する。戻り値は [4,S,S]。"""
    def load(path: Path) -> torch.Tensor:
        array = np.asarray(Image.open(path).convert("RGBA"), dtype=np.float32) / 255.0
        return torch.from_numpy(array).permute(2, 0, 1).unsqueeze(0)

    grid = full_grid(size)
    hi = sample_latent(load(hi_path), grid)
    lo = sample_latent(load(lo_path), grid)
    x = torch.cat([hi, lo], dim=1).permute(0, 2, 3, 1).reshape(-1, INPUT_DIM).numpy().astype(np.float16)

    hidden = int(weights["NT_HIDDEN_DIM"])
    w1 = weights["NT_W1"].reshape(hidden, INPUT_DIM)
    w2 = weights["NT_W2"].reshape(hidden, hidden)
    w3 = weights["NT_W3"].reshape(OUTPUT_DIM, hidden)
    h = np.maximum(x @ w1.T + weights["NT_B1"], np.float16(0))
    h = np.maximum(h @ w2.T + weights["NT_B2"], np.float16(0))
    s = h @ w3.T + weights["NT_B3"]
    # half では exp(-s) が s < -11 付近で inf になるので、シェーダーと同じ範囲に clamp する
    s = np.clip(s, np.float16(-SIGMOID_INPUT_CLAMP), np.float16(SIGMOID_INPUT_CLAMP))
    out = (np.float16(1) / (np.float16(1) + np.exp(-s))).astype(np.float16)
    assert out.dtype == np.float16
    return torch.from_numpy(out.astype(np.float32).reshape(size, size, OUTPUT_DIM)).permute(2, 0, 1)


def save_preview(premultiplied: torch.Tensor, path: Path):
    """Linear, Premultiplied の [4,H,W] を、sRGB の通常の (Straight) アルファへ戻して PNG に保存する。"""
    rgba = premultiplied.clamp(0, 1).permute(1, 2, 0)
    alpha = rgba[..., 3:4]
    rgb = torch.where(alpha > 1e-3, rgba[..., :3] / alpha.clamp(min=1e-3), torch.zeros_like(rgba[..., :3]))
    rgba = torch.cat([linear_to_srgb(rgb.clamp(0, 1)), alpha], dim=-1).numpy()
    Image.fromarray(np.round(rgba * 255.0).astype(np.uint8), "RGBA").save(path)


def astc_bytes(size: int, block: int) -> int:
    """ASTC は 1 ブロック 16 バイト固定。"""
    return math.ceil(size / block) ** 2 * 16


# ---------------------------------------------------------------------------
def pick_device(name: str) -> torch.device:
    if name != "auto":
        return torch.device(name)
    if torch.cuda.is_available():
        return torch.device("cuda")
    return torch.device("cpu")


def main():
    parser = argparse.ArgumentParser(description="Neural Texture (共有 MLP) の学習と書き出し")
    parser.add_argument("--input", type=Path, default=ROOT / "input_images" / "cropped")
    parser.add_argument("--output", type=Path, default=ROOT / "output")
    parser.add_argument("--size", type=int, default=512, help="学習時の画像解像度")
    parser.add_argument("--hidden-dim", type=int, default=16, help="MLP の隠れ層の幅 (検証用: 12, 24, 32)")
    parser.add_argument("--hi-res", type=int, default=128, help="高解像度 Latent の解像度")
    parser.add_argument("--lo-res", type=int, default=64, help="低解像度 Latent の解像度")
    parser.add_argument("--steps", type=int, default=5000)
    parser.add_argument("--batch-pixels", type=int, default=16384, help="1 ステップで画像 1 枚から選ぶピクセル数")
    parser.add_argument("--lr-latent", type=float, default=1e-2)
    parser.add_argument("--lr-mlp", type=float, default=2e-3)
    parser.add_argument("--log-every", type=int, default=500)
    parser.add_argument("--seed", type=int, default=0)
    parser.add_argument("--device", default="auto", help="auto / cpu / cuda / mps")
    args = parser.parse_args()

    torch.manual_seed(args.seed)
    device = pick_device(args.device)

    paths = sorted(args.input.glob("*.png"))
    if not paths:
        raise SystemExit(f"{args.input} に PNG がありません。先に prepare_images.py を実行してください。")
    names = [p.stem for p in paths]
    print(f"device: {device} / images: {len(paths)} / size: {args.size} / hidden_dim: {args.hidden_dim} / "
          f"latent: {args.hi_res}+{args.lo_res}")

    targets_cpu = torch.stack([load_premultiplied(p, args.size) for p in paths])
    model = NeuralTextureSet(len(paths), args.hidden_dim, args.hi_res, args.lo_res).to(device)
    train(model, targets_cpu.to(device), args, device)

    # --- 書き出し ---
    latent_dir = args.output / "latents"
    preview_dir = args.output / "preview"
    latent_dir.mkdir(parents=True, exist_ok=True)
    preview_dir.mkdir(parents=True, exist_ok=True)
    hlsl_path = args.output / "NeuralTextureWeights.hlsl"

    for i, name in enumerate(names):
        save_latent_png(model.latent_hi[i], latent_dir / f"{name}_hi.png")
        save_latent_png(model.latent_lo[i], latent_dir / f"{name}_lo.png")
    export_hlsl(model.decoder, args.hidden_dim, hlsl_path)

    # --- 検証: 書き出したファイルを読み直して復元する ---
    in_memory = reconstruct_in_memory(model, args.size, device)
    weights = parse_hlsl(hlsl_path)
    print("\n=== PSNR (Premultiplied RGBA。sRGB は RGB を sRGB エンコードして比べた値) ===")
    print(f"{'name':<20}{'モデル sRGB':>14}{'ファイル(half) sRGB':>22}{'ファイル(half) Linear':>22}")
    file_psnrs = []
    for i, name in enumerate(names):
        recon = reconstruct_from_files(latent_dir / f"{name}_hi.png", latent_dir / f"{name}_lo.png", weights, args.size)
        save_preview(recon, preview_dir / f"{name}_recon.png")
        target_srgb = to_perceptual(targets_cpu[i], 0)
        memory_psnr = psnr(to_perceptual(in_memory[i], 0), target_srgb)
        file_psnr = psnr(to_perceptual(recon, 0), target_srgb)
        linear_psnr = psnr(recon, targets_cpu[i])
        file_psnrs.append(file_psnr)
        print(f"{name:<20}{memory_psnr:>13.2f} dB{file_psnr:>21.2f} dB{linear_psnr:>23.2f} dB")
    print(f"{'平均':<20}{'':>16}{sum(file_psnrs) / len(file_psnrs):>21.2f} dB")

    # --- サイズ比較 ---
    n = len(paths)
    original_png = sum(p.stat().st_size for p in paths)
    latent_png = sum(f.stat().st_size for f in latent_dir.glob("*.png") if f.stem.rsplit("_", 1)[0] in names)
    latent_raw = n * (args.hi_res**2 + args.lo_res**2) * 4
    num_params = sum(p.numel() for p in model.decoder.parameters())
    weights_half = num_params * 2
    rgba32 = n * args.size**2 * 4
    astc4 = n * astc_bytes(args.size, 4)
    astc6 = n * astc_bytes(args.size, 6)
    neural_raw = latent_raw + weights_half

    print(f"\n=== データサイズ ({n} 枚, {args.size}x{args.size}) ===")
    rows = [
        ("元画像 PNG ファイル", original_png),
        ("元画像 RGBA32 (非圧縮)", rgba32),
        ("元画像 ASTC 4x4", astc4),
        ("元画像 ASTC 6x6", astc6),
        ("Latent PNG ファイル", latent_png),
        ("Latent RGBA32 (非圧縮)", latent_raw),
        (f"MLP の重み ({num_params} 個, half)", weights_half),
        ("Latent RGBA32 + MLP", neural_raw),
    ]
    for label, size_bytes in rows:
        print(f"{label:<32}{size_bytes:>12,} B  ({size_bytes / 1024:8.1f} KB)")
    print(f"\nLatent RGBA32 + MLP は ASTC 4x4 の {neural_raw / astc4 * 100:.1f}%、"
          f"ASTC 6x6 の {neural_raw / astc6 * 100:.1f}%、RGBA32 の {neural_raw / rgba32 * 100:.1f}%")
    print(f"\n出力先: {args.output}")


if __name__ == "__main__":
    main()
