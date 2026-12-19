using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NeuralTexture
{
    /// <summary>
    /// 部屋の背景の上に家具の Quad を置き、Original (ASTC) と Neural Texture の切り替え、
    /// 家具の差し替え、重ね描きの倍率の変更、FPS の表示を行う。
    /// </summary>
    public sealed class DemoController : MonoBehaviour
    {
        public enum Mode
        {
            Original,
            Neural,
        }

        [Serializable]
        public struct FurnitureEntry
        {
            public string name;

            [Tooltip("家具の種類 (bed, sofa など)。部屋には種類ごとに 1 個だけ置く。")]
            public string kind;

            public Material original;
            public Material neural;

            [Tooltip("Quad の中心。背景画像に対する割合で、左上が (0, 0)。")]
            public Vector2 center;

            [Tooltip("Quad の一辺の長さ (背景画像の幅に対する割合)。")]
            public float size;

            [Tooltip("重なり順。大きいほど手前に描く。")]
            public int order;
        }

        [Header("部屋")]
        [SerializeField] private Camera targetCamera;
        [SerializeField] private Material backgroundMaterial;
        [Tooltip("背景画像の幅 / 高さ")]
        [SerializeField] private float backgroundAspect = 9f / 16f;
        [SerializeField] private FurnitureEntry[] furniture = Array.Empty<FurnitureEntry>();
        [Tooltip("最初に部屋に置く家具の名前")]
        [SerializeField] private string[] defaultRoom = Array.Empty<string>();

        [Header("重ね描きの倍率 (負荷テスト用)")]
        [Tooltip("部屋の家具一式を、同じ位置に何回重ねて描くか。見た目は変わらず、描画する画素数だけ増える。")]
        [SerializeField] private int[] multipliers = { 1, 10, 20, 40 };

        [Header("UI")]
        [SerializeField] private Button originalButton;
        [SerializeField] private Button neuralButton;
        [SerializeField] private Button[] multiplierButtons = Array.Empty<Button>();
        [Tooltip("家具リストのボタン。furniture と同じ並び。")]
        [SerializeField] private Button[] itemButtons = Array.Empty<Button>();
        [SerializeField] private Button resetButton;
        [SerializeField] private Button randomButton;
        [SerializeField] private Text hudText;
        [SerializeField] private Color selectedButtonColor = new Color(1f, 0.78f, 0.2f, 1f);
        [SerializeField] private Color normalButtonColor = new Color(1f, 1f, 1f, 0.85f);
        [SerializeField] private Color selectedItemColor = new Color(1f, 0.87f, 0.45f, 1f);
        [SerializeField] private Color normalItemColor = new Color(1f, 0.99f, 0.96f, 1f);

        [Header("計測")]
        [SerializeField] private float hudUpdateInterval = 0.5f;

        // 1 回分の家具一式に割り当てる sortingOrder の幅。家具の order はこれより小さくする。
        private const int OrdersPerLayer = 16;

        private readonly List<string> kinds = new List<string>();
        private readonly Dictionary<string, int> room = new Dictionary<string, int>();
        private readonly List<MeshRenderer> quads = new List<MeshRenderer>();
        private readonly FrameTiming[] frameTimings = new FrameTiming[1];
        private Mesh quadMesh;
        private Transform quadRoot;
        private Transform background;
        private Mode mode = Mode.Original;
        private int multiplier = 1;
        private float laidOutAspect;

        private float elapsed;
        private int frames;
        private double gpuTimeSum;
        private int gpuTimeSamples;
        private int framesToSkip;

        public Mode CurrentMode => mode;
        public int CurrentMultiplier => multiplier;

        /// <summary>実際に表示している家具の Quad の数。</summary>
        public int ActiveQuadCount
        {
            get
            {
                var active = 0;
                foreach (var quad in quads)
                {
                    if (quad.gameObject.activeSelf)
                    {
                        active++;
                    }
                }

                return active;
            }
        }

        /// <summary>部屋に置いている家具の名前 (種類の順)。</summary>
        public string[] CurrentRoom
        {
            get
            {
                var names = new string[kinds.Count];
                for (var i = 0; i < kinds.Count; i++)
                {
                    names[i] = furniture[room[kinds[i]]].name;
                }

                return names;
            }
        }

        private void Awake()
        {
            // Android の既定は 30 FPS 上限なので、画面のリフレッシュレートまで出せるようにする。
            QualitySettings.vSyncCount = 0;
            var refreshRate = (int)Math.Round(Screen.currentResolution.refreshRateRatio.value);
            Application.targetFrameRate = refreshRate > 0 ? refreshRate : 60;

            if (targetCamera == null)
            {
                targetCamera = Camera.main;
            }

            if (furniture.Length == 0)
            {
                Debug.LogError("DemoController: furniture が空です。NeuralTexture > Build Demo Scene を実行してください。", this);
            }

            foreach (var entry in furniture)
            {
                if (!kinds.Contains(entry.kind))
                {
                    kinds.Add(entry.kind);
                }
            }

            quadMesh = CreateQuadMesh();
            quadRoot = new GameObject("Furniture").transform;
            quadRoot.SetParent(transform, false);
            if (backgroundMaterial != null)
            {
                var renderer = CreateQuad("Background", transform);
                renderer.sharedMaterial = backgroundMaterial;
                renderer.sortingOrder = -1000;
                background = renderer.transform;
            }

            if (originalButton != null)
            {
                originalButton.onClick.AddListener(() => SetMode(Mode.Original));
            }

            if (neuralButton != null)
            {
                neuralButton.onClick.AddListener(() => SetMode(Mode.Neural));
            }

            for (var i = 0; i < multiplierButtons.Length && i < multipliers.Length; i++)
            {
                var value = multipliers[i];
                multiplierButtons[i].onClick.AddListener(() => SetMultiplier(value));
            }

            for (var i = 0; i < itemButtons.Length && i < furniture.Length; i++)
            {
                var index = i;
                itemButtons[i].onClick.AddListener(() => SelectFurniture(index));
            }

            if (resetButton != null)
            {
                resetButton.onClick.AddListener(ResetRoom);
            }

            if (randomButton != null)
            {
                randomButton.onClick.AddListener(RandomizeRoom);
            }
        }

        private void Start()
        {
            SetDefaultRoom();
            SetMultiplier(multipliers.Length > 0 ? multipliers[0] : 1);
        }

        private void OnDestroy()
        {
            if (quadMesh != null)
            {
                Destroy(quadMesh);
            }
        }

        private void Update()
        {
            // ウィンドウサイズが変わったら並べ直す。
            if (!Mathf.Approximately(targetCamera.aspect, laidOutAspect))
            {
                Layout();
            }

            UpdateMeasurement();
        }

        public void SetMode(Mode newMode)
        {
            mode = newMode;
            Refresh();
        }

        /// <summary>家具一式を重ねて描く回数を変える。</summary>
        public void SetMultiplier(int newMultiplier)
        {
            multiplier = Mathf.Max(newMultiplier, 1);
            var count = multiplier * kinds.Count;
            while (quads.Count < count)
            {
                quads.Add(CreateQuad($"Quad {quads.Count}", quadRoot));
            }

            for (var i = 0; i < quads.Count; i++)
            {
                quads[i].gameObject.SetActive(i < count);
            }

            Refresh();
        }

        /// <summary>部屋にある同じ種類の家具を、指定した家具に差し替える。</summary>
        public void SelectFurniture(int index)
        {
            if (index < 0 || index >= furniture.Length)
            {
                return;
            }

            room[furniture[index].kind] = index;
            Refresh();
        }

        /// <summary>最初の配置に戻す。</summary>
        public void ResetRoom()
        {
            SetDefaultRoom();
            Refresh();
        }

        /// <summary>種類ごとに、家具をランダムに選び直す (おまかせ配置)。</summary>
        public void RandomizeRoom()
        {
            foreach (var kind in kinds)
            {
                var candidates = new List<int>();
                for (var i = 0; i < furniture.Length; i++)
                {
                    // 今と違う家具から選び、押すたびに必ず見た目が変わるようにする。
                    if (furniture[i].kind == kind && room[kind] != i)
                    {
                        candidates.Add(i);
                    }
                }

                if (candidates.Count > 0)
                {
                    room[kind] = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                }
            }

            Refresh();
        }

        private void SetDefaultRoom()
        {
            // 種類ごとに、リストで最初に出てくる家具を置く。defaultRoom に名前があればそちらを使う。
            for (var i = furniture.Length - 1; i >= 0; i--)
            {
                room[furniture[i].kind] = i;
            }

            for (var i = 0; i < furniture.Length; i++)
            {
                if (Array.IndexOf(defaultRoom, furniture[i].name) >= 0)
                {
                    room[furniture[i].kind] = i;
                }
            }
        }

        private void Refresh()
        {
            ApplyMaterials();
            Layout();
            RefreshButtons();
            ResetMeasurement();
        }

        private void ApplyMaterials()
        {
            var count = Mathf.Min(multiplier * kinds.Count, quads.Count);
            for (var i = 0; i < count; i++)
            {
                var entry = furniture[room[kinds[i % kinds.Count]]];
                // sharedMaterial を使う。material だと Quad ごとにマテリアルが複製される。
                quads[i].sharedMaterial = mode == Mode.Neural ? entry.neural : entry.original;
                // 重ねた回ごとに、家具一式の重なり順を保ったまま手前に描く。
                quads[i].sortingOrder = (i / kinds.Count) * OrdersPerLayer + entry.order;
            }
        }

        /// <summary>
        /// 背景を画面に収まる最大の大きさで中央に置き、その上に家具を置く。
        /// 位置はモードによらず同じなので、2 つのモードで描画する画素数は等しい。
        /// </summary>
        private void Layout()
        {
            laidOutAspect = targetCamera.aspect;
            var viewHeight = targetCamera.orthographicSize * 2f;
            var viewWidth = viewHeight * laidOutAspect;
            // 画面が背景より縦長なら幅に合わせ、横長なら高さに合わせる。余った部分はカメラの背景色になる。
            var width = Mathf.Min(viewWidth, viewHeight * backgroundAspect);
            var height = width / backgroundAspect;

            var cameraTransform = targetCamera.transform;
            var rotation = cameraTransform.rotation;
            var distance = targetCamera.nearClipPlane + 1f;
            var origin = cameraTransform.position + rotation * new Vector3(-width * 0.5f, height * 0.5f, distance);

            if (background != null)
            {
                background.position = cameraTransform.position + rotation * new Vector3(0f, 0f, distance);
                background.rotation = rotation;
                background.localScale = new Vector3(width, height, 1f);
            }

            var count = Mathf.Min(multiplier * kinds.Count, quads.Count);
            for (var i = 0; i < count; i++)
            {
                var entry = furniture[room[kinds[i % kinds.Count]]];
                var quad = quads[i].transform;
                quad.position = origin + rotation * new Vector3(entry.center.x * width, -entry.center.y * height, 0f);
                quad.rotation = rotation;
                var size = entry.size * width;
                quad.localScale = new Vector3(size, size, 1f);
            }
        }

        private void RefreshButtons()
        {
            SetButtonColor(originalButton, mode == Mode.Original ? selectedButtonColor : normalButtonColor);
            SetButtonColor(neuralButton, mode == Mode.Neural ? selectedButtonColor : normalButtonColor);
            for (var i = 0; i < multiplierButtons.Length && i < multipliers.Length; i++)
            {
                SetButtonColor(multiplierButtons[i], multipliers[i] == multiplier ? selectedButtonColor : normalButtonColor);
            }

            for (var i = 0; i < itemButtons.Length && i < furniture.Length; i++)
            {
                var placed = room.TryGetValue(furniture[i].kind, out var index) && index == i;
                SetButtonColor(itemButtons[i], placed ? selectedItemColor : normalItemColor);
            }
        }

        private static void SetButtonColor(Button button, Color color)
        {
            if (button != null && button.targetGraphic != null)
            {
                button.targetGraphic.color = color;
            }
        }

        private MeshRenderer CreateQuad(string quadName, Transform parent)
        {
            var go = new GameObject(quadName);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = quadMesh;
            var quad = go.AddComponent<MeshRenderer>();
            quad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            quad.receiveShadows = false;
            quad.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            quad.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            return quad;
        }

        private void ResetMeasurement()
        {
            elapsed = 0f;
            frames = 0;
            gpuTimeSum = 0d;
            gpuTimeSamples = 0;
            // 切り替え直後は、マテリアルの差し替えや Quad の生成で 1 フレームだけ長くなる。
            // そのフレームを平均に入れないように、直後の 2 フレームは集計しない。
            framesToSkip = 2;
            if (hudText != null)
            {
                hudText.text = BuildHudText(0f, 0f, 0d);
            }
        }

        private void UpdateMeasurement()
        {
            if (framesToSkip > 0)
            {
                framesToSkip--;
                return;
            }

            elapsed += Time.unscaledDeltaTime;
            frames++;

            // GPU 時間は、Player Settings の Frame Timing Stats が有効な場合 (または Development Build) だけ取れる。
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, frameTimings) > 0 && frameTimings[0].gpuFrameTime > 0d)
            {
                gpuTimeSum += frameTimings[0].gpuFrameTime;
                gpuTimeSamples++;
            }

            if (elapsed < hudUpdateInterval)
            {
                return;
            }

            var frameTimeMs = elapsed / frames * 1000f;
            var fps = frames / elapsed;
            var gpuMs = gpuTimeSamples > 0 ? gpuTimeSum / gpuTimeSamples : 0d;
            if (hudText != null)
            {
                hudText.text = BuildHudText(fps, frameTimeMs, gpuMs);
            }

            elapsed = 0f;
            frames = 0;
            gpuTimeSum = 0d;
            gpuTimeSamples = 0;
        }

        private string BuildHudText(float fps, float frameTimeMs, double gpuMs)
        {
            var measured = fps > 0f ? $"{fps:F1} FPS / {frameTimeMs:F2} ms" : "-- FPS / -- ms";
            var gpu = gpuMs > 0d ? $"{gpuMs:F2} ms" : "--";
            // 計測条件を画面で確かめられるように、実際に使われている Graphics API と画面解像度も表示する。
            var environment = $"{SystemInfo.graphicsDeviceType} {Screen.width}x{Screen.height}";
            return $"Mode: {GetModeLabel()}\nAvg: {measured}\nGPU: {gpu}\n" +
                   $"Quads: {kinds.Count} x{multiplier} = {kinds.Count * multiplier}  ({environment})";
        }

        private string GetModeLabel()
        {
            if (mode == Mode.Neural)
            {
                return "Neural Texture";
            }

            // 実際に使われている圧縮形式を表示する (Android では ASTC_4x4、エディターでは別の形式になる)。
            var texture = furniture.Length > 0 && furniture[0].original != null
                ? furniture[0].original.mainTexture as Texture2D
                : null;
            return texture != null ? $"Original ({texture.format})" : "Original";
        }

        private static Mesh CreateQuadMesh()
        {
            var mesh = new Mesh { name = "Furniture Quad" };
            mesh.SetVertices(new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
            });
            mesh.SetUVs(0, new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
            });
            mesh.SetTriangles(new[] { 0, 2, 1, 2, 3, 1 }, 0);
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
