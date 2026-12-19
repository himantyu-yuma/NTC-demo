using UnityEngine;

namespace NeuralTexture
{
    /// <summary>
    /// RectTransform を Screen.safeArea に合わせる。ステータスバーやカメラのパンチホールに UI が重ならないようにする。
    /// 親いっぱいに広げた RectTransform (Canvas の直下) に付ける。
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public sealed class SafeAreaFitter : MonoBehaviour
    {
        private Rect appliedSafeArea;
        private Vector2Int appliedScreenSize;

        private void OnEnable()
        {
            Apply();
        }

        private void Update()
        {
            if (Screen.safeArea != appliedSafeArea || Screen.width != appliedScreenSize.x ||
                Screen.height != appliedScreenSize.y)
            {
                Apply();
            }
        }

        private void Apply()
        {
            appliedSafeArea = Screen.safeArea;
            appliedScreenSize = new Vector2Int(Screen.width, Screen.height);
            if (Screen.width <= 0 || Screen.height <= 0)
            {
                return;
            }

            var rect = (RectTransform)transform;
            rect.anchorMin = new Vector2(appliedSafeArea.xMin / Screen.width, appliedSafeArea.yMin / Screen.height);
            rect.anchorMax = new Vector2(appliedSafeArea.xMax / Screen.width, appliedSafeArea.yMax / Screen.height);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
