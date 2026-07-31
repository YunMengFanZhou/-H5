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

    void OnEnable()
    {
        _rect = GetComponent<RectTransform>();
        _parent = _rect.parent as RectTransform;
        TryReadSource();
        Fit();
    }

    void Update()
    {
        if (_parent == null) _parent = _rect.parent as RectTransform;
        if (_parent != null && _parent.rect.size != _lastParentSize)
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
        if (_parent == null) return;
        _lastParentSize = _parent.rect.size;

        // 居中
        _rect.anchorMin = new Vector2(0.5f, 0.5f);
        _rect.anchorMax = new Vector2(0.5f, 0.5f);
        _rect.pivot     = new Vector2(0.5f, 0.5f);
        _rect.anchoredPosition = Vector2.zero;

        float parentAspect = _lastParentSize.x / _lastParentSize.y;
        float srcAspect    = sourceSize.x / sourceSize.y;

        float w, h;
        if (parentAspect >= srcAspect)
        {
            // 容器更宽 → 以宽为准铺满，高度溢出被裁
            w = _lastParentSize.x;
            h = w / srcAspect;
        }
        else
        {
            // 容器更高 → 以高为准铺满，宽度溢出被裁
            h = _lastParentSize.y;
            w = h * srcAspect;
        }

        _rect.sizeDelta = new Vector2(w, h);
    }
}
