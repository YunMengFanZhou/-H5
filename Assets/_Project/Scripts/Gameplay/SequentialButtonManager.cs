using System;
using System.Collections;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static UnityEngine.GraphicsBuffer;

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

            SequentialButtonManager manager = (SequentialButtonManager)target;

            // 1. 将绿色大按钮置顶放置在 Inspector 最上方，防止被下方的长列表盖住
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

            // 2. 绘制原生 Inspector 视图
            DrawDefaultInspector();

            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>
        /// Unity 顶部菜单栏快捷快捷入口: Tools -> ⚡ 一键自动索引下属子按钮
        /// </summary>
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

        [Header("点击反馈事件 (Click Event Callback)")]
        [InspectorLabel("点击回调事件 (On Clicked)")]
        [Tooltip("该特定子按钮被点击/激活时调用的事件回调")]
        public UnityEvent onClicked;

        /// <summary>
        /// 获取当前按钮的总过渡时间（动画时长 + 额外过渡时间）
        /// </summary>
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

            // 完整过渡时间 = 动画时长 + 额外延迟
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

        [Header("图标设置 (Sprite Configuration)")]
        [InspectorLabel("默认图标")]
        [Tooltip("默认（未选中/待激活）图标")]
        [SerializeField] private Sprite defaultSprite;

        [InspectorLabel("选中图标")]
        [Tooltip("选中/已完成状态图标")]
        [SerializeField] private Sprite selectedSprite;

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

        // 供 Editor 使用的获取接口
        public List<MainButtonGroup> GetMainButtonGroups() => mainButtonGroups;

#if UNITY_EDITOR
        /// <summary>
        /// 核心自动索引匹配算法（同时支持组件右键 ContextMenu 菜单触发与按钮触发）
        /// </summary>
        [ContextMenu("⚡ 一键自动索引下属子按钮 (Auto Index)")]
        public void AutoIndexSubButtons()
        {
            var groups = GetMainButtonGroups();
            if (groups == null || groups.Count == 0)
            {
                UnityEditor.EditorUtility.DisplayDialog("提示", "主按钮分组列表为空！请先在 Inspector 中添加主按钮分组。", "确定");
                return;
            }

            // 注册 Undo 操作，方便 Ctrl+Z 撤销
            UnityEditor.Undo.RecordObject(this, "Auto Index Sub Buttons");

            // 兼容 Unity 新旧 API 获取场景中的所有 GameObject (解决 FindObjectsOfType 弃用警告)
#if UNITY_2023_1_OR_NEWER
            GameObject[] allObjects = UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#else
            GameObject[] allObjects = UnityEngine.Object.FindObjectsOfType<GameObject>(true);
#endif
            int totalMatchCount = 0;

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (group == null || group.mainButton == null) continue;

                string mainBtnName = group.mainButton.gameObject.name;
                // 提取关键词：例如 "钻中心孔-btn" 提取出 "钻中心孔"
                string cleanKey = mainBtnName.Replace("-btn", "").Replace("_btn", "").Replace("btn", "").Trim();

                // 寻找名字包含关键词 + Scroll View 的物体
                GameObject targetScrollView = null;
                foreach (var obj in allObjects)
                {
                    if (obj != null && obj.name.Contains(cleanKey) && (obj.name.Contains("Scroll View") || obj.name.Contains("Scroll")))
                    {
                        targetScrollView = obj;
                        break;
                    }
                }

                if (targetScrollView != null)
                {
                    // 优先寻找 Viewport/Content
                    Transform contentTrans = targetScrollView.transform.Find("Viewport/Content");
                    if (contentTrans == null)
                    {
                        // 备用寻找模式：直接找名为 Content 的子物体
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
                        // 提取 Content 下所有的直属 Button（排除 Scrollbar 等其他组件）
                        List<Button> foundButtons = new List<Button>();
                        for (int c = 0; c < contentTrans.childCount; c++)
                        {
                            Transform child = contentTrans.GetChild(c);
                            if (child.TryGetComponent<Button>(out var btn))
                            {
                                foundButtons.Add(btn);
                            }
                        }

                        // 保留已有的配置（避免覆盖用户已设置的动画/事件），同时追加新找到的按钮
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
                                var newCfg = new SubButtonConfig();
                                newCfg.button = btn;
                                group.subButtons.Add(newCfg);
                            }
                        }

                        totalMatchCount += foundButtons.Count;
                        Debug.Log($"[SequentialButtonManager Editor] 匹配成功: '{mainBtnName}' -> 自动填充 {foundButtons.Count} 个子按钮于 '{targetScrollView.name}'");
                    }
                    else
                    {
                        Debug.LogWarning($"[SequentialButtonManager Editor] 找到了 ScrollView '{targetScrollView.name}'，但未在其下寻找到 Viewport/Content 层级！");
                    }
                }
                else
                {
                    Debug.LogWarning($"[SequentialButtonManager Editor] 未能在场景中寻找到与 '{cleanKey}' 对应的 Scroll View！");
                }
            }

            // 标记场景修改，确保 Unity 会保存配置
            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);

            UnityEditor.EditorUtility.DisplayDialog("自动索引完成", $"共成功匹配并索引了 {totalMatchCount} 个子按钮！", "确定");
        }
#endif

        // 内部状态指针
        private int currentMainIndex = 0;
        private int currentSubIndex = -1;
        private bool isCurrentSubSequenceFinished = false;
        private bool isInitialized = false;

        // 自动播放协程句柄
        private Coroutine autoPlayCoroutine;
        private bool isAutoPlaying = false;

        // Visual 动画缓存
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
        /// 仅在初始化时绑定一次监听器与视觉组件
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

        private void RegisterButton(Button btn, UnityAction clickAction)
        {
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(clickAction);

            if (enableScaleFeedback)
            {
                if (!btn.TryGetComponent<SequentialButtonVisual>(out var visual))
                {
                    visual = btn.gameObject.AddComponent<SequentialButtonVisual>();
                }
                visual.SetupAnimationParams(hoverScaleFactor, clickScaleFactor, animationDuration);
                visualCache[btn] = visual;
            }
        }

        /// <summary>
        /// 切换当前操作模式（自动运行 / 手动单步）
        /// </summary>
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

        /// <summary>
        /// 开启自动运行流程
        /// </summary>
        public void StartAutoPlay()
        {
            StopAutoPlay();
            isAutoPlaying = true;
            autoPlayCoroutine = StartCoroutine(AutoPlayRoutine());
        }

        /// <summary>
        /// 停止自动运行流程
        /// </summary>
        public void StopAutoPlay()
        {
            if (autoPlayCoroutine != null)
            {
                StopCoroutine(autoPlayCoroutine);
                autoPlayCoroutine = null;
            }
            isAutoPlaying = false;
        }

        private IEnumerator AutoPlayRoutine()
        {
            while (isAutoPlaying)
            {
                // 若处于结束状态，重置回初始点
                if (currentMainIndex >= mainButtonGroups.Count - 1 && isCurrentSubSequenceFinished)
                {
                    ResetSequence();
                    yield return new WaitForSecondsRealtime(0.5f);
                }

                while (currentMainIndex < mainButtonGroups.Count)
                {
                    var group = mainButtonGroups[currentMainIndex];

                    // 1. 如果有子按钮且尚未全部完成，顺序播放子按钮
                    if (group.subButtons != null && group.subButtons.Count > 0 && !isCurrentSubSequenceFinished)
                    {
                        int nextSubIndex = currentSubIndex + 1;
                        if (nextSubIndex < group.subButtons.Count)
                        {
                            ExecuteSubButtonStep(currentMainIndex, nextSubIndex);
                            var subConfig = group.subButtons[nextSubIndex];

                            // 根据过渡时长（动画时长 + 额外延迟）等待
                            float waitTime = subConfig.GetTotalStepDuration();
                            yield return new WaitForSecondsRealtime(waitTime);
                        }
                    }
                    else
                    {
                        // 2. 无子按钮或子按钮已完成，移动到下一个主按钮
                        int nextMainIndex = currentMainIndex + 1;
                        if (nextMainIndex < mainButtonGroups.Count)
                        {
                            ExecuteMainButtonStep(nextMainIndex);
                            yield return new WaitForSecondsRealtime(0.5f);
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                // 完成全盘序列
                onSequenceCompleted?.Invoke();
                yield return new WaitForSecondsRealtime(1.0f);

                // 若非循环模式，停止自动播放
                break;
            }

            isAutoPlaying = false;
        }

        private void ExecuteMainButtonStep(int mainIndex)
        {
            currentMainIndex = mainIndex;
            currentSubIndex = -1;

            var currentGroup = mainButtonGroups[currentMainIndex];
            bool hasSub = currentGroup.subButtons != null && currentGroup.subButtons.Count > 0;
            isCurrentSubSequenceFinished = !hasSub;

            // 触发点击视觉与组内事件
            if (currentGroup.mainButton != null)
            {
                TriggerClickVisual(currentGroup.mainButton);
            }
            currentGroup.onMainButtonClicked?.Invoke();
            onMainButtonChanged?.Invoke(currentMainIndex);

            UpdateAllButtonStates();
        }

        private void ExecuteSubButtonStep(int mainIndex, int subIndex)
        {
            currentMainIndex = mainIndex;
            currentSubIndex = subIndex;

            var currentGroup = mainButtonGroups[mainIndex];
            var subConfig = currentGroup.subButtons[subIndex];

            // 触发按钮本身的缩放反馈
            if (subConfig.button != null)
            {
                TriggerClickVisual(subConfig.button);
            }

            // 触发自定义动画（若开启，调用 Animator.Play）
            if (subConfig.enableAnimation)
            {
                if (subConfig.targetAnimator != null && !string.IsNullOrEmpty(subConfig.animStateName))
                {
                    // 参数 0 为基础层(Base Layer)，0f 代表重头开始播放动画
                    subConfig.targetAnimator.Play(subConfig.animStateName, 0, 0f);
                }
            }

            // 触发独有事件与系统事件
            subConfig.onClicked?.Invoke();
            onSubButtonCompleted?.Invoke(mainIndex, subIndex);

            // 标记子序列进度
            if (currentSubIndex >= currentGroup.subButtons.Count - 1)
            {
                isCurrentSubSequenceFinished = true;
            }

            UpdateAllButtonStates();
        }

        private void OnMainButtonClicked(int mainIndex)
        {
            if (currentMode == OperationMode.AutoRun) return; // 自动运行模式下屏蔽直接交互

            if (allowFreeClickInManual)
            {
                // 自由单步模式：允许自由跳跃选择主按钮
                ExecuteMainButtonStep(mainIndex);
            }
            else
            {
                // 严格顺序模式
                if (mainIndex == currentMainIndex + 1 && isCurrentSubSequenceFinished)
                {
                    ExecuteMainButtonStep(mainIndex);
                    CheckOverallCompletion();
                }
            }
        }

        private void OnSubButtonClicked(int mainIndex, int subIndex)
        {
            if (currentMode == OperationMode.AutoRun) return; // 自动运行模式下屏蔽直接交互

            if (allowFreeClickInManual)
            {
                // 自由单步模式：直接执行该子按钮的对应逻辑与动画
                ExecuteSubButtonStep(mainIndex, subIndex);
            }
            else
            {
                // 严格顺序模式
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

        /// <summary>
        /// 重置序列状态
        /// </summary>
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

        /// <summary>
        /// 全局 UI 外观与交互状态刷新
        /// </summary>
        private void UpdateAllButtonStates()
        {
            for (int m = 0; m < mainButtonGroups.Count; m++)
            {
                var group = mainButtonGroups[m];
                if (group == null) continue;

                bool isCurrentMain = (m == currentMainIndex);
                bool isNextMainUnlocked = (m == currentMainIndex + 1 && isCurrentSubSequenceFinished);

                // 自由模式下允许全量交互，否则按顺序限制
                bool mainInteractable = allowFreeClickInManual || isNextMainUnlocked;

                // 1. 主按钮更新
                if (group.mainButton != null)
                {
                    if (isCurrentMain)
                        SetButtonAppearance(group.mainButton, selectedSprite, allowFreeClickInManual);
                    else
                        SetButtonAppearance(group.mainButton, defaultSprite, mainInteractable);
                }

                // 2. 子按钮更新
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
                            SetButtonAppearance(subConfig.button, selectedSprite, allowFreeClickInManual);
                        else
                            SetButtonAppearance(subConfig.button, defaultSprite, subInteractable);
                    }
                }
            }
        }

        private void SetButtonAppearance(Button btn, Sprite sprite, bool interactable)
        {
            if (btn == null) return;

            if (btn.image != null && sprite != null)
            {
                btn.image.sprite = sprite;
            }

            // 自动运行模式下整体关闭点击交互，由系统掌控
            btn.interactable = (currentMode == OperationMode.AutoRun) ? false : interactable;

            if (!interactable && visualCache.TryGetValue(btn, out var visual))
            {
                visual.ForceResetScale();
            }
        }

        private void TriggerClickVisual(Button btn)
        {
            if (btn != null && visualCache.TryGetValue(btn, out var visual))
            {
                visual.PlayClickAnimation();
            }
        }
    }

    /// <summary>
    /// UI 按压与悬停视觉组件 (与主逻辑解耦)
    /// </summary>
    public class SequentialButtonVisual : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private Button button;
        private Vector3 originalScale;
        private float hoverFactor = 1.1f;
        private float clickFactor = 0.9f;
        private float duration = 0.1f;

        private Coroutine activeCoroutine;
        private bool isHovered = false;

        private void Awake()
        {
            button = GetComponent<Button>();
            originalScale = transform.localScale;
        }

        public void SetupAnimationParams(float hoverScale, float clickScale, float animDuration)
        {
            hoverFactor = hoverScale;
            clickFactor = clickScale;
            duration = animDuration;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (button != null && !button.interactable) return;
            isHovered = true;
            StartScaleAnimation(originalScale * hoverFactor);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            isHovered = false;
            if (button != null && !button.interactable) return;
            StartScaleAnimation(originalScale);
        }

        public void PlayClickAnimation()
        {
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