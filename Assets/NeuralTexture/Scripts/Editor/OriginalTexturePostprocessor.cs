using UnityEditor;
using UnityEngine;

namespace NeuralTexture.Editor
{
    /// <summary>
    /// Original フォルダー配下の比較用テクスチャに、ASTC 4x4 (Android) のインポート設定を適用する。
    /// </summary>
    public sealed class OriginalTexturePostprocessor : AssetPostprocessor
    {
        private const string OriginalFolder = "Assets/NeuralTexture/Textures/Original/";

        private void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(OriginalFolder))
            {
                return;
            }

            var importer = (TextureImporter)assetImporter;
            importer.textureType = TextureImporterType.Default;
            importer.textureShape = TextureImporterShape.Texture2D;

            importer.sRGBTexture = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            // 透明な画素の RGB を周囲の色で埋める。OFF だと、補間で輪郭に透明部分の色 (黒) が混ざる。
            importer.alphaIsTransparency = true;

            // Neural Texture 側と条件をそろえる。
            importer.mipmapEnabled = false;
            importer.filterMode = FilterMode.Bilinear;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.npotScale = TextureImporterNPOTScale.None;

            var android = importer.GetPlatformTextureSettings("Android");
            android.overridden = true;
            android.format = TextureImporterFormat.ASTC_4x4;
            android.maxTextureSize = 2048;
            importer.SetPlatformTextureSettings(android);
        }
    }
}
