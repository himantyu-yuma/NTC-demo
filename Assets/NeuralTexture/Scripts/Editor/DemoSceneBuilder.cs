using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace NeuralTexture.Editor
{
    /// <summary>
    /// Textures/Latents と Textures/Original の画像からマテリアルを作り、部屋の比較デモシーンを作り直す。
    /// 家具画像を差し替えて再学習したあとは、trainer の sync_to_unity.py と make_layout.py を実行してから、
    /// メニューの NeuralTexture > Build Demo Scene を実行する。
    /// </summary>
    public static class DemoSceneBuilder
    {
        private const string Root = "Assets/NeuralTexture";
        private const string LatentFolder = Root + "/Textures/Latents";
        private const string OriginalFolder = Root + "/Textures/Original";
        private const string ThumbnailFolder = Root + "/Textures/Thumbnails";
        private const string BackgroundPath = Root + "/Textures/Background/room_background.jpeg";
        private const string LayoutPath = Root + "/Data/furniture_layout.json";
        private const string MaterialFolder = Root + "/Materials";
        private const string ScenePath = Root + "/Scenes/FurnitureDemo.unity";
        private const string NeuralShaderName = "NeuralTexture/NeuralSpriteURP";
        private const string OriginalShaderName = "NeuralTexture/OriginalSpriteURP";

        private static readonly int[] Multipliers = { 1, 10, 20, 40 };

        // 家具リストに並べる種類の順 (リファレンス画像の並びに合わせる)。同じ type の家具を、この順に並べる。
        private static readonly string[] KindOrder = { "sofa", "low_table", "bed", "bookshelf", "rug", "stool" };

        // 家具リストに表示する名前、星の数、価格。星と価格は飾りで、動作には関係しない。
        private static readonly Dictionary<string, (string label, int stars, int price)> Catalog =
            new Dictionary<string, (string, int, int)>
            {
                { "sofa_type_a", ("シンプルソファ", 3, 300) },
                { "sofa_type_b", ("ブルーソファ", 3, 320) },
                { "sofa_type_c", ("レザーソファ", 4, 480) },
                { "sofa_type_d", ("ミントソファ", 3, 320) },
                { "low_table_type_a", ("木製テーブル", 2, 120) },
                { "low_table_type_b", ("ダークテーブル", 3, 160) },
                { "low_table_type_c", ("丸テーブル", 2, 140) },
                { "low_table_type_d", ("白いテーブル", 3, 180) },
                { "bed_type_a", ("シングルベッド", 3, 200) },
                { "bed_type_b", ("水色のベッド", 3, 220) },
                { "bed_type_c", ("チェックベッド", 3, 240) },
                { "bed_type_d", ("いちごベッド", 4, 280) },
                { "bookshelf_type_a", ("本棚", 2, 180) },
                { "bookshelf_type_b", ("アンティーク本棚", 4, 260) },
                { "bookshelf_type_c", ("白いシェルフ", 3, 200) },
                { "bookshelf_type_d", ("ラダーシェルフ", 3, 220) },
                { "rug_type_a", ("丸ラグ", 2, 90) },
                { "rug_type_b", ("パッチワークラグ", 3, 130) },
                { "rug_type_c", ("リーフラグ", 3, 130) },
                { "rug_type_d", ("チェックラグ", 2, 110) },
                { "stool_type_a", ("木製スツール", 1, 60) },
                { "stool_type_b", ("丸スツール", 2, 90) },
                { "stool_type_c", ("木製チェア", 2, 100) },
                { "stool_type_d", ("白いスツール", 2, 90) },
            };

        // 色 (リファレンス画像から拾った値)
        private static readonly Color RoomEdgeColor = new Color32(226, 196, 160, 255);
        private static readonly Color PanelColor = new Color32(252, 246, 232, 255);
        private static readonly Color PanelBorderColor = new Color32(214, 196, 164, 255);
        private static readonly Color TabColor = new Color32(240, 230, 208, 255);
        private static readonly Color TextColor = new Color32(92, 64, 40, 255);
        private static readonly Color CardColor = new Color32(255, 252, 245, 255);
        private static readonly Color ThumbnailBackColor = new Color32(214, 232, 242, 255);
        private static readonly Color PriceBackColor = new Color32(238, 228, 206, 255);
        private static readonly Color StarColor = new Color32(246, 186, 40, 255);
        private static readonly Color LabelColor = new Color32(62, 82, 116, 255);
        private static readonly Color GreenColor = new Color32(96, 190, 96, 255);
        private static readonly Color OrangeColor = new Color32(246, 164, 60, 255);

        [Serializable]
        private sealed class LayoutFile
        {
            public int backgroundWidth;
            public int backgroundHeight;
            public string[] defaultRoom;
            public LayoutItem[] items;
        }

        [Serializable]
        private sealed class LayoutItem
        {
            public string name;
            public string kind;
            public float centerX;
            public float centerY;
            public float size;
            public int order;
        }

        private sealed class Entry
        {
            public LayoutItem layout;
            public Material original;
            public Material neural;
            public Sprite thumbnail;
        }

        private static Sprite roundedSprite;
        private static Sprite knobSprite;

        [MenuItem("NeuralTexture/Build Demo Scene")]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            var layoutAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(LayoutPath);
            if (layoutAsset == null)
            {
                Debug.LogError($"DemoSceneBuilder: {LayoutPath} がありません。trainer/make_layout.py を実行してください。");
                return;
            }

            var layout = JsonUtility.FromJson<LayoutFile>(layoutAsset.text);
            var entries = BuildEntries(layout);
            if (entries.Count == 0)
            {
                Debug.LogError($"DemoSceneBuilder: 表示できる家具がありません。{LatentFolder} と {LayoutPath} を確認してください。");
                return;
            }

            var backgroundMaterial = BuildBackgroundMaterial();
            roundedSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            knobSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");

            // レイアウトが縦向き専用なので、実機でも縦向きに固定する。
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camera = CreateCamera();
            var safeArea = CreateCanvas();
            CreateEventSystem();

            // 画面上部: デモ用の HUD と切替ボタン (リファレンスにはない要素)
            var hudText = CreateHud(safeArea);
            var originalButton = CreateDemoButton(safeArea, "Original Button", "Original (ASTC 4x4)",
                new Vector2(650f, -20f), new Vector2(410f, 76f), 28);
            var neuralButton = CreateDemoButton(safeArea, "Neural Button", "Neural Texture",
                new Vector2(650f, -106f), new Vector2(410f, 76f), 28);
            var multiplierButtons = new Button[Multipliers.Length];
            for (var i = 0; i < Multipliers.Length; i++)
            {
                multiplierButtons[i] = CreateDemoButton(safeArea, $"Multiplier Button {Multipliers[i]}",
                    $"x{Multipliers[i]}", new Vector2(20f + i * 130f, -192f), new Vector2(120f, 70f), 28);
            }

            // 画面下部: もようがえパネル
            var itemButtons = CreateRoomPanel(safeArea, entries, out var resetButton, out var randomButton);

            var controller = new GameObject("DemoController").AddComponent<DemoController>();
            var serialized = new SerializedObject(controller);
            serialized.FindProperty("targetCamera").objectReferenceValue = camera;
            serialized.FindProperty("backgroundMaterial").objectReferenceValue = backgroundMaterial;
            serialized.FindProperty("backgroundAspect").floatValue =
                layout.backgroundWidth / (float)layout.backgroundHeight;
            var furniture = serialized.FindProperty("furniture");
            furniture.arraySize = entries.Count;
            for (var i = 0; i < entries.Count; i++)
            {
                var element = furniture.GetArrayElementAtIndex(i);
                var item = entries[i].layout;
                element.FindPropertyRelative("name").stringValue = item.name;
                element.FindPropertyRelative("kind").stringValue = item.kind;
                element.FindPropertyRelative("original").objectReferenceValue = entries[i].original;
                element.FindPropertyRelative("neural").objectReferenceValue = entries[i].neural;
                element.FindPropertyRelative("center").vector2Value = new Vector2(item.centerX, item.centerY);
                element.FindPropertyRelative("size").floatValue = item.size;
                element.FindPropertyRelative("order").intValue = item.order;
            }

            var defaultRoom = serialized.FindProperty("defaultRoom");
            defaultRoom.arraySize = layout.defaultRoom.Length;
            for (var i = 0; i < layout.defaultRoom.Length; i++)
            {
                defaultRoom.GetArrayElementAtIndex(i).stringValue = layout.defaultRoom[i];
            }

            var multipliers = serialized.FindProperty("multipliers");
            multipliers.arraySize = Multipliers.Length;
            for (var i = 0; i < Multipliers.Length; i++)
            {
                multipliers.GetArrayElementAtIndex(i).intValue = Multipliers[i];
            }

            serialized.FindProperty("originalButton").objectReferenceValue = originalButton;
            serialized.FindProperty("neuralButton").objectReferenceValue = neuralButton;
            SetObjectArray(serialized.FindProperty("multiplierButtons"), multiplierButtons);
            SetObjectArray(serialized.FindProperty("itemButtons"), itemButtons);
            serialized.FindProperty("resetButton").objectReferenceValue = resetButton;
            serialized.FindProperty("randomButton").objectReferenceValue = randomButton;
            serialized.FindProperty("hudText").objectReferenceValue = hudText;
            serialized.FindProperty("normalItemColor").colorValue = CardColor;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"DemoSceneBuilder: 家具 {entries.Count} 種類で {ScenePath} を作りました。");
        }

        /// <summary>配置の JSON にある家具ごとに、Neural と Original のマテリアルを作る (あれば更新する)。</summary>
        private static List<Entry> BuildEntries(LayoutFile layout)
        {
            var result = new List<Entry>();
            var neuralShader = Shader.Find(NeuralShaderName);
            var originalShader = Shader.Find(OriginalShaderName);
            if (neuralShader == null || originalShader == null)
            {
                Debug.LogError("DemoSceneBuilder: シェーダーが見つかりません。");
                return result;
            }

            Directory.CreateDirectory(MaterialFolder);
            foreach (var item in layout.items)
            {
                var name = item.name;
                var hi = AssetDatabase.LoadAssetAtPath<Texture2D>($"{LatentFolder}/{name}_hi.png");
                var lo = AssetDatabase.LoadAssetAtPath<Texture2D>($"{LatentFolder}/{name}_lo.png");
                var original = AssetDatabase.LoadAssetAtPath<Texture2D>($"{OriginalFolder}/{name}.png");
                if (hi == null || lo == null || original == null)
                {
                    Debug.LogWarning($"DemoSceneBuilder: {name} は Latent か元画像がないので除外しました。");
                    continue;
                }

                var neuralMaterial = GetOrCreateMaterial($"{MaterialFolder}/{name}_Neural.mat", neuralShader);
                neuralMaterial.SetTexture("_LatentHi", hi);
                neuralMaterial.SetTexture("_LatentLo", lo);
                EditorUtility.SetDirty(neuralMaterial);

                var originalMaterial = GetOrCreateMaterial($"{MaterialFolder}/{name}_Original.mat", originalShader);
                originalMaterial.SetTexture("_MainTex", original);
                EditorUtility.SetDirty(originalMaterial);

                result.Add(new Entry
                {
                    layout = item,
                    original = originalMaterial,
                    neural = neuralMaterial,
                    thumbnail = AssetDatabase.LoadAssetAtPath<Sprite>($"{ThumbnailFolder}/{name}.png"),
                });
            }

            // 家具リストの並び: type (a, b, ...) ごとに、KindOrder の順。
            result.Sort((a, b) =>
            {
                var type = string.CompareOrdinal(TypeOf(a.layout), TypeOf(b.layout));
                return type != 0 ? type : KindIndex(a.layout.kind).CompareTo(KindIndex(b.layout.kind));
            });

            AssetDatabase.SaveAssets();
            return result;
        }

        private static string TypeOf(LayoutItem item)
        {
            return item.name.Substring(item.kind.Length);
        }

        private static int KindIndex(string kind)
        {
            var index = Array.IndexOf(KindOrder, kind);
            return index >= 0 ? index : KindOrder.Length;
        }

        private static Material BuildBackgroundMaterial()
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(BackgroundPath);
            if (texture == null)
            {
                Debug.LogWarning($"DemoSceneBuilder: {BackgroundPath} がないので、背景なしで作ります。");
                return null;
            }

            // 背景は通常の ASTC テクスチャとして、Original と同じシェーダーで描く。
            var material = GetOrCreateMaterial($"{MaterialFolder}/Background.mat", Shader.Find(OriginalShaderName));
            material.SetTexture("_MainTex", texture);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            return material;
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
            // 画面が背景より縦長のときに上下へ出る余白を、背景画像の端と同じ色にする。
            camera.backgroundColor = RoomEdgeColor;
            camera.allowHDR = false;
            return camera;
        }

        /// <summary>Canvas を作り、UI を入れる Safe Area の RectTransform を返す。</summary>
        private static RectTransform CreateCanvas()
        {
            var go = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            // 縦向き専用。画面の幅が 1080 になるように拡大し、UI の座標は幅 1080 を前提に決める。
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0f;

            // ステータスバーやパンチホールを避けるため、UI はすべて Safe Area の中に置く。
            var safeArea = new GameObject("Safe Area", typeof(RectTransform), typeof(SafeAreaFitter));
            safeArea.transform.SetParent(go.transform, false);
            var rect = (RectTransform)safeArea.transform;
            Stretch(rect);
            return rect;
        }

        private static void CreateEventSystem()
        {
            // プロジェクトの入力は Input System だけなので、StandaloneInputModule ではボタンが反応しない。
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        }

        // ------------------------------------------------------------------
        // 画面上部 (デモ用)
        // ------------------------------------------------------------------
        private static Text CreateHud(Transform parent)
        {
            var panel = CreateImage(parent, "HUD", new Color(0f, 0f, 0f, 0.6f), true);
            PlaceTopLeft(panel.rectTransform, new Vector2(20f, -20f), new Vector2(620f, 162f));

            var text = CreateText(panel.transform, "HUD Text", string.Empty, 25, Color.white, TextAnchor.UpperLeft);
            text.rectTransform.offsetMin = new Vector2(16f, 8f);
            text.rectTransform.offsetMax = new Vector2(-16f, -8f);
            return text;
        }

        private static Button CreateDemoButton(Transform parent, string name, string label, Vector2 position,
            Vector2 size, int fontSize)
        {
            var button = CreateButton(parent, name, label, Color.white, new Color(0.1f, 0.1f, 0.1f, 1f), fontSize);
            PlaceTopLeft((RectTransform)button.transform, position, size);
            return button;
        }

        // ------------------------------------------------------------------
        // 画面下部 (もようがえパネル)
        // ------------------------------------------------------------------
        private static Button[] CreateRoomPanel(Transform parent, List<Entry> entries, out Button resetButton,
            out Button randomButton)
        {
            const float panelHeight = 262f;
            const float tabHeight = 62f;
            const float listWidth = 836f;

            var root = new GameObject("Room Panel", typeof(RectTransform));
            root.transform.SetParent(parent, false);
            var rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = new Vector2(1f, 0f);
            rootRect.pivot = new Vector2(0.5f, 0f);
            rootRect.anchoredPosition = Vector2.zero;
            rootRect.sizeDelta = new Vector2(0f, panelHeight + tabHeight + 80f);

            // 「もようがえ」ラベル。左端の角丸を画面の外に出して、左から伸びた帯に見せる。
            var label = CreateImage(root.transform, "Mode Label", LabelColor, true);
            PlaceBottomLeft(label.rectTransform, new Vector2(-24f, panelHeight + tabHeight + 22f), new Vector2(290f, 58f));
            var labelText = CreateText(label.transform, "Label", "もようがえ", 32, Color.white, TextAnchor.MiddleCenter);
            labelText.fontStyle = FontStyle.Bold;
            labelText.rectTransform.offsetMin = new Vector2(24f, 0f);

            // タブ (見た目だけ)
            var tabs = new[] { "すべて", "家具", "壁・床", "装飾", "その他" };
            for (var i = 0; i < tabs.Length; i++)
            {
                var selected = i == 0;
                var tab = CreateImage(root.transform, $"Tab {tabs[i]}", selected ? PanelColor : TabColor, true);
                // 下端をパネルに重ねて、下側の角丸を隠す。
                PlaceBottomLeft(tab.rectTransform, new Vector2(34f + i * 163f, panelHeight - 10f),
                    new Vector2(155f, selected ? tabHeight + 14f : tabHeight + 6f));
                var tabText = CreateText(tab.transform, "Label", tabs[i], 27, TextColor, TextAnchor.MiddleCenter);
                tabText.fontStyle = FontStyle.Bold;
                tabText.rectTransform.offsetMin = new Vector2(0f, 10f);
            }

            // 「決定」(見た目だけ)
            var decide = CreateButton(root.transform, "Decide Button", "決定", GreenColor, Color.white, 32);
            PlaceBottomRight((RectTransform)decide.transform, new Vector2(-20f, panelHeight + 2f), new Vector2(190f, 70f));

            // パネル本体。下端はジェスチャーバーの領域まで伸ばす。
            var panel = CreateImage(root.transform, "Panel", PanelColor, true);
            panel.raycastTarget = true; // パネルの上のタップが部屋に抜けないようにする
            panel.rectTransform.anchorMin = Vector2.zero;
            panel.rectTransform.anchorMax = new Vector2(1f, 0f);
            panel.rectTransform.pivot = new Vector2(0.5f, 0f);
            panel.rectTransform.anchoredPosition = new Vector2(0f, -300f);
            panel.rectTransform.sizeDelta = new Vector2(40f, panelHeight + 300f);
            AddOutline(panel.gameObject, PanelBorderColor);

            // 家具リスト (横スクロール)
            var scroll = new GameObject("Furniture List", typeof(RectTransform), typeof(ScrollRect));
            scroll.transform.SetParent(root.transform, false);
            PlaceBottomLeft((RectTransform)scroll.transform, new Vector2(20f, 12f), new Vector2(listWidth, panelHeight - 24f));
            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            viewport.transform.SetParent(scroll.transform, false);
            Stretch((RectTransform)viewport.transform);
            // 透明な Image を置いて、カードの隙間でもドラッグを受け取れるようにする。
            viewport.GetComponent<Image>().color = Color.clear;
            var content = new GameObject("Content", typeof(RectTransform), typeof(HorizontalLayoutGroup),
                typeof(ContentSizeFitter));
            content.transform.SetParent(viewport.transform, false);
            var contentRect = (RectTransform)content.transform;
            contentRect.anchorMin = new Vector2(0f, 0f);
            contentRect.anchorMax = new Vector2(0f, 1f);
            contentRect.pivot = new Vector2(0f, 0.5f);
            contentRect.offsetMin = contentRect.offsetMax = Vector2.zero;
            var group = content.GetComponent<HorizontalLayoutGroup>();
            group.spacing = 10f;
            group.padding = new RectOffset(4, 4, 0, 0);
            group.childControlWidth = false;
            group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = true;
            content.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scrollRect = scroll.GetComponent<ScrollRect>();
            scrollRect.viewport = (RectTransform)viewport.transform;
            scrollRect.content = contentRect;
            scrollRect.horizontal = true;
            scrollRect.vertical = false;
            scrollRect.movementType = ScrollRect.MovementType.Elastic;

            var itemButtons = new Button[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                itemButtons[i] = CreateItemCard(content.transform, entries[i]);
            }

            // 右側のボタン
            resetButton = CreateButton(root.transform, "Reset Button", "リセット", OrangeColor, Color.white, 28);
            PlaceBottomRight((RectTransform)resetButton.transform, new Vector2(-20f, 178f), new Vector2(190f, 68f));
            var shop = CreateButton(root.transform, "Shop Button", "家具ショップ", CardColor, TextColor, 26);
            PlaceBottomRight((RectTransform)shop.transform, new Vector2(-20f, 98f), new Vector2(190f, 68f));
            AddOutline(shop.gameObject, PanelBorderColor);
            randomButton = CreateButton(root.transform, "Random Button", "おまかせ配置", CardColor, TextColor, 26);
            PlaceBottomRight((RectTransform)randomButton.transform, new Vector2(-20f, 18f), new Vector2(190f, 68f));
            AddOutline(randomButton.gameObject, PanelBorderColor);

            return itemButtons;
        }

        private static Button CreateItemCard(Transform parent, Entry entry)
        {
            var name = entry.layout.name;
            var info = Catalog.TryGetValue(name, out var found) ? found : (name, 1, 100);

            var card = new GameObject($"Item {name}", typeof(Image), typeof(Button), typeof(LayoutElement));
            card.transform.SetParent(parent, false);
            card.GetComponent<LayoutElement>().preferredWidth = 158f;
            ((RectTransform)card.transform).sizeDelta = new Vector2(158f, 0f);
            var image = card.GetComponent<Image>();
            image.sprite = roundedSprite;
            image.type = Image.Type.Sliced;
            image.color = CardColor;
            AddOutline(card, PanelBorderColor);
            var button = card.GetComponent<Button>();
            button.targetGraphic = image;
            SetPressedColorOnly(button);

            // サムネイル
            var back = CreateImage(card.transform, "Thumbnail Back", ThumbnailBackColor, true);
            PlaceTop(back.rectTransform, -8f, new Vector2(142f, 118f));
            var thumbnail = CreateImage(back.transform, "Thumbnail", Color.white, false);
            thumbnail.sprite = entry.thumbnail;
            thumbnail.preserveAspect = true;
            Stretch(thumbnail.rectTransform);
            thumbnail.rectTransform.offsetMin = new Vector2(8f, 0f);
            thumbnail.rectTransform.offsetMax = new Vector2(-8f, 0f);

            // 星
            var stars = CreateText(card.transform, "Stars", new string('★', info.Item2), 22, StarColor,
                TextAnchor.MiddleCenter);
            PlaceTop(stars.rectTransform, -116f, new Vector2(150f, 26f));

            // 名前
            var label = CreateText(card.transform, "Name", info.Item1, 20, TextColor, TextAnchor.MiddleCenter);
            label.fontStyle = FontStyle.Bold;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = 20;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            PlaceTop(label.rectTransform, -144f, new Vector2(150f, 30f));

            // 価格
            var price = CreateImage(card.transform, "Price", PriceBackColor, true);
            PlaceTop(price.rectTransform, -180f, new Vector2(130f, 34f));
            var coin = CreateImage(price.transform, "Coin", StarColor, false);
            coin.sprite = knobSprite;
            coin.rectTransform.anchorMin = coin.rectTransform.anchorMax = new Vector2(0f, 0.5f);
            coin.rectTransform.pivot = new Vector2(0f, 0.5f);
            coin.rectTransform.anchoredPosition = new Vector2(16f, 0f);
            coin.rectTransform.sizeDelta = new Vector2(24f, 24f);
            var priceText = CreateText(price.transform, "Label", info.Item3.ToString(), 24, TextColor,
                TextAnchor.MiddleCenter);
            priceText.fontStyle = FontStyle.Bold;
            priceText.rectTransform.offsetMin = new Vector2(30f, 0f);
            return button;
        }

        // ------------------------------------------------------------------
        // UI の部品
        // ------------------------------------------------------------------
        private static Image CreateImage(Transform parent, string name, Color color, bool rounded)
        {
            var go = new GameObject(name, typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            if (rounded)
            {
                image.sprite = roundedSprite;
                image.type = Image.Type.Sliced;
            }

            return image;
        }

        private static Button CreateButton(Transform parent, string name, string label, Color color, Color textColor,
            int fontSize)
        {
            var go = new GameObject(name, typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.sprite = roundedSprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            var button = go.GetComponent<Button>();
            button.targetGraphic = image;
            SetPressedColorOnly(button);
            var text = CreateText(go.transform, "Label", label, fontSize, textColor, TextAnchor.MiddleCenter);
            text.fontStyle = FontStyle.Bold;
            return button;
        }

        /// <summary>選択中の色は targetGraphic の色で示すので、押したときの色変化だけ残す。</summary>
        private static void SetPressedColorOnly(Button button)
        {
            var colors = button.colors;
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
            button.colors = colors;
        }

        private static void AddOutline(GameObject go, Color color)
        {
            var outline = go.AddComponent<Outline>();
            outline.effectColor = color;
            outline.effectDistance = new Vector2(2f, -2f);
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
            Stretch(text.rectTransform);
            return text;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static void PlaceTopLeft(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void PlaceBottomLeft(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void PlaceBottomRight(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        /// <summary>親の上端の中央を基準に置く。y は上端からの距離 (負の値)。</summary>
        private static void PlaceTop(RectTransform rect, float y, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, y);
            rect.sizeDelta = size;
        }

        private static void SetObjectArray(SerializedProperty property, UnityEngine.Object[] values)
        {
            property.arraySize = values.Length;
            for (var i = 0; i < values.Length; i++)
            {
                property.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
            }
        }
    }
}
