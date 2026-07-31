using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

/// <summary>
/// 单个子按钮（小按钮）的具体配置，包含按钮组件与激活下一个按钮的延迟时间。
/// </summary>
[System.Serializable]
public class SubButtonConfig
{
    [Tooltip("子按钮 UI 组件")]
    public Button button;

    [Tooltip("点击该子按钮后，解锁下一个按钮前需要等待的时间间隔（秒）")]
    [Min(0f)]
    public float delayToNext = 0f;
}

/// <summary>
/// 主按钮分组配置，每个主按钮包含一个子按钮配置列表。
/// </summary>
[System.Serializable]
public class MainButtonGroup
{
    [Tooltip("主按钮 UI 组件")]
    public Button mainButton;

    [Tooltip("该主按钮下属的子按钮（小按钮）按顺序点击列表及其延迟配置")]
    public List<SubButtonConfig> subButtons = new List<SubButtonConfig>();
}

/// <summary>
/// 树状分层顺序启动且带自定义延迟激活的按钮管理器。
/// </summary>
public class SequentialButtonManager : MonoBehaviour
{
    [Header("全局图标设置 (Shared Sprite Settings)")]
    [Tooltip("所有按钮共用的默认（未选中/正常）图标")]
    [SerializeField] private Sprite defaultSprite;
    [Tooltip("所有按钮共用的选中状态图标")]
    [SerializeField] private Sprite selectedSprite;

    [Header("主按钮层级列表 (Main Button Sequence)")]
    [Tooltip("包含主按钮及各自子按钮列表的顺序结构")]
    [SerializeField] private List<MainButtonGroup> mainButtonGroups = new List<MainButtonGroup>();

    [Header("可选行为 (Optional Behavior)")]
    [Tooltip("勾选后，点击完最后一个主按钮的最后一个子按钮后，自动重置序列，重新从主按钮1已选中开始。")]
    [SerializeField] private bool autoResetOnComplete = false;

    [Header("视觉反馈设置 (Visual Feedback)")]
    [Tooltip("是否开启悬停与点击时的平滑缩放反馈动画。")]
    [SerializeField] private bool enableScaleFeedback = true;
    [Tooltip("悬停在当前【可点击按钮】上时的缩放倍率。")]
    [SerializeField] private float hoverScaleFactor = 1.1f;
    [Tooltip("按压点击时的缩放倍率（产生按压凹陷感）。")]
    [SerializeField] private float clickScaleFactor = 0.9f;
    [Tooltip("缩放过渡动画的时长（单位：秒）。")]
    [SerializeField] private float animationDuration = 0.1f;

    // 当前激活的主按钮索引
    private int currentMainIndex = 0;
    // 当前主按钮下正处于【选中】或【等待点击】的子按钮索引（-1表示尚未开始子按钮流程或全部完成）
    private int currentSubIndex = -1;
    // 标记当前主按钮的子按钮流程是否已经全部点击完毕
    private bool isCurrentSubSequenceFinished = false;
    // 标记当前是否正在处于点击后的延迟等待/冷却阶段
    private bool isDelaying = false;

    // 缓存所有按钮的初始缩放比例、正在运行的动画协程与悬停状态
    private Dictionary<Transform, Vector3> originalScales = new Dictionary<Transform, Vector3>();
    private Dictionary<Transform, Coroutine> activeCoroutines = new Dictionary<Transform, Coroutine>();
    private HashSet<Transform> hoveredButtons = new HashSet<Transform>();
    private Coroutine activeDelayCoroutine = null;
    private bool isScalesCaptured = false;

    private void Awake()
    {
        // 游戏启动最开始捕获绝对原始尺寸（仅执行一次，避免重复重置时累乘放大）
        CaptureInitialScales();
    }

    private void Start()
    {
        InitializeSequence();
    }

    /// <summary>
    /// 捕获并锁定所有主按钮及子按钮的最原始 Scale。
    /// </summary>
    private void CaptureInitialScales()
    {
        if (isScalesCaptured) return;

        foreach (var group in mainButtonGroups)
        {
            if (group == null) continue;

            // 记录主按钮原始 Scale
            RegisterButtonScale(group.mainButton);

            // 记录所有子按钮原始 Scale
            if (group.subButtons != null)
            {
                foreach (var subConfig in group.subButtons)
                {
                    if (subConfig != null)
                    {
                        RegisterButtonScale(subConfig.button);
                    }
                }
            }
        }
        isScalesCaptured = true;
    }

    private void RegisterButtonScale(Button btn)
    {
        if (btn != null && !originalScales.ContainsKey(btn.transform))
        {
            originalScales.Add(btn.transform, btn.transform.localScale);
        }
    }

    /// <summary>
    /// 初始化或重置整个主/子按钮点击序列。
    /// </summary>
    public void InitializeSequence()
    {
        if (mainButtonGroups == null || mainButtonGroups.Count == 0)
        {
            Debug.LogWarning("[SequentialButtonManager] 未分配任何主按钮分组！");
            return;
        }

        CaptureInitialScales();

        // 停止所有残留的缩放与延迟协程
        foreach (var kvp in activeCoroutines)
        {
            if (kvp.Value != null) StopCoroutine(kvp.Value);
        }
        activeCoroutines.Clear();

        if (activeDelayCoroutine != null)
        {
            StopCoroutine(activeDelayCoroutine);
            activeDelayCoroutine = null;
        }

        hoveredButtons.Clear();

        // 重置指针与状态标记
        currentMainIndex = 0;
        currentSubIndex = -1;
        isCurrentSubSequenceFinished = false;
        isDelaying = false;

        // 绑定所有按钮的点击与悬停事件
        SetupAllButtonListeners();

        // 初始化判断：如果第一个主按钮有子按钮，小按钮1设为等待点击
        var firstGroup = mainButtonGroups[0];
        if (firstGroup.subButtons != null && firstGroup.subButtons.Count > 0)
        {
            currentSubIndex = -1; // -1 代表小按钮1处于【可点击】状态
        }
        else
        {
            isCurrentSubSequenceFinished = true; // 无子按钮则直接视为子序列完成
        }

        // 全面刷新所有按钮的状态
        UpdateAllButtonStates();
    }

    /// <summary>
    /// 批量绑定主按钮与子按钮的 Click 监听与 PointerEnter/Exit 悬停监听。
    /// </summary>
    private void SetupAllButtonListeners()
    {
        for (int m = 0; m < mainButtonGroups.Count; m++)
        {
            MainButtonGroup group = mainButtonGroups[m];
            if (group == null) continue;

            // 绑定主按钮
            if (group.mainButton != null)
            {
                group.mainButton.onClick.RemoveAllListeners();
                int mainIdx = m;
                group.mainButton.onClick.AddListener(() => OnMainButtonClicked(mainIdx));
                SetupHoverEvents(group.mainButton);
            }

            // 绑定子按钮
            if (group.subButtons != null)
            {
                for (int s = 0; s < group.subButtons.Count; s++)
                {
                    SubButtonConfig subConfig = group.subButtons[s];
                    if (subConfig == null || subConfig.button == null) continue;

                    subConfig.button.onClick.RemoveAllListeners();
                    int mainIdx = m;
                    int subIdx = s;
                    subConfig.button.onClick.AddListener(() => OnSubButtonClicked(mainIdx, subIdx));
                    SetupHoverEvents(subConfig.button);
                }
            }
        }
    }

    /// <summary>
    /// 为指定按钮绑定 PointerEnter 和 PointerExit 事件。
    /// </summary>
    private void SetupHoverEvents(Button btn)
    {
        if (btn == null) return;

        EventTrigger trigger = btn.gameObject.GetComponent<EventTrigger>();
        if (trigger == null)
        {
            trigger = btn.gameObject.AddComponent<EventTrigger>();
        }
        else
        {
            trigger.triggers.Clear();
        }

        // 鼠标移入
        EventTrigger.Entry entryEnter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        entryEnter.callback.AddListener((_) => OnButtonHoverEnter(btn));
        trigger.triggers.Add(entryEnter);

        // 鼠标移出
        EventTrigger.Entry entryExit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
        entryExit.callback.AddListener((_) => OnButtonHoverExit(btn));
        trigger.triggers.Add(entryExit);
    }

    /// <summary>
    /// 当任意子按钮（小按钮）被点击时触发。
    /// </summary>
    private void OnSubButtonClicked(int mainIndex, int subIndex)
    {
        // 处于延迟等待期间，阻断所有点击操作
        if (isDelaying) return;

        // 只能点击当前激活主按钮下的指定可点击子按钮
        if (mainIndex != currentMainIndex) return;

        int expectedClickableSubIndex = currentSubIndex + 1;
        if (subIndex != expectedClickableSubIndex) return;

        SubButtonConfig clickedConfig = mainButtonGroups[mainIndex].subButtons[subIndex];
        Debug.Log($"[SequentialButtonManager] 点击成功：主按钮 {mainIndex + 1} 的子按钮 {subIndex + 1}。");

        // 触发点击按压反馈
        AnimateClickPunch(clickedConfig.button);

        // 推进子按钮指针：当前子按钮变为选中状态
        currentSubIndex = subIndex;

        // 启动延迟等待流程
        float delayDuration = clickedConfig.delayToNext;
        if (activeDelayCoroutine != null) StopCoroutine(activeDelayCoroutine);
        activeDelayCoroutine = StartCoroutine(ProcessSubButtonDelay(mainIndex, subIndex, delayDuration));
    }

    /// <summary>
    /// 处理子按钮点击后的时间间隔延迟解锁协程。
    /// </summary>
    private IEnumerator ProcessSubButtonDelay(int mainIndex, int subIndex, float delay)
    {
        isDelaying = true;

        // 立即更新状态：将当前点击的子按钮设为【已选中图标/不可点击】，下一个按钮暂不解锁
        UpdateAllButtonStates();

        if (delay > 0f)
        {
            Debug.Log($"[SequentialButtonManager] 开始延迟等待：{delay} 秒后解锁下一个目标...");
            yield return new WaitForSeconds(delay);
        }

        isDelaying = false;

        // 检查该主按钮下的子按钮是否已全部点击完毕
        List<SubButtonConfig> currentSubList = mainButtonGroups[mainIndex].subButtons;
        if (currentSubIndex >= currentSubList.Count - 1)
        {
            isCurrentSubSequenceFinished = true;
            Debug.Log($"[SequentialButtonManager] 主按钮 {mainIndex + 1} 的所有子按钮均已完成！主按钮 {mainIndex + 2} 已解锁。");
        }
        else
        {
            Debug.Log($"[SequentialButtonManager] 延迟结束：子按钮 {subIndex + 2} 已解锁可点击。");
        }

        // 延迟结束后刷新状态：解锁下一个子按钮或下一个主按钮
        UpdateAllButtonStates();

        // 检查是否全盘结束
        CheckOverallCompletion();

        activeDelayCoroutine = null;
    }

    /// <summary>
    /// 当主按钮被点击时触发。
    /// </summary>
    private void OnMainButtonClicked(int mainIndex)
    {
        if (isDelaying) return;

        // 只有【下一个待解锁的主按钮】在【前一主按钮子序列完成】时才能被点击
        if (mainIndex != currentMainIndex + 1 || !isCurrentSubSequenceFinished) return;

        Debug.Log($"[SequentialButtonManager] 切换主按钮成功：进入主按钮 {mainIndex + 1}");

        // 触发按压反馈
        Button clickedBtn = mainButtonGroups[mainIndex].mainButton;
        AnimateClickPunch(clickedBtn);

        // 切换主按钮
        currentMainIndex = mainIndex;
        currentSubIndex = -1; // 重置新主按钮的子按钮指针
        isCurrentSubSequenceFinished = (mainButtonGroups[currentMainIndex].subButtons == null || mainButtonGroups[currentMainIndex].subButtons.Count == 0);

        // 刷新所有按钮状态
        UpdateAllButtonStates();

        // 检查是否全盘结束
        CheckOverallCompletion();
    }

    /// <summary>
    /// 检查整个序列是否已全部按顺序点击完毕。
    /// </summary>
    private void CheckOverallCompletion()
    {
        bool isLastMain = (currentMainIndex == mainButtonGroups.Count - 1);
        if (isLastMain && isCurrentSubSequenceFinished)
        {
            Debug.Log("[SequentialButtonManager] 所有主按钮及其子按钮已全部按顺序点击完成！");
            if (autoResetOnComplete)
            {
                InitializeSequence();
            }
        }
    }

    /// <summary>
    /// 核心状态控制逻辑：精准更新所有主按钮与子按钮的图标与 Interactable 属性。
    /// </summary>
    private void UpdateAllButtonStates()
    {
        for (int m = 0; m < mainButtonGroups.Count; m++)
        {
            MainButtonGroup group = mainButtonGroups[m];
            if (group == null) continue;

            // ----------------------------------------------------
            // 1. 更新主按钮状态
            // ----------------------------------------------------
            bool isCurrentMain = (m == currentMainIndex);
            // 主按钮解锁条件：是下一个主按钮、前一主按钮子序列已结束、且不在延迟冷却中
            bool isNextMainUnlocked = (m == currentMainIndex + 1 && isCurrentSubSequenceFinished && !isDelaying);

            if (group.mainButton != null)
            {
                if (isCurrentMain)
                {
                    // 当前激活的主按钮：保持【选中图标】，不可点击
                    SetButtonAppearance(group.mainButton, selectedSprite, false);
                }
                else if (isNextMainUnlocked)
                {
                    // 下一个待解锁的主按钮：显示【默认图标】，处于【可点击】状态
                    SetButtonAppearance(group.mainButton, defaultSprite, true);
                }
                else
                {
                    // 其他主按钮：【默认图标】，不可点击
                    SetButtonAppearance(group.mainButton, defaultSprite, false);
                }
            }

            // ----------------------------------------------------
            // 2. 更新该主按钮下的子按钮状态
            // ----------------------------------------------------
            if (group.subButtons != null)
            {
                for (int s = 0; s < group.subButtons.Count; s++)
                {
                    SubButtonConfig subConfig = group.subButtons[s];
                    if (subConfig == null || subConfig.button == null) continue;

                    Button subBtn = subConfig.button;

                    if (isCurrentMain)
                    {
                        // 属于当前主按钮的子按钮流程
                        if (s == currentSubIndex)
                        {
                            // 【当前处于选中状态的子按钮】：显示选中图标，不可再次点击
                            SetButtonAppearance(subBtn, selectedSprite, false);
                        }
                        else if (s == currentSubIndex + 1 && !isDelaying)
                        {
                            // 【下一个可点击的子按钮】：仅在非延迟冷却阶段显示默认图标且允许点击
                            SetButtonAppearance(subBtn, defaultSprite, true);
                        }
                        else
                        {
                            // 其他子按钮（已过期的前置子按钮、未解锁或延迟等待中的后续子按钮）：显示默认图标，不可点击
                            SetButtonAppearance(subBtn, defaultSprite, false);
                        }
                    }
                    else
                    {
                        // 非当前主按钮下的所有子按钮：一律显示默认图标，不可点击
                        SetButtonAppearance(subBtn, defaultSprite, false);
                    }
                }
            }
        }
    }

    /// <summary>
    /// 设置按钮图标、Interactable 属性及尺寸复位。
    /// </summary>
    private void SetButtonAppearance(Button btn, Sprite sprite, bool interactable)
    {
        if (btn == null) return;

        // 设置图标
        if (btn.image != null && sprite != null)
        {
            btn.image.sprite = sprite;
        }

        // 设置交互响应
        btn.interactable = interactable;

        // 若变为不可点击状态，立即强行复位其 Scale
        if (!interactable && originalScales.TryGetValue(btn.transform, out Vector3 baseScale))
        {
            if (activeCoroutines.TryGetValue(btn.transform, out Coroutine c) && c != null)
            {
                StopCoroutine(c);
                activeCoroutines[btn.transform] = null;
            }
            btn.transform.localScale = baseScale;
        }
    }

    private void OnButtonHoverEnter(Button btn)
    {
        if (btn == null || !btn.interactable) return;

        hoveredButtons.Add(btn.transform);

        if (enableScaleFeedback && originalScales.TryGetValue(btn.transform, out Vector3 baseScale))
        {
            Vector3 targetScale = baseScale * hoverScaleFactor;
            AnimateButtonScale(btn.transform, targetScale);
        }
    }

    private void OnButtonHoverExit(Button btn)
    {
        if (btn == null) return;

        hoveredButtons.Remove(btn.transform);

        if (enableScaleFeedback && originalScales.TryGetValue(btn.transform, out Vector3 baseScale))
        {
            AnimateButtonScale(btn.transform, baseScale);
        }
    }

    private void AnimateButtonScale(Transform btnTransform, Vector3 targetScale)
    {
        if (activeCoroutines.TryGetValue(btnTransform, out Coroutine existingCoroutine) && existingCoroutine != null)
        {
            StopCoroutine(existingCoroutine);
        }

        activeCoroutines[btnTransform] = StartCoroutine(ScaleRoutine(btnTransform, targetScale, animationDuration));
    }

    private IEnumerator ScaleRoutine(Transform targetTransform, Vector3 targetScale, float duration)
    {
        if (targetTransform == null) yield break;

        Vector3 startScale = targetTransform.localScale;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            targetTransform.localScale = Vector3.Lerp(startScale, targetScale, t);
            yield return null;
        }

        targetTransform.localScale = targetScale;
    }

    private void AnimateClickPunch(Button btn)
    {
        if (btn == null) return;

        Transform btnTransform = btn.transform;
        if (activeCoroutines.TryGetValue(btnTransform, out Coroutine existingCoroutine) && existingCoroutine != null)
        {
            StopCoroutine(existingCoroutine);
        }

        activeCoroutines[btnTransform] = StartCoroutine(ClickPunchRoutine(btn));
    }

    private IEnumerator ClickPunchRoutine(Button btn)
    {
        Transform targetTransform = btn.transform;
        if (targetTransform == null || !originalScales.TryGetValue(targetTransform, out Vector3 baseScale)) yield break;

        Vector3 pressedScale = baseScale * clickScaleFactor;

        float halfDuration = animationDuration * 0.5f;
        float elapsed = 0f;
        Vector3 startScale = targetTransform.localScale;

        // 下压缩放
        while (elapsed < halfDuration)
        {
            elapsed += Time.deltaTime;
            targetTransform.localScale = Vector3.Lerp(startScale, pressedScale, elapsed / halfDuration);
            yield return null;
        }
        targetTransform.localScale = pressedScale;

        // 检查点击后按钮是否仍处于【可点击】且【鼠标悬停】状态
        bool isStillInteractable = (btn != null && btn.interactable);
        bool isHovered = hoveredButtons.Contains(targetTransform);
        Vector3 targetEndScale = (isStillInteractable && isHovered) ? (baseScale * hoverScaleFactor) : baseScale;

        // 弹回目标尺寸
        elapsed = 0f;
        while (elapsed < halfDuration)
        {
            elapsed += Time.deltaTime;
            targetTransform.localScale = Vector3.Lerp(pressedScale, targetEndScale, elapsed / halfDuration);
            yield return null;
        }
        targetTransform.localScale = targetEndScale;
    }

    /// <summary>
    /// 手动重置序列接口
    /// </summary>
    public void ResetSequence()
    {
        InitializeSequence();
    }
}