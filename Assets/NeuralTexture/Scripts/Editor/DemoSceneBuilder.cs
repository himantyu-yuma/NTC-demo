using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace NeuralTexture.Editor
{
    /// <summary>
    /// Textures/Latents と Textures/Original の画像からマテリアルを作り、比較デモシーンを作り直す。
    /// 家具画像を差し替えて再学習したあとは、メニューの NeuralTexture > Build Demo Scene を実行する。
    /// </summary>
    public static class DemoSceneBuilder
    {
        private const string Root = "Assets/NeuralTexture";
        private const string LatentFolder = Root + "/Textures/Latents";
        private const string OriginalFolder = Root + "/Textures/Original";
        private const string MaterialFolder = Root + "/Materials";
        private const string ScenePath = Root + "/Scenes/FurnitureDemo.unity";
        private const string NeuralShaderName = "NeuralTexture/NeuralSpriteURP";
        private const string OriginalShaderName = "NeuralTexture/OriginalSpriteURP";

        private static readonly int[] Counts = { 5, 25, 100, 200 };

        [MenuItem("NeuralTexture/Build Demo Scene")]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            var entries = BuildMaterials();
            if (entries.Count == 0)
            {
                Debug.LogError($"DemoSceneBuilder: {LatentFolder} に *_hi.png がありません。");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camera = CreateCamera();
            var canvas = CreateCanvas();
            CreateEventSystem();
            var hudText = CreateHud(canvas.transform);
            var originalButton = CreateButton(canvas.transform, "Original Button", "Original (ASTC 4x4)",
                new Vector2(20f, 20f), new Vector2(420f, 120f));
            var neuralButton = CreateButton(canvas.transform, "Neural Button", "Neural Texture",
                new Vector2(460f, 20f), new Vector2(420f, 120f));
            var countButtons = new Button[Counts.Length];
            for (var i = 0; i < Counts.Length; i++)
            {
                countButtons[i] = CreateButton(canvas.transform, $"Count Button {Counts[i]}", Counts[i].ToString(),
                    new Vector2(20f + i * 220f, 160f), new Vector2(200f, 120f));
            }

            var controller = new GameObject("DemoController").AddComponent<DemoController>();
            var serialized = new SerializedObject(controller);
            serialized.FindProperty("targetCamera").objectReferenceValue = camera;
            var furniture = serialized.FindProperty("furniture");
            furniture.arraySize = entries.Count;
            for (var i = 0; i < entries.Count; i++)
            {
                var element = furniture.GetArrayElementAtIndex(i);
                element.FindPropertyRelative("name").stringValue = entries[i].name;
                element.FindPropertyRelative("original").objectReferenceValue = entries[i].original;
                element.FindPropertyRelative("neural").objectReferenceValue = entries[i].neural;
            }

            SetIntArray(serialized.FindProperty("counts"), Counts);
            serialized.FindProperty("originalButton").objectReferenceValue = originalButton;
            serialized.FindProperty("neuralButton").objectReferenceValue = neuralButton;
            var buttons = serialized.FindProperty("countButtons");
            buttons.arraySize = countButtons.Length;
            for (var i = 0; i < countButtons.Length; i++)
            {
                buttons.GetArrayElementAtIndex(i).objectReferenceValue = countButtons[i];
            }

            serialized.FindProperty("hudText").objectReferenceValue = hudText;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"DemoSceneBuilder: 家具 {entries.Count} 種類で {ScenePath} を作りました。");
        }

        /// <summary>Latent の *_hi.png ごとに、Neural と Original のマテリアルを作る (あれば更新する)。</summary>
        private static List<(string name, Material original, Material neural)> BuildMaterials()
        {
            var result = new List<(string, Material, Material)>();
            var neuralShader = Shader.Find(NeuralShaderName);
            var originalShader = Shader.Find(OriginalShaderName);
            if (neuralShader == null || originalShader == null)
            {
                Debug.LogError("DemoSceneBuilder: シェーダーが見つかりません。");
                return result;
            }

            Directory.CreateDirectory(MaterialFolder);
            var paths = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { LatentFolder }))
            {
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            }

            paths.Sort(System.StringComparer.Ordinal);
            foreach (var hiPath in paths)
            {
                var file = Path.GetFileNameWithoutExtension(hiPath);
                if (!file.EndsWith("_hi"))
                {
                    continue;
                }

                var name = file.Substring(0, file.Length - "_hi".Length);
                var hi = AssetDatabase.LoadAssetAtPath<Texture2D>(hiPath);
                var lo = AssetDatabase.LoadAssetAtPath<Texture2D>($"{LatentFolder}/{name}_lo.png");
                var original = AssetDatabase.LoadAssetAtPath<Texture2D>($"{OriginalFolder}/{name}.png");
                if (lo == null || original == null)
                {
                    Debug.LogWarning($"DemoSceneBuilder: {name} は _lo.png か元画像がないので除外しました。");
                    continue;
                }

                var neuralMaterial = GetOrCreateMaterial($"{MaterialFolder}/{name}_Neural.mat", neuralShader);
                neuralMaterial.SetTexture("_LatentHi", hi);
                neuralMaterial.SetTexture("_LatentLo", lo);
                EditorUtility.SetDirty(neuralMaterial);

                var originalMaterial = GetOrCreateMaterial($"{MaterialFolder}/{name}_Original.mat", originalShader);
                originalMaterial.SetTexture("_MainTex", original);
                EditorUtility.SetDirty(originalMaterial);

                result.Add((name, originalMaterial, neuralMaterial));
            }

            AssetDatabase.SaveAssets();
            return result;
        }

        private static Material GetOrCreateMaterial(string path, Shader shader)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            else
            {
                material.shader = shader;
            }

            return material;
        }

        private static Camera CreateCamera()
        {
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            go.transform.position = new Vector3(0f, 0f, -10f);
            var camera = go.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 5f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.85f, 0.82f, 0.76f, 1f);
            camera.allowHDR = false;
            return camera;
        }

        private static Canvas CreateCanvas()
        {
            var go = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            // ボタン 2 行の幅 (880) と余白が、縦向きでも横向きでも画面に収まるようにする。
            // Expand は、画面の短辺が referenceResolution の 1 辺と同じ長さになるように拡大する。
            scaler.referenceResolution = new Vector2(920f, 920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            return canvas;
        }

        private static void CreateEventSystem()
        {
            // プロジェクトの入力は Input System だけなので、StandaloneInputModule ではボタンが反応しない。
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        }

        private static Text CreateHud(Transform parent)
        {
            var panel = new GameObject("HUD", typeof(Image));
            panel.transform.SetParent(parent, false);
            var image = panel.GetComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0.65f);
            image.raycastTarget = false;
            var rect = panel.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(20f, -20f);
            rect.sizeDelta = new Vector2(600f, 200f);

            var text = CreateText(panel.transform, "HUD Text", string.Empty, 36, Color.white, TextAnchor.UpperLeft);
            var textRect = text.rectTransform;
            textRect.offsetMin = new Vector2(20f, 12f);
            textRect.offsetMax = new Vector2(-20f, -12f);
            return text;
        }

        private static Button CreateButton(Transform parent, string name, string label, Vector2 position, Vector2 size)
        {
            var go = new GameObject(name, typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero; // 左下
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            var button = go.GetComponent<Button>();
            button.targetGraphic = go.GetComponent<Image>();
            // 選択中の色は DemoController が targetGraphic の色で示すので、押したときの色変化だけ残す。
            var colors = button.colors;
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(0.7f, 0.7f, 0.7f, 1f);
            button.colors = colors;
            CreateText(go.transform, "Label", label, 36, new Color(0.1f, 0.1f, 0.1f, 1f), TextAnchor.MiddleCenter);
            return button;
        }

        private static Text CreateText(Transform parent, string name, string value, int fontSize, Color color,
            TextAnchor alignment)
        {
            var go = new GameObject(name, typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = value;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = alignment;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            var rect = text.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return text;
        }

        private static void SetIntArray(SerializedProperty property, int[] values)
        {
            property.arraySize = values.Length;
            for (var i = 0; i < values.Length; i++)
            {
                property.GetArrayElementAtIndex(i).intValue = values[i];
            }
        }
    }
}
