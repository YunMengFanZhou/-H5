using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 背景全屏铺满（cover 模式，等价于 CSS background-size: cover）
///
/// 原理：
///   背景图要永远铺满整个屏幕、不留黑边、不变形。
///   做法：按图片原始比例等比放大，取"较大的缩放"使其完全覆盖屏幕，
///   多出来的部分自然裁切（居中裁切）。
///   这正是第五人格那张大插画的行为：窗口变宽变高，画面始终铺满、边缘被裁。
///
/// 用法：
///   挂在背景 Image / RawImage 所在的 RectTransform 上。
///   该 RectTransform 通常作为 Canvas 的直接子物体，放在所有 UI 的最底层。
/// </summary>
[RequireComponent(typeof(RectTransform))]
[DisallowMultipleComponent]
[ExecuteAlways]
public class BackgroundCoverFitter : MonoBehaviour
{
    [Tooltip("背景图原始宽高比尺寸。开启下方自动读取后会被贴图尺寸覆盖")]
    public Vector2 sourceSize = new Vector2(1920, 1080);

    [Tooltip("自动从 Image.sprite / RawImage.texture 读取原始尺寸")]
    public bool autoReadFromImage = true;

    private RectTransform _rect;
    private RectTransform _parent;
    private Vector2 _lastParentSize;
    private Vector2 _lastSourceSize;
    private bool _pending = true;

    void OnEnable()
    {
        _rect = GetComponent<RectTransform>();
        _parent = _rect.parent as RectTransform;
        TryReadSource();
        Fit();
    }

    void Update()
    {
        var parent = _rect.parent as RectTransform;
        if (parent != _parent) { _parent = parent; _pending = true; }
        TryReadSource();
        if (_pending || sourceSize != _lastSourceSize ||
            (_parent != null && _parent.rect.size != _lastParentSize))
            Fit();
    }

    void TryReadSource()
    {
        if (!autoReadFromImage) return;

        var img = GetComponent<Image>();
        if (img != null && img.sprite != null)
        {
            sourceSize = img.sprite.rect.size;
            return;
        }

        var raw = GetComponent<RawImage>();
        if (raw != null && raw.texture != null)
            sourceSize = new Vector2(raw.texture.width, raw.texture.height);
    }

    /// <summary>重新计算铺满尺寸</summary>
    public void Fit()
    {
        _pending = true;
        if (_rect == null) _rect = GetComponent<RectTransform>();
        _parent = _rect.parent as RectTransform;
        if (_parent == null) return;
        TryReadSource();
        Vector2 parentSize = _parent.rect.size;
        if (!UIAdaptationMath.IsPositiveSize(parentSize) ||
            !UIAdaptationMath.IsPositiveSize(sourceSize)) return;

        // 用 double 完成中间计算，避免极端比例在 float 除法中溢出。
        double scale = System.Math.Max((double)parentSize.x / sourceSize.x,
                                       (double)parentSize.y / sourceSize.y);
        Vector2 targetSize = new Vector2((float)(sourceSize.x * scale),
                                         (float)(sourceSize.y * scale));
        if (!UIAdaptationMath.IsPositiveSize(targetSize)) return;

        // 居中
        _rect.anchorMin = new Vector2(0.5f, 0.5f);
        _rect.anchorMax = new Vector2(0.5f, 0.5f);
        _rect.pivot     = new Vector2(0.5f, 0.5f);
        _rect.anchoredPosition3D = Vector3.zero;
        _rect.sizeDelta = targetSize;
        _lastParentSize = parentSize;
        _lastSourceSize = sourceSize;
        _pending = false;
    }
}
