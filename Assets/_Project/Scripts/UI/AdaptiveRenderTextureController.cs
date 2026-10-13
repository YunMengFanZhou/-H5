using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>按 UI 显示面积控制双视图的渲染尺寸，保留原纹理的比例、颜色和深度格式。</summary>
[DisallowMultipleComponent]
public sealed class AdaptiveRenderTextureController : MonoBehaviour
{
    [Serializable]
    public class View
    {
        public Camera camera;
        public RawImage image;
        public int maximumWidth = 1280;
        public int minimumWidth = 320;

        [NonSerialized] public RenderTexture runtimeTexture;
        [NonSerialized] public RenderTexture originalCameraTexture;
        [NonSerialized] public Texture originalImageTexture;
        [NonSerialized] public bool originalCameraEnabled;
        [NonSerialized] public bool captured;
    }

    [SerializeField] private List<View> views = new List<View>();
    [SerializeField, Min(0.1f)] private float resizeCheckInterval = 0.5f;
    private readonly Vector3[] corners = new Vector3[4];
    private float nextResizeCheck;

    private void OnEnable() { nextResizeCheck = 0f; }

    private void LateUpdate()
    {
        bool checkSize = Time.unscaledTime >= nextResizeCheck;
        if (checkSize) nextResizeCheck = Time.unscaledTime + resizeCheckInterval;
        foreach (var view in views)
        {
            if (view == null || view.camera == null || view.image == null) continue;
            if (!view.captured)
            {
                view.originalCameraTexture = view.camera.targetTexture;
                view.originalImageTexture = view.image.texture;
                view.originalCameraEnabled = view.camera.enabled;
                view.captured = true;
            }
            bool visible = view.image.isActiveAndEnabled;
            view.camera.enabled = view.originalCameraEnabled && visible;
            if (!visible || (!checkSize && view.runtimeTexture != null)) continue;
            Resize(view);
        }
    }

    private void Resize(View view)
    {
        var source = view.originalCameraTexture;
        if (source == null) return;
        var canvas = view.image.canvas;
        var uiCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        view.image.rectTransform.GetWorldCorners(corners);
        Vector2 first = RectTransformUtility.WorldToScreenPoint(uiCamera, corners[0]);
        Vector2 last = RectTransformUtility.WorldToScreenPoint(uiCamera, corners[2]);
        float ratio = (float)source.width / source.height;
        float needed = Mathf.Max(Mathf.Abs(last.x - first.x), Mathf.Abs(last.y - first.y) * ratio);
        if (needed <= 1f) return;
        int maxWidth = Mathf.Max(64, view.maximumWidth);
        int width = Mathf.Clamp(Mathf.CeilToInt(needed / 32f) * 32,
            Mathf.Clamp(view.minimumWidth, 64, maxWidth), maxWidth);
        int height = Mathf.Max(1, Mathf.RoundToInt(width / ratio));
        if (view.runtimeTexture != null && view.runtimeTexture.width == width && view.runtimeTexture.height == height) return;

        var descriptor = source.descriptor;
        descriptor.width = width;
        descriptor.height = height;
        descriptor.useMipMap = false;
        descriptor.autoGenerateMips = false;
        var replacement = new RenderTexture(descriptor) { name = source.name + " (Adaptive)", hideFlags = HideFlags.DontSave };
        if (!replacement.Create())
        {
            Destroy(replacement);
            return;
        }
        var previous = view.runtimeTexture;
        view.runtimeTexture = replacement;
        view.camera.targetTexture = replacement;
        view.image.texture = replacement;
        if (previous != null) { previous.Release(); Destroy(previous); }
    }

    private void OnDisable()
    {
        foreach (var view in views)
        {
            if (view == null || !view.captured) continue;
            if (view.camera != null)
            {
                if (view.camera.targetTexture == view.runtimeTexture) view.camera.targetTexture = view.originalCameraTexture;
                view.camera.enabled = view.originalCameraEnabled;
            }
            if (view.image != null && view.image.texture == view.runtimeTexture) view.image.texture = view.originalImageTexture;
            if (view.runtimeTexture != null) { view.runtimeTexture.Release(); Destroy(view.runtimeTexture); }
            view.runtimeTexture = null;
            view.captured = false;
        }
    }
}
