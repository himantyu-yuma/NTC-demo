# Neural Texture 2D Furniture Demo

複数の2D家具スプライトでデコーダー（MLP）を共有する Neural Texture を実装し、Unity（URP）上で ASTC 圧縮と画質・容量・FPS を比較するデモです。仕様は [SPEC.md](SPEC.md) を参照してください。

## 構成

- `trainer/`: Python の学習環境（uv で管理）。家具画像から Latent Texture と MLP の重みを作り、Unity にコピーします。
- `Assets/NeuralTexture/`: Unity 側のシェーダー、スクリプト、デモシーン（`Scenes/FurnitureDemo.unity`）。
- Unity のバージョン: 6000.3.28f1

## 注意事項

- `trainer/input_images/` と `Assets/NeuralTexture/Textures/` にある家具画像と背景画像は、このデモのために Google Gemini で生成した画像と、それを加工した画像です。実在の製品やゲームの素材ではありません。
- AI で生成した画像に著作権が生じるかどうかは、国や地域によって判断が分かれています。画像をこのデモ以外で使う場合は、利用する地域の法律と Gemini の利用規約を確認してください。
- このリポジトリは技術検証用のサンプルです。動作や品質は保証しません。
