using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Vertical Layout Group 自动高度适配组件
/// ----------------------------------------------------------------------------
/// 挂在带 VerticalLayoutGroup 的容器上，让容器的高度始终自动调整到
/// "刚好容纳当前所有可见子物体"——往里拖入新节点（如 380×600 的大块）时，
/// 容器自动变长把它包住；子物体之间的间距严格保持 VerticalLayoutGroup 的
/// spacing 设定不变，原有布局不被打乱（只调高度，宽度不受影响）。
///
/// 行为细节：
///   * 子物体增删（编辑器里拖进拖出）、显隐、尺寸变化都会触发重算；
///     编辑器里拖动即时生效（ExecuteAlways），运行时同样生效
///   * 隐藏（SetActive false）的子物体不占高度——配合"子程序步骤初始隐藏"功能，
///     显示时容器自动撑开、隐藏时自动收拢
///   * 子物体高度取 LayoutUtility.GetPreferredHeight（优先 LayoutElement/Text 的
///     首选高度，普通 RectTransform 取自身高度），与排版用的是同一套数值，
///     不会出现"容器尺寸和子项排布对不上"的错位
///   * 勾了 childScaleHeight 时会把子物体的缩放计入高度
///   * ignoreLayout 的子物体跳过（与 VerticalLayoutGroup 同口径）
///   * 排列（谁在上面、间距多少）仍完全由 VerticalLayoutGroup 负责，本组件只管容器高度
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(VerticalLayoutGroup))]
[DisallowMultipleComponent]
public class VerticalLayoutAutoHeight : MonoBehaviour
{
    [Header("适配选项 (Adaptive Options)")]
    [Tooltip("容器在内容之外的额外高度（底部留白），默认 0")]
    [SerializeField] private float extraHeight = 0f;

    [Tooltip("容器最小高度：内容不足时也不低于此值（想保留固定留白就设它）")]
    [SerializeField] private float minHeight = 0f;

    private RectTransform _rt;
    private VerticalLayoutGroup _vg;

    // 子物体 → LayoutElement 查询缓存（null 也缓存：没挂该组件的子物体不再反复 GetComponent）。
    // LateUpdate 每帧都要算高度，GetComponent 是热路径；子物体增删 / Inspector 改动时清空重建。
    private readonly Dictionary<RectTransform, LayoutElement> layoutElementCache =
        new Dictionary<RectTransform, LayoutElement>();

    private void OnEnable()
    {
        _rt = GetComponent<RectTransform>();
        _vg = GetComponent<VerticalLayoutGroup>();
        Apply();
    }

    // 子物体增删/排序时立即重算（拖进新节点立刻适应，不等下一帧）；缓存一并作废
    private void OnTransformChildrenChanged()
    {
        layoutElementCache.Clear();
        Apply();
    }

    // 兜底：每帧检查一次（子物体显隐/尺寸变化不会触发 ChildrenChanged，靠这里跟上）
    private void LateUpdate() => Apply();

    // Inspector 里调参数立即生效
    private void OnValidate()
    {
        layoutElementCache.Clear();
        Apply();
    }

    /// <summary>手动强制重算一次（外部可调）</summary>
    public void ForceRefresh() => Apply();

    /// <summary>
    /// 计算容纳全部可见子物体所需的高度：Σ子物体高度 + 间距×(数量-1) + padding + extra
    /// </summary>
    private float ComputeRequiredHeight()
    {
        if (_rt == null) _rt = GetComponent<RectTransform>();
        if (_vg == null) _vg = GetComponent<VerticalLayoutGroup>();
        if (_vg == null) return _rt != null ? _rt.sizeDelta.y : 0f;

        float sum = 0f;
        int count = 0;
        foreach (Transform child in transform)
        {
            if (child == null || !child.gameObject.activeSelf) continue;      // 隐藏的不占位
            var crt = child as RectTransform;
            if (crt == null) continue;

            // 带缓存的 LayoutElement 查询：每帧热路径，命中后不再 GetComponent
            if (!layoutElementCache.TryGetValue(crt, out var le))
            {
                le = crt.GetComponent<LayoutElement>();
                layoutElementCache[crt] = le;   // null 也缓存——没挂组件的子物体只查一次
            }
            if (le != null && le.ignoreLayout) continue;                      // 与 VLG 同口径

            // 与 VerticalLayoutGroup 的排版口径保持一致：
            //   勾了 childControlHeight → 用首选高度（Text/LayoutElement 生效；普通节点为 0，与 VLG 行为一致）
            //   没勾 childControlHeight → 直接用子物体自身 rect 高度（VLG 排版用的就是这个）
            float h = _vg.childControlHeight ? LayoutUtility.GetPreferredHeight(crt) : crt.rect.height;
            if (_vg.childScaleHeight) h *= Mathf.Abs(crt.localScale.y);       // 开了子项缩放就把缩放计入
            sum += h;
            count++;
        }

        float spacingTotal = count > 1 ? _vg.spacing * (count - 1) : 0f;      // 间距按 VLG 设定原样计入
        float pad = _vg.padding.top + _vg.padding.bottom;
        return Mathf.Max(minHeight, sum + spacingTotal + pad + extraHeight);
    }

    /// <summary>把容器高度写到计算值（有变化才写，避免无谓的脏标记）</summary>
    private void Apply()
    {
        if (_rt == null) _rt = GetComponent<RectTransform>();
        if (_vg == null) _vg = GetComponent<VerticalLayoutGroup>();
        if (_rt == null || _vg == null) return;

        float target = ComputeRequiredHeight();
        if (Mathf.Abs(_rt.sizeDelta.y - target) < 0.01f) return;

        _rt.sizeDelta = new Vector2(_rt.sizeDelta.x, target);   // 只改高度，宽度不动

#if UNITY_EDITOR
        if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(this);
#endif
    }
}
