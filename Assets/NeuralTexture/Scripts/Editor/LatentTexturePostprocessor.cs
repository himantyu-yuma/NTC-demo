using UnityEditor;
using UnityEngine;

namespace NeuralTexture.Editor
{
    /// <summary>
    /// Latents フォルダー配下のテクスチャに、Neural Texture のデコードに必要なインポート設定を適用する。
    /// Latent は色ではなく MLP の入力データなので、インポート時に値が変わる設定をすべて無効にする。
    /// </summary>
    public sealed class LatentTexturePostprocessor : AssetPostprocessor
    {
        private const string LatentFolder = "Assets/NeuralTexture/Textures/Latents/";

        private void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(LatentFolder))
            {
                return;
            }

            var importer = (TextureImporter)assetImporter;
            importer.textureType = TextureImporterType.Default;
            importer.textureShape = TextureImporterShape.Texture2D;

            // ON だとガンマ補正がかかり、復元結果が壊れる。
            importer.sRGBTexture = false;
            // アルファもデータの 1 チャンネルとして使う。ON だとアルファ 0 のテクセルの RGB が書き換えられる。
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = false;

            importer.mipmapEnabled = false;
            importer.filterMode = FilterMode.Bilinear;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.textureCompression = TextureImporterCompression.Uncompressed;

            // プラットフォーム別の上書きが残っていると、上の設定より優先されて圧縮される。
            importer.ClearPlatformTextureSettings("Android");
            importer.ClearPlatformTextureSettings("iPhone");
            importer.ClearPlatformTextureSettings("Standalone");
        }
    }
}
