using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 动态画布适配器（核心脚本）
///
/// 原理：
///   CanvasScaler 的 matchWidthOrHeight 决定 UI 按"宽"还是按"高"缩放。
///   固定写死 0 或 1，在不同比例的设备上一定会出现"被裁切"或"留黑边"。
///   本脚本根据【当前屏幕宽高比】与【设计稿宽高比】的关系，每帧动态计算 match，
///   保证设计稿内容在任意分辨率下都完整显示且等比缩放（contain 模式）。
///
/// 适用：PC 窗口任意拖拽 / 手机各种刘海屏、挖孔屏、4:3~21:9 各种比例。
/// 挂载：挂在最外层 Canvas（与 CanvasScaler 同物体）上即可。
/// </summary>
[RequireComponent(typeof(CanvasScaler))]
[DisallowMultipleComponent]
[ExecuteAlways]
[DefaultExecutionOrder(-100)]
public class AdaptiveCanvasScaler : MonoBehaviour
{
    public enum AdaptMode
    {
        /// <summary>Contain：完整显示设计稿，UI 永不被裁切（推荐，绝大多数游戏用这个）</summary>
        Contain,
        /// <summary>Expand：填满屏幕，可能裁掉设计稿边缘（适合纯背景/全屏铺图）</summary>
        Expand,
        /// <summary>固定按宽匹配</summary>
        MatchWidth,
        /// <summary>固定按高匹配</summary>
        MatchHeight,
    }

    [Header("设计分辨率（UI 美术稿基准）")]
    [Tooltip("PC/横屏手游一般 1920x1080；竖屏手游一般 1080x1920")]
    public Vector2 referenceResolution = new Vector2(1920, 1080);

    [Header("适配模式")]
    public AdaptMode mode = AdaptMode.Contain;

    [Header("性能")]
    [Tooltip("是否每帧检测分辨率变化。PC 可自由拖拽窗口必须开启；手机可关闭仅在旋转时刷新")]
    public bool checkEveryFrame = true;

    private CanvasScaler _scaler;
    private Vector2Int _lastScreen;
    private bool _pending = true;

    void OnEnable()
    {
        _scaler = GetComponent<CanvasScaler>();
        _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        Apply();
    }

    void Update()
    {
        if (!_pending && !checkEveryFrame) return;
        if (!_pending && Screen.width == _lastScreen.x && Screen.height == _lastScreen.y &&
            _scaler.referenceResolution == referenceResolution) return;
        Apply();
    }

    /// <summary>立即重新计算并应用适配（旋转屏幕、改分辨率后可手动调用）</summary>
    public void Apply()
    {
        if (_scaler == null) _scaler = GetComponent<CanvasScaler>();
        referenceResolution = UIAdaptationMath.SanitizeReference(referenceResolution);
        _scaler.referenceResolution = referenceResolution;
        int width = Screen.width;
        int height = Screen.height;
        if (width <= 0 || height <= 0)
        {
            // CanvasScaler 自身也会对屏幕尺寸取对数；尚未就绪时先使用有限缩放。
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            _scaler.scaleFactor = 1f;
            _pending = true;
            return;
        }
        _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;

        float refAspect = referenceResolution.x / referenceResolution.y;
        float curAspect = (float)width / height;

        float match;
        switch (mode)
        {
            case AdaptMode.MatchWidth:  match = 0f; break;
            case AdaptMode.MatchHeight: match = 1f; break;

            // 取较大缩放 → 填满屏幕（会裁边）
            case AdaptMode.Expand:
                match = curAspect >= refAspect ? 0f : 1f;
                break;

            // 取较小缩放 → 完整显示（不裁切），默认推荐
            default:
                match = curAspect >= refAspect ? 1f : 0f;
                break;
        }

        _scaler.matchWidthOrHeight = match;
        _lastScreen = new Vector2Int(width, height);
        _pending = false;
    }
}
