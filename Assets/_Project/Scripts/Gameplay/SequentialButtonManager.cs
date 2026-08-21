using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace UI.SequentialSystem
{
    /// <summary>
    /// 自定义 Inspector 字段中文标签显示属性
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class InspectorLabelAttribute : PropertyAttribute
    {
        public string label;
        public InspectorLabelAttribute(string label)
        {
            this.label = label;
        }
    }

#if UNITY_EDITOR
    /// <summary>
    /// 自动将 C# 变量名重映射为中文 Label 显示在 Unity Inspector 编辑器中
    /// </summary>
    [CustomPropertyDrawer(typeof(InspectorLabelAttribute))]
    public class InspectorLabelDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            InspectorLabelAttribute customLabel = (InspectorLabelAttribute)attribute;
            label.text = customLabel.label;
            EditorGUI.PropertyField(position, property, label, true);
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUI.GetPropertyHeight(property, label, true);
        }
    }

    /// <summary>
    /// 自动索引编辑器拓展：为 Inspector 增加一键自动填充/绑定子按钮的功能
    /// </summary>
    [CustomEditor(typeof(SequentialButtonManager))]
    [CanEditMultipleObjects]
    public class SequentialButtonManagerEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.Space(6);
            GUI.backgroundColor = new Color(0.2f, 0.85f, 0.4f);
            if (GUILayout.Button("⚡ 一键自动索引下属子按钮 (Auto Index Sub Buttons)", GUILayout.Height(42)))
            {
                foreach (var t in targets)
                {
                    if (t is SequentialButtonManager mgr)
                    {
                        mgr.AutoIndexSubButtons();
                    }
                }
            }
            GUI.backgroundColor = Color.white;

            EditorGUILayout.HelpBox(
                "【使用说明】\n" +
                "1. 顶部绿色按钮：直接点击上方按钮即可自动完成下属子按钮匹配。\n" +
                "2. 快捷菜单：右键 Inspector 组件标题选择 '⚡ 一键自动索引下属子按钮'。\n" +
                "3. 顶部菜单栏：在 Unity 菜单栏点击 'Tools -> ⚡ 一键自动索引下属子按钮'。",
                MessageType.Info);
            EditorGUILayout.Space(6);

            DrawDefaultInspector();

            serializedObject.ApplyModifiedProperties();
        }

        [MenuItem("Tools/⚡ 一键自动索引下属子按钮 (Auto Index)")]
        public static void AutoIndexAllSelected()
        {
            var managers = Selection.GetFiltered<SequentialButtonManager>(SelectionMode.Editable | SelectionMode.ExcludePrefab);
            if (managers == null || managers.Length == 0)
            {
#if UNITY_2023_1_OR_NEWER
                managers = UnityEngine.Object.FindObjectsByType<SequentialButtonManager>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#else
                managers = UnityEngine.Object.FindObjectsOfType<SequentialButtonManager>(true);
#endif
            }

            if (managers == null || managers.Length == 0)
            {
                EditorUtility.DisplayDialog("提示", "场景中未寻找到 SequentialButtonManager 组件！", "确定");
                return;
            }

            foreach (var mgr in managers)
            {
                mgr.AutoIndexSubButtons();
            }
        }
    }
#endif

    /// <summary>
    /// 按钮系统的操作模式
    /// </summary>
    public enum OperationMode
    {
        [InspectorName("手动单步模式 (Manual Step)")]
        [Tooltip("手动单步模式：允许自由点击任意步骤或顺序点击")]
        ManualStep,

        [InspectorName("自动运行模式 (Auto Run)")]
        [Tooltip("自动运行模式：按步骤过渡时间自动顺序推进")]
        AutoRun
    }

    /// <summary>
    /// 子按钮独立配置类（动画、过渡时间与事件）
    /// </summary>
    [Serializable]
    public class SubButtonConfig
    {
        [Header("基础 UI 组件 (Base UI Component)")]
        [InspectorLabel("子按钮 UI 组件")]
        [Tooltip("子按钮 UI 组件 (Button)")]
        public Button button;

        [Header("动画配置 (Animation Settings)")]
        [InspectorLabel("开启动画")]
        [Tooltip("点击时是否开启/播放对应的额外动画")]
        public bool enableAnimation = false;

        [InspectorLabel("目标 Animator")]
        [Tooltip("目标 Animator 组件 (可选，不填则默认不播放)")]
        public Animator targetAnimator;

        [InspectorLabel("动画状态名称")]
        [Tooltip("播放动画的状态名称 (调用 Animator.Play)")]
        public string animStateName = "StateName";

        [InspectorLabel("动画 Clip")]
        [Tooltip("关联的 AnimationClip (用于精确获取动画时长，可选)")]
        public AnimationClip animationClip;

        [InspectorLabel("保底动画时长(秒)")]
        [Tooltip("若无 AnimationClip 时的保底动画时长（单位：秒）")]
        public float fallbackAnimDuration = 1.0f;

        [Header("时间控制 (Timing Setup)")]
        [InspectorLabel("额外过渡延迟(秒)")]
        [Tooltip("动画播放结束后的额外过渡延迟时间（单位：秒）")]
        public float extraTransitionDelay = 0.5f;

        [InspectorLabel("次级Animator")]
        [Tooltip("次级 Animator 组件 (可选，不填则默认不播放)")]
        public Animator secAnimator;

        [InspectorLabel("次级动画状态名称")]
        [Tooltip("播放次级动画的状态名称 (调用 Animator.Play)")]
        public string secAnimStateName = "SecStateName";

        [Header("点击反馈事件 (Click Event Callback)")]
        [InspectorLabel("点击回调事件 (On Clicked)")]
        [Tooltip("该特定子按钮被点击/激活时调用的事件回调")]
        public UnityEvent onClicked;

        public float GetTotalStepDuration()
        {
            float animDuration = 0f;
            if (enableAnimation)
            {
                if (animationClip != null)
                {
                    animDuration = animationClip.length;
                }
                else
                {
                    animDuration = Mathf.Max(0f, fallbackAnimDuration);
                }
            }

            return Mathf.Max(0.05f, animDuration + extraTransitionDelay);
        }
    }

    /// <summary>
    /// 主按钮分组配置
    /// </summary>
    [Serializable]
    public class MainButtonGroup
    {
        [Header("主按钮配置 (Main Button Setup)")]
        [InspectorLabel("主按钮 UI 组件")]
        [Tooltip("主按钮 UI 组件 (Button)")]
        public Button mainButton;

        [InspectorLabel("主按钮点击事件")]
        [Tooltip("主按钮被点击/激活时的反馈事件")]
        public UnityEvent onMainButtonClicked;

        [Header("下属子按钮列表 (Sub Buttons List)")]
        [InspectorLabel("下属子按钮列表")]
        [Tooltip("该主按钮下属的子按钮（小按钮）配置列表")]
        public List<SubButtonConfig> subButtons = new List<SubButtonConfig>();
    }

    /// <summary>
    /// 树状分层按钮管理器（支持自动运行与自由手动单步模式）
    /// </summary>
    [DisallowMultipleComponent]
    public class SequentialButtonManager : MonoBehaviour
    {
        [Header("模式控制 (Operation Modes)")]
        [InspectorLabel("当前模式")]
        [Tooltip("当前运行模式（手动单步模式 / 自动运行模式）")]
        [SerializeField] private OperationMode currentMode = OperationMode.ManualStep;

        [InspectorLabel("手动模式允许自由点击")]
        [Tooltip("手动模式下，是否允许自由点击任意按钮（取消顺序限制）")]
        [SerializeField] private bool allowFreeClickInManual = true;

        [Header("主按钮图标设置 (Main Button Sprites)")]
        [InspectorLabel("主按钮默认图标")]
        [Tooltip("主按钮默认（未选中/待激活）图标")]
        [SerializeField] private Sprite mainDefaultSprite;

        [InspectorLabel("主按钮选中图标")]
        [Tooltip("主按钮选中/已完成状态图标")]
        [SerializeField] private Sprite mainSelectedSprite;

        [Header("子按钮图标设置 (Sub Button Sprites)")]
        [InspectorLabel("子按钮默认图标")]
        [Tooltip("子按钮默认（未选中/待激活）图标")]
        [SerializeField] private Sprite subDefaultSprite;

        [InspectorLabel("子按钮选中图标")]
        [Tooltip("子按钮选中/已完成状态图标")]
        [SerializeField] private Sprite subSelectedSprite;

        [Header("层级结构 (Hierarchy Config)")]
        [InspectorLabel("主按钮分组列表")]
        [Tooltip("包含所有主按钮分组与其下属子按钮的层级列表")]
        [SerializeField] private List<MainButtonGroup> mainButtonGroups = new List<MainButtonGroup>();

        [Header("全局动画反馈 (Hover/Click Punch Scale)")]
        [InspectorLabel("开启悬停/按压缩放")]
        [Tooltip("是否开启悬停与点击时的缩放动画反馈")]
        [SerializeField] private bool enableScaleFeedback = true;

        [InspectorLabel("悬停缩放倍率")]
        [Tooltip("悬停在可点击按钮上时的缩放倍率")]
        [SerializeField] private float hoverScaleFactor = 1.1f;

        [InspectorLabel("按压缩放倍率")]
        [Tooltip("按压点击按钮时的缩放倍率（凹陷感）")]
        [SerializeField] private float clickScaleFactor = 0.9f;

        [InspectorLabel("缩放动画时长(秒)")]
        [Tooltip("缩放过渡动画的时长（单位：秒）")]
        [SerializeField] private float animationDuration = 0.1f;

        [Header("全局事件回调 (Global Callbacks)")]
        [InspectorLabel("模式切换事件")]
        [Tooltip("运行模式发生切换时调用的事件回调（传递新 OperationMode）")]
        public UnityEvent<OperationMode> onModeChanged;

        [InspectorLabel("主按钮切换事件")]
        [Tooltip("主按钮发生切换时调用的事件回调（传递主按钮索引 int）")]
        public UnityEvent<int> onMainButtonChanged;

        [InspectorLabel("子按钮完成事件")]
        [Tooltip("子按钮完成点击时调用的事件回调（传递主按钮索引 int, 子按钮索引 int）")]
        public UnityEvent<int, int> onSubButtonCompleted;

        [InspectorLabel("全盘完成事件")]
        [Tooltip("全盘所有序列节点均点击/播放完成时调用的事件回调")]
        public UnityEvent onSequenceCompleted;

        public List<MainButtonGroup> GetMainButtonGroups() => mainButtonGroups;

#if UNITY_EDITOR
        [ContextMenu("⚡ 一键自动索引下属子按钮 (Auto Index)")]
        public void AutoIndexSubButtons()
        {
            var groups = GetMainButtonGroups();
            if (groups == null || groups.Count == 0)
            {
                EditorUtility.DisplayDialog("提示", "主按钮分组列表为空！请先在 Inspector 中添加主按钮分组。", "确定");
                return;
            }

            Undo.RecordObject(this, "Auto Index Sub Buttons");

#if UNITY_2023_1_OR_NEWER
            ScrollRect[] allScrollViews = UnityEngine.Object.FindObjectsByType<ScrollRect>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#else
            ScrollRect[] allScrollViews = UnityEngine.Object.FindObjectsOfType<ScrollRect>(true);
#endif
            int totalMatchCount = 0;
            string[] suffixesToRemove = new string[] { "-btn", "_btn", "btn", "-Button", "_Button" };

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (group == null || group.mainButton == null) continue;

                string mainBtnName = group.mainButton.gameObject.name;
                string cleanKey = mainBtnName;
                foreach (var suffix in suffixesToRemove)
                {
                    cleanKey = cleanKey.Replace(suffix, "");
                }
                cleanKey = cleanKey.Trim();

                ScrollRect targetScrollView = null;
                foreach (var sv in allScrollViews)
                {
                    if (sv != null && sv.gameObject.name.Contains(cleanKey))
                    {
                        targetScrollView = sv;
                        break;
                    }
                }

                if (targetScrollView != null)
                {
                    Transform contentTrans = targetScrollView.content;
                    if (contentTrans == null)
                    {
                        contentTrans = targetScrollView.transform.Find("Viewport/Content");
                    }
                    if (contentTrans == null)
                    {
                        foreach (Transform child in targetScrollView.GetComponentsInChildren<Transform>(true))
                        {
                            if (child.name.Equals("Content"))
                            {
                                contentTrans = child;
                                break;
                            }
                        }
                    }

                    if (contentTrans != null)
                    {
                        List<Button> foundButtons = new List<Button>();
                        for (int c = 0; c < contentTrans.childCount; c++)
                        {
                            Transform child = contentTrans.GetChild(c);
                            if (child.TryGetComponent<Button>(out var btn))
                            {
                                foundButtons.Add(btn);
                            }
                        }

                        Dictionary<Button, SubButtonConfig> existingConfigs = new Dictionary<Button, SubButtonConfig>();
                        if (group.subButtons != null)
                        {
                            foreach (var cfg in group.subButtons)
                            {
                                if (cfg != null && cfg.button != null)
                                {
                                    existingConfigs[cfg.button] = cfg;
                                }
                            }
                        }

                        group.subButtons = new List<SubButtonConfig>();
                        foreach (var btn in foundButtons)
                        {
                            if (existingConfigs.TryGetValue(btn, out var oldCfg))
                            {
                                group.subButtons.Add(oldCfg);
                            }
                            else
                            {
                                var newCfg = new SubButtonConfig { button = btn };
                                group.subButtons.Add(newCfg);
                            }
                        }

                        totalMatchCount += foundButtons.Count;
                        Debug.Log($"[SequentialButtonManager Editor] 匹配成功: '{mainBtnName}' -> 自动填充 {foundButtons.Count} 个子按钮于 '{targetScrollView.name}'");
                    }
                    else
                    {
                        Debug.LogWarning($"[SequentialButtonManager Editor] 找到了 ScrollView '{targetScrollView.name}'，但未寻找到 Content 层级！");
                    }
                }
                else
                {
                    Debug.LogWarning($"[SequentialButtonManager Editor] 未能在场景中寻找到与 '{cleanKey}' 对应的 Scroll View！");
                }
            }

            EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
            EditorUtility.DisplayDialog("自动索引完成", $"共成功匹配并索引了 {totalMatchCount} 个子按钮！", "确定");
        }
#endif

        private int currentMainIndex = 0;
        private int currentSubIndex = -1;
        private bool isCurrentSubSequenceFinished = false;
        private bool isInitialized = false;

        private Coroutine autoPlayCoroutine;
        private bool isAutoPlaying = false;

        private readonly Dictionary<Button, SequentialButtonVisual> visualCache = new Dictionary<Button, SequentialButtonVisual>();

        private void Awake()
        {
            InitializeVisualsAndListeners();
        }

        private void Start()
        {
            ResetSequence();
            if (currentMode == OperationMode.AutoRun)
            {
                StartAutoPlay();
            }
        }

        private void OnDisable()
        {
            StopAutoPlay();
        }

        /// <summary>
        /// 初始化绑定事件与 Visual 组件（修复 Scale 为 0 的异常）
        /// </summary>
        private void InitializeVisualsAndListeners()
        {
            if (isInitialized) return;

            for (int m = 0; m < mainButtonGroups.Count; m++)
            {
                var group = mainButtonGroups[m];
                if (group == null) continue;

                // 绑定主按钮
                if (group.mainButton != null)
                {
                    int mainIdx = m;
                    RegisterButton(group.mainButton, () => OnMainButtonClicked(mainIdx));
                }

                // 绑定子按钮
                if (group.subButtons != null)
                {
                    for (int s = 0; s < group.subButtons.Count; s++)
                    {
                        var subConfig = group.subButtons[s];
                        if (subConfig == null || subConfig.button == null) continue;

                        int mainIdx = m;
                        int subIdx = s;
                        RegisterButton(subConfig.button, () => OnSubButtonClicked(mainIdx, subIdx));
                    }
                }
            }

            isInitialized = true;
        }

        /// <summary>
        /// 注册按钮事件并防范 Scale 为 0 的异常
        /// </summary>
        private void RegisterButton(Button btn, UnityAction clickAction)
        {
            if (btn == null) return;

            if (btn.transform.localScale.sqrMagnitude < 0.001f)
            {
                btn.transform.localScale = Vector3.one;
            }

            btn.onClick.AddListener(clickAction);

            if (enableScaleFeedback)
            {
                if (!btn.TryGetComponent<SequentialButtonVisual>(out var visual))
                {
                    visual = btn.gameObject.AddComponent<SequentialButtonVisual>();
                }
                visual.SetupAnimationParams(hoverScaleFactor, clickScaleFactor, animationDuration);
                visual.EnsureValidScale();
                visualCache[btn] = visual;
            }
        }

        public void SetOperationMode(OperationMode mode)
        {
            if (currentMode == mode && isInitialized) return;

            currentMode = mode;
            onModeChanged?.Invoke(currentMode);

            if (currentMode == OperationMode.AutoRun)
            {
                StartAutoPlay();
            }
            else
            {
                StopAutoPlay();
                UpdateAllButtonStates();
            }
        }

        public void SwitchToManualMode() => SetOperationMode(OperationMode.ManualStep);
        public void SwitchToAutoRunMode() => SetOperationMode(OperationMode.AutoRun);

        public void StartAutoPlay()
        {
            StopAutoPlay();
            isAutoPlaying = true;
            autoPlayCoroutine = StartCoroutine(AutoPlayRoutine());
        }

        public void StopAutoPlay()
        {
            if (autoPlayCoroutine != null)
            {
                StopCoroutine(autoPlayCoroutine);
                autoPlayCoroutine = null;
            }
            isAutoPlaying = false;
        }

        /// <summary>
        /// 自动播放协程：深度修复 UGUI TextMeshPro 延迟渲染死锁与帧末强制 Rebuild
        /// </summary>
        private IEnumerator AutoPlayRoutine()
        {
            while (isAutoPlaying)
            {
                if (mainButtonGroups.Count == 0) yield break;

                if (currentMainIndex >= mainButtonGroups.Count - 1 && isCurrentSubSequenceFinished)
                {
                    ResetSequence();
                    yield return new WaitForSecondsRealtime(0.5f);
                }

                while (currentMainIndex < mainButtonGroups.Count)
                {
                    var group = mainButtonGroups[currentMainIndex];

                    if (currentSubIndex == -1)
                    {
                        ExecuteMainButtonStep(currentMainIndex);

                        yield return new WaitForEndOfFrame();
                        yield return null;

                        TryForceRebuildGroupScrollView(group);

                        yield return new WaitForSecondsRealtime(0.3f);
                    }

                    if (group.subButtons != null && group.subButtons.Count > 0 && !isCurrentSubSequenceFinished)
                    {
                        int nextSubIndex = currentSubIndex + 1;
                        if (nextSubIndex < group.subButtons.Count)
                        {
                            ExecuteSubButtonStep(currentMainIndex, nextSubIndex);
                            var subConfig = group.subButtons[nextSubIndex];

                            float waitTime = subConfig.GetTotalStepDuration();
                            yield return new WaitForSecondsRealtime(waitTime);
                        }
                    }
                    else
                    {
                        int nextMainIndex = currentMainIndex + 1;
                        if (nextMainIndex < mainButtonGroups.Count)
                        {
                            ExecuteMainButtonStep(nextMainIndex);

                            yield return new WaitForEndOfFrame();
                            yield return null;
                            TryForceRebuildGroupScrollView(mainButtonGroups[nextMainIndex]);

                            yield return new WaitForSecondsRealtime(0.5f);
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                onSequenceCompleted?.Invoke();
                yield return new WaitForSecondsRealtime(1.0f);
                break;
            }

            isAutoPlaying = false;
        }

        /// <summary>
        /// 尝试定位 ScrollRect 并对其及其 Content 智能矫正锚点 + 强刷新布局
        /// </summary>
        private void TryForceRebuildGroupScrollView(MainButtonGroup group)
        {
            if (group == null) return;

            ScrollRect scrollRect = null;

            if (group.subButtons != null && group.subButtons.Count > 0)
            {
                for (int i = 0; i < group.subButtons.Count; i++)
                {
                    if (group.subButtons[i]?.button != null)
                    {
                        scrollRect = group.subButtons[i].button.GetComponentInParent<ScrollRect>(true);
                        if (scrollRect != null) break;
                    }
                }
            }

            if (scrollRect == null && group.mainButton != null)
            {
                scrollRect = group.mainButton.GetComponentInParent<ScrollRect>(true);
            }

            if (scrollRect != null)
            {
                ForceRebuildLayoutRecursive(scrollRect.GetComponent<RectTransform>());
            }
        }

        /// <summary>
        /// 深度递归刷新 UGUI 布局（先刷新 TMP 字体尺寸，再自下而上强重建 LayoutGroup）
        /// </summary>
        public static void ForceRebuildLayoutRecursive(RectTransform rootRect)
        {
            if (rootRect == null) return;

            TMP_Text[] tmps = rootRect.GetComponentsInChildren<TMP_Text>(true);
            foreach (var tmp in tmps)
            {
                if (tmp != null)
                {
                    tmp.ForceMeshUpdate();
                }
            }

            Canvas.ForceUpdateCanvases();

            ContentSizeFitter[] fitters = rootRect.GetComponentsInChildren<ContentSizeFitter>(true);
            for (int i = fitters.Length - 1; i >= 0; i--)
            {
                if (fitters[i] != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(fitters[i].GetComponent<RectTransform>());
                }
            }

            LayoutGroup[] layoutGroups = rootRect.GetComponentsInChildren<LayoutGroup>(true);
            for (int i = layoutGroups.Length - 1; i >= 0; i--)
            {
                if (layoutGroups[i] != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(layoutGroups[i].GetComponent<RectTransform>());
                }
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(rootRect);
        }

        private void ExecuteMainButtonStep(int mainIndex)
        {
            if (mainIndex < 0 || mainIndex >= mainButtonGroups.Count) return;

            currentMainIndex = mainIndex;
            currentSubIndex = -1;

            var currentGroup = mainButtonGroups[currentMainIndex];

            // 切换主按钮时，自动定位并渲染当前主按钮下第一个子按钮动画的第一帧姿态
            ApplyFirstSubButtonFirstFrame(currentGroup);

            bool hasSub = currentGroup.subButtons != null && currentGroup.subButtons.Count > 0;
            isCurrentSubSequenceFinished = !hasSub;

            if (currentGroup.mainButton != null)
            {
                TriggerClickVisual(currentGroup.mainButton);

                // 直接安全调用挂载在主按钮上的 CodeButtonPrefab 逻辑，避免递归触发导致 StackOverflow
                if (currentGroup.mainButton.TryGetComponent<CodeButtonPrefab>(out var codeBtn))
                {
                    codeBtn.OnButtonClicked();
                }
            }

            currentGroup.onMainButtonClicked?.Invoke();
            onMainButtonChanged?.Invoke(currentMainIndex);

            UpdateAllButtonStates();
        }

        /// <summary>
        /// 将动画渲染并固定在指定主按钮分组中第一个子按钮动画的第一帧（0f）
        /// </summary>
        private void ApplyFirstSubButtonFirstFrame(MainButtonGroup group)
        {
            if (group == null || group.subButtons == null || group.subButtons.Count == 0) return;

            var firstSub = group.subButtons[0];
            if (firstSub != null && firstSub.enableAnimation)
            {
                if (firstSub.targetAnimator != null && !string.IsNullOrEmpty(firstSub.animStateName))
                {
                    firstSub.targetAnimator.Play(firstSub.animStateName, 0, 0f);
                    firstSub.targetAnimator.Update(0f);
                }
                if (firstSub.secAnimator != null && !string.IsNullOrEmpty(firstSub.secAnimStateName))
                {
                    firstSub.secAnimator.Play(firstSub.secAnimStateName, 0, 0f);
                    firstSub.secAnimator.Update(0f);
                }
            }
        }

        private void ExecuteSubButtonStep(int mainIndex, int subIndex)
        {
            if (mainIndex < 0 || mainIndex >= mainButtonGroups.Count) return;

            var currentGroup = mainButtonGroups[mainIndex];
            if (subIndex < 0 || subIndex >= currentGroup.subButtons.Count) return;

            currentMainIndex = mainIndex;
            currentSubIndex = subIndex;

            var subConfig = currentGroup.subButtons[subIndex];

            if (subConfig.button != null)
            {
                TriggerClickVisual(subConfig.button);

                // 安全调用挂载在子按钮上的 CodeButtonPrefab 逻辑，避免递归触发引发堆栈溢出
                if (subConfig.button.TryGetComponent<CodeButtonPrefab>(out var codeBtn))
                {
                    codeBtn.OnButtonClicked();
                }
            }

            if (subConfig.enableAnimation)
            {
                if (subConfig.targetAnimator != null && !string.IsNullOrEmpty(subConfig.animStateName))
                {
                    subConfig.targetAnimator.Play(subConfig.animStateName, 0, 0f);
                }
                if (subConfig.secAnimator != null && !string.IsNullOrEmpty(subConfig.secAnimStateName))
                {
                    subConfig.secAnimator.Play(subConfig.secAnimStateName, 0, 0f);
                }
            }

            subConfig.onClicked?.Invoke();
            onSubButtonCompleted?.Invoke(mainIndex, subIndex);

            if (currentSubIndex >= currentGroup.subButtons.Count - 1)
            {
                isCurrentSubSequenceFinished = true;
            }

            UpdateAllButtonStates();
        }

        /// <summary>
        /// 停止并重置所有子按钮绑定的 Animator 动画，使其恢复到默认初始姿态
        /// </summary>
        public void StopAllSubAnimations()
        {
            if (mainButtonGroups == null) return;

            HashSet<Animator> animatorsToReset = new HashSet<Animator>();

            // 收集所有子按钮配置中关联的 Animator 引用（去重）
            foreach (var group in mainButtonGroups)
            {
                if (group == null || group.subButtons == null) continue;
                foreach (var sub in group.subButtons)
                {
                    if (sub == null) continue;
                    if (sub.targetAnimator != null) animatorsToReset.Add(sub.targetAnimator);
                    if (sub.secAnimator != null) animatorsToReset.Add(sub.secAnimator);
                }
            }

            // 强制重置 Animator 状态并刷新姿态
            foreach (var anim in animatorsToReset)
            {
                if (anim != null && anim.gameObject.activeInHierarchy && anim.enabled)
                {
                    anim.Rebind();
                    anim.Update(0f);
                }
            }
        }

        private void OnMainButtonClicked(int mainIndex)
        {
            if (currentMode == OperationMode.AutoRun) return;

            if (allowFreeClickInManual)
            {
                ExecuteMainButtonStep(mainIndex);
            }
            else
            {
                if (mainIndex == currentMainIndex + 1 && isCurrentSubSequenceFinished)
                {
                    ExecuteMainButtonStep(mainIndex);
                    CheckOverallCompletion();
                }
            }
        }

        private void OnSubButtonClicked(int mainIndex, int subIndex)
        {
            if (currentMode == OperationMode.AutoRun) return;

            if (allowFreeClickInManual)
            {
                ExecuteSubButtonStep(mainIndex, subIndex);
            }
            else
            {
                if (mainIndex == currentMainIndex && subIndex == currentSubIndex + 1)
                {
                    ExecuteSubButtonStep(mainIndex, subIndex);
                    CheckOverallCompletion();
                }
            }
        }

        private void CheckOverallCompletion()
        {
            bool isLastMain = (currentMainIndex == mainButtonGroups.Count - 1);
            if (isLastMain && isCurrentSubSequenceFinished)
            {
                onSequenceCompleted?.Invoke();
            }
        }

        public void ResetSequence()
        {
            if (!isInitialized) InitializeVisualsAndListeners();

            currentMainIndex = 0;
            currentSubIndex = -1;
            isCurrentSubSequenceFinished = false;

            if (mainButtonGroups.Count > 0)
            {
                var firstGroup = mainButtonGroups[0];
                bool hasSubButtons = firstGroup.subButtons != null && firstGroup.subButtons.Count > 0;
                isCurrentSubSequenceFinished = !hasSubButtons;
            }

            UpdateAllButtonStates();
        }

        private void UpdateAllButtonStates()
        {
            for (int m = 0; m < mainButtonGroups.Count; m++)
            {
                var group = mainButtonGroups[m];
                if (group == null) continue;

                bool isCurrentMain = (m == currentMainIndex);
                bool isNextMainUnlocked = (m == currentMainIndex + 1 && isCurrentSubSequenceFinished);

                bool mainInteractable = allowFreeClickInManual || isNextMainUnlocked;

                if (group.mainButton != null)
                {
                    if (isCurrentMain)
                        SetButtonAppearance(group.mainButton, mainSelectedSprite, allowFreeClickInManual);
                    else
                        SetButtonAppearance(group.mainButton, mainDefaultSprite, mainInteractable);
                }

                if (group.subButtons != null)
                {
                    for (int s = 0; s < group.subButtons.Count; s++)
                    {
                        var subConfig = group.subButtons[s];
                        if (subConfig == null || subConfig.button == null) continue;

                        bool isSelectedSub = (isCurrentMain && s == currentSubIndex);
                        bool isNextSubUnlocked = (isCurrentMain && s == currentSubIndex + 1);

                        bool subInteractable = allowFreeClickInManual || isNextSubUnlocked;

                        if (isSelectedSub)
                            SetButtonAppearance(subConfig.button, subSelectedSprite, allowFreeClickInManual);
                        else
                            SetButtonAppearance(subConfig.button, subDefaultSprite, subInteractable);
                    }
                }
            }
        }

        private void SetButtonAppearance(Button btn, Sprite sprite, bool interactable)
        {
            if (btn == null) return;

            if (btn.transform.localScale.sqrMagnitude < 0.001f)
            {
                btn.transform.localScale = Vector3.one;
            }

            if (btn.image != null && sprite != null)
            {
                btn.image.sprite = sprite;
            }

            btn.interactable = (currentMode == OperationMode.AutoRun) ? false : interactable;

            if (visualCache.TryGetValue(btn, out var visual))
            {
                visual.EnsureValidScale();
                if (!btn.interactable)
                {
                    visual.ForceResetScale();
                }
            }
        }

        private void TriggerClickVisual(Button btn)
        {
            if (btn != null && visualCache.TryGetValue(btn, out var visual))
            {
                visual.EnsureValidScale();
                visual.PlayClickAnimation();
            }
        }
    }

    /// <summary>
    /// UI 按压与悬停视觉组件 (包含 Scale 为 0 的自动修复)
    /// </summary>
    public class SequentialButtonVisual : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private Button button;
        private Vector3 originalScale = Vector3.one;
        private float hoverFactor = 1.1f;
        private float clickFactor = 0.9f;
        private float duration = 0.1f;

        private Coroutine activeCoroutine;
        private bool isHovered = false;

        private void Awake()
        {
            button = GetComponent<Button>();
            EnsureValidScale();
        }

        private void OnEnable()
        {
            EnsureValidScale();
        }

        private void OnDisable()
        {
            ForceResetScale();
        }

        public void EnsureValidScale()
        {
            if (transform.localScale.sqrMagnitude < 0.001f)
            {
                transform.localScale = Vector3.one;
            }
            if (originalScale.sqrMagnitude < 0.001f)
            {
                originalScale = Vector3.one;
            }
        }

        public void SetupAnimationParams(float hoverScale, float clickScale, float animDuration)
        {
            hoverFactor = hoverScale;
            clickFactor = clickScale;
            duration = animDuration;
            EnsureValidScale();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            isHovered = true;
            StartScaleAnimation(originalScale * hoverFactor);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            isHovered = false;
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            StartScaleAnimation(originalScale);
        }

        public void PlayClickAnimation()
        {
            EnsureValidScale();
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ClickPunchRoutine());
        }

        public void ForceResetScale()
        {
            if (activeCoroutine != null)
            {
                StopCoroutine(activeCoroutine);
                activeCoroutine = null;
            }
            isHovered = false;
            EnsureValidScale();
            transform.localScale = originalScale;
        }

        private void StartScaleAnimation(Vector3 targetScale)
        {
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ScaleRoutine(targetScale, duration));
        }

        private IEnumerator ScaleRoutine(Vector3 targetScale, float animDuration)
        {
            Vector3 startScale = transform.localScale;
            float elapsed = 0f;

            while (elapsed < animDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / animDuration);
                transform.localScale = Vector3.Lerp(startScale, targetScale, t);
                yield return null;
            }

            transform.localScale = targetScale;
            activeCoroutine = null;
        }

        private IEnumerator ClickPunchRoutine()
        {
            EnsureValidScale();
            Vector3 pressedScale = originalScale * clickFactor;
            float halfDuration = duration * 0.5f;

            Vector3 startScale = transform.localScale;
            float elapsed = 0f;
            while (elapsed < halfDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                transform.localScale = Vector3.Lerp(startScale, pressedScale, elapsed / halfDuration);
                yield return null;
            }
            transform.localScale = pressedScale;

            bool canInteract = button != null && button.interactable;
            Vector3 targetEndScale = (canInteract && isHovered) ? (originalScale * hoverFactor) : originalScale;

            elapsed = 0f;
            while (elapsed < halfDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                transform.localScale = Vector3.Lerp(pressedScale, targetEndScale, elapsed / halfDuration);
                yield return null;
            }
            transform.localScale = targetEndScale;
            activeCoroutine = null;
        }
    }
}