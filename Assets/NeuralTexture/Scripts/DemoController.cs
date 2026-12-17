using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NeuralTexture
{
    /// <summary>
    /// 家具の Quad を並べ、Original (ASTC) と Neural Texture の切り替え、個数の変更、FPS の表示を行う。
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
            public Material original;
            public Material neural;
        }

        [Header("家具")]
        [SerializeField] private Camera targetCamera;
        [SerializeField] private FurnitureEntry[] furniture = Array.Empty<FurnitureEntry>();

        [Header("個数")]
        [SerializeField] private int[] counts = { 5, 25, 100, 200 };
        [SerializeField] private int initialCountIndex;

        [Tooltip("Quad の一辺の長さ (画面の短辺に対する割合)。個数を増やしても大きさは変えないので、" +
                 "個数に比例して描画する画素数が増える。")]
        [SerializeField, Range(0.05f, 1f)] private float quadSizeRatio = 0.3f;

        [Tooltip("下部のボタンが占める高さ (画面の短辺に対する割合)。この範囲には Quad の中心を置かない。")]
        [SerializeField, Range(0f, 0.6f)] private float bottomUiRatio = 0.33f;

        [Header("UI")]
        [SerializeField] private Button originalButton;
        [SerializeField] private Button neuralButton;
        [SerializeField] private Button[] countButtons = Array.Empty<Button>();
        [SerializeField] private Text hudText;
        [SerializeField] private Color selectedButtonColor = new Color(1f, 0.78f, 0.2f, 1f);
        [SerializeField] private Color normalButtonColor = new Color(1f, 1f, 1f, 0.85f);

        [Header("計測")]
        [SerializeField] private float hudUpdateInterval = 0.5f;

        private readonly List<MeshRenderer> quads = new List<MeshRenderer>();
        private readonly FrameTiming[] frameTimings = new FrameTiming[1];
        private Mesh quadMesh;
        private Transform quadRoot;
        private Mode mode = Mode.Original;
        private int count;
        private float laidOutAspect;

        private float elapsed;
        private int frames;
        private double gpuTimeSum;
        private int gpuTimeSamples;
        private int framesToSkip;

        public Mode CurrentMode => mode;
        public int CurrentCount => count;

        /// <summary>実際に表示している Quad の数。</summary>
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

            quadMesh = CreateQuadMesh();
            quadRoot = new GameObject("Furniture").transform;
            quadRoot.SetParent(transform, false);

            if (originalButton != null)
            {
                originalButton.onClick.AddListener(() => SetMode(Mode.Original));
            }

            if (neuralButton != null)
            {
                neuralButton.onClick.AddListener(() => SetMode(Mode.Neural));
            }

            for (var i = 0; i < countButtons.Length && i < counts.Length; i++)
            {
                var value = counts[i];
                countButtons[i].onClick.AddListener(() => SetCount(value));
            }
        }

        private void Start()
        {
            var index = Mathf.Clamp(initialCountIndex, 0, Mathf.Max(counts.Length - 1, 0));
            SetCount(counts.Length > 0 ? counts[index] : 5);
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
            // 画面の向きやウィンドウサイズが変わったら並べ直す。
            if (!Mathf.Approximately(targetCamera.aspect, laidOutAspect))
            {
                Layout();
            }

            UpdateMeasurement();
        }

        public void SetMode(Mode newMode)
        {
            mode = newMode;
            ApplyMaterials();
            RefreshButtons();
            ResetMeasurement();
        }

        public void SetCount(int newCount)
        {
            count = Mathf.Max(newCount, 0);
            if (furniture.Length == 0)
            {
                Debug.LogError("DemoController: furniture が空です。NeuralTexture > Build Demo Scene を実行してください。", this);
                count = 0;
            }

            while (quads.Count < count)
            {
                var go = new GameObject($"Quad {quads.Count}");
                go.transform.SetParent(quadRoot, false);
                go.AddComponent<MeshFilter>().sharedMesh = quadMesh;
                var quad = go.AddComponent<MeshRenderer>();
                quad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                quad.receiveShadows = false;
                quad.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                quad.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                // 重なり順を固定する。番号が大きい Quad を手前に描画する。
                quad.sortingOrder = quads.Count;
                quads.Add(quad);
            }

            for (var i = 0; i < quads.Count; i++)
            {
                quads[i].gameObject.SetActive(i < count);
            }

            ApplyMaterials();
            Layout();
            RefreshButtons();
            ResetMeasurement();
        }

        private void ApplyMaterials()
        {
            if (furniture.Length == 0)
            {
                return;
            }

            for (var i = 0; i < count; i++)
            {
                var entry = furniture[i % furniture.Length];
                // sharedMaterial を使う。material だと Quad ごとにマテリアルが複製される。
                quads[i].sharedMaterial = mode == Mode.Neural ? entry.neural : entry.original;
            }
        }

        /// <summary>
        /// Quad を格子状に並べる。Quad の大きさは個数によらず一定で、個数が多いと重なる。
        /// 位置はモードによらず同じなので、2 つのモードで描画する画素数は等しい。
        /// </summary>
        private void Layout()
        {
            laidOutAspect = targetCamera.aspect;
            if (count == 0)
            {
                return;
            }

            var viewHeight = targetCamera.orthographicSize * 2f;
            var viewWidth = viewHeight * laidOutAspect;
            var shortSide = Mathf.Min(viewWidth, viewHeight);
            var size = shortSide * quadSizeRatio;
            var bottomUi = shortSide * bottomUiRatio;

            var columns = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(count * viewWidth / viewHeight)), 1, count);
            var rows = Mathf.CeilToInt(count / (float)columns);
            var rangeX = Mathf.Max(viewWidth - size, 0f);
            var rangeY = Mathf.Max(viewHeight - bottomUi - size, 0f);
            var center = targetCamera.transform.position;
            var distance = targetCamera.nearClipPlane + 1f;

            // 固定シードで少しずらし、部屋に置いたような見た目にする。
            var random = new System.Random(12345);
            var jitter = size * 0.08f;

            for (var i = 0; i < count; i++)
            {
                var column = i % columns;
                var row = i / columns;
                var u = columns > 1 ? column / (float)(columns - 1) : 0.5f;
                var v = rows > 1 ? row / (float)(rows - 1) : 0.5f;
                var x = (u - 0.5f) * rangeX + ((float)random.NextDouble() - 0.5f) * jitter;
                // 上の行から並べる。下の行ほど番号が大きく、手前に描画される。
                var y = (0.5f - v) * rangeY + bottomUi * 0.5f + ((float)random.NextDouble() - 0.5f) * jitter;

                var quad = quads[i].transform;
                quad.position = center + targetCamera.transform.rotation * new Vector3(x, y, distance);
                quad.rotation = targetCamera.transform.rotation;
                quad.localScale = new Vector3(size, size, 1f);
            }
        }

        private void RefreshButtons()
        {
            SetButtonSelected(originalButton, mode == Mode.Original);
            SetButtonSelected(neuralButton, mode == Mode.Neural);
            for (var i = 0; i < countButtons.Length && i < counts.Length; i++)
            {
                SetButtonSelected(countButtons[i], counts[i] == count);
            }
        }

        private void SetButtonSelected(Button button, bool selected)
        {
            if (button != null && button.targetGraphic != null)
            {
                button.targetGraphic.color = selected ? selectedButtonColor : normalButtonColor;
            }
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
            var gpu = gpuMs > 0d ? $"\nGPU: {gpuMs:F2} ms" : string.Empty;
            return $"Mode: {GetModeLabel()}\nAvg: {measured}{gpu}\nCount: {count}";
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
