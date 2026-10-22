using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;

/// <summary>
/// 负责管理文本内容更新与 UI 边框自适应尺寸/平滑动画计算
/// </summary>
public class ProgramDisplayController : MonoBehaviour
{
    [Header("UI 控件引用")]
    [Tooltip("黑色/蓝框内唯一链接的 TextMeshPro 控件")]
    [SerializeField] private TMP_Text displayTMP;

    [Tooltip("需要进行尺寸自适应的背景胶囊/边框 RectTransform")]
    [SerializeField] private RectTransform frameContainer;

    [Tooltip("边框容器上的 Horizontal/Vertical Layout Group (用于读取 Padding)")]
    [SerializeField] private LayoutGroup layoutGroup;

    [Header("尺寸限制与边距设置")]
    [Tooltip("边框允许的最大宽度（超出后文字将自动换行并增加高度）")]
    [SerializeField] private float maxWidth = 1000f;

    [Tooltip("边框允许的最小宽度")]
    [SerializeField] private float minWidth = 120f;

    [Tooltip("边框允许的最小高度")]
    [SerializeField] private float minHeight = 45f;

    [Header("自适应效果设置")]
    [Tooltip("是否开启平滑缩放过渡动画")]
    [SerializeField] private bool useSmoothAnimation = true;

    [Tooltip("平滑过渡持续时间（秒）")]
    [SerializeField] private float animationDuration = 0.2f;

    private Coroutine resizeCoroutine;

    /// <summary>UpdateDisplayText 被调用的累计次数（回归检查用它断言"点一次步骤说明更新一次"）</summary>
    public int UpdateCount { get; private set; }

    private void Awake()
    {
        if (frameContainer == null) frameContainer = GetComponent<RectTransform>();
        if (layoutGroup == null && frameContainer != null) layoutGroup = frameContainer.GetComponent<LayoutGroup>();

        // 自动检查并禁用 ContentSizeFitter，防止 UGUI 布局引擎与平滑动画发生冲撞
        if (frameContainer != null)
        {
            ContentSizeFitter csf = frameContainer.GetComponent<ContentSizeFitter>();
            if (csf != null)
            {
                csf.enabled = false;
                Debug.Log("[ProgramDisplayController] 已自动禁用 ContentSizeFitter，由脚本完全接管尺寸平滑动画。");
            }
        }
    }

    /// <summary>
    /// 核心方法：更新文本内容并调整边框大小
    /// </summary>
    /// <param name="newText">按钮传进来的代码/文本</param>
    public void UpdateDisplayText(string newText)
    {
        if (displayTMP == null || frameContainer == null)
        {
            Debug.LogError("[ProgramDisplayController] 请确保在 Inspector 中正确赋值 displayTMP 和 frameContainer！", this);
            return;
        }
        UpdateCount++;

        // 1. 更新 TextMeshPro 内容
        displayTMP.text = newText;

        // 2. 读取边距 (Padding)
        float paddingX = 32f;
        float paddingY = 16f;
        if (layoutGroup != null)
        {
            paddingX = layoutGroup.padding.left + layoutGroup.padding.right;
            paddingY = layoutGroup.padding.top + layoutGroup.padding.bottom;
        }

        // 3. 计算 TMP 文字最佳尺寸（带最大宽度约束）
        float maxTextWidth = Mathf.Max(20f, maxWidth - paddingX);
        displayTMP.textWrappingMode = TextWrappingModes.Normal; // 开启自动换行保护（替代已弃用的 enableWordWrapping）

        // 获取在此约束宽度下要求的首选宽高
        Vector2 preferredSize = displayTMP.GetPreferredValues(newText, maxTextWidth, float.PositiveInfinity);

        // 4. 计算最终框体目标尺寸
        float targetWidth = Mathf.Clamp(preferredSize.x + paddingX, minWidth, maxWidth);
        float targetHeight = Mathf.Max(preferredSize.y + paddingY, minHeight);
        Vector2 targetSize = new Vector2(targetWidth, targetHeight);

        // 5. 调整 TMP 自身的 RectTransform，防止超出框内
        RectTransform tmpRect = displayTMP.rectTransform;
        if (tmpRect != null && tmpRect != frameContainer)
        {
            tmpRect.sizeDelta = new Vector2(targetWidth - paddingX, preferredSize.y);
        }

        // 6. 强制更新文字网格
        displayTMP.ForceMeshUpdate();

        // 7. 启动平滑缩放动画或直接设定尺寸
        if (useSmoothAnimation && gameObject.activeInHierarchy)
        {
            if (resizeCoroutine != null) StopCoroutine(resizeCoroutine);
            resizeCoroutine = StartCoroutine(AnimateContainerResize(targetSize));
        }
        else
        {
            if (resizeCoroutine != null) StopCoroutine(resizeCoroutine);
            resizeCoroutine = null;
            frameContainer.sizeDelta = targetSize;
        }
    }

    /// <summary>
    /// 平滑改变边框尺寸的协程
    /// </summary>
    private IEnumerator AnimateContainerResize(Vector2 targetSize)
    {
        Vector2 startSize = frameContainer.sizeDelta;
        float elapsed = 0f;

        while (elapsed < animationDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.SmoothStep(0f, 1f, elapsed / animationDuration);
            frameContainer.sizeDelta = Vector2.Lerp(startSize, targetSize, t);
            yield return null;
        }

        frameContainer.sizeDelta = targetSize;
        resizeCoroutine = null;
    }
}
