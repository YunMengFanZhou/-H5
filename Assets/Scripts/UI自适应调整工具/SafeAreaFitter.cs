using UnityEngine;

/// <summary>
/// 安全区域适配（刘海屏 / 挖孔屏 / 底部 Home 条）
///
/// 原理：
///   手机的刘海、挖孔、圆角、底部手势条会遮挡 UI。
///   Unity 提供 Screen.safeArea 给出"绝对不会被遮挡"的矩形区域。
///   本脚本把挂载的 RectTransform 收缩到 safeArea 内。
///
/// 用法：
///   做一个全屏空物体 "SafeArea"，挂上本脚本，
///   把所有【功能性 UI / 按钮 / HUD】放进它里面。
///   ⚠ 背景图不要放进来——背景要铺满整屏，刘海下面也要有画面，不能留黑边。
/// </summary>
[RequireComponent(typeof(RectTransform))]
[DisallowMultipleComponent]
[ExecuteAlways]
public class SafeAreaFitter : MonoBehaviour
{
    [Tooltip("是否避让左右边（横屏刘海/挖孔建议开；纯竖屏可关）")]
    public bool applyLeftRight = true;

    [Tooltip("是否避让上下边（竖屏顶部刘海/底部 Home 条建议开）")]
    public bool applyTopBottom = true;

    private RectTransform _rect;
    private Rect _lastSafe;
    private Vector2Int _lastScreen;
    private bool _pending = true;

    void OnEnable()
    {
        _rect = GetComponent<RectTransform>();
        Refresh();
    }

    void Update()
    {
        if (_pending || Screen.safeArea != _lastSafe ||
            Screen.width != _lastScreen.x ||
            Screen.height != _lastScreen.y)
        {
            Refresh();
        }
    }

    void Refresh()
    {
        _pending = true;
        int width = Screen.width;
        int height = Screen.height;
        if (width <= 0 || height <= 0) return;
        Rect safe = Screen.safeArea;
        if (!UIAdaptationMath.IsPositiveSize(safe.size) ||
            !UIAdaptationMath.IsFinite(safe.xMin) || !UIAdaptationMath.IsFinite(safe.yMin) ||
            !UIAdaptationMath.IsFinite(safe.xMax) || !UIAdaptationMath.IsFinite(safe.yMax)) return;

        // 把像素坐标的安全区转成 0~1 的锚点比例
        Vector2 anchorMin = safe.position;
        Vector2 anchorMax = safe.position + safe.size;
        anchorMin.x = Mathf.Clamp01(anchorMin.x / width);
        anchorMin.y = Mathf.Clamp01(anchorMin.y / height);
        anchorMax.x = Mathf.Clamp01(anchorMax.x / width);
        anchorMax.y = Mathf.Clamp01(anchorMax.y / height);
        if (anchorMax.x <= anchorMin.x || anchorMax.y <= anchorMin.y) return;

        if (!applyLeftRight) { anchorMin.x = 0f; anchorMax.x = 1f; }
        if (!applyTopBottom) { anchorMin.y = 0f; anchorMax.y = 1f; }

        _rect.anchorMin = anchorMin;
        _rect.anchorMax = anchorMax;
        // offset setter 会读取旧尺寸，旧值若已是 NaN 则无法恢复。直接覆盖底层值。
        _rect.sizeDelta = Vector2.zero;
        _rect.anchoredPosition3D = Vector3.zero;
        _lastSafe = safe;
        _lastScreen = new Vector2Int(width, height);
        _pending = false;
    }
}
