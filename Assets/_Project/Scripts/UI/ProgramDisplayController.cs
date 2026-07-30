using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;

/// <summary>
/// 负责管理文本内容更新与边框自适应尺寸计算
/// </summary>
public class ProgramDisplayController : MonoBehaviour
{
    [Header("UI 控件引用")]
    [Tooltip("黑色框内唯一链接的 TextMeshPro 控件")]
    [SerializeField] private TMP_Text displayTMP;

    [Tooltip("需要进行尺寸自适应的背景胶囊/边框 RectTransform")]
    [SerializeField] private RectTransform frameContainer;

    [Tooltip("边框容器上的 Horizontal/Vertical Layout Group (用于读取 Padding)")]
    [SerializeField] private HorizontalLayoutGroup layoutGroup;

    [Header("自适应效果设置")]
    [Tooltip("是否开启平滑缩放过渡动画")]
    [SerializeField] private bool useSmoothAnimation = true;

    [Tooltip("平滑过渡持续时间（秒）")]
    [SerializeField] private float animationDuration = 0.2f;

    private Coroutine resizeCoroutine;

    /// <summary>
    /// 供按钮调用的核心方法：更新文本内容并调整边框大小
    /// </summary>
    /// <param name="newText">按钮传进来的不同代码文本</param>
    public void UpdateDisplayText(string newText)
    {
        if (displayTMP == null || frameContainer == null)
        {
            Debug.LogError("[ProgramDisplayController] 请确保在 Inspector 中正确赋值 displayTMP 和 frameContainer！");
            return;
        }

        // 1. 更新 TextMeshPro 的文字内容
        displayTMP.text = newText;

        // 2. 强制刷新 Canvas，使 TMP 立即重新计算 Preferred Size（首选宽高）
        Canvas.ForceUpdateCanvases();

        // 3. 根据配置选择平滑动画或即时调整
        if (useSmoothAnimation)
        {
            if (resizeCoroutine != null) StopCoroutine(resizeCoroutine);
            resizeCoroutine = StartCoroutine(AnimateContainerResize());
        }
        else
        {
            // 即时刷新 UGUI 布局
            LayoutRebuilder.ForceRebuildLayoutImmediate(frameContainer);
        }
    }

    /// <summary>
    /// 平滑改变边框尺寸的协程
    /// </summary>
    private IEnumerator AnimateContainerResize()
    {
        // 如果容器上有 ContentSizeFitter，临时禁用它以便手动控制 sizeDelta
        ContentSizeFitter csf = frameContainer.GetComponent<ContentSizeFitter>();
        if (csf != null) csf.enabled = false;

        Vector2 startSize = frameContainer.sizeDelta;

        // 计算目标尺寸：TextMeshPro 文字实际所需宽度 + 左右 padding 留白
        float paddingX = layoutGroup != null ? (layoutGroup.padding.left + layoutGroup.padding.right) : 32f;
        float paddingY = layoutGroup != null ? (layoutGroup.padding.top + layoutGroup.padding.bottom) : 16f;

        float targetWidth = displayTMP.preferredWidth + paddingX;
        float targetHeight = displayTMP.preferredHeight + paddingY;

        Vector2 targetSize = new Vector2(targetWidth, targetHeight);

        float elapsed = 0f;
        while (elapsed < animationDuration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, elapsed / animationDuration);
            frameContainer.sizeDelta = Vector2.Lerp(startSize, targetSize, t);
            yield return null;
        }

        frameContainer.sizeDelta = targetSize;

        // 动画完成后重新启用 ContentSizeFitter 保持系统自动计算
        if (csf != null) csf.enabled = true;
    }
}