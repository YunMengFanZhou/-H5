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
        /// (工序索引, 段首下标) → 该段已完成的循环遍数。
        /// 每一段子程序（连续的特殊步骤排）有自己独立的计数器，段与段互不串扰——
        /// 第一段跑完 5 遍后，第二段（无论是否先点它的 M98）都从自己的第 1 遍开始。
        /// </summary>
        private readonly Dictionary<(int mainIndex, int segStart), int> subroutineLoopCounters = new Dictionary<(int, int), int>();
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

        // ============================ 子程序辅助 ============================

        /// <summary>
        /// 读取某工序某一段子程序当前的循环计数（已完成的遍数，默认 0）。
        /// 公开供外部（UI 显示、回归测试）读取。
        /// </summary>
        public int GetSubroutineLoopCounter(int mainIndex, int segmentStart) =>
            subroutineLoopCounters.TryGetValue((mainIndex, segmentStart), out int value) ? value : 0;

        /// <summary>
        /// 本步骤所在"连续子程序段"的第一个下标（向前走，直到遇到非子程序步骤）
        /// </summary>
        private static int SubroutineSegmentStart(MainButtonGroup group, int index)
        {
            int start = index;
            var subs = group?.subButtons;
            if (subs == null) return start;
            for (int i = index - 1; i >= 0; i--)
            {
                var cfg = subs[i];
                if (cfg == null || !cfg.isSubroutineStep) break;
                start = i;
            }
            return start;
        }

        /// <summary>
        /// 本步骤所在"连续子程序段"的最后一个下标（向后走，直到遇到非子程序步骤）
        /// </summary>
        private static int SubroutineSegmentEnd(MainButtonGroup group, int index)
        {
            int end = index;
            var subs = group?.subButtons;
            if (subs == null) return end;
            for (int i = index + 1; i < subs.Count; i++)
            {
                var cfg = subs[i];
                if (cfg == null || !cfg.isSubroutineStep) break;
                end = i;
            }
            return end;
        }

        /// <summary>
        /// 从本段第一个步骤向前找最近的"子程序调用按钮"，返回它配置的 L 值（至少 1）。
        /// 段前没有特殊子按钮的启动按钮时默认 1 遍（不回头）——支持一个工序里多段子程序各带各的 L。
        /// </summary>
        private static int SubroutineLoopTarget(MainButtonGroup group, int segmentStart)
        {
            var subs = group?.subButtons;
            if (subs == null || segmentStart <= 0) return 1;
            for (int i = segmentStart - 1; i >= 0; i--)
            {
                var cfg = subs[i];
                if (cfg != null && cfg.isSubroutineCall)
                    return Mathf.Max(1, cfg.subroutineLoopCount);
            }
            return 1;
        }

        /// <summary>
        /// 从 fromIndex 起向后找第一个"子程序步骤"的下标——即本 M98 之后最近一段的段首。
        /// 找不到返回 -1（M98 后面没有子程序段时，重置操作自然跳过）。
        /// </summary>
        private static int FindNextSegmentStart(MainButtonGroup group, int fromIndex)
        {
            var subs = group?.subButtons;
            if (subs == null) return -1;
            for (int i = Mathf.Max(0, fromIndex); i < subs.Count; i++)
                if (subs[i] != null && subs[i].isSubroutineStep) return i;
            return -1;
        }

        /// <summary>清掉某工序全部子程序段的循环计数（进入该工序时调用，对应"程序从头执行"）</summary>
        private void ClearGroupSubroutineCounters(int mainIndex)
        {
            // 先收集再删除：不能在遍历 Keys 的同时修改字典
            var stale = new List<(int, int)>();
            foreach (var key in subroutineLoopCounters.Keys)
                if (key.mainIndex == mainIndex) stale.Add(key);
            foreach (var key in stale) subroutineLoopCounters.Remove(key);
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
                while (remainingStepDuration > 0f && IsAutoPlayCurrent(version))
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
        /// 冻结首个子按钮动画到第 0 帧、刷新全部按钮外观。
        /// 手动点击主按钮 / 自动播放进入新工序时都会走到这里。
        /// </summary>
        private void ExecuteMainButtonStep(int mainIndex)
        {
            if (mainIndex < 0 || mainIndex >= mainButtonGroups.Count) return;

            // 重置该工序的推进状态（游标回到"未点任何步骤"）
            currentMainIndex = mainIndex;
            currentSubIndex = -1;
            remainingStepDuration = 0f;
            sequenceCompletionRaised = false;
            isCurrentMainPrepared = false;

            var currentGroup = mainButtonGroups[currentMainIndex];
            if (currentGroup == null) return;

            // 进入工序即清掉该工序全部段的循环计数
            //（对应"程序从头执行"；各段的 M98 调用按钮执行时还会再清零自己那一段）
            ClearGroupSubroutineCounters(mainIndex);
            nextSubIndexOverride = -1;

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
            // 先完成模型激活和初始化，再采样第一帧，避免对隐藏 Animator 播放。
            ApplyFirstSubButtonFirstFrame(currentGroup);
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

///子程序记录===========================================================================
            // 跨工序点击（手动自由模式）：先补一次工序激活，保证面板/模型就位
            if (currentMainIndex != mainIndex) ExecuteMainButtonStep(mainIndex);

            // 每次执行都重算"下一步指向"；回头标记由下方子程序循环逻辑按需重新设置
            nextSubIndexOverride = -1;

            // 计算本步骤所属"连续段"的段首（子程序步骤才有段，其余为 -1）。
            // 循环计数按段隔离：每段自己的遍数互不串扰
            int mySegStart = subConfig.isSubroutineStep ? SubroutineSegmentStart(currentGroup, subIndex) : -1;

            // 记录执行本步骤时"本段"的循环遍数（用于选取"本遍动画"与测算时长）
            int loopIndexAtExecution = mySegStart >= 0 ? GetSubroutineLoopCounter(mainIndex, mySegStart) : 0;

            // [调试] 每次执行子程序（特殊）步骤时打印当前是第几遍（L 取自本段前面的 M98）
            if (subConfig.isSubroutineStep)
            {
                int debugTarget = SubroutineLoopTarget(currentGroup, mySegStart);
                Debug.Log($"[子程序] 工序{mainIndex} '{currentGroup.mainButton?.name}' 的特殊按钮 '{subConfig.button?.name}' —— 当前第 {loopIndexAtExecution + 1} 遍（本段共 {debugTarget} 遍）", this);
            }

            //子程序调用按钮：执行即清零"它之后最近一段"的循环计数
            //（对应"调用子程序，子程序从第一遍开始"；各段计数独立，
            //  即使不点 M98 直接点下一段的步骤，也不会继承上一段的遍数）
            if (subConfig.isSubroutineCall)
            {
                int nextSegStart = FindNextSegmentStart(currentGroup, subIndex + 1);
                if (nextSegStart >= 0)
                {
                    subroutineLoopCounters[(mainIndex, nextSegStart)] = 0;
                }
            }

            // 推进游标；点到最后一个步骤时标记本工序完成
            currentMainIndex = mainIndex;
            currentSubIndex = subIndex;
            isCurrentSubSequenceFinished = subIndex == currentGroup.subButtons.Count - 1;

            // 子程序收尾：本步是它所在"连续段"的最后一个步骤时，已完成遍数 +1；
            // 未计满本段 M98 配置的 L 值 → 工序不算完成，下一步跳回本段第一个步骤
            //（按连续段识别，一个工序里可以有多段子程序各循环各的，互不越界）
            if (subConfig.isSubroutineStep && subIndex == SubroutineSegmentEnd(currentGroup, subIndex))
            {
                int segStart = mySegStart;   // 本段段首（上面已算好）
                int loopTarget = SubroutineLoopTarget(currentGroup, segStart);
                int loopNow = loopIndexAtExecution + 1;
                subroutineLoopCounters[(mainIndex, segStart)] = loopNow;
                if (loopNow < loopTarget)
                {
                    isCurrentSubSequenceFinished = false;
                    nextSubIndexOverride = segStart;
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

            // 播放该步动画：speed=1 确保之前的"首帧冻结"被解除，从头正常播放。
            // 子程序步骤优先走"按遍数区分"的动画列表：当前第几遍播第几个条目
            //（超出列表数量时重复最后一个条目），从而实现"每走完一遍，动画全部切换"
            if (subConfig.isSubroutineStep && subConfig.loopAnimations != null && subConfig.loopAnimations.Count > 0)
            {
                var entry = subConfig.loopAnimations[Mathf.Clamp(loopIndexAtExecution, 0, subConfig.loopAnimations.Count - 1)];
                if (entry.targetAnimator != null && entry.targetAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(entry.animStateName))
                {
                    entry.targetAnimator.speed = 1f;
                    entry.targetAnimator.Play(entry.animStateName, 0, 0f);
                    entry.targetAnimator.Update(0f);
                }
                if (entry.secAnimator != null && entry.secAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(entry.secAnimStateName))
                {
                    entry.secAnimator.speed = 1f;
                    entry.secAnimator.Play(entry.secAnimStateName, 0, 0f);
                    entry.secAnimator.Update(0f);
                }
            }
            else if (subConfig.enableAnimation)
            {
                if (subConfig.targetAnimator != null && subConfig.targetAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(subConfig.animStateName))
                {
                    subConfig.targetAnimator.speed = 1f; // 恢复正常播放速度
                    subConfig.targetAnimator.Play(subConfig.animStateName, 0, 0f);
                    subConfig.targetAnimator.Update(0f);
                }
                if (subConfig.secAnimator != null && subConfig.secAnimator.isActiveAndEnabled && !string.IsNullOrEmpty(subConfig.secAnimStateName))
                {
                    subConfig.secAnimator.speed = 1f; // 恢复正常播放速度
                    subConfig.secAnimator.Play(subConfig.secAnimStateName, 0, 0f);
                    subConfig.secAnimator.Update(0f);
                }
            }

            // 记录本步骤总时长（动画实际时长+过渡延迟）：
            // 自动模式下它决定推进节奏，也在切手动时被保留用于"接续等待"。
            // 子程序步骤按"本遍动画"测算，其余沿用基础测算
            remainingStepDuration = (subConfig.isSubroutineStep && subConfig.loopAnimations != null && subConfig.loopAnimations.Count > 0)
                ? subConfig.GetSubroutineStepDuration(loopIndexAtExecution)
                : subConfig.GetTotalStepDuration();
            onSubButtonCompleted?.Invoke(mainIndex, subIndex);

            UpdateAllButtonStates();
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
                    if (sub == null || !sub.enableAnimation) continue;

                    if (sub.targetAnimator != null) animators.Add(sub.targetAnimator);
                    if (sub.secAnimator != null) animators.Add(sub.secAnimator);
                }
            }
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
            if (currentMode == OperationMode.AutoRun) return;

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
            if (currentMode == OperationMode.AutoRun) return;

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
                if (mainIndex == currentMainIndex && isNextStep)
                {
                    ExecuteSubButtonStep(mainIndex, subIndex);
                    CheckOverallCompletion();
                }
            }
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
            if (!isInitialized) InitializeVisualsAndListeners();

            // 游标与状态归零
            currentMainIndex = 0;
            currentSubIndex = -1;
            isCurrentSubSequenceFinished = false;
            sequenceCompletionRaised = false;
            remainingStepDuration = 0f;
            isCurrentMainPrepared = false;

            // 子程序循环状态全部归零（ExecuteMainButtonStep(0) 还会重置第 0 道工序的计数）
            subroutineLoopCounters.Clear();
            nextSubIndexOverride = -1;

            // 收集所有步骤动画涉及的 SmoothAxisRotator（演示图/剖面图上的自转组件）
            var rotators = new HashSet<VisualUtils.SmoothAxisRotator>();
            foreach (var group in mainButtonGroups)
            {
                if (group?.subButtons == null) continue;
                foreach (var sub in group.subButtons)
                {
                    if (sub == null) continue;
                    if (sub.targetAnimator != null)
                        foreach (var rotator in sub.targetAnimator.GetComponentsInChildren<VisualUtils.SmoothAxisRotator>(true))
                            rotators.Add(rotator);
                    if (sub.secAnimator != null)
                        foreach (var rotator in sub.secAnimator.GetComponentsInChildren<VisualUtils.SmoothAxisRotator>(true))
                            rotators.Add(rotator);
                }
            }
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

                        bool isSelectedSub = (isCurrentMain && s == currentSubIndex);
                        // 严格模式的解锁目标：子程序循环中是"回头目标"，其余为当前步骤 +1
                        bool isNextSubUnlocked = isCurrentMain &&
                            (nextSubIndexOverride >= 0
                                ? s == nextSubIndexOverride
                                : s == currentSubIndex + 1);

                        bool subInteractable = allowFreeClickInManual || isNextSubUnlocked;

                        if (isSelectedSub)
                            SetButtonAppearance(subConfig.button, subSelectedSprite, allowFreeClickInManual);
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
            btn.interactable = (currentMode == OperationMode.AutoRun) ? false : interactable;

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
