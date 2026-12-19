using UnityEditor;
using UnityEngine;

namespace NeuralTexture.Editor
{
    /// <summary>
    /// Background フォルダー配下の背景画像に、通常の ASTC 圧縮 (Android) のインポート設定を適用する。
    /// Thumbnails フォルダー配下の家具リスト用の画像は、UI で使えるように Sprite としてインポートする。
    /// </summary>
    public sealed class BackgroundTexturePostprocessor : AssetPostprocessor
    {
        private const string BackgroundFolder = "Assets/NeuralTexture/Textures/Background/";
        private const string ThumbnailFolder = "Assets/NeuralTexture/Textures/Thumbnails/";

        private void OnPreprocessTexture()
        {
            var importer = (TextureImporter)assetImporter;
            if (assetPath.StartsWith(BackgroundFolder))
            {
                importer.textureType = TextureImporterType.Default;
                importer.textureShape = TextureImporterShape.Texture2D;
                importer.sRGBTexture = true;
                importer.mipmapEnabled = false;
                importer.filterMode = FilterMode.Bilinear;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.npotScale = TextureImporterNPOTScale.None;
                // 背景は 1530x2720。既定の 2048 だと縮小されるので、上限を上げる。
                importer.maxTextureSize = 4096;

                var android = importer.GetPlatformTextureSettings("Android");
                android.overridden = true;
                android.format = TextureImporterFormat.ASTC_4x4;
                android.maxTextureSize = 4096;
                importer.SetPlatformTextureSettings(android);
            }
            else if (assetPath.StartsWith(ThumbnailFolder))
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.sRGBTexture = true;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = false;
                importer.filterMode = FilterMode.Bilinear;
                importer.wrapMode = TextureWrapMode.Clamp;
            }
        }
    }
}
