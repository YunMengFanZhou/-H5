using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using TMPro;

#if UNITY_EDITOR
using UnityEditor;
#endif

// ============================================================================
// SequentialButtonManager —— 树状分层按钮序列管理器（本系统的"大脑"/状态机）
// ----------------------------------------------------------------------------
// 【模块结构】与同目录的三个文件配合工作（本文件只含管理器本体）：
//   SequentialButtonConfig.cs  —— 数据契约：MainButtonGroup / SubButtonConfig /
//                                OperationMode / InspectorLabelAttribute
//   SequentialButtonVisual.cs —— 表现层：按钮悬停/按压的缩放动画（运行时动态挂载）
//   Editor/SequentialButtonManagerEditor.cs —— 编辑器扩展：自定义 Inspector 与
//                                一键自动索引按钮
//
// 【组织模型】两级树：
//   mainButtonGroups（工序列表，本场景 11 个工序）
//     └── subButtons（每道工序下的步骤按钮，共 86 个步骤）
//   主按钮 = 顶部工序标签；子按钮 = 该工序要依次点击的加工步骤。
//
// 【两种运行模式】
//   ManualStep 手动单步 —— 用户自由点击；allowFreeClickInManual=false 时
//                          变成"严格顺序"：只能点当前组的下一个，逐步解锁
//   AutoRun    自动运行 —— 协程按每步动画时长自动推进全流程（演示模式）
//
// 【与其他系统的协作】
//   * CodeButtonPrefab：挂子按钮上的说明文字更新组件。管理器注册点击时
//     通过 SetSequenceOwner 接管它——此后按钮的直点路径被抑制，说明文字
//     由管理器统一驱动，避免"点击一次、文本更新两次"。
//   * SmoothAxisRotator：ResetSequence 时借助它复位模型初始姿态。
//   * SubButtonConfig.targetAnimator/secAnimator：每步对应的演示动画。
//
// 【事件出口】（供场景里其他逻辑挂接，全部可在 Inspector 里绑定）
//   onModeChanged / onMainButtonChanged / onSubButtonCompleted / onSequenceCompleted
//
// 【健壮性设计】
//   * autoPlayVersion 版本号守卫：切换/停止自动播放后，旧协程即使仍在
//     yield 中也会因版本不匹配而自杀，杜绝"幽灵协程"继续推进步骤。
//   * remainingStepDuration：手动→自动接续时等待当前动画播完，避免动画
//     被下一步立刻打断。
//   * Scale=0 自愈：历史上出现过按钮 Scale 被动画打成 0 的 bug，注册与
//     刷新外观时都会检测并复原。
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// 树状分层按钮管理器（支持自动运行与自由手动单步模式）
    /// </summary>
    [DisallowMultipleComponent]
    public class SequentialButtonManager : MonoBehaviour
    {
        // ============================ Inspector 配置区 ============================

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
        // 以下四项是传给 SequentialButtonVisual 的全局缩放参数（悬停/按压反馈）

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

        /// <summary>暴露分组配置给外部工具（编辑器索引、回归测试脚本等）只读使用</summary>
        public List<MainButtonGroup> GetMainButtonGroups() => mainButtonGroups;

#if UNITY_EDITOR
        // ========================================================================
        // 编辑器工具：一键自动索引下属子按钮
        // ------------------------------------------------------------------------
        // 约定：主按钮名去掉 -btn/_btn/btn/-Button/_Button 等后缀后得到"工序关键词"，
        // 场景里名字包含该关键词的 ScrollView 即为它的子按钮容器；其 Content 下的
        // 全部 Button 会被收集为该组的 subButtons。
        // 已配置过的按钮（带动画/事件等）会按 Button 引用保留原 SubButtonConfig，
        // 重新索引不会丢配置；新增的按钮以空白配置加入。
        // 入口：Inspector 绿色大按钮 / 组件右键菜单 / Tools 菜单（后两者见 Editor 目录）。
        // ========================================================================
        [ContextMenu("⚡ 一键自动索引下属子按钮 (Auto Index)")]
        public void AutoIndexSubButtons()
        {
            var groups = GetMainButtonGroups();
            if (groups == null || groups.Count == 0)
            {
                EditorUtility.DisplayDialog("提示", "主按钮分组列表为空！请先在 Inspector 中添加主按钮分组。", "确定");
                return;
            }

            // 登记撤销：改坏了可以直接 Ctrl+Z 回滚
            Undo.RecordObject(this, "Auto Index Sub Buttons");

#if UNITY_2023_1_OR_NEWER
            ScrollRect[] allScrollViews = UnityEngine.Object.FindObjectsByType<ScrollRect>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#else
            ScrollRect[] allScrollViews = UnityEngine.Object.FindObjectsOfType<ScrollRect>(true);
#endif

            int totalMatchCount = 0;
            // 主按钮名 → 工序关键词 的后缀清洗表
            string[] suffixesToRemove = new string[] { "-btn", "_btn", "btn", "-Button", "_Button" };

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (group == null || group.mainButton == null) continue;

                // 1) 主按钮名去后缀 → 工序关键词
                string mainBtnName = group.mainButton.gameObject.name;
                string cleanKey = mainBtnName;
                foreach (var suffix in suffixesToRemove)
                {
                    cleanKey = cleanKey.Replace(suffix, "");
                }
                cleanKey = cleanKey.Trim();

                // 2) 名字包含关键词的 ScrollView 即为目标容器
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
                    // 3) 定位 Content：优先 ScrollView.content 引用，
                    //    其次约定路径 Viewport/Content，最后全子树找名为 Content 的节点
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
                        // 4) 收集 Content 直属子物体上的全部 Button
                        List<Button> foundButtons = new List<Button>();
                        for (int c = 0; c < contentTrans.childCount; c++)
                        {
                            Transform child = contentTrans.GetChild(c);
                            if (child.TryGetComponent<Button>(out var btn))
                            {
                                foundButtons.Add(btn);
                            }
                        }

                        // 5) 保留旧配置：以 Button 引用为键做映射，重新索引不丢动画/事件配置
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

                        // 6) 重建列表：旧按钮带原配置，新按钮给空白配置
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

            // 7) 标脏场景，提示保存；弹窗汇报索引结果
            EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
            EditorUtility.DisplayDialog("自动索引完成", $"共成功匹配并索引了 {totalMatchCount} 个子按钮！", "确定");
        }
#endif

        // ============================ 运行时状态区 ============================

        // —— 序列推进状态 ——
        /// <summary>
        /// 当前工序索引（0 起）
        /// </summary>
        private int currentMainIndex = 0;                        // 当前工序索引（0 起）
        /// <summary>
        /// 当前步骤索引；-1 表示工序刚激活、还没点任何步骤
        /// </summary>
        private int currentSubIndex = -1;                        // 当前步骤索引；-1 表示工序刚激活、还没点任何步骤
        /// <summary>
        /// 当前工序的步骤是否全部完成
        /// </summary>
        private bool isCurrentSubSequenceFinished = false;      // 当前工序的步骤是否全部完成
        /// <summary>
        /// Awake 绑定只执行一次的幂等标记
        /// </summary>
        private bool isInitialized = false;                     // Awake 绑定只执行一次的幂等标记

        // —— 自动播放控制 ——
        /// <summary>
        /// 自动播放协程句柄
        /// </summary>
        private Coroutine autoPlayCoroutine;                     // 自动播放协程句柄
        /// <summary>
        /// 是否处于自动播放中
        /// </summary>
        private bool isAutoPlaying = false;                      // 是否处于自动播放中
        /// <summary>
        /// 版本号：每次 Start/Stop 自增，旧协程发现版本不匹配即自杀（防幽灵协程）
        /// </summary>
        private int autoPlayVersion;                             // 版本号：每次 Start/Stop 自增，
                                                                // 旧协程发现版本不匹配即自杀（防幽灵协程）
        /// <summary>
        /// 当前步骤动画的剩余秒数（Update 里递减）,手动切自动时先等它归零再继续推进
        /// </summary>
        private float remainingStepDuration;                     // 当前步骤动画的剩余秒数（Update 里递减）；
                                                                // 手动切自动时先等它归零再继续推进
        /// <summary>
        /// "全盘完成"事件只触发一次的闸门
        /// </summary>
        private bool sequenceCompletionRaised;                    // "全盘完成"事件只触发一次的闸门
        /// <summary>
        /// 当前工序是否已执行过"激活工序"（主按钮事件+首帧冻结）
        /// </summary>
        private bool isCurrentMainPrepared;                      // 当前工序是否已执行过"激活工序"（主按钮事件+首帧冻结）

        // —— 缓存区 ——
        /// <summary>
        ///  按钮→视觉组件
        /// </summary>
        private readonly Dictionary<Button, SequentialButtonVisual> visualCache = new Dictionary<Button, SequentialButtonVisual>(); // 按钮→视觉组件
        /// <summary>
        /// 按钮→已注册的监听器（OnDestroy 精确反注册）
        /// </summary>
        private readonly Dictionary<Button, UnityAction> buttonListeners = new Dictionary<Button, UnityAction>();                 // 按钮→已注册的监听器（OnDestroy 精确反注册）

        // —— 子程序运行时状态 ——
        /// <summary>
        /// 子程序控制器（特殊子按钮/M98 的全部配置与逻辑都在这个组件上）；
        /// 留空时自动取同物体上的（迁移工具会挂在 Canvas 上），未挂载则子程序功能整体关闭。
        /// </summary>
        [SerializeField] private SubroutineController subroutineController;

        [Header("循环组 (Call Groups)")]
        [InspectorLabel("循环组控制器")]
        [Tooltip("管理『组入口按钮 → 调用按钮容器』的展开收起与三层高亮链。未挂载则组入口按钮不生效")]
        /// <summary>
        /// 循环组控制器（调用按钮容器的展开收起 + 三层高亮链）；
        /// 留空时自动取同物体上的，未挂载则"组入口按钮"功能整体关闭（容器保持原样）。
        /// </summary>
        [SerializeField] private SubroutineGroupController subroutineGroupController;

        /// <summary>
        /// 循环组链路的额外高亮：焦点组的入口按钮（全工程最多亮一个）+
        /// 属于焦点组的当前链调用按钮。每次刷新外观时由 SubroutineGroupController 重建。
        /// </summary>
        private readonly HashSet<Button> groupHighlight = new HashSet<Button>();
        private readonly SequenceRotationState rotationState = new SequenceRotationState();
        // 集体高亮时游标留在调用按钮；这里只记录本遍尚待播放的分配步骤。
        private SubroutineDefinition groupedCallInProgress;
        private int nextGroupedAssignment;

        private SubroutineDefinition CurrentGroupedCall
        {
            get
            {
                var definition = subroutineController?.CurrentDefinition;
                return definition?.playbackMode == SubroutinePlaybackMode.HighlightTogether ? definition : null;
            }
        }

        /// <summary>
        /// 循环回头目标：≥0 表示下一步应跳回子程序第一个步骤（覆盖默认的 +1 推进）
        /// </summary>
        private int nextSubIndexOverride = -1;    // 循环回头目标：≥0 表示下一步应跳回子程序第一个步骤（覆盖默认的 +1 推进）

        // 只读状态出口（回归测试脚本会读取这些值做断言）
        public OperationMode CurrentMode => currentMode;
        public int CurrentMainIndex => currentMainIndex;
        public int CurrentSubIndex => currentSubIndex;
        public bool IsAutoPlaying => isAutoPlaying;

        // ============================ 生命周期 ============================

        private void Awake()
        {
            // 子程序控制器留空时自动取同物体上的（迁移工具会挂在 Canvas 上）
            if (subroutineController == null) subroutineController = GetComponent<SubroutineController>();
            // 循环组控制器同理，留空时自动取同物体上的
            if (subroutineGroupController == null) subroutineGroupController = GetComponent<SubroutineGroupController>();
            // 绑定全部按钮监听 + 挂载视觉组件；必须在 Start/外部调用 ResetSequence 之前完成
            InitializeVisualsAndListeners();
        }

        private void Start()
        {
            // 进入场景即复位到第一工序（顺带恢复模型/面板初始状态）
            ResetSequence();
            // 序列化配置为自动运行时，进场直接开演
            if (currentMode == OperationMode.AutoRun && !isAutoPlaying)
            {
                StartAutoPlay();
            }
        }

        private void OnDisable()
        {
            // 组件被禁用（含切场景）时停掉自动播放，避免协程引用已禁用对象
            StopAutoPlay();
        }

        private void Update()
        {
            // 与 Animator 的默认时间一致。切回手动后仍记录正在播放步骤的剩余时间。
            remainingStepDuration = Mathf.Max(0f, remainingStepDuration - Time.deltaTime);
            if (groupedCallInProgress != null && remainingStepDuration <= 0f)
                AdvanceGroupedCall();
        }

        private void OnDestroy()
        {
            // 精确反注册：只移除自己登记过的监听器（不用 RemoveAllListeners，
            // 那会误伤其他系统挂在同一按钮上的监听）；同时解除 CodeButtonPrefab 的接管，
            // 让按钮恢复"独立直点"能力
            foreach (var pair in buttonListeners)
            {
                if (pair.Key == null) continue;
                pair.Key.onClick.RemoveListener(pair.Value);
                if (pair.Key.TryGetComponent<CodeButtonPrefab>(out var codeButton))
                    codeButton.SetSequenceOwner(null);
            }
            buttonListeners.Clear();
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
                    int mainIdx = m;   // 闭包捕获：把循环变量复制到局部，保证监听器拿到正确索引
                    RegisterButton(group.mainButton, () => OnMainButtonClicked(mainIdx));
                }

                // 绑定子按钮
                if (group.subButtons != null)
                {
                    for (int s = 0; s < group.subButtons.Count; s++)
                    {
                        var subConfig = group.subButtons[s];
                        if (subConfig == null || subConfig.button == null) continue;

                        int mainIdx = m;   // 同上：两个索引都要局部化，闭包才不会串组
                        int subIdx = s;
                        RegisterButton(subConfig.button, () => OnSubButtonClicked(mainIdx, subIdx));
                    }
                }
            }

            // 绑定完成后：把勾了"首次点击时显示"的子程序按钮清单隐藏（未点 M98 前不可见）
            if (subroutineController != null) subroutineController.ResetAll();

            // 循环组：全部容器收起（调用按钮平时是关闭的）。
            // 入口按钮（btn-5_01/btn-6_02）已在序列步骤里，上面的循环会统一注册
            // 它们的点击（OnSubButtonClicked → ExecuteSubButtonStep 的入口分支），
            // 不再需要单独注册。
            if (subroutineGroupController != null) subroutineGroupController.ResetAll();

            isInitialized = true;
        }

        /// <summary>
        /// 注册按钮事件并防范 Scale 为 0 的异常
        /// </summary>
        private void RegisterButton(Button btn, UnityAction clickAction)
        {
            if (btn == null) return;
            // 同一按钮被配置两次（跨组重复）会引发双触发，直接拒绝并提示
            if (buttonListeners.ContainsKey(btn))
            {
                Debug.LogWarning($"[SequentialButtonManager] 按钮 '{btn.name}' 被重复配置，请检查工序列表。", this);
                return;
            }

            // Scale 自愈：历史 bug 中按钮 Scale 被动画打成 0 导致永久不可见/不可点，
            // 注册时发现异常直接复原
            if (btn.transform.localScale.sqrMagnitude < 0.001f)
            {
                btn.transform.localScale = Vector3.one;
            }

            btn.onClick.AddListener(clickAction);
            buttonListeners.Add(btn, clickAction);
            // 接管 CodeButtonPrefab：此后按钮直点被抑制，说明文字由管理器统一时机更新
            if (btn.TryGetComponent<CodeButtonPrefab>(out var codeButton))
                codeButton.SetSequenceOwner(this);

            // 悬停/按压反馈：没有 Visual 组件就动态挂一个，并注入全局缩放参数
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

        // ============================ 子程序钩子辅助 ============================

        /// <summary>按按钮引用反查它在某工序步骤列表里的下标（回头目标 → 游标换算用）</summary>
        private static int FindSubIndexByButton(MainButtonGroup group, Button btn)
        {
            var subs = group?.subButtons;
            if (subs == null || btn == null) return -1;
            for (int i = 0; i < subs.Count; i++)
                if (subs[i] != null && subs[i].button == btn) return i;
            return -1;
        }

        // ============================ 模式切换 ============================

        /// <summary>
        /// 切换运行模式的统一入口（手动⇄自动）。
        /// 幂等守卫：目标模式与当前一致、且自动模式下已在播放中，则什么都不做。
        /// </summary>
        public void SetOperationMode(OperationMode mode)
        {
            if (currentMode == mode && isInitialized &&
                (mode != OperationMode.AutoRun || isAutoPlaying)) return;

            currentMode = mode;
            onModeChanged?.Invoke(currentMode);

            if (currentMode == OperationMode.AutoRun)
            {
                StartAutoPlay();
            }
            else
            {
                // 切回手动：停掉自动协程并把所有按钮刷回可点状态
                StopAutoPlay();
                UpdateAllButtonStates();
            }
        }

        public void SwitchToManualMode() => SetOperationMode(OperationMode.ManualStep);
        public void SwitchToAutoRunMode() => SetOperationMode(OperationMode.AutoRun);

        // ============================ 自动播放 ============================

        public void StartAutoPlay()
        {
            // 模式不是自动时先切模式（会递归回来），保证 StartAutoPlay 总在自动模式下执行
            if (currentMode != OperationMode.AutoRun)
            {
                SetOperationMode(OperationMode.AutoRun);
                return;
            }
            // 清场：终止旧协程（版本号+1 让它自杀），再开新的
            StopAutoPlay();
            // 组件未激活或没有工序：无东西可演，只刷新外观后返回
            if (!isActiveAndEnabled || mainButtonGroups.Count == 0)
            {
                UpdateAllButtonStates();
                return;
            }

            // 末尾再次点击自动运行，从第一工序重新开始。
            if (currentMainIndex == mainButtonGroups.Count - 1 && isCurrentSubSequenceFinished)
                ResetSequence();

            isAutoPlaying = true;
            UpdateAllButtonStates();                    // 自动模式下所有按钮置为不可点
            int version = ++autoPlayVersion;            // 领取本次播放的版本号
            var routine = StartCoroutine(AutoPlayRoutine(version));
            // 启动瞬间就被 Stop（版本已过期）则不保留句柄
            if (IsAutoPlayCurrent(version)) autoPlayCoroutine = routine;
        }

        public void StopAutoPlay()
        {
            autoPlayVersion++;                          // 版本号+1：所有旧协程在下个 yield 点自杀
            if (autoPlayCoroutine != null)
            {
                StopCoroutine(autoPlayCoroutine);
                autoPlayCoroutine = null;
            }
            isAutoPlaying = false;
        }

        /// <summary>
        /// 自动播放协程
        /// </summary>
        /// <remarks>
        /// 状态机循环（每轮处理一个"推进"决策）：
        ///   ① 等待 remainingStepDuration 归零（手动模式接续时先让当前动画播完）
        ///   ② 步骤未激活（currentSubIndex==-1）→ 执行工序激活（主按钮事件+首帧冻结）
        ///      → 强制重建滚动区布局 → 等 0.3 秒让 UI 稳定
        ///   ③ 步骤未完成 → 执行下一步骤（currentSubIndex+1），continue 回到 ①
        ///   ④ 当前工序完成且还有下一道 → 索引+1 进入下一工序，continue
        ///   ⑤ 全部完成 → 清理状态 → 触发 onSequenceCompleted → 自动切回手动模式
        /// 每个 yield 之后都校验版本号，一旦外部 Stop/重启，本协程立即退出。
        /// </remarks>
        private bool IsAutoPlayCurrent(int version) => isAutoPlaying && version == autoPlayVersion;

        private IEnumerator AutoPlayRoutine(int version)
        {
            while (IsAutoPlayCurrent(version))
            {
                // 从手动模式接续时，先等当前动作结束，避免立即覆盖尚未结束的动画。
                while ((remainingStepDuration > 0f || groupedCallInProgress != null) && IsAutoPlayCurrent(version))
                    yield return null;
                if (!IsAutoPlayCurrent(version)) yield break;

                // 防御：当前工序未配置（列表元素为空）→ 报错并退回手动模式
                var group = mainButtonGroups[currentMainIndex];
                if (group == null)
                {
                    Debug.LogError($"[SequentialButtonManager] 工序 {currentMainIndex} 未配置，自动运行已停止。", this);
                    isAutoPlaying = false;
                    autoPlayCoroutine = null;
                    SwitchToManualMode();
                    yield break;
                }

                // 阶段①：进入新工序——只激活一次（isCurrentMainPrepared 防重复执行）
                if (currentSubIndex == -1)
                {
                    if (!isCurrentMainPrepared) ExecuteMainButtonStep(currentMainIndex);
                    yield return null;
                    if (!IsAutoPlayCurrent(version)) yield break;
                    // 激活后 ContentSizeFitter/布局组可能还没算完位置，
                    // 强制重建滚动区布局再等 0.3 秒，保证下一步点击的按钮位置正确
                    TryForceRebuildGroupScrollView(group);
                    yield return new WaitForSeconds(0.3f);
                    if (!IsAutoPlayCurrent(version)) yield break;
                }

                // 阶段②：当前工序还有未执行的步骤 → 推进下一步
                //（子程序循环未计满时 nextSubIndexOverride 指向回头目标，否则按 +1 顺序）
                if (!isCurrentSubSequenceFinished)
                {
                    int nextSub = nextSubIndexOverride >= 0 ? nextSubIndexOverride : currentSubIndex + 1;
                    ExecuteSubButtonStep(currentMainIndex, nextSub);
                    continue;
                }

                // 阶段③：工序完成 → 有下一道就推进索引，下一轮再统一执行激活
                if (currentMainIndex < mainButtonGroups.Count - 1)
                {
                    // 下一轮统一执行工序事件与布局更新，避免一工序执行两次。
                    currentMainIndex++;
                    currentSubIndex = -1;
                    isCurrentSubSequenceFinished = false;
                    isCurrentMainPrepared = false;
                    continue;
                }

                // 阶段④：最后一道工序也完成 → 收尾。
                // 先清理运行状态再发出完成事件，事件切换模式不会中断清理。
                isAutoPlaying = false;
                autoPlayCoroutine = null;
                CheckOverallCompletion();
                // 完成事件里可能有人又切了模式/重启了播放（版本已变），
                // 只有版本仍是自己的才执行"自动播完回手动"的默认行为
                if (version == autoPlayVersion && currentMode == OperationMode.AutoRun)
                    SwitchToManualMode();
                yield break;
            }
        }

        // ============================ 布局重建 ============================

        /// <summary>
        /// 找到该工序子按钮所在的滚动区并强制重建布局。
        /// 场景里的工序面板可能处于未激活状态，布局系统对 inactive 对象不会自动刷新，
        /// 自动播放激活面板后必须手动重建，否则按钮的显示位置/大小是旧值。
        /// </summary>
        private void TryForceRebuildGroupScrollView(MainButtonGroup group)
        {
            if (group == null) return;

            ScrollRect scrollRect = null;

            // 优先从子按钮向上找最近的 ScrollRect（含未激活对象）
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

            // 兜底：子按钮都缺失时从主按钮找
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
        /// 递归强制重建一块 UI 的布局（公开静态：其他脚本处理同类问题时也可复用）。
        /// 顺序有讲究：
        ///   1) 先刷新全部 TMP 文本的网格（文字尺寸变化会驱动布局）
        ///   2) 刷 Canvas
        ///   3) 从最深的子节点往根逐层 ForceRebuildLayoutImmediate——
        ///      ContentSizeFitter 和 LayoutGroup 必须先算子再算父，反了会互相覆盖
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

            // 倒序遍历（Length-1 → 0）保证子级先于父级重建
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

        // ============================ 步骤执行 ============================

        /// <summary>
        /// 激活一道工序（主按钮步骤）：复位步骤游标、触发主按钮事件、
        /// 手动时恢复前置工序全部完成后的姿态；主轴状态按前面流程定位。
        /// 手动点击主按钮 / 自动播放进入新工序时都会走到这里。
        /// </summary>
        private void ExecuteMainButtonStep(int mainIndex)
        {
            if (mainIndex < 0 || mainIndex >= mainButtonGroups.Count) return;

            groupedCallInProgress = null;
            // 重置该工序的推进状态（游标回到"未点任何步骤"）
            currentMainIndex = mainIndex;
            currentSubIndex = -1;
            remainingStepDuration = 0f;
            sequenceCompletionRaised = false;
            isCurrentMainPrepared = false;

            var currentGroup = mainButtonGroups[currentMainIndex];
            if (currentGroup == null) return;
            rotationState.Capture(mainButtonGroups, subroutineController);

            // 进入工序即清掉该工序全部段的循环计数
            //（对应"程序从头执行"；各段的 M98 调用按钮执行时还会再清零自己那一段）
            nextSubIndexOverride = -1;

            // 进入工序：属于该工序的子程序计数清零 + 子程序按钮重新隐藏（需重新点 M98 才显示）
            if (subroutineController?.CurrentDefinition?.directCall == true)
                subroutineController.ResetCurrentCall();
            if (subroutineController != null) subroutineController.OnModuleEnter(currentGroup);

            // 切换工序：全部循环组收起（调用按钮容器回到关闭态，需重新点组入口按钮才展开）
            if (subroutineGroupController != null) subroutineGroupController.ResetAll();

            // 没有子按钮的"空工序"视为立即完成（自动播放会直接跳到下一道）
            bool hasSub = currentGroup.subButtons != null && currentGroup.subButtons.Count > 0;
            isCurrentSubSequenceFinished = !hasSub;

            if (currentGroup.mainButton != null)
            {
                // 模拟一次点击的按压视觉反馈（自动播放时没人真的点按钮）
                TriggerClickVisual(currentGroup.mainButton);

                // 直接安全调用挂载在主按钮上的 CodeButtonPrefab 逻辑，避免递归触发导致 StackOverflow
                if (currentGroup.mainButton.TryGetComponent<CodeButtonPrefab>(out var codeBtn))
                {
                    codeBtn.OnButtonClicked();
                }
            }

            // 工序级事件（通常挂"切换演示面板/模型显隐"）
            currentGroup.onMainButtonClicked?.Invoke();
            // 先完成模型激活，再还原姿态，避免对隐藏 Animator 采样。
            // 手动点击标题显示前置工序完成姿态，转速承接前面流程命令。
            if (currentMode != OperationMode.ManualStep || !RestoreManualMainStartPose(mainIndex))
                ApplyFirstSubButtonFirstFrame(currentGroup);
            if (currentMode == OperationMode.ManualStep)
                rotationState.Restore(mainButtonGroups, subroutineController, mainIndex);
            isCurrentMainPrepared = true;
            onMainButtonChanged?.Invoke(currentMainIndex);

            UpdateAllButtonStates();
        }

        /// <summary>
        /// 点击切换主按钮后，将该主按钮分组中第一个子按钮的动画定位并冻结在第一帧 (第 0 帧)
        /// </summary>
        /// <remarks>
        /// 教学语义：工序刚打开时，模型应摆出"第一步开始前"的静止姿态，
        /// 等用户点了第一步才真正播放动画。speed=0 + Play(0) + Update(0)
        /// 三步是"定位并采样动画首帧"的标准写法（主/次 Animator 同理）。
        /// </remarks>
        private void ApplyFirstSubButtonFirstFrame(MainButtonGroup group)
        {
            if (group == null || group.subButtons == null || group.subButtons.Count == 0) return;

            var firstSub = group.subButtons[0];
            if (firstSub != null && firstSub.enableAnimation)
            {
                if (firstSub.targetAnimator != null && firstSub.targetAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(firstSub.animStateName))
                {
                    firstSub.targetAnimator.speed = 0f; // 暂停播放
                    firstSub.targetAnimator.Play(firstSub.animStateName, 0, 0f);
                    firstSub.targetAnimator.Update(0f); // 强制刷新并采样第 0 帧姿态
                }
                if (firstSub.secAnimator != null && firstSub.secAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(firstSub.secAnimStateName))
                {
                    firstSub.secAnimator.speed = 0f; // 暂停播放
                    firstSub.secAnimator.Play(firstSub.secAnimStateName, 0, 0f);
                    firstSub.secAnimator.Update(0f); // 强制刷新并采样第 0 帧姿态
                }
            }
        }

        /// <summary>
        /// 执行一个步骤（子按钮步骤）：更新游标、播放该步动画、记录时长、触发事件。
        /// 手动点击与自动播放共用此入口，保证两条路径行为完全一致。
        /// </summary>
        private void ExecuteSubButtonStep(int mainIndex, int subIndex)
        {
            if (mainIndex < 0 || mainIndex >= mainButtonGroups.Count) return;

            var currentGroup = mainButtonGroups[mainIndex];
            if (currentGroup == null || currentGroup.subButtons == null ||
                subIndex < 0 || subIndex >= currentGroup.subButtons.Count) return;

            var subConfig = currentGroup.subButtons[subIndex];
            if (subConfig == null)
            {
                // 配置缺口：该步骤条目为空 → 自动播放时必须停下，避免死循环推进空步骤
                Debug.LogError($"[SequentialButtonManager] 工序 {mainIndex} 的步骤 {subIndex} 未配置。", this);
                if (isAutoPlaying) SwitchToManualMode();
                return;
            }

// 子程序记录（逻辑已拆分至 SubroutineController.cs）===========================================
            // 跨工序点击（手动自由模式）：先补一次工序激活，保证面板/模型就位
            if (currentMainIndex != mainIndex) ExecuteMainButtonStep(mainIndex);
            var callDefinition = subroutineController != null ? subroutineController.DefinitionOf(subConfig.button) : null;

            // 循环组兜底展开：调用按钮/子程序按钮藏在"平时关闭"的容器里，
            // 自动播放或严格顺序模式会直接推进到它们——不先展开就会点到隐藏按钮。
            // 注意顺序必须排在"跨工序激活"之后（激活工序会把组全部收起）。
            if (subroutineGroupController != null)
            {
                // 入口步骤（btn-5_01/btn-6_02）：流程步骤 + 组管理（Z2 的同类，多点管理职责）
                if (callDefinition?.directCall != true && subroutineGroupController.IsEntryButton(subConfig.button))
                {
                    // ① 原本启动的子程序复位（当前遍的块收起+作废）
                    if (subroutineController != null) subroutineController.ResetCurrentCall();
                    // ② 其他组连容器带子程序收起复位（同一时刻只摊开一个组）
                    subroutineGroupController.CloseGroupsExcept(subConfig.button);
                    // ③ 姿态还原到"流程上一步播放完成"（点 L5 → Z2 播完；点 L3 → 第五次调用播完）
                    // 手动模式在本步事件执行后统一重建全部前置姿态，清除后续动画残留。
                    // 自动模式保留原检查点推进方式。
                    if (currentMode != OperationMode.ManualStep)
                        RestoreGroupCheckpointPose(subConfig.button);
                    // ④ 切换本组：收着 → 展开；摊着 → 收起（再点收起是管理意图）
                    subroutineGroupController.ToggleGroup(subConfig.button);
                    // 展开/收起都改变滚动区高度 → 重建布局
                    TryForceRebuildGroupScrollView(currentGroup);
                }
                else
                {
                    // 链按钮 = 调用按钮 或 已装载那一遍的子程序按钮
                    bool isChainButton = subroutineController != null &&
                        (callDefinition != null ||
                         subroutineController.IsStepButton(subConfig.button));

                    if (isChainButton)
                    {
                        if (subroutineGroupController.EnsureGroupOpen(subConfig.button.transform))
                        {
                            // 刚展开：容器从隐藏变可见，滚动区布局要重算，否则按钮位置是旧值
                            TryForceRebuildGroupScrollView(currentGroup);
                        }
                    }
                    else if (subroutineGroupController.HasAnyOpenGroup())
                    {
                        // 限制规则：点普通步骤按钮 = 离开循环组——
                        // 全部组收起 + 子程序块复位（全工程只留本步高亮）。
                        // 没有展开的组时跳过，省掉无谓的复位与布局重建。
                        subroutineGroupController.ResetAll();
                        // 收起同样改变滚动区高度，布局要重算
                        TryForceRebuildGroupScrollView(currentGroup);
                    }
                }
            }

            // 每次执行都重算"下一步指向"；回头标记由下方子程序循环逻辑按需重新设置
            int previousNextSub = nextSubIndexOverride;
            nextSubIndexOverride = -1;

            // 子程序钩子：调用按钮的三条规则（折叠当前/跨组收起/装载展开）
            SubroutineDefinition previousCallForPose = null;
            SubroutineDefinition groupedCall = null;
            if (callDefinition != null)
            {
                // 限制②（流程模型修正版）：点"其他"调用按钮 = 切换装载目标——
                // 先把原本启动的子程序复位（当前遍的块收起+作废，跟点普通按钮一样），
                // 再收起其他循环组（不分上下游）——界面上同一时刻只摊开一个组。
                // 复位完再装载点中的这一遍（块在目标按钮下方重新展开）。
                var prevCall = subroutineController.CurrentCallButton;
                // ResetCurrentCall 会清掉当前定义，先保留旧定义以便停止并复位旧动画器。
                previousCallForPose = subroutineController.DefinitionOf(prevCall);
                if (prevCall != null && prevCall != subConfig.button)
                {
                    subroutineController.ResetCurrentCall();
                    if (subroutineGroupController != null)
                        subroutineGroupController.CloseGroupsExcept(subConfig.button);
                }
                if (callDefinition.directCall && subroutineGroupController != null &&
                    subroutineGroupController.EntryOf(subConfig.button) == null && subroutineGroupController.HasAnyOpenGroup())
                    subroutineGroupController.ResetAll();

                bool loaded = subroutineController.HandleCallButton(subConfig.button, out var firstStep);
                if (loaded)
                {
                    // 展开路径：块已显示并排到按钮下方 → 重建布局 + 序列跳回第一个子程序步骤
                    TryForceRebuildGroupScrollView(currentGroup);
                    groupedCall = CurrentGroupedCall;
                    if (!callDefinition.directCall && groupedCall == null && firstStep != null)
                        nextSubIndexOverride = FindSubIndexByButton(currentGroup, firstStep);
                }
                else
                {
                    // 折叠路径：块已收起 → 取消该按钮高亮；不推进游标、不触发事件
                    //（序列保持原位，再点一次可重新展开）
                    if (CurrentGroupedCall != null)
                    {
                        nextSubIndexOverride = previousNextSub;
                        subroutineController.ResetCurrentCall();
                        TryForceRebuildGroupScrollView(currentGroup);
                        UpdateAllButtonStates();
                    }
                    SetButtonAppearance(subConfig.button, subDefaultSprite, true);
                    return;
                }
            }
            else if (subroutineController?.CurrentDefinition?.directCall == true &&
                     !subroutineController.IsStepButton(subConfig.button))
            {
                // 直接调用不依赖循环组。离开子程序时由流程管理器收起它的代码块。
                previousCallForPose = subroutineController.CurrentDefinition;
                subroutineController.ResetCurrentCall();
                TryForceRebuildGroupScrollView(currentGroup);
            }

            // 推进游标；点到最后一个步骤时标记本工序完成
            currentMainIndex = mainIndex;
            currentSubIndex = subIndex;
            isCurrentSubSequenceFinished = groupedCall == null && subIndex == currentGroup.subButtons.Count - 1;
            if (groupedCall != null)
            {
                // 先登记整遍状态。调用事件可能开启自动运行，协程必须看到当前仍在执行。
                groupedCallInProgress = groupedCall;
                nextGroupedAssignment = 0;
            }

            // 子程序收尾：当前调用的最后一个步骤走完 → 跳到下一个调用按钮（装载下一遍）；
            // 没有下一个调用（本循环组播完）→ 跳到"最后一次调用按钮"的下一序列步。
            // 不能自然 +1：游标此刻停在子程序末步（如[17]），+1 会绕回"第二次调用"。
            if (callDefinition?.directCall == true && groupedCall == null)
            {
                SetDirectCallNextStep(currentGroup, null);
            }
            else if (subroutineController != null && subroutineController.IsStepButton(subConfig.button))
            {
                if (subroutineController.CurrentDefinition.directCall)
                {
                    SetDirectCallNextStep(currentGroup, subConfig.button);
                }
                else
                {
                    var nextCall = subroutineController.AdvancePass(subConfig.button);
                    if (nextCall != null)
                    {
                        isCurrentSubSequenceFinished = false; // 循环组还没走完，工序不算完成。
                        nextSubIndexOverride = FindSubIndexByButton(currentGroup, nextCall);
                    }
                    else if (subroutineController.IsLastStepOfCurrentCall(subConfig.button))
                    {
                        // 本循环组播完后从最后一次调用的下一步继续。
                        int lastCallIdx = FindSubIndexByButton(currentGroup, subroutineController.CurrentCallButton);
                        if (lastCallIdx >= 0 && lastCallIdx + 1 < currentGroup.subButtons.Count)
                            nextSubIndexOverride = lastCallIdx + 1;
                    }
                }
            }

            // 只要没回到"最后一道工序的最后一步"，完成事件闸门保持可触发状态
            if (mainIndex != mainButtonGroups.Count - 1 || !isCurrentSubSequenceFinished)
                sequenceCompletionRaised = false;

            if (subConfig.button != null)
            {
                // 按压反馈 + 直接驱动说明文字（按钮自身监听已被 SetSequenceOwner 抑制）
                TriggerClickVisual(subConfig.button);

                if (subConfig.button.TryGetComponent<CodeButtonPrefab>(out var codeBtn))
                {
                    codeBtn.OnButtonClicked();
                }
            }

            // 步骤级事件（Inspector 里配置：切换剖面图、播放音效等）
            subConfig.onClicked?.Invoke();
            if (groupedCall != null && groupedCallInProgress != groupedCall) return;

            // 手动定位步骤时，先重建“目标步骤开始前”的动画姿态。
            // 不能只把正在播放的动画推到末尾：回点/跳步时它未必是目标的前一步。
            // 放在本步事件之后，让事件激活的模型也能被采样；不补触发历史事件。
            if (currentMode == OperationMode.ManualStep)
            {
                RestoreManualPose(currentGroup, subIndex, previousCallForPose);
            }

            // 播放该步动画：speed=1 确保之前的"首帧冻结"被解除，从头正常播放。
            // 子程序步骤：按"当前遍数"从调用按钮的动画分配表取条目（每走完一遍整表下移一行）
            bool isSubStep = subroutineController != null && subroutineController.IsStepButton(subConfig.button);
            if (isSubStep)
            {
                PlaySubroutineEntries(subroutineController.GetPassEntries(subConfig.button));
                Debug.Log($"[子程序] 工序{mainIndex} '{currentGroup.mainButton?.name}' 的特殊按钮 '{subConfig.button?.name}' —— 当前第 {subroutineController.GetCurrentCallOrdinal()}/{subroutineController.GetCurrentLoopTotal()} 次调用", this);
            }
            else if (subConfig.enableAnimation)
            {
                PlayStepAnimation(subConfig.targetAnimator, subConfig.animStateName);
                PlayStepAnimation(subConfig.secAnimator, subConfig.secAnimStateName);
            }
            if (groupedCall != null && groupedCallInProgress != groupedCall) return;

            // 本步和本遍事件全部执行后，再将主轴对齐到该步骤应有的状态。
            // 如果放在 onPassEvent 前，ToggleRotation 一类命令会在还原后再次翻转。
            if (currentMode == OperationMode.ManualStep)
                rotationState.Restore(mainButtonGroups, subroutineController, mainIndex, subIndex);

            // 记录本步骤总时长（动画实际时长+过渡延迟）：
            // 自动模式下它决定推进节奏，也在切手动时被保留用于"接续等待"。
            // 子程序步骤按"本遍动画"测算（时长逻辑在控制器），其余沿用基础测算
            remainingStepDuration = isSubStep
                ? subroutineController.GetStepDuration(subConfig.button, subConfig.extraTransitionDelay)
                : subConfig.GetTotalStepDuration();
            if (groupedCall != null)
            {
                // 未配置整遍动画时，下帧开始分配表中的第一段。
                if (!subConfig.enableAnimation) remainingStepDuration = 0f;
            }
            else
            {
                onSubButtonCompleted?.Invoke(mainIndex, subIndex);
            }

            UpdateAllButtonStates();
        }

        /// <summary>
        /// 直接调用按分配表走完代码行，再返回本条 M98 后的位置。
        /// 两条 M98 可以共用同一组按钮，返回位置始终由当前调用按钮决定。
        /// </summary>
        private void SetDirectCallNextStep(MainButtonGroup group, Button completedStep, bool visitRemainingLines = true)
        {
            var call = subroutineController.CurrentDefinition;
            if (visitRemainingLines && call.stepAssignments != null)
            {
                bool pastCompletedStep = completedStep == null;
                foreach (var assignment in call.stepAssignments)
                {
                    var button = assignment?.stepButton;
                    if (button == null) continue;
                    if (!pastCompletedStep)
                    {
                        pastCompletedStep = button == completedStep;
                        continue;
                    }

                    int index = FindSubIndexByButton(group, button);
                    if (index < 0) continue;
                    nextSubIndexOverride = index;
                    isCurrentSubSequenceFinished = false;
                    return;
                }
            }

            int next = FindSubIndexByButton(group, call.callButton) + 1;
            // 代码行也登记在工序步骤表里，返回主程序时要跳过这一遍已处理的行。
            while (next < group.subButtons.Count && subroutineController.IsStepButton(group.subButtons[next]?.button))
                next++;
            isCurrentSubSequenceFinished = next >= group.subButtons.Count;
            nextSubIndexOverride = isCurrentSubSequenceFinished ? -1 : next;
        }

        private static void PlayStepAnimation(Animator animator, string stateName)
        {
            if (animator == null || !animator.isActiveAndEnabled || string.IsNullOrEmpty(stateName)) return;
            animator.speed = 1f;
            animator.Play(stateName, 0, 0f);
            animator.Update(0f);
        }

        private void PlaySubroutineEntries(List<SubButtonLoopAnimation> entries, SubroutineDefinition groupedCall = null)
        {
            if (entries == null) return;
            foreach (var entry in entries)
            {
                if (groupedCall != null && groupedCallInProgress != groupedCall) return;
                if (entry == null) continue;
                PlayStepAnimation(entry.targetAnimator, entry.animStateName);
                PlayStepAnimation(entry.secAnimator, entry.secAnimStateName);
                entry.onPassEvent?.Invoke();
            }
        }

        /// <summary>集体高亮期间按分配表顺序播放，多段动画可以共用同一个 Animator。</summary>
        private void AdvanceGroupedCall()
        {
            var call = groupedCallInProgress;
            var group = mainButtonGroups[currentMainIndex];
            var assignments = call.stepAssignments;
            while (assignments != null && nextGroupedAssignment < assignments.Count)
            {
                var assignment = assignments[nextGroupedAssignment++];
                if (assignment?.stepButton == null) continue;
                int index = FindSubIndexByButton(group, assignment.stepButton);
                var config = index >= 0 ? group.subButtons[index] : null;

                config?.onClicked?.Invoke();
                if (groupedCallInProgress != call) return; // 回调可能已复位流程。
                PlaySubroutineEntries(assignment.passEntries, call);
                if (groupedCallInProgress != call) return;

                float duration = SubroutineController.GetPassDuration(assignment.passEntries);
                if (duration <= 0f) continue; // 纯说明或事件行不额外停顿。
                remainingStepDuration = Mathf.Max(0.05f, duration + Mathf.Max(0f, config?.extraTransitionDelay ?? 0f));
                return;
            }

            groupedCallInProgress = null;
            if (call.directCall)
            {
                SetDirectCallNextStep(group, null, visitRemainingLines: false);
            }
            else
            {
                int next = FindSubIndexByButton(group, subroutineController.GetNextCallButton());
                if (next < 0)
                {
                    // 只有一遍的组也可能把共享代码行排在调用按钮后面，跳过已经整组执行的行。
                    next = currentSubIndex + 1;
                    while (next < group.subButtons.Count && subroutineController.IsAnyStepButton(group.subButtons[next]?.button))
                        next++;
                }
                isCurrentSubSequenceFinished = next >= group.subButtons.Count;
                nextSubIndexOverride = isCurrentSubSequenceFinished ? -1 : next;
            }
            UpdateAllButtonStates();
            onSubButtonCompleted?.Invoke(currentMainIndex, currentSubIndex);
            if (currentMode == OperationMode.ManualStep) CheckOverallCompletion();
        }

        /// <summary>
        /// 停止/复位所有子按钮绑定的动画（可由外部脚本主动调用）
        /// </summary>
        /// <remarks>Rebind 会把 Animator 完全重置回初始姿态（含未激活子物体），
        /// 配合 speed=0 + Update(0) 即"全部动画冻结归零"。</remarks>
        public void StopAllSubAnimations()
        {
            // 用 HashSet 去重：两个步骤可能引用同一个 Animator
            var animators = new HashSet<Animator>();
            foreach (var group in mainButtonGroups)
            {
                if (group == null || group.subButtons == null) continue;
                foreach (var sub in group.subButtons)
                {
                    if (sub == null) continue;

                    // 基础动画字段：勾了"开启动画"才收集（原有行为）
                    if (sub.enableAnimation)
                    {
                        if (sub.targetAnimator != null) animators.Add(sub.targetAnimator);
                        if (sub.secAnimator != null) animators.Add(sub.secAnimator);
                    }
                }
            }
            // 子程序分配表里的动画器：由控制器统一提供
            if (subroutineController != null) subroutineController.CollectAnimators(animators);
            foreach (var animator in animators)
            {
                if (!animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) continue;
                animator.Rebind();
                animator.speed = 0f;
                animator.Update(0f);
            }
        }

        // ============================ 点击处理 ============================

        /// <summary>主按钮点击入口（由 RegisterButton 注册的监听器调用）</summary>
        private void OnMainButtonClicked(int mainIndex)
        {
            // 自动播放模式下按钮全部不可交互，这里再挡一道保险
            if (currentMode == OperationMode.AutoRun || groupedCallInProgress != null) return;

            if (allowFreeClickInManual)
            {
                // 自由模式：任意工序任意切换
                ExecuteMainButtonStep(mainIndex);
                CheckOverallCompletion();
            }
            else
            {
                // 严格顺序：只有"当前工序已完成"且点的是"下一道工序"才放行
                if (mainIndex == currentMainIndex + 1 && isCurrentSubSequenceFinished)
                {
                    ExecuteMainButtonStep(mainIndex);
                    CheckOverallCompletion();
                }
            }
        }

        /// <summary>子按钮点击入口（由 RegisterButton 注册的监听器调用）</summary>
        private void OnSubButtonClicked(int mainIndex, int subIndex)
        {
            if (currentMode == OperationMode.AutoRun || groupedCallInProgress != null) return;
            if (CurrentGroupedCall != null && subroutineController.IsStepButton(mainButtonGroups[mainIndex]?.subButtons?[subIndex]?.button))
                return;

            if (allowFreeClickInManual)
            {
                ExecuteSubButtonStep(mainIndex, subIndex);
                CheckOverallCompletion();
            }
            else
            {
                // 严格顺序：只接受"下一步"；子程序循环未计满时"下一步"是回头目标
                bool isNextStep = nextSubIndexOverride >= 0
                    ? subIndex == nextSubIndexOverride
                    : subIndex == currentSubIndex + 1;
                if (mainIndex == currentMainIndex && !isCurrentSubSequenceFinished && isNextStep)
                {
                    ExecuteSubButtonStep(mainIndex, subIndex);
                    CheckOverallCompletion();
                }
            }
        }

        // ==================== 循环组流程检查点辅助（限制③） ====================

        /// <summary>在全部工序的步骤列表里反查某按钮的位置；找不到返回 false</summary>
        private bool TryFindButtonPos(Button btn, out int mainIdx, out int subIdx)
        {
            mainIdx = -1;
            subIdx = -1;
            if (btn == null) return false;
            for (int m = 0; m < mainButtonGroups.Count; m++)
            {
                var subs = mainButtonGroups[m]?.subButtons;
                if (subs == null) continue;
                for (int s = 0; s < subs.Count; s++)
                {
                    if (subs[s] != null && subs[s].button == btn)
                    {
                        mainIdx = m;
                        subIdx = s;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 解析入口按钮的"流程检查点"位置 = 入口按钮自身在序列里的前一步
        /// （同工序内是 s-1；s==0 时退到上一道工序的最后一步）。
        /// 入口按钮已在序列里（btn-5_01 在 Z2 之后、btn-6_02 在循环1第五次调用之后），
        /// 所以前一步天然就是"进入这个循环组之前"的流程位置。
        /// </summary>
        private bool TryResolveCheckpoint(Button entryBtn, out int mainIdx, out int subIdx)
        {
            mainIdx = -1;
            subIdx = -1;
            if (entryBtn == null) return false;
            if (!TryFindButtonPos(entryBtn, out int m, out int s)) return false;

            int pm = m, ps = s - 1;
            if (ps < 0)
            {
                pm--;
                if (pm < 0) return false;
                var prevSubs = mainButtonGroups[pm]?.subButtons;
                if (prevSubs == null || prevSubs.Count == 0) return false;
                ps = prevSubs.Count - 1;
            }
            mainIdx = pm;
            subIdx = ps;
            return true;
        }

        /// <summary>
        /// 把动画姿态还原到"入口步骤的前一流程步骤播放完成"（限制③，防确定性措施）：
        ///   前一步是普通步骤 → 把它配置的动画定格到结尾（如点 L5 → Z2 播完的姿态）
        ///   前一步是某次调用  → 把那一遍分配表全部步骤的本遍动画按顺序定格到结尾，
        ///                       同一 Animator 后面覆盖前面 = "这次调用结束后的姿态"
        ///                       （如点 L3 → 第五次调用结束后的姿态）
        /// 检查点从流程结构推导，与用户在子程序里怎么点来点去无关——所以永远可复现。
        /// 防御：按钮缺失/没配动画/找不到位置都只告警跳过，绝不抛错。
        /// </summary>
        private void RestoreGroupCheckpointPose(Button entryBtn)
        {
            if (subroutineGroupController == null || entryBtn == null) return;

            if (!TryResolveCheckpoint(entryBtn, out int pm, out int ps))
            {
                Debug.LogWarning($"[循环组检查点] '{entryBtn.name}' 的组找不到流程上一步，跳过姿态还原。", this);
                return;
            }

            var cfg = mainButtonGroups[pm]?.subButtons?[ps];
            if (cfg?.button == null)
            {
                Debug.LogWarning($"[循环组检查点] 流程上一步（工序{pm}/步骤{ps}）未配置，跳过姿态还原。", this);
                return;
            }

            if (subroutineController != null && subroutineController.IsCallButton(cfg.button))
            {
                // 上一步是一次调用 → 还原到"那一遍播完"的姿态：分配表按步骤顺序
                // 逐条定格（同一 Animator 后面的覆盖前面），最终即该遍结束姿态
                var def = subroutineController.DefinitionOf(cfg.button);
                if (cfg.enableAnimation && def != null && (def.directCall || def.playbackMode == SubroutinePlaybackMode.HighlightTogether))
                {
                    PoseAnimatorAtClipEnd(cfg.targetAnimator, cfg.animStateName);
                    PoseAnimatorAtClipEnd(cfg.secAnimator, cfg.secAnimStateName);
                }
                if (def?.stepAssignments == null)
                {
                    Debug.LogWarning($"[循环组检查点] '{cfg.button.name}' 没有动画分配表，跳过姿态还原。", this);
                    return;
                }
                foreach (var asg in def.stepAssignments)
                {
                    if (asg?.passEntries == null) continue;
                    foreach (var e in asg.passEntries)
                    {
                        if (e == null) continue;
                        PoseAnimatorAtClipEnd(e.targetAnimator, e.animStateName);
                        PoseAnimatorAtClipEnd(e.secAnimator, e.secAnimStateName);
                    }
                }
            }
            else
            {
                // 上一步是普通步骤 → 把它配置的动画定格到结尾。
                // 注意不看 enableAnimation 开关：开关只管"点击该按钮时播不播动画"，
                // 检查点关心的是"这一步走完后模型该在什么姿态"——只要配了
                // 动画器+状态名就能定格（如 Z2 没开播放开关但配了 T1_A/T3-E）。
                bool posed = PoseAnimatorAtClipEnd(cfg.targetAnimator, cfg.animStateName);
                posed |= PoseAnimatorAtClipEnd(cfg.secAnimator, cfg.secAnimStateName);
                if (!posed)
                {
                    Debug.LogWarning($"[循环组检查点] 流程上一步 '{cfg.button.name}' 没有配置任何动画器+状态，" +
                                     $"没有\"播完姿态\"可还原，已跳过。", this);
                }
            }
        }

        /// <summary>
        /// 把一个 Animator 定格到指定状态动画的"最后一帧"：
        /// speed=0 冻结 + Play 到 normalizedTime=1（动画结尾）+ Update(0) 立即采样。
        /// 返回是否真的执行了定格（没配/无效/状态不存在 → false，状态不存在时告警）。
        /// </summary>
        private static bool PoseAnimatorAtClipEnd(Animator animator, string stateName)
        {
            if (animator == null || string.IsNullOrEmpty(stateName)) return false;
            if (!animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) return false;
            if (!animator.HasState(0, Animator.StringToHash(stateName)))
            {
                Debug.LogWarning($"[循环组检查点] Animator '{animator.name}' 上没有状态 '{stateName}'，跳过该条。", animator);
                return false;
            }

            animator.speed = 0f;                 // 定格不动（后续点步骤时会恢复 speed=1）
            animator.Play(stateName, 0, 1f);     // normalizedTime=1 → 动画结尾姿态
            animator.Update(0f);                 // 立即采样这一帧
            return true;
        }

        /// <summary>
        /// 为手动步骤定位重建起始姿态，不播放历史过程，也不触发历史事件。
        /// 普通步骤按本工序顺序收集前置动画；遇到调用按钮则展开其分配表。
        /// 子程序目标以当前装载调用为准，只收集到本遍目标步骤之前为止。
        /// </summary>
        /// <param name="group">当前工序配置。</param>
        /// <param name="targetIndex">目标在工序 subButtons 中的 0 基索引。</param>
        private void RestoreManualStepStartPose(MainButtonGroup group, int targetIndex)
        {
            RestoreManualPose(group, targetIndex, null);
        }

        /// <summary>
        /// 手动步骤和调用共用的姿态重建。调用目标只还原到该遍开始，不采样该遍动画。
        /// </summary>
        /// <param name="group">当前工序。</param>
        /// <param name="targetIndex">步骤或调用按钮的序列下标。</param>
        /// <param name="previousCall">切换前的调用定义；旧动画器即使不属于新调用也需要复位。</param>
        private void RestoreManualPose(MainButtonGroup group, int targetIndex, SubroutineDefinition previousCall)
        {
            if (group?.subButtons == null || targetIndex < 0 || targetIndex >= group.subButtons.Count) return;
            var target = group.subButtons[targetIndex];
            if (target?.button == null) return;

            // 循环入口与普通步骤共用前置姿态重建；调用折叠分支已提前返回。
            bool isEntry = subroutineGroupController != null && subroutineGroupController.IsEntryButton(target.button);
            var targetCall = subroutineController != null ? subroutineController.DefinitionOf(target.button) : null;

            bool isSubStep = subroutineController != null && subroutineController.IsStepButton(target.button);
            var currentCall = isSubStep ? subroutineController.CurrentCallButton : null;
            int stopIndex = isSubStep ? FindSubIndexByButton(group, currentCall) : targetIndex;
            if (stopIndex < 0) return;

            var poses = new List<KeyValuePair<Animator, string>>();
            var animators = new HashSet<Animator>();

            // 步骤/调用的起点也需要承接之前工序，不能回绑后丢掉主标题恢复的姿态。
            int mainIndex = mainButtonGroups.IndexOf(group);
            for (int m = 0; m < mainIndex; m++)
                CollectCompletedGroupPoses(mainButtonGroups[m], poses, animators);

            // 将目标自身动画器纳入初始姿态恢复，即使它没有任何前置动画。
            // 从后面的步骤回到第一步时，也不会残留后续步骤修改过的 Transform。
            // 对调用按钮，复位范围包含旧遍与新遍的动画器；不执行它们的本遍事件。
            if (previousCall?.stepAssignments != null)
                foreach (var assignment in previousCall.stepAssignments)
                    if (assignment != null) CollectManualPassPoses(assignment.passEntries, null, animators);

            if (isEntry)
            {
                // 回点 L5/L3 时，后续步骤独有的动画器也要清除残留，而非只采样最近一段。
                foreach (var configuredGroup in mainButtonGroups)
                    if (configuredGroup?.subButtons != null)
                        foreach (var config in configuredGroup.subButtons)
                            if (config != null) CollectManualBasePose(config, null, animators);
                if (subroutineController != null) subroutineController.CollectAnimators(animators);
            }
            else if (targetCall != null)
            {
                if (target.enableAnimation && (targetCall.directCall || targetCall.playbackMode == SubroutinePlaybackMode.HighlightTogether))
                    CollectManualBasePose(target, null, animators);
                if (targetCall.stepAssignments != null)
                    foreach (var assignment in targetCall.stepAssignments)
                        if (assignment != null) CollectManualPassPoses(assignment.passEntries, null, animators);
            }
            else if (isSubStep)
                CollectManualPassPoses(subroutineController.GetPassEntries(target.button), null, animators);
            else if (target.enableAnimation)
                CollectManualBasePose(target, null, animators);
            else return; // 纯说明/事件步骤不强制回绑模型。

            for (int i = 0; i <= stopIndex; i++)
            {
                var config = group.subButtons[i];
                if (config?.button == null) continue;
                // 调用目标停在装载前；不能把刚选中这遍的整套动画采样到结尾。
                if (i == stopIndex && !isSubStep) break;
                var definition = subroutineController != null ? subroutineController.DefinitionOf(config.button) : null;
                if (definition != null)
                {
                    if (config.enableAnimation && (definition.directCall || definition.playbackMode == SubroutinePlaybackMode.HighlightTogether))
                        CollectManualBasePose(config, poses, animators);
                    if (definition.stepAssignments == null) continue;
                    foreach (var assignment in definition.stepAssignments)
                    {
                        if (assignment?.stepButton == null) continue;
                        // 此处的目标属于当前调用；不能误用相同按钮在其他遍的动画。
                        if (i == stopIndex && isSubStep && assignment.stepButton == target.button) break;
                        CollectManualPassPoses(assignment.passEntries, poses, animators);
                    }
                    continue;
                }

                if (i == stopIndex) break; // 普通目标自身留给正常播放代码执行。
                if (subroutineController != null && subroutineController.IsAnyStepButton(config.button))
                    continue; // 共享子程序步骤已在调用分配表中展开，不按扁平列表重复采样。

                if (subroutineGroupController != null && subroutineGroupController.IsEntryButton(config.button))
                {
                    // 与入口检查点保持一致：前一步即使未开播放，也可能配置了参考姿态。
                    if (i > 0)
                    {
                        var previous = group.subButtons[i - 1];
                        if (previous != null && (subroutineController == null || !subroutineController.IsCallButton(previous.button)))
                            CollectManualBasePose(previous, poses, animators);
                    }
                }
                else if (config.enableAnimation)
                    CollectManualBasePose(config, poses, animators);
            }

            // 入口前一步即使关闭播放，也可能配置了检查点参考动画，保持原配置语义。
            if (isEntry && targetIndex > 0)
            {
                var previous = group.subButtons[targetIndex - 1];
                if (previous != null && !previous.enableAnimation &&
                    (subroutineController == null || !subroutineController.IsCallButton(previous.button)))
                    CollectManualBasePose(previous, poses, animators);
            }

            // 先恢复动画绑定的初始值，再按实际流程依次采样结束帧。
            // 不能只采样最近的一段：不同动画可能分别控制不同轴或不同对象。
            foreach (var animator in animators)
            {
                animator.Rebind();
                animator.speed = 0f;
                animator.Update(0f);
            }
            foreach (var pose in poses)
                PoseAnimatorAtClipEnd(pose.Key, pose.Value);
        }

        /// <summary>
        /// 手动选择主标题时，清除后续动画残留，重建前置工序全部完成后的姿态并冻结。
        /// 前置工序没有有效动画（例如机床准备）时，才使用当前模块首个有效动画的开始帧。
        /// </summary>
        /// <param name="mainIndex">目标主标题的 0 基下标。</param>
        /// <returns>是否已采样前置结束姿态或当前首帧；false 时使用原有首项初始化。</returns>
        private bool RestoreManualMainStartPose(int mainIndex)
        {
            var animators = new HashSet<Animator>();
            var completedPoses = new List<KeyValuePair<Animator, string>>();

            // 累积前面各工序，才能保留由不同动画分别控制的节点。
            // 子程序按各次调用分配表展开到最后一遍；只采样动画，不补触发历史事件。
            for (int i = 0; i < mainIndex; i++)
                CollectCompletedGroupPoses(mainButtonGroups[i], completedPoses, animators);

            // 清除所有当前可见动画器上的后续姿态，支持从后面的主标题回点前面。
            foreach (var group in mainButtonGroups)
            {
                if (group?.subButtons == null) continue;
                foreach (var config in group.subButtons)
                    if (config != null) CollectManualBasePose(config, null, animators);
            }
            if (subroutineController != null) subroutineController.CollectAnimators(animators);

            foreach (var animator in animators)
            {
                if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) continue;
                animator.Rebind();
                animator.speed = 0f;
                animator.Update(0f);
            }
            if (completedPoses.Count > 0)
            {
                foreach (var pose in completedPoses)
                    PoseAnimatorAtClipEnd(pose.Key, pose.Value);
                return true; // 避免再被本模块首帧覆盖。
            }
            var currentGroup = mainButtonGroups[mainIndex];
            if (currentGroup?.subButtons == null) return false;
            foreach (var config in currentGroup.subButtons)
            {
                if (config?.button == null) continue;
                var definition = subroutineController != null ? subroutineController.DefinitionOf(config.button) : null;
                if (config.enableAnimation && definition != null && (definition.directCall || definition.playbackMode == SubroutinePlaybackMode.HighlightTogether))
                {
                    bool posed = PoseAnimatorAtClipStart(config.targetAnimator, config.animStateName);
                    posed |= PoseAnimatorAtClipStart(config.secAnimator, config.secAnimStateName);
                    if (posed) return true;
                }
                if (definition?.stepAssignments != null)
                    foreach (var assignment in definition.stepAssignments)
                    {
                        if (assignment?.passEntries == null) continue;
                        bool posed = false;
                        foreach (var entry in assignment.passEntries)
                        {
                            if (entry == null) continue;
                            posed |= PoseAnimatorAtClipStart(entry.targetAnimator, entry.animStateName);
                            posed |= PoseAnimatorAtClipStart(entry.secAnimator, entry.secAnimStateName);
                        }
                        if (posed) return true;
                    }
                if (!config.enableAnimation || (subroutineController != null && subroutineController.IsAnyStepButton(config.button))) continue;
                bool basePosed = PoseAnimatorAtClipStart(config.targetAnimator, config.animStateName);
                basePosed |= PoseAnimatorAtClipStart(config.secAnimator, config.secAnimStateName);
                if (basePosed) return true;
            }
            return false;
        }

        /// <summary>冻结并采样一个有效状态的开始帧；未配置的占位状态直接跳过。</summary>
        private static bool PoseAnimatorAtClipStart(Animator animator, string stateName)
        {
            if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) return false;
            if (string.IsNullOrEmpty(stateName) || !animator.HasState(0, Animator.StringToHash(stateName))) return false;
            animator.speed = 0f;
            animator.Play(stateName, 0, 0f);
            animator.Update(0f);
            return true;
        }

        /// <summary>
        /// 收集一道工序完整结束时的动画采样顺序；调用按钮展开各遍分配表，共享步骤不重复计算。
        /// 只读取配置，不改变当前装载调用，不触发工序、步骤或本遍事件。
        /// </summary>
        private void CollectCompletedGroupPoses(MainButtonGroup group,
            List<KeyValuePair<Animator, string>> poses, HashSet<Animator> animators)
        {
            if (group?.subButtons == null) return;
            for (int i = 0; i < group.subButtons.Count; i++)
            {
                var config = group.subButtons[i];
                if (config?.button == null) continue;
                var definition = subroutineController != null ? subroutineController.DefinitionOf(config.button) : null;
                if (definition != null)
                {
                    if (config.enableAnimation && (definition.directCall || definition.playbackMode == SubroutinePlaybackMode.HighlightTogether))
                        CollectManualBasePose(config, poses, animators);
                    if (definition.stepAssignments != null)
                        foreach (var assignment in definition.stepAssignments)
                            if (assignment?.stepButton != null) CollectManualPassPoses(assignment.passEntries, poses, animators);
                    continue;
                }
                if (subroutineController != null && subroutineController.IsAnyStepButton(config.button)) continue;
                if (subroutineGroupController != null && subroutineGroupController.IsEntryButton(config.button))
                {
                    // 保持与组入口检查点一致：普通前一步即使关闭播放，也可配置参考姿态。
                    var previous = i > 0 ? group.subButtons[i - 1] : null;
                    if (previous != null && (subroutineController == null || !subroutineController.IsCallButton(previous.button)))
                        CollectManualBasePose(previous, poses, animators);
                }
                else if (config.enableAnimation)
                    CollectManualBasePose(config, poses, animators);
            }
        }

        /// <summary>将普通步骤的双动画配置追加到手动姿态采样队列。</summary>
        /// <param name="config">步骤配置。</param>
        /// <param name="poses">结束姿态队列；为 null 时只收集动画器，不采样该状态。</param>
        /// <param name="animators">需要还原初始姿态的有效动画器集合。</param>
        private static void CollectManualBasePose(SubButtonConfig config,
            List<KeyValuePair<Animator, string>> poses, HashSet<Animator> animators)
        {
            CollectManualPose(config.targetAnimator, config.animStateName, poses, animators);
            CollectManualPose(config.secAnimator, config.secAnimStateName, poses, animators);
        }

        /// <summary>收集本次调用某步骤的全部双动画条目；不调用 onPassEvent。</summary>
        private static void CollectManualPassPoses(List<SubButtonLoopAnimation> entries,
            List<KeyValuePair<Animator, string>> poses, HashSet<Animator> animators)
        {
            if (entries == null) return;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                CollectManualPose(entry.targetAnimator, entry.animStateName, poses, animators);
                CollectManualPose(entry.secAnimator, entry.secAnimStateName, poses, animators);
            }
        }

        /// <summary>只收集可用状态，跳过失效引用、隐藏模型与未配置的占位状态。</summary>
        private static void CollectManualPose(Animator animator, string stateName,
            List<KeyValuePair<Animator, string>> poses, HashSet<Animator> animators)
        {
            if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) return;
            if (string.IsNullOrEmpty(stateName) || !animator.HasState(0, Animator.StringToHash(stateName))) return;
            animators.Add(animator);
            if (poses != null) poses.Add(new KeyValuePair<Animator, string>(animator, stateName));
        }

        /// <summary>
        /// 全盘完成判定：处于最后一道工序且其步骤全部完成时，触发一次 onSequenceCompleted。
        /// sequenceCompletionRaised 闸门保证事件只发一次（重复点末步不会重复触发）。
        /// </summary>
        private void CheckOverallCompletion()
        {
            bool isLastMain = mainButtonGroups.Count > 0 && (currentMainIndex == mainButtonGroups.Count - 1);
            if (isLastMain && isCurrentSubSequenceFinished && !sequenceCompletionRaised)
            {
                sequenceCompletionRaised = true;
                onSequenceCompleted?.Invoke();
            }
        }

        // ============================ 整体复位 ============================

        /// <summary>
        /// 整个序列复位到第一工序的初始状态：游标归零、动画归零、模型姿态还原、
        /// 面板恢复到第一工序的样子。Start 时和"自动播放重开"时调用。
        /// </summary>
        public void ResetSequence()
        {
            bool resumeAutoPlay = isAutoPlaying;    // 记住复位前的播放意图
            StopAutoPlay();
            groupedCallInProgress = null;
            if (!isInitialized) InitializeVisualsAndListeners();

            // 游标与状态归零
            currentMainIndex = 0;
            currentSubIndex = -1;
            isCurrentSubSequenceFinished = false;
            sequenceCompletionRaised = false;
            remainingStepDuration = 0f;
            isCurrentMainPrepared = false;

            nextSubIndexOverride = -1;

            // 子程序整体复位：全部子程序计数清零 + 按钮重新隐藏
            if (subroutineController != null) subroutineController.ResetAll();

            // 循环组整体复位：全部调用按钮容器收起
            if (subroutineGroupController != null) subroutineGroupController.ResetAll();

            // 收集全部相关 Animator（基础字段 + 子程序分配表）→ 再从它们的子树找旋转器
            var animatorSet = new HashSet<Animator>();
            foreach (var group in mainButtonGroups)
            {
                if (group?.subButtons == null) continue;
                foreach (var sub in group.subButtons)
                {
                    if (sub == null) continue;
                    if (sub.targetAnimator != null) animatorSet.Add(sub.targetAnimator);
                    if (sub.secAnimator != null) animatorSet.Add(sub.secAnimator);
                }
            }
            if (subroutineController != null) subroutineController.CollectAnimators(animatorSet);
            var rotators = new HashSet<VisualUtils.SmoothAxisRotator>();
            foreach (var anim in animatorSet)
                if (anim != null)
                    foreach (var rotator in anim.GetComponentsInChildren<VisualUtils.SmoothAxisRotator>(true))
                        rotators.Add(rotator);
            // 隐藏模型上的 Awake 可能尚未执行，先捕获初始姿态，再重绑定 Animator。
            // 顺序：Capture（记录初始四元数）→ StopAllSubAnimations（Rebind 回初始）→ Reset（强制写回初始姿态）
            foreach (var rotator in rotators) rotator.CaptureInitialRotation();
            StopAllSubAnimations();
            foreach (var rotator in rotators) rotator.ResetRotation();

            if (mainButtonGroups.Count > 0 && mainButtonGroups[0] != null)
            {
                // 复用第一工序的场景绑定恢复面板和模型，不依赖全场景快照组件。
                // （即：直接"激活第 0 道工序"来完成复位后的界面初始化）
                ExecuteMainButtonStep(0);
                TryForceRebuildGroupScrollView(mainButtonGroups[0]);
            }

            UpdateAllButtonStates();
            // 复位前就在自动播放 → 复位后继续播（如"末尾重播"场景）
            if (resumeAutoPlay && currentMode == OperationMode.AutoRun) StartAutoPlay();
        }

        // ============================ 外观刷新 ============================

        /// <summary>
        /// 全量刷新所有主/子按钮的图标与可交互状态。
        /// 规则：
        ///   * 图标——当前选中的用 Selected 图标，其余用 Default 图标
        ///   * 可交互——自由模式下全部可点；严格模式下只有"下一个"解锁；
        ///     自动模式下强制全部不可点
        /// 点击/模式切换/复位都会调用，写法上保持"全量重算"以保证状态自愈。
        /// </summary>
        private void UpdateAllButtonStates()
        {
            // 循环组链路高亮（父级）：游标是调用/子程序按钮时，把所属组的入口
            // 按钮（和当前调用按钮）加进集合——三层链的父级部分。
            // 入口按钮自身在序列里，它的"选中"由游标分量统一处理，无需特殊逻辑。
            groupHighlight.Clear();
            Button cursorButton = null;
            if (currentMainIndex >= 0 && currentMainIndex < mainButtonGroups.Count && currentSubIndex >= 0)
            {
                var cursorGroup = mainButtonGroups[currentMainIndex];
                if (cursorGroup?.subButtons != null && currentSubIndex < cursorGroup.subButtons.Count)
                    cursorButton = cursorGroup.subButtons[currentSubIndex]?.button;
            }
            if (subroutineGroupController != null)
                subroutineGroupController.CollectHighlight(groupHighlight, cursorButton);
            var activeCall = subroutineController?.CurrentDefinition;
            if (activeCall?.directCall == true && cursorButton != null && subroutineController.IsStepButton(cursorButton))
                groupHighlight.Add(activeCall.callButton);
            var groupedCall = CurrentGroupedCall;
            if (groupedCall != null && groupedCall.callButton == cursorButton && groupedCall.stepAssignments != null)
                foreach (var assignment in groupedCall.stepAssignments)
                    if (assignment?.stepButton != null) groupHighlight.Add(assignment.stepButton);

            for (int m = 0; m < mainButtonGroups.Count; m++)
            {
                var group = mainButtonGroups[m];
                if (group == null) continue;

                bool isCurrentMain = (m == currentMainIndex);
                // 严格顺序模式的解锁规则：当前工序完成后，下一道工序才亮起来
                bool isNextMainUnlocked = (m == currentMainIndex + 1 && isCurrentSubSequenceFinished);

                bool mainInteractable = allowFreeClickInManual || isNextMainUnlocked;

                if (group.mainButton != null)
                {
                    if (isCurrentMain)
                        // 当前工序按钮：自由模式下仍可点（可反复切回），图标高亮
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

                        // 选中 = 游标所在步骤（入口/普通/调用/子程序统一），或高亮链上的父级
                        bool isSelectedSub = (isCurrentMain && s == currentSubIndex)
                                             || groupHighlight.Contains(subConfig.button);
                        // 严格模式的解锁目标：子程序循环中是"回头目标"，其余为当前步骤 +1
                        bool isNextSubUnlocked = isCurrentMain && !isCurrentSubSequenceFinished &&
                            (nextSubIndexOverride >= 0
                                ? s == nextSubIndexOverride
                                : s == currentSubIndex + 1);

                        bool isGroupedStep = groupedCall != null && subroutineController.IsStepButton(subConfig.button);
                        bool subInteractable = !isGroupedStep && (allowFreeClickInManual || isNextSubUnlocked);

                        if (isSelectedSub)
                            SetButtonAppearance(subConfig.button, subSelectedSprite, !isGroupedStep && allowFreeClickInManual);
                        else
                            SetButtonAppearance(subConfig.button, subDefaultSprite, subInteractable);
                    }
                }
            }
        }

        /// <summary>
        /// 设置单个按钮的外观：图标交换 + Scale 自愈 + 可交互状态 + 视觉组件复位。
        /// </summary>
        private void SetButtonAppearance(Button btn, Sprite sprite, bool interactable)
        {
            if (btn == null) return;

            // Scale=0 自愈（同 RegisterButton 里的防御）
            if (btn.transform.localScale.sqrMagnitude < 0.001f)
            {
                btn.transform.localScale = Vector3.one;
            }

            if (btn.image != null && sprite != null)
            {
                btn.image.sprite = sprite;
            }

            // 自动运行模式下一律禁用点击（推进只由协程驱动）；
            // 此处 interactable 参数在自动模式下被覆盖，手动模式下原样生效
            btn.interactable = currentMode != OperationMode.AutoRun && groupedCallInProgress == null && interactable;

            // 按钮不可交互时把悬停/按压的缩放动画复位，避免带着放大状态被禁用
            if (visualCache.TryGetValue(btn, out var visual))
            {
                visual.EnsureValidScale();
                if (!btn.interactable)
                {
                    visual.ForceResetScale();
                }
            }
        }

        /// <summary>程序化触发点击的按压视觉反馈（自动播放时无人真点按钮）</summary>
        private void TriggerClickVisual(Button btn)
        {
            if (btn != null && visualCache.TryGetValue(btn, out var visual))
            {
                visual.EnsureValidScale();
                visual.PlayClickAnimation();
            }
        }
    }
}
