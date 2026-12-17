# Neural Texture 2D Furniture Demo 実装仕様書

## 1. プロジェクト概要・目的
ゲーム開発向けLT用の技術検証デモ。
大量の2D家具スプライト（RGBA）に対し、**複数画像でデコーダー（MLP）を共有する Neural Texture** を自前実装し、Unity（URP / Android Vulkan 実機含む）上で動作させる。
従来のテクスチャ圧縮（ASTC 4x4 / 6x6）と「画質」「アセット容量」「FPS（GPU負荷）」を比較できるデモを構築する。

---

## 2. ディレクトリ構成
UnityプロジェクトとPython学習環境を同一リポジトリ内で分離する。

```text
.
├── trainer/                      # Python学習環境 (uv管理)
│   ├── pyproject.toml
│   ├── input_images/             # 学習元の2D家具PNG画像 (RGBA)
│   ├── output/                   # 学習結果の出力先
│   │   ├── latents/              # 各家具の *_hi.png, *_lo.png
│   │   ├── preview/              # Python側での復元確認用PNG
│   │   └── NeuralTextureWeights.hlsl
│   └── train.py                  # 学習・書き出しスクリプト
└── unity_project/                # Unity URP 空プロジェクト
    └── Assets/
        ├── NeuralTexture/
        │   ├── Shaders/
        │   │   ├── NeuralTextureWeights.hlsl  # trainerからコピー
        │   │   └── NeuralSpriteURP.shader
        │   ├── Textures/
        │   │   ├── Original/     # 比較用の元画像 (ASTC設定)
        │   │   └── Latents/      # trainerからコピー (sRGB OFF)
        │   ├── Materials/
        │   ├── Scripts/
        │   │   ├── DemoController.cs          # ASTC/Neural切替・FPS計測
        │   │   └── Editor/
        │   │       └── LatentTexturePostprocessor.cs # インポート設定自動化
        │   └── Scenes/
        │       └── FurnitureDemo.unity

```

---

## 3. Python側（`trainer/`）の仕様

### 3.1 環境構築 (`uv`)

* パッケージ管理には `uv` を使用する。
* 依存パッケージ: `torch`, `pillow`, `numpy`
* 実行コマンド例:
```bash
cd trainer
uv init --no-workspace
uv add torch pillow numpy
uv run python train.py

```



### 3.2 モデル・学習仕様

* **入力**: `input_images/*.png`（RGBA）。学習時に指定解像度（デフォルト `512x512`）へリサイズ。
* **前処理（重要）**: 透過輪郭の滲み（フリンジ）を防ぐため、読み込み時に **Premultiplied Alpha**（`RGB = RGB * Alpha`）へ変換して正解データとする。
* **Latent Texture（各画像ごとに保持）**:
* 高解像度: `128x128` × 4ch (RGBA)
* 低解像度: `64x64` × 4ch (RGBA)
* 8bit PNG保存時の劣化を防ぐため、Forward内で **Straight-Through Estimator (STE)** による8bit疑似量子化（`fake_quantize_8bit`）を適用する。
* サンプリングは Unity と挙動を合わせるため `F.grid_sample(..., mode="bilinear", padding_mode="border", align_corners=False)` を使用する。


* **共有MLP（全画像で1つを共有）**:
* 構造: `Linear(8, HIDDEN_DIM) -> ReLU -> Linear(HIDDEN_DIM, HIDDEN_DIM) -> ReLU -> Linear(HIDDEN_DIM, 4) -> Sigmoid`
* `HIDDEN_DIM` はコマンドライン引数または定数で変更可能にする（デフォルト `16`、検証用に `12`, `24`, `32` へ切り替えられるようにする）。


* **出力**:
1. `output/latents/{name}_hi.png`, `{name}_lo.png`（8bit RGBA PNG）
2. `output/preview/{name}_recon.png`（復元結果プレビュー）
3. `output/NeuralTextureWeights.hlsl`（MLPの重み・バイアスを `static const half` 配列として書き出し）
4. 学習完了時に各画像の PSNR と、元画像 vs Latent+MLP の総データサイズ比較をコンソール出力する。



---

## 4. Unity側（`unity_project/`）の仕様

### 4.1 ターゲット環境

* Unity URP（2D / Universal RP）
* ターゲットGraphics API: Desktop（動作確認用）および **Android Vulkan**（実機負荷計測用）

### 4.2 シェーダー仕様 (`NeuralSpriteURP.shader`)

* URP互換の Unlit シェーダー（SpriteRenderer または Quad/UI Image に適用可能）。
* **ブレンドモード**: Premultiplied Alpha 出力のため `Blend One OneMinusSrcAlpha`、`ZWrite Off`、`Cull Off` を指定。
* **演算精度**: モバイルVulkanでの負荷を抑えるため、MLP推論はすべて **`half`（FP16）** で計算し、ループには `[unroll]` を付与する。
* **重み読み込み**: `#include "NeuralTextureWeights.hlsl"` で定数配列を読み込む。
* **テクスチャプロパティ**:
* `_LatentHi ("Latent Hi (1/4)", 2D) = "gray" {}`
* `_LatentLo ("Latent Lo (1/8)", 2D) = "gray" {}`


* **フラグメントシェーダー処理**:
1. `_LatentHi` と `_LatentLo` を同一UVでサンプリングし、8要素の `half` 配列に格納。
2. Layer 1 (`8 -> HIDDEN_DIM`, ReLU)
3. Layer 2 (`HIDDEN_DIM -> HIDDEN_DIM`, ReLU)
4. Output Layer (`HIDDEN_DIM -> 4`, Sigmoid: `1.0h / (1.0h + exp(-sum))`)
5. 出力 `half4` をそのまま返す。



### 4.3 テクスチャインポート設定（自動化推奨）

`Assets/NeuralTexture/Textures/Latents/` 配下のテクスチャに対し、`AssetPostprocessor`（`LatentTexturePostprocessor.cs`）で以下を自動適用する。

* `sRGBTexture = false`（**必須**: ONだとガンマ補正で復元が破綻する）
* `mipmapEnabled = false`
* `filterMode = FilterMode.Bilinear`
* `wrapMode = TextureWrapMode.Clamp`
* `textureCompression = TextureImporterCompression.Uncompressed`（まずはRGBA32で画質と動作を確認）
* `npotScale = TextureImporterNPOTScale.None`

※比較対象の `Textures/Original/` 側は、通常の `sRGBTexture = true`、Android向けに ASTC 4x4 / 6x6 設定とする。

### 4.4 比較デモシーン (`FurnitureDemo.unity` & `DemoController.cs`)

LTでのデモ・実機計測用に以下の機能を実装する。

* 画面上に複数の家具（例: 10〜50個程度をグリッドまたは部屋風に配置、数も増減できると良い）を並べる。
* **モード切替UI（ボタン）**:
* `Original (ASTC)` と `Neural Texture` をワンタップで一括切り替え。


* **計測HUD（画面隅に常時表示）**:
* 現在のモード名
* 平均FPS / フレームタイム（ms）
* 表示中の家具数



---

## 5. 実装の進め方（推奨ステップ）

Claude Code には以下の順でタスクを依頼する。

1. **Step 1 (Python環境構築 & 学習スクリプト作成)**: `trainer/` に `uv` 環境を作り、`train.py` を実装。ダミー画像または用意した家具PNG数枚で学習を実行し、`preview/` の復元画質と `NeuralTextureWeights.hlsl` の出力を確認する。
2. **Step 2 (Unityシェーダー & インポーター作成)**: `NeuralSpriteURP.shader` と `LatentTexturePostprocessor.cs` を作成。出力されたLatentとHLSLをUnityへコピーし、1枚の家具が正しく復元描画されることを確認する。
3. **Step 3 (比較デモシーン構築)**: `DemoController.cs` とUIを作成し、ASTC版とNeural Texture版を切り替えられるようにする。
4. **Step 4 (実機計測 & パラメータ調整)**: Android（Vulkan）へビルドし、FPSと画質を見ながら `HIDDEN_DIM` や Latent解像度を調整する。