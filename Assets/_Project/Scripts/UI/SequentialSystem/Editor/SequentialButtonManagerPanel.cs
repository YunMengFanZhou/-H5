using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// 新 Inspector 面板的阅读导航（本文件只在 Unity 编辑器内使用）
// 1. SequentialButtonManagerEditor：工序选择、步骤列表、步骤详情、批量填写。
// 2. AnimationStateSearchDropdown：输入关键字搜索 Animator 状态的弹窗。
// 3. SubroutineConfigurationEditor：每次子程序调用的步骤、动画、事件配置。
// 4. ConfigurationListTools：两个面板共用的列表绘制、增删复制、排序和拖入工具。
//
// 调用入口：另一个文件 SequentialButtonManagerEditor.cs 的 OnInspectorGUI()
//           → 本文件 DrawConfigurationInspector() → DrawStepPanel()。
// 数据流：组件的已有配置 → serializedObject.Update() → 绘制/修改属性
//         → ApplyModifiedProperties() → 写回同一组件（原始面板也读这份数据）。
//
// 常见术语：
//   target / targets：Editor 基类提供的当前编辑对象 / 当前多选的对象。
//   SerializedObject：目标组件的序列化编辑入口，不是另建一份教学配置。
//   SerializedProperty：某个字段或列表项的编辑句柄，修改后需要提交才写回。
//   ref 参数：方法可以修改调用者传入的变量，例如添加后更新选中项索引。
//   Action：一段可被调用的操作；Action<T> 会额外接收一个 T 类型参数。
//   void 方法没有返回值，但可能修改属性、界面状态或调用回调；详见方法注释。
// 索引内部从 0 开始；界面通常显示 index + 1，便于用户阅读。
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// 工序/步骤的新 Inspector。只负责编辑配置，不负责运行时播放动画。
    /// partial 表示与另一个文件的同名类合成一个类，因此可直接调用原始面板方法。
    /// </summary>
    public partial class SequentialButtonManagerEditor
    {
        // —— 面板浏览状态：仅供当前 Editor 实例使用，不保存为场景配置 ——
        private int panelTab;                // 当前页签：0 步骤配置，1 全局设置，2 原始面板。
        private int groupIndex;              // 当前编辑的工序在 mainButtonGroups 中的位置。
        private int stepIndex;               // 当前编辑的步骤在当前工序 subButtons 中的位置。
        private string stepSearch = "";      // 按钮名称筛选词；忽略大小写，空字符串表示全部。
        private Vector2 stepScroll;          // 步骤列表滚动偏移；切换工序时清零。
        // HashSet 保证同一步不会重复勾选。readonly 只禁止换集合，仍可 Add/Clear。
        private readonly HashSet<int> batchSelection = new HashSet<int>();
        private bool showBatch;              // 是否展开批量工具，同时控制列表勾选框是否显示。
        private bool showGroupEvent;         // 是否展开“工序设置”，含工序按钮与事件。
        private bool showTiming;             // 是否展开当前步骤的时间、Clip 和保底时长设置。
        private bool showStepEvent;          // 是否展开当前步骤的 onClicked 事件编辑区。
        // 只在无法唯一识别按钮容器时，临时允许指定 Scroll View 或 Content。
        private bool chooseStepButtonSource;
        private Transform stepButtonSource;
        private string stepButtonImportMessage;

        // —— 批量填写的临时输入：点“应用”才写入已勾选步骤 ——
        private bool onlyEmpty = true;       // true：动画器仅填空项；false：允许替换已有动画器。
        private Animator batchPrimary;       // 待批量赋予的演示 Animator；null 表示不处理。
        private Animator batchSecondary;     // 待批量赋予的剖面 Animator；null 表示不处理。
        private bool applyDelay;             // 是否将 batchDelay 同时写入所选步骤。
        private float batchDelay = 0.5f;      // 待应用的过渡延迟，单位秒，须为有限非负数。

        /// <summary>新面板总入口：处理页签、读取配置、绘制内容并提交修改。</summary>
        /// <remarks>
        /// 无参数、无返回值。读取 Editor 自带的 targets/serializedObject。
        /// 多选对象或选择原始页签时转交 DrawLegacyInspector；新面板在播放时只读。
        /// Unity 会因布局、重绘和输入事件反复绘制，并非只在点击时调用一次。
        /// </remarks>
        private void DrawConfigurationInspector()
        {
            if (targets.Length != 1)
            {
                EditorGUILayout.HelpBox("多对象编辑使用原始面板。步骤配置面板请只选择一个管理器。", MessageType.Info);
                DrawLegacyInspector();
                return;
            }
            panelTab = GUILayout.Toolbar(panelTab, new[] { "步骤配置", "全局设置", "原始面板 / 索引工具" });
            if (panelTab == 2)
            {
                EditorGUILayout.HelpBox("原有索引会按层级重新生成列表。嵌套调用按钮可能被遗漏，请核对索引后的列表；可用 Ctrl+Z 撤销。", MessageType.Warning);
                DrawLegacyInspector();
                return;
            }
            // 先同步组件最新数据，避免使用上次绘制留下的属性值。
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (panelTab == 1)
                    DrawPropertiesExcluding(serializedObject, "m_Script", "mainButtonGroups");
                else
                    DrawStepPanel();
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                EditorGUILayout.HelpBox("播放期间仅查看配置，请停止播放后编辑。", MessageType.Info);
            // 将本轮字段修改写回组件，并交由 Unity 记录 Undo / Prefab 修改。
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>绘制“工序 → 步骤列表 → 当前步骤详情”的主体界面。</summary>
        /// <remarks>
        /// 无参数、无返回值。通过 serializedObject 读取 mainButtonGroups。
        /// 会更新当前选中项、搜索词、滚动位置与勾选集合，并编辑组件里的步骤配置。
        /// 结构增删交给 ConfigurationListTools；动画播放仍由运行时 Manager 处理。
        /// </remarks>
        private void DrawStepPanel()
        {
            // 【先看整体】本方法按界面从上到下绘制，共分 9 段：
            // ① 取得工序列表并处理空列表；② 选择工序；③ 编辑工序设置；
            // ④ 准备步骤搜索和类型查询；⑤ 绘制每一步；⑥ 添加与批量操作；
            // ⑦ 显示当前步骤详情；⑧ 按按钮类型显示动画；⑨ 显示时间和事件。
            //
            // 要区分两类变化：
            //   groupIndex / stepIndex / 搜索词等变化：只改变“正在看什么”。
            //   PropertyField 或列表工具修改属性：改变“组件配置了什么”。
            // 普通字段在外层 DrawConfigurationInspector 末尾统一提交；
            // 列表增删工具会立即提交并 ExitGUI，下一轮再绘制新结构。

            // ==================== ① 取得工序列表，处理首次配置 ====================
            // groups：整个工序列表；后面的 group 是当前工序，steps 是其步骤列表。
            // var 让编译器推断类型，此处 groups 实际是 SerializedProperty。
            // FindProperty 按 C# 字段名查找，并不是按 Inspector 上的中文标题查找。
            var groups = serializedObject.FindProperty("mainButtonGroups");

            // Space 只增加界面间距，LabelField 只显示文字，都不修改配置。
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("工序", EditorStyles.boldLabel);

            // arraySize 对应 List.Count。没有工序时不能访问第 0 项，先给添加入口。
            if (groups.arraySize == 0)
            {
                EditorGUILayout.HelpBox("点击新增工序，然后拖入工序按钮。", MessageType.Info);

                // NewGroup 在这里没有括号：传入的是“初始化方法”，不是立即执行它。
                // 真正点击添加时，工具才扩容列表 → 调用 NewGroup → 选中新项 → 提交。
                // ref groupIndex 允许工具把新工序的下标传回本面板。
                ConfigurationListTools.AddButton(groups, ref groupIndex, "添加工序", ConfigurationListTools.NewGroup);

                // 结束本次方法调用，避免后面的代码读取不存在的工序。
                return;
            }

            // ==================== ② 绘制工序选择器 ====================
            // 删除工序或执行撤销后，旧索引可能超出新列表；Clamp 将它限制在有效范围。
            groupIndex = Mathf.Clamp(groupIndex, 0, groups.arraySize - 1);

            // names 只是下拉框的显示文案，不是另外保存的工序数据。
            var names = new string[groups.arraySize];
            for (int i = 0; i < names.Length; i++)
            {
                // GetArrayElementAtIndex(i)：取得第 i 个 MainButtonGroup 的编辑句柄。
                // FindPropertyRelative：从该工序内部继续找字段，而不是从组件根部找。
                var item = groups.GetArrayElementAtIndex(i);

                // $ 字符串插值把变量放到文字里，例如“1. 机床准备-btn · 4 步”。
                // 内部下标 i 从 0 开始，展示时 +1，用户就从第 1 道工序开始阅读。
                names[i] = $"{i + 1}. {ReferenceName(item.FindPropertyRelative("mainButton"))}  ·  {item.FindPropertyRelative("subButtons").arraySize} 步";
            }

            // Popup 返回这次绘制后用户选中的索引；与旧值比较判断是否切换工序。
            int nextGroup = EditorGUILayout.Popup("当前工序", groupIndex, names);
            if (nextGroup != groupIndex)
            {
                // 切工序是浏览行为，不是运行游戏时的“激活工序”，也不会播放动画。
                groupIndex = nextGroup;

                // 新工序有自己的步骤列表，不能继续沿用旧工序的步骤选择和批量勾选。
                stepIndex = 0;
                batchSelection.Clear();
                stepScroll = Vector2.zero;
                ClearStepButtonImport();
            }

            // ==================== ③ 当前工序的设置与添加入口 ====================
            var group = groups.GetArrayElementAtIndex(groupIndex);

            // Foldout 返回展开状态，再存回 showGroupEvent，下一轮绘制才能记住它。
            showGroupEvent = EditorGUILayout.Foldout(showGroupEvent, "工序设置", true);

            // || 表示“或”：用户展开，或者按钮尚未绑定，都显示设置区。
            // 空白工序强制显示绑定位置，避免用户添加后找不到该往哪里拖按钮。
            if (showGroupEvent || group.FindPropertyRelative("mainButton").objectReferenceValue == null)
            {
                // using + VerticalScope：开始一个纵向背景框，离开大括号时自动结束。
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    // PropertyField 让 Unity 根据字段类型生成编辑控件：
                    // mainButton 显示对象引用框；onMainButtonClicked 显示 UnityEvent。
                    // 第二行的 true 表示同时绘制事件里面的子字段。
                    EditorGUILayout.PropertyField(group.FindPropertyRelative("mainButton"), new GUIContent("工序按钮"));
                    EditorGUILayout.PropertyField(group.FindPropertyRelative("onMainButtonClicked"), true);

                    // 操作对象是 groups（整个工序列表），不是 group（单个工序）。
                    // () => {...} 是无参数回调，结构变化后执行，清理步骤浏览状态。
                    // “mainButton”表示复制后清空副本的工序按钮，其他配置保留。
                    // 最后 false 隐藏工具条的新增按钮，新增统一放在下面。
                    ConfigurationListTools.Toolbar(groups, ref groupIndex, "工序", ConfigurationListTools.NewGroup,
                        () => { stepIndex = 0; batchSelection.Clear(); ClearStepButtonImport(); }, "mainButton", false);
                }
            }

            // 新增成功后展开设置，方便立即绑定新工序按钮。
            ConfigurationListTools.AddButton(groups, ref groupIndex, "＋ 添加工序", ConfigurationListTools.NewGroup,
                () => { showGroupEvent = true; stepIndex = 0; batchSelection.Clear(); ClearStepButtonImport(); });

            // ==================== ④ 准备步骤列表、搜索和类型查询 ====================
            var steps = group.FindPropertyRelative("subButtons");

            // 删除/撤销配置后，原来勾选的下标可能越界，先去除无效下标。
            // i => 条件 是判断函数：RemoveWhere 会删除满足条件的集合成员。
            batchSelection.RemoveWhere(i => i < 0 || i >= steps.arraySize);

            EditorGUILayout.Space();

            DrawStepButtonImport(groups, group);

            // 辅助工具在独立窗口中预览和应用，主面板只留一个入口。
            if (GUILayout.Button("动画绑定与检查…", EditorStyles.miniButton))
            {
                serializedObject.ApplyModifiedProperties();
                SequentialAnimationToolsWindow.Open((SequentialButtonManager)target, groupIndex);
            }

            // TextField 的返回值是最新输入；保存到 stepSearch 以供下方过滤。
            // 搜索只影响列表显示，不会删掉配置，也不会改变步骤的真实顺序。
            stepSearch = EditorGUILayout.TextField("搜索按钮名称", stepSearch);
            EditorGUILayout.LabelField($"步骤列表 · {steps.arraySize} 步", EditorStyles.boldLabel);

            // 关联组件用于识别按钮种类，不在本方法中执行子程序。
            // target 来自 Editor 基类；强制转换后可调用 Manager 的组件查询接口。
            var manager = (SequentialButtonManager)target;
            var controller = manager.GetComponent<SubroutineController>();
            var groupController = manager.GetComponent<SubroutineGroupController>();

            // ==================== ⑤ 逐行绘制步骤概览 ====================
            // 列表窗口高 200 像素，内容超出时滚动；返回值是更新后的滚动偏移。
            // BeginScrollView 与循环后面的 EndScrollView 必须配对。
            stepScroll = EditorGUILayout.BeginScrollView(stepScroll, GUILayout.Height(200));
            for (int i = 0; i < steps.arraySize; i++)
            {
                // 先取第 i 项，再取其中的 button 引用，最后 as Button 转成按钮类型。
                // as 转换失败会得到 null，不会像强制转换那样抛出类型转换异常。
                var button = steps.GetArrayElementAtIndex(i).FindPropertyRelative("button").objectReferenceValue as Button;

                // 三元表达式“条件 ? 成立时的值 : 不成立时的值”生成显示名称。
                string name = button != null ? button.name : "未绑定按钮";

                // IndexOf 返回匹配位置，找不到时为 -1；OrdinalIgnoreCase 忽略大小写。
                // continue 只跳过本轮循环，不绘制这一行，原 steps 数据仍保留。
                if (name.IndexOf(stepSearch, StringComparison.OrdinalIgnoreCase) < 0) continue;

                // 同一行左侧可放批量勾选框，右侧是名称和动画摘要。
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (showBatch)
                    {
                        // selected 是“批量勾选”；stepIndex 才是“正在查看的步骤”。
                        bool selected = batchSelection.Contains(i);

                        // Toggle 接收旧状态，返回用户操作后的新状态。
                        bool toggled = EditorGUILayout.Toggle(selected, GUILayout.Width(18));
                        if (toggled != selected)
                        {
                            // 点击时只修改勾选集合，不会立刻批量覆盖 Animator。
                            if (toggled) batchSelection.Add(i); else batchSelection.Remove(i);
                        }
                    }

                    // kind 只用于显示“普通步骤/循环入口/调用/子程序步骤”等标签。
                    string kind = StepKind(button, controller, groupController);
                    var config = steps.GetArrayElementAtIndex(i);

                    // && 是短路判断：控制器存在才继续调用 IsAnyStepButton，避免空引用。
                    // 子程序的真实动画来自调用表，因此不显示误导性的基础动画摘要。
                    string summary = controller != null && controller.IsAnyStepButton(button)
                        ? "动画来自调用分配表" : ConfigurationListTools.AnimationSummary(config);

                    // OverviewRow 接收“是否选中、标题、摘要”，返回该行的 Toggle 状态。
                    // true 时让详情区显示这一项；这一步不改变运行时流程游标。
                    // {i + 1:00} 中的 :00 表示两位数字，如 01、02、10。
                    if (ConfigurationListTools.OverviewRow(stepIndex == i, $"{i + 1:00}  {name}  ·  {kind}", summary)) stepIndex = i;
                }
            }
            EditorGUILayout.EndScrollView();

            // ==================== ⑥ 添加步骤、拖入按钮和批量操作 ====================
            // 添加工具会将 stepIndex 改为新项索引；清空搜索，防止新空白项被过滤掉。
            ConfigurationListTools.AddButton(steps, ref stepIndex, "＋ 添加步骤", ConfigurationListTools.NewStep,
                () => { batchSelection.Clear(); stepSearch = ""; });

            // 拖入工具负责去重并追加配置；“button”是需要填入引用的相对字段名。
            // 回调执行时列表已扩容，所以 arraySize - 1 正好是最后一个新增项。
            ConfigurationListTools.ButtonDropArea(steps, "button", ConfigurationListTools.NewStep,
                () => { stepIndex = steps.arraySize - 1; batchSelection.Clear(); stepSearch = ""; });

            if (showBatch)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    // 没有大括号时，if 只控制紧接着的一条语句；这里该语句是整个 for。
                    // 搜索为空时所有名称都能匹配，因此相当于勾选整个当前工序。
                    // 这里只追加匹配项，不会取消先前勾选但已被搜索隐藏的步骤。
                    if (GUILayout.Button("勾选搜索结果"))
                        for (int i = 0; i < steps.arraySize; i++)
                            if (ReferenceName(steps.GetArrayElementAtIndex(i).FindPropertyRelative("button"))
                                .IndexOf(stepSearch, StringComparison.OrdinalIgnoreCase) >= 0) batchSelection.Add(i);

                    if (GUILayout.Button("取消勾选")) batchSelection.Clear();
                }
            }

            // 真正的批量输入与应用逻辑在独立方法中；这里传入当前步骤列表和分类控制器。
            DrawBatchTools(steps, controller);

            // 空步骤列表仍可显示上面的添加区，但不能再绘制下方的“当前步骤”。
            if (steps.arraySize == 0) return;

            // ==================== ⑦ 当前步骤详情：绑定和结构操作 ====================
            stepIndex = Mathf.Clamp(stepIndex, 0, steps.arraySize - 1);

            // step 是原列表中当前项的属性句柄；下方 PropertyField 直接编辑它。
            // stepButton 是读取出的实际 Button 对象，用于类型判断，不是属性句柄。
            var step = steps.GetArrayElementAtIndex(stepIndex);
            var stepButton = step.FindPropertyRelative("button").objectReferenceValue as Button;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"步骤 {stepIndex + 1}：{ReferenceName(step.FindPropertyRelative("button"))}", EditorStyles.boldLabel);

            // 此处操作 steps 列表中的当前项，复制时只清空副本自身 button 引用。
            // 移动会改变配置顺序，修改后工具会结束本轮 GUI，避免旧索引继续被使用。
            ConfigurationListTools.Toolbar(steps, ref stepIndex, "步骤", ConfigurationListTools.NewStep,
                () => { batchSelection.Clear(); stepSearch = ""; }, "button", false);

            // 这里是当前步骤的按钮拖拽框，不是会在游戏中点击的按钮。
            EditorGUILayout.PropertyField(step.FindPropertyRelative("button"));

            // ==================== ⑧ 按类型显示动画配置 ====================
            // 子程序步骤的动画存于 passEntries，不能把这里的基础动画误当播放来源。
            // isSub：被某次调用分配表引用的步骤；isCall：装载一次调用的按钮。
            // 二者不是同一个概念，分别决定动画来源和提示文案。
            bool isSub = controller != null && controller.IsAnyStepButton(stepButton);
            bool isCall = controller != null && controller.IsCallButton(stepButton);

            if (isSub || isCall)
            {
                // 根据按钮类型提示应去哪一份配置修改动画。
                EditorGUILayout.HelpBox(isSub
                    ? "此步骤的播放动画来自 SubroutineController 中每次调用的分配表，下方基础动画不参与子程序播放。"
                    : "此按钮负责装载本次调用的分配表；各子程序步骤的动画在 SubroutineController 中配置。", MessageType.Info);

                // 点击后只切换 Unity 当前选中对象，让 Inspector 打开控制器配置。
                // 不会自动播放子程序，也不会把当前步骤配置迁移到控制器。
                if (GUILayout.Button("选择子程序控制器")) Selection.activeObject = controller;
            }

            // !isSub 表示“不是子程序步骤”。普通步骤、入口和调用按钮仍可编辑基础动画。
            if (!isSub)
            {
                EditorGUILayout.PropertyField(step.FindPropertyRelative("enableAnimation"));

                // 未开启播放也允许编辑：循环组检查点会使用这里的 Animator 和状态。
                // 同一个绘制函数分别传入两套字段名，就能编辑演示侧和剖面侧。
                DrawAnimatorFields(step, "targetAnimator", "animStateName", "演示动画");
                DrawAnimatorFields(step, "secAnimator", "secAnimStateName", "剖面动画");
            }

            // ==================== ⑨ 时间与步骤事件 ====================
            // 折叠标题先展示延迟摘要，用户无需展开也能知道数值。
            // :0.## 表示最多显示两位小数；只改变文字格式，不改变保存精度。
            showTiming = EditorGUILayout.Foldout(showTiming, $"时间设置 · 过渡延迟 {step.FindPropertyRelative("extraTransitionDelay").floatValue:0.##} 秒", true);
            if (showTiming)
            {
                // 所有步骤都有过渡延迟；子程序的动画时长则由本次调用的动画测算。
                EditorGUILayout.PropertyField(step.FindPropertyRelative("extraTransitionDelay"));
                if (!isSub)
                {
                    // 普通动画使用 Clip 长度或保底时长，实际计时逻辑不在本编辑器中。
                    EditorGUILayout.PropertyField(step.FindPropertyRelative("animationClip"));
                    EditorGUILayout.PropertyField(step.FindPropertyRelative("fallbackAnimDuration"));
                }
            }

            // onClicked 是当前步骤的 UnityEvent；ref 让工具保存折叠状态。
            // 这里只配置“步骤执行时要触发谁”，不会在绘制 Inspector 时 Invoke 事件。
            ConfigurationListTools.EventFoldout(step.FindPropertyRelative("onClicked"), "步骤事件", ref showStepEvent);
        }

        private void ClearStepButtonImport()
        {
            chooseStepButtonSource = false;
            stepButtonSource = null;
            stepButtonImportMessage = null;
        }

        /// <summary>从当前工序的按钮容器补全步骤，找不到唯一来源时允许临时指定。</summary>
        private void DrawStepButtonImport(SerializedProperty groups, SerializedProperty group)
        {
            if (chooseStepButtonSource)
                stepButtonSource = (Transform)EditorGUILayout.ObjectField("子按钮容器", stepButtonSource, typeof(Transform), true);

            if (GUILayout.Button(new GUIContent("一键添加子按钮", "扫描当前工序的按钮容器，只添加还没绑定的按钮。")))
            {
                var manager = (SequentialButtonManager)target;
                var content = stepButtonSource != null
                    ? SequentialStepButtonImport.ResolveSource(stepButtonSource)
                    : SequentialStepButtonImport.FindContent(manager, group);

                if (content == null || content.gameObject.scene != manager.gameObject.scene)
                {
                    chooseStepButtonSource = true;
                    stepButtonImportMessage = "请先绑定工序按钮，或把本场景的 Scroll View ／ Content 拖到「子按钮容器」，再点一次。";
                    Repaint();
                    return;
                }

                var controller = serializedObject.FindProperty("subroutineController").objectReferenceValue as SubroutineController;
                if (controller == null) controller = manager.GetComponent<SubroutineController>();
                var buttons = SequentialStepButtonImport.CollectButtons(content, controller);
                int added = SequentialStepButtonImport.AddMissing(groups, groupIndex, buttons, out int firstNewIndex);
                ClearStepButtonImport();
                stepButtonImportMessage = buttons.Count == 0 ? "该容器下没有找到按钮。" :
                    added == 0 ? "找到的按钮都已绑定。" : $"已为当前工序添加 {added} 个子按钮。";
                if (added > 0)
                {
                    Undo.SetCurrentGroupName("一键添加子按钮");
                    stepIndex = firstNewIndex;
                    batchSelection.Clear();
                    stepSearch = "";
                    ConfigurationListTools.Commit(serializedObject);
                }
                Repaint();
            }

            if (!string.IsNullOrEmpty(stepButtonImportMessage))
                EditorGUILayout.HelpBox(stepButtonImportMessage, MessageType.Info);
        }

        /// <summary>绘制批量工具，按勾选集合填写动画器和可选的过渡延迟。</summary>
        /// <param name="steps">输入兼编辑目标：当前工序的 subButtons 列表属性。</param>
        /// <param name="controller">输入：用于识别子程序步骤的控制器，可为 null。</param>
        /// <remarks>
        /// 无返回值。点击应用后修改 steps 中对应字段，外层统一提交。
        /// 子程序步骤跳过基础 Animator 填写，但仍可设置延迟；状态名、事件、播放开关不变。
        /// </remarks>
        private void DrawBatchTools(SerializedProperty steps, SubroutineController controller)
        {
            showBatch = EditorGUILayout.Foldout(showBatch, $"批量填充（已勾选 {batchSelection.Count} 步）", true);
            if (!showBatch) return;
            EditorGUILayout.LabelField("在列表中勾选步骤；子程序步骤的动画请配置调用分配表。", EditorStyles.wordWrappedMiniLabel);
            batchPrimary = (Animator)EditorGUILayout.ObjectField("演示 Animator", batchPrimary, typeof(Animator), true);
            batchSecondary = (Animator)EditorGUILayout.ObjectField("剖面 Animator", batchSecondary, typeof(Animator), true);
            onlyEmpty = EditorGUILayout.Toggle("动画器仅填空项", onlyEmpty);
            applyDelay = EditorGUILayout.Toggle("同时设置过渡延迟", applyDelay);
            if (applyDelay) batchDelay = EditorGUILayout.FloatField("过渡延迟（秒）", batchDelay);
            bool validDelay = !float.IsNaN(batchDelay) && !float.IsInfinity(batchDelay) && batchDelay >= 0f;
            using (new EditorGUI.DisabledScope(batchSelection.Count == 0 ||
                (batchPrimary == null && batchSecondary == null && !applyDelay) || (applyDelay && !validDelay)))
            {
                if (GUILayout.Button("应用到已勾选步骤（支持 Ctrl+Z）"))
                {
                    foreach (int i in batchSelection)
                    {
                        var step = steps.GetArrayElementAtIndex(i);
                        var button = step.FindPropertyRelative("button").objectReferenceValue as Button;
                        if (controller == null || !controller.IsAnyStepButton(button))
                        {
                            FillReference(step.FindPropertyRelative("targetAnimator"), batchPrimary);
                            FillReference(step.FindPropertyRelative("secAnimator"), batchSecondary);
                        }
                        if (applyDelay) step.FindPropertyRelative("extraTransitionDelay").floatValue = batchDelay;
                    }
                }
            }
        }

        /// <summary>根据 onlyEmpty 策略，向一个 Animator 引用字段填入值。</summary>
        /// <param name="property">输入兼输出：待修改的对象引用字段。</param>
        /// <param name="value">输入：要填入的 Animator；null 表示不做任何修改。</param>
        /// <remarks>无返回值。onlyEmpty 为 true 且字段已有引用时跳过；由外层提交修改。</remarks>
        private void FillReference(SerializedProperty property, Animator value)
        {
            if (value != null && (!onlyEmpty || property.objectReferenceValue == null)) property.objectReferenceValue = value;
        }

        /// <summary>读取引用对象的名字，供下拉框、列表标题和搜索使用。</summary>
        /// <param name="property">输入：对象引用类型的字段属性，属性本身须存在。</param>
        /// <returns>引用对象的 name；引用为空时返回“未绑定按钮”。不修改数据。</returns>
        private static string ReferenceName(SerializedProperty property)
            => property.objectReferenceValue != null ? property.objectReferenceValue.name : "未绑定按钮";

        /// <summary>按入口、调用、子程序步骤的优先级，生成按钮类型标签。</summary>
        /// <param name="button">输入：要识别的按钮；null 时显示缺少引用。</param>
        /// <param name="controller">输入：子程序定义查询器，可为 null。</param>
        /// <param name="groups">输入：循环入口查询器，可为 null。</param>
        /// <returns>“缺少引用”“循环入口”“调用”“子程序步骤”或“普通步骤”。</returns>
        private static string StepKind(Button button, SubroutineController controller, SubroutineGroupController groups)
        {
            if (button == null) return "缺少引用";
            if (groups != null && groups.IsEntryButton(button)) return "循环入口";
            if (controller != null && controller.IsCallButton(button)) return "调用";
            if (controller != null && controller.IsAnyStepButton(button)) return "子程序步骤";
            return "普通步骤";
        }

        /// <summary>绘制一组 Animator 引用、状态名输入框和可搜索的状态选择按钮。</summary>
        /// <param name="root">输入兼编辑目标：包含动画器和状态字段的步骤/动画条目。</param>
        /// <param name="animatorField">输入：相对字段名，如 targetAnimator 或 secAnimator。</param>
        /// <param name="stateField">输入：相对状态名字段，如 animStateName 或 secAnimStateName。</param>
        /// <param name="title">输入：区域标题，如“演示动画”或“剖面动画”。</param>
        /// <remarks>
        /// 无返回值。输入框修改当前属性；搜索回调会重新获取属性并立即提交状态名。
        /// 解开 AnimatorOverrideController 后，只搜索第 0 层，和运行时 Play 的层索引一致。
        /// </remarks>
        internal static void DrawAnimatorFields(SerializedProperty root, string animatorField, string stateField, string title)
        {
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            var animatorProperty = root.FindPropertyRelative(animatorField);
            var stateProperty = root.FindPropertyRelative(stateField);
            EditorGUILayout.PropertyField(animatorProperty);
            // 保留手动输入，兼容已有短名称与特殊路径。
            // Rect 是编辑器内的矩形区域；为同一行的输入框和搜索按钮分别留出宽度。
            Rect pickerRect = EditorGUILayout.GetControlRect();
            Rect stateRect = new Rect(pickerRect.x, pickerRect.y, pickerRect.width - 56f, pickerRect.height);
            Rect buttonRect = new Rect(pickerRect.xMax - 52f, pickerRect.y, 52f, pickerRect.height);
            EditorGUI.PropertyField(stateRect, stateProperty, new GUIContent("动画状态"));
            var animator = animatorProperty.objectReferenceValue as Animator;
            RuntimeAnimatorController runtime = animator != null ? animator.runtimeAnimatorController : null;
            while (runtime is AnimatorOverrideController overrides) runtime = overrides.runtimeAnimatorController;
            if (!(runtime is AnimatorController controller) || controller.layers.Length == 0) return;
            var states = new List<string>();
            CollectStates(controller.layers[0].stateMachine, controller.layers[0].name + ".", states);
            if (states.Count == 0) return;
            if (GUI.Button(buttonRect, new GUIContent("搜索", $"搜索 {states.Count} 个动画状态"), EditorStyles.miniButton))
            {
                // 弹窗选择是异步回调，不持有可能失效的 SerializedProperty。
                var owner = root.serializedObject;
                var targetObject = owner.targetObject;
                // 保存完整字段路径（含数组下标），弹窗选中后才能写回原来的那一项。
                string propertyPath = stateProperty.propertyPath;
                owner.ApplyModifiedProperties();
                // selected 是弹窗传回的完整状态路径，例如 Base Layer.T0_A。
                new AnimationStateSearchDropdown(states, selected =>
                {
                    if (targetObject == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    using (var serialized = new SerializedObject(targetObject))
                    {
                        serialized.Update();
                        var property = serialized.FindProperty(propertyPath);
                        if (property == null || property.propertyType != SerializedPropertyType.String) return;
                        property.stringValue = selected;
                        serialized.ApplyModifiedProperties();
                    }
                    UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                }).Show(buttonRect);
            }
        }

        /// <summary>递归遍历状态机与嵌套子状态机，收集完整动画状态路径。</summary>
        /// <param name="machine">输入：当前要遍历的状态机，必须有效。</param>
        /// <param name="prefix">输入：当前路径前缀，含末尾点，如“Base Layer.”。</param>
        /// <param name="into">输入兼输出：将找到的状态路径追加到此列表，不清空已有内容。</param>
        /// <remarks>无返回值。递归意味着子状态机仍调用本方法，直到没有更深层节点。</remarks>
        internal static void CollectStates(AnimatorStateMachine machine, string prefix, List<string> into)
        {
            foreach (var state in machine.states) into.Add(prefix + state.state.name);
            foreach (var child in machine.stateMachines) CollectStates(child.stateMachine, prefix + child.stateMachine.name + ".", into);
        }
    }

    /// <summary>
    /// 动画状态搜索弹窗。继承 Unity 的 AdvancedDropdown，沿用搜索、滚动和键盘导航。
    /// 自己只负责提供状态列表，以及选中后把字符串交回调用方，不直接操作教学配置。
    /// </summary>
    internal sealed class AnimationStateSearchDropdown : AdvancedDropdown
    {
        private readonly List<string> states;       // 可选择的完整状态路径；条目 id 对应其下标。
        private readonly Action<string> selected;   // 选中回调：接收一个状态路径字符串，无返回值。

        /// <summary>创建搜索窗口的数据与回调，并设置最小窗口尺寸。</summary>
        /// <param name="states">输入：候选状态路径列表，要求非 null。</param>
        /// <param name="selected">输入：选中后的操作，参数是所选状态路径，要求非 null。</param>
        /// <remarks>构造函数不返回值；创建后还需调用 Show(rect) 才会显示窗口。</remarks>
        internal AnimationStateSearchDropdown(List<string> states, Action<string> selected)
            : base(new AdvancedDropdownState())
        {
            this.states = states;
            this.selected = selected;
            minimumSize = new Vector2(420f, 360f);
        }

        /// <summary>Unity 创建下拉内容时调用：将字符串列表转成可搜索的菜单条目。</summary>
        /// <returns>菜单根节点；其每个子条目的 id 是 states 中的索引。</returns>
        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem("动画状态（输入名称搜索）");
            for (int i = 0; i < states.Count; i++)
                root.AddChild(new AdvancedDropdownItem(states[i]) { id = i });
            return root;
        }

        /// <summary>Unity 在用户确认一个状态后调用，把完整状态路径传回外部。</summary>
        /// <param name="item">输入：被选中的菜单条目，id 用于查 states。</param>
        /// <remarks>无返回值；只有 id 有效时才调用 selected 回调。</remarks>
        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item.id >= 0 && item.id < states.Count) selected(states[item.id]);
        }
    }

    /// <summary>
    /// SubroutineController 专用 Inspector：按“调用 → 分配步骤 → 动画条目”编辑。
    /// CustomEditor 将此界面绑定到控制器；选中该组件时 Unity 自动使用此类绘制。
    /// </summary>
    [CustomEditor(typeof(SubroutineController))]
    public class SubroutineConfigurationEditor : Editor
    {
        // 以下都是面板浏览状态，不是 SubroutineController 的教学配置。
        private bool original;                  // true 显示 Unity 默认字段；false 显示新配置面板。
        private int callIndex;                  // 当前调用在 subroutines 列表中的 0 基索引。
        private int assignmentIndex;            // 当前步骤在该调用 stepAssignments 中的 0 基索引。
        private Vector2 callScroll;             // 调用列表的滚动位置。
        private Vector2 assignmentScroll;       // 分配步骤列表的滚动位置。

        /// <summary>Unity Inspector 入口：读取控制器、绘制配置、提交并刷新调用索引。</summary>
        /// <remarks>
        /// 无参数、无返回值。新面板在播放时禁止编辑；原始面板交由 DrawDefaultInspector。
        /// 新面板提交数据后执行 BuildIndex，让“调用按钮 → 定义”的缓存与配置一致。
        /// </remarks>
        public override void OnInspectorGUI()
        {
            original = GUILayout.Toolbar(original ? 1 : 0, new[] { "调用动画配置", "原始面板" }) == 1;
            if (original) { DrawDefaultInspector(); return; }
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || ((SubroutineController)target).GetComponent<SequentialButtonManager>() == null))
                if (GUILayout.Button("动画绑定与检查…", EditorStyles.miniButton))
                    SequentialAnimationToolsWindow.Open(((SubroutineController)target).GetComponent<SequentialButtonManager>());
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var calls = serializedObject.FindProperty("subroutines");
                if (calls.arraySize == 0)
                {
                    EditorGUILayout.HelpBox("点击新增调用，然后设置调用按钮和步骤分配。", MessageType.Info);
                    ConfigurationListTools.AddButton(calls, ref callIndex, "＋ 添加调用", ConfigurationListTools.NewCall);
                }
                else
                    DrawCall(calls);
            }
            if (serializedObject.ApplyModifiedProperties()) ((SubroutineController)target).BuildIndex();
        }

        /// <summary>绘制调用总览，以及当前调用内的步骤分配与动画/事件详情。</summary>
        /// <param name="calls">输入兼编辑目标：控制器的 subroutines 列表，调用前保证至少一项。</param>
        /// <remarks>
        /// 无返回值。浏览操作更新 callIndex/assignmentIndex；字段编辑写入序列化属性。
        /// calls → call → assignments → assignment → entries → entry 对应逐层配置结构。
        /// 不会在编辑面板时真正调用子程序或播放这些动画。
        /// </remarks>
        private void DrawCall(SerializedProperty calls)
        {
            callIndex = Mathf.Clamp(callIndex, 0, calls.arraySize - 1);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"调用列表 · {calls.arraySize} 次", EditorStyles.boldLabel);
            callScroll = EditorGUILayout.BeginScrollView(callScroll, GUILayout.Height(145));
            for (int i = 0; i < calls.arraySize; i++)
            {
                var item = calls.GetArrayElementAtIndex(i);
                var button = item.FindPropertyRelative("callButton").objectReferenceValue;
                if (ConfigurationListTools.OverviewRow(callIndex == i,
                    $"{i + 1:00}  {(button != null ? button.name : "未绑定调用按钮")}",
                    $"{item.FindPropertyRelative("stepAssignments").arraySize} 个分配步骤"))
                {
                    if (callIndex != i) { callIndex = i; assignmentIndex = 0; }
                }
            }
            EditorGUILayout.EndScrollView();
            ConfigurationListTools.AddButton(calls, ref callIndex, "＋ 添加调用", ConfigurationListTools.NewCall,
                () => assignmentIndex = 0);
            // call：某一次调用，不是整个循环组；其步骤可以引用与其他调用相同的按钮。
            var call = calls.GetArrayElementAtIndex(callIndex);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"当前调用 {callIndex + 1}", EditorStyles.boldLabel);
            ConfigurationListTools.Toolbar(calls, ref callIndex, "调用", ConfigurationListTools.NewCall,
                () => assignmentIndex = 0, "callButton", false);
            EditorGUILayout.PropertyField(call.FindPropertyRelative("callButton"));
            var directCall = call.FindPropertyRelative("directCall");
            EditorGUILayout.PropertyField(directCall);
            if (directCall.boolValue)
                EditorGUILayout.HelpBox("调用按钮绑定主程序中的 M98。走完分配表后，继续该条 M98 后面的主程序。", MessageType.Info);
            var playbackMode = call.FindPropertyRelative("playbackMode");
            EditorGUILayout.PropertyField(playbackMode);
            if (playbackMode.intValue == (int)SubroutinePlaybackMode.HighlightTogether)
                EditorGUILayout.HelpBox("分配表中的步骤一起高亮。整遍动画可设在调用按钮上，多段动画可按步骤分配。", MessageType.Info);
            var nodes = call.FindPropertyRelative("showOnCallNodes");
            nodes.isExpanded = EditorGUILayout.Foldout(nodes.isExpanded, $"显示节点 · {nodes.arraySize} 个", true);
            if (nodes.isExpanded) EditorGUILayout.PropertyField(nodes, true);
            // assignments：本次调用中“步骤按钮 → 本遍动画/事件”的分配列表。
            var assignments = call.FindPropertyRelative("stepAssignments");
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField($"子程序步骤 · {assignments.arraySize} 步", EditorStyles.boldLabel);
            assignmentScroll = EditorGUILayout.BeginScrollView(assignmentScroll, GUILayout.Height(155));
            for (int i = 0; i < assignments.arraySize; i++)
            {
                var item = assignments.GetArrayElementAtIndex(i);
                var button = item.FindPropertyRelative("stepButton").objectReferenceValue;
                var animations = item.FindPropertyRelative("passEntries");
                string summary = animations.arraySize == 0 ? "尚未配置动画"
                    : ConfigurationListTools.AnimationSummary(animations.GetArrayElementAtIndex(0))
                        + (animations.arraySize > 1 ? $"  · 共 {animations.arraySize} 条" : "");
                if (ConfigurationListTools.OverviewRow(assignmentIndex == i,
                    $"{i + 1:00}  {(button != null ? button.name : "未绑定步骤按钮")}", summary)) assignmentIndex = i;
            }
            EditorGUILayout.EndScrollView();
            ConfigurationListTools.AddButton(assignments, ref assignmentIndex, "＋ 添加分配步骤", ConfigurationListTools.NewAssignment);
            ConfigurationListTools.ButtonDropArea(assignments, "stepButton", ConfigurationListTools.NewAssignment,
                () => assignmentIndex = assignments.arraySize - 1);
            if (assignments.arraySize == 0)
            {
                EditorGUILayout.HelpBox("点击新增分配步骤，或批量拖入子程序按钮。", MessageType.Info);
                return;
            }
            assignmentIndex = Mathf.Clamp(assignmentIndex, 0, assignments.arraySize - 1);
            var assignment = assignments.GetArrayElementAtIndex(assignmentIndex);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"当前步骤 {assignmentIndex + 1} 的本次调用配置", EditorStyles.boldLabel);
            ConfigurationListTools.Toolbar(assignments, ref assignmentIndex, "分配步骤", ConfigurationListTools.NewAssignment,
                null, "stepButton", false);
            EditorGUILayout.PropertyField(assignment.FindPropertyRelative("stepButton"));
            // entries：当前步骤在本次调用中的全部动画条目，多条可同时生效。
            var entries = assignment.FindPropertyRelative("passEntries");
            for (int i = 0; i < entries.arraySize; i++)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var entry = entries.GetArrayElementAtIndex(i);
                    entry.isExpanded = EditorGUILayout.Foldout(entry.isExpanded,
                        $"动画 {i + 1} · {ConfigurationListTools.AnimationSummary(entry)}", true);
                    if (!entry.isExpanded) continue;
                    // ref 要求传变量，不能直接传 for 循环的显示表达式；工具更新此索引后结束本轮 GUI。
                    int entryIndex = i;
                    ConfigurationListTools.Toolbar(entries, ref entryIndex, "条目", ConfigurationListTools.NewAnimation,
                        null, null, false);
                    SequentialButtonManagerEditor.DrawAnimatorFields(entry, "targetAnimator", "animStateName", "演示动画");
                    SequentialButtonManagerEditor.DrawAnimatorFields(entry, "secAnimator", "secAnimStateName", "剖面动画");
                    var passEvent = entry.FindPropertyRelative("onPassEvent");
                    bool expanded = passEvent.isExpanded;
                    ConfigurationListTools.EventFoldout(passEvent, "本次调用事件", ref expanded);
                    passEvent.isExpanded = expanded;
                }
            }
            if (GUILayout.Button("＋ 添加动画"))
            {
                ConfigurationListTools.Append(entries, ConfigurationListTools.NewAnimation);
                ConfigurationListTools.Commit(serializedObject);
            }
        }
    }

    /// <summary>
    /// 两个新面板的共用工具：列表行、摘要、事件折叠、添加、增删排序、拖入与初始化。
    /// static 类不创建实例；方法只处理传入的属性，不负责选择当前工序或运行序列。
    /// 结构修改通过 SerializedProperty 写回，交由 Unity 记录 Undo 和 Prefab override。
    /// </summary>
    internal static class ConfigurationListTools
    {
        /// <summary>绘制一行可选择的两行列表项：背景 + 标题 + 动画摘要。</summary>
        /// <param name="selected">输入：调用前此项是否选中，用于背景和 Toggle 初值。</param>
        /// <param name="title">输入：第一行文本，通常是序号、按钮名和类型。</param>
        /// <param name="summary">输入：第二行文本；与标题一起作为悬停提示。</param>
        /// <returns>本轮 GUI.Toggle 的选中结果。调用方结果为 true 时记住该行索引。</returns>
        /// <remarks>不修改配置或保存选中索引；不是“仅点击瞬间返回 true”的按钮。</remarks>
        internal static bool OverviewRow(bool selected, string title, string summary)
        {
            // miniButton 的 fixedHeight 来自单行皮肤。仅给 GUILayout.Height 无法
            // 保证两行文字的绘制区域，因此分开分配行区域、背景和两段文字。
            float lineHeight = EditorGUIUtility.singleLineHeight; // Unity 当前标准单行高度。
            float rowHeight = lineHeight * 2f + 12f;              // 两行高度加上下留白，防止纵向裁切。
            Rect row = GUILayoutUtility.GetRect(0f, 10000f, rowHeight, rowHeight, GUILayout.ExpandWidth(true));
            string tooltip = title + "\n" + summary;
            bool result = GUI.Toggle(row, selected, new GUIContent("", tooltip), GUIStyle.none);
            // IMGUI 多次调用同一方法；只有 Repaint 事件才需要绘制背景像素。
            if (Event.current.type == EventType.Repaint)
            {
                Color background = selected
                    ? (EditorGUIUtility.isProSkin ? new Color(0.20f, 0.32f, 0.46f) : new Color(0.69f, 0.81f, 0.94f))
                    : (EditorGUIUtility.isProSkin ? new Color(0.23f, 0.23f, 0.23f) : new Color(0.88f, 0.88f, 0.88f));
                EditorGUI.DrawRect(row, background);
            }
            var titleStyle = new GUIStyle(EditorStyles.boldLabel) { clipping = TextClipping.Clip };
            var summaryStyle = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
            GUI.Label(new Rect(row.x + 8f, row.y + 4f, Mathf.Max(1f, row.width - 16f), lineHeight),
                new GUIContent(title, tooltip), titleStyle);
            GUI.Label(new Rect(row.x + 8f, row.y + 6f + lineHeight, Mathf.Max(1f, row.width - 16f), lineHeight),
                new GUIContent(summary, tooltip), summaryStyle);
            return result;
        }

        /// <summary>生成一条配置的演示/剖面动画摘要，只读不修改配置。</summary>
        /// <param name="item">输入：含双 Animator 和状态名的普通步骤或本遍动画条目。</param>
        /// <returns>双动画说明；存在 enableAnimation 且为 false 时附加未启用提示。</returns>
        internal static string AnimationSummary(SerializedProperty item)
        {
            string primary = AnimationSide(item, "targetAnimator", "animStateName");
            string secondary = AnimationSide(item, "secAnimator", "secAnimStateName");
            string summary = $"演示：{primary}    剖面：{secondary}";
            var enabled = item.FindPropertyRelative("enableAnimation");
            if (enabled != null && !enabled.boolValue) summary += "  · 未启用播放";
            return summary;
        }

        /// <summary>生成单侧动画的“动画器名 / 状态短名”展示文本。</summary>
        /// <param name="item">输入：动画配置所在的属性。</param>
        /// <param name="animatorField">输入：该侧 Animator 的相对字段名。</param>
        /// <param name="stateField">输入：该侧动画状态的相对字段名。</param>
        /// <returns>摘要文字；无动画器显示“未设置”，空状态显示“未选状态”。</returns>
        /// <remarks>仅显示时去掉路径前缀，实际保存的完整状态路径不会改变。</remarks>
        private static string AnimationSide(SerializedProperty item, string animatorField, string stateField)
        {
            var animator = item.FindPropertyRelative(animatorField).objectReferenceValue;
            if (animator == null) return "未设置";
            string state = item.FindPropertyRelative(stateField).stringValue;
            int separator = state.LastIndexOf('.');
            return animator.name + " / " + (string.IsNullOrEmpty(state) ? "未选状态" : state.Substring(separator + 1));
        }

        /// <summary>绘制 UnityEvent 的折叠标题和可选的回调编辑区。</summary>
        /// <param name="property">输入兼编辑目标：一个 UnityEvent 属性。</param>
        /// <param name="label">输入：标题文字。</param>
        /// <param name="expanded">输入兼输出：原展开状态；ref 将用户切换后的状态写回调用者。</param>
        /// <remarks>无返回值。计数仅含 Inspector 持久回调，不含运行时 AddListener 添加的监听。</remarks>
        internal static void EventFoldout(SerializedProperty property, string label, ref bool expanded)
        {
            int count = property.FindPropertyRelative("m_PersistentCalls.m_Calls").arraySize;
            expanded = EditorGUILayout.Foldout(expanded, $"{label} · {count} 个回调", true);
            if (expanded) EditorGUILayout.PropertyField(property, true);
        }

        /// <summary>绘制列表末尾的添加按钮；点击后初始化新项、选中它并提交。</summary>
        /// <param name="list">输入兼输出：要追加的配置列表。</param>
        /// <param name="index">输入兼输出：当前选中索引；添加后变成新项下标。</param>
        /// <param name="label">输入：按钮文字，例如“＋ 添加步骤”。</param>
        /// <param name="initialize">输入：新项初始化函数，接收新增项属性，负责清空旧数据。</param>
        /// <param name="changed">输入：结构变化后额外执行的操作，如清搜索/勾选；可为 null。</param>
        /// <remarks>无返回值。未点击时立即返回；点击后 Commit 会结束本轮 GUI 绘制。</remarks>
        internal static void AddButton(SerializedProperty list, ref int index, string label,
            Action<SerializedProperty> initialize, Action changed = null)
        {
            if (!GUILayout.Button(label, GUILayout.Height(25))) return;
            Append(list, initialize);
            index = list.arraySize - 1;
            changed?.Invoke();
            Commit(list.serializedObject);
        }

        /// <summary>提交属性修改，刷新子程序索引，然后结束当前轮 Inspector 绘制。</summary>
        /// <param name="owner">输入兼输出：属性所属的序列化对象，提交到它对应的组件。</param>
        /// <remarks>
        /// 无返回值。ExitGUI 用 Unity 的退出机制中断当前 GUI，避免数组改变后继续访问旧属性。
        /// 它不是关闭 Unity 或 Inspector；下一次绘制会按新列表重新布局。
        /// </remarks>
        internal static void Commit(SerializedObject owner)
        {
            owner.ApplyModifiedProperties();
            if (owner.targetObject is SubroutineController controller) controller.BuildIndex();
            GUIUtility.ExitGUI(); // 数组变化后旧属性和布局不再继续使用。
        }

        /// <summary>列表扩容一项并初始化；本方法本身不提交、不改变面板的选中索引。</summary>
        /// <param name="list">输入兼输出：配置数组/列表属性。</param>
        /// <param name="initialize">输入：接收新增项的初始化函数，要求非 null。</param>
        /// <remarks>无返回值。调用者可继续填写新项字段，最后统一 Apply/Commit。</remarks>
        internal static void Append(SerializedProperty list, Action<SerializedProperty> initialize)
        {
            int index = list.arraySize;
            list.arraySize++;
            // Unity 扩容常复制最后一项；新建必须显式初始化，避免继承动画和事件。
            initialize(list.GetArrayElementAtIndex(index));
        }

        /// <summary>绘制当前项的复制、删除、上移、下移，以及可选的新增操作。</summary>
        /// <param name="list">输入兼输出：被操作的列表；删除仅移除配置，不删除场景物体。</param>
        /// <param name="index">输入兼输出：当前项索引，操作后跟随被选中的配置更新。</param>
        /// <param name="label">输入：对象称呼，如“步骤”，用于组成按钮文案。</param>
        /// <param name="initialize">输入：仅在新增时调用的初始化函数；复制不会重新初始化。</param>
        /// <param name="changed">输入：结构修改后的额外操作，可为 null。</param>
        /// <param name="clearReference">输入：复制后清空的相对引用字段名；null 表示完全保留副本。</param>
        /// <param name="allowAdd">输入：是否显示新增按钮；默认 true，详情区通常传 false。</param>
        /// <remarks>无返回值。复制保留其他嵌套配置及事件；所有结构操作最后统一 Commit。</remarks>
        internal static void Toolbar(SerializedProperty list, ref int index, string label,
            Action<SerializedProperty> initialize, Action changed, string clearReference, bool allowAdd = true)
        {
            index = Mathf.Clamp(index, 0, Mathf.Max(0, list.arraySize - 1));
            bool modified = false; // 仅在执行了结构操作时，才回调并提交。
            using (new EditorGUILayout.HorizontalScope())
            {
                if (allowAdd && GUILayout.Button("新增" + label))
                {
                    Append(list, initialize);
                    index = list.arraySize - 1;
                    modified = true;
                }
                using (new EditorGUI.DisabledScope(list.arraySize == 0))
                {
                    if (GUILayout.Button(new GUIContent("复制" + label, "保留配置，清空该项自身的按钮引用")))
                    {
                        list.InsertArrayElementAtIndex(index);
                        index++;
                        if (clearReference != null)
                            list.GetArrayElementAtIndex(index).FindPropertyRelative(clearReference).objectReferenceValue = null;
                        modified = true;
                    }
                    if (GUILayout.Button(new GUIContent("删除" + label, "仅移除配置；支持 Ctrl+Z 撤销")))
                    {
                        list.DeleteArrayElementAtIndex(index);
                        index = Mathf.Clamp(index, 0, Mathf.Max(0, list.arraySize - 1));
                        modified = true;
                    }
                }
                using (new EditorGUI.DisabledScope(list.arraySize == 0 || index == 0))
                    if (GUILayout.Button("上移"))
                    {
                        list.MoveArrayElement(index, index - 1);
                        index--;
                        modified = true;
                    }
                using (new EditorGUI.DisabledScope(list.arraySize == 0 || index >= list.arraySize - 1))
                    if (GUILayout.Button("下移"))
                    {
                        list.MoveArrayElement(index, index + 1);
                        index++;
                        modified = true;
                    }
            }
            if (modified)
            {
                changed?.Invoke();
                Commit(list.serializedObject);
            }
        }

        /// <summary>绘制拖放区域；接收多个按钮并追加为配置，跳过当前列表已有引用。</summary>
        /// <param name="list">输入兼输出：步骤或分配步骤列表。</param>
        /// <param name="buttonField">输入：每个配置的按钮字段名，如 button 或 stepButton。</param>
        /// <param name="initialize">输入：每个新增配置的初始化函数。</param>
        /// <param name="changed">输入：拖入成功后执行的操作，如选中末项；调用方须提供有效回调或 null。</param>
        /// <remarks>
        /// 无返回值。只接受 Button 组件或自身带 Button 的 GameObject，不递归收集子节点。
        /// DragUpdated 只显示可放入提示；DragPerform 才写数据。按拖放系统提供的引用顺序追加。
        /// </remarks>
        internal static void ButtonDropArea(SerializedProperty list, string buttonField,
            Action<SerializedProperty> initialize, Action changed)
        {
            Rect area = GUILayoutUtility.GetRect(0f, 24f, GUILayout.ExpandWidth(true));
            GUI.Box(area, "或拖入多个按钮，直接添加（已有按钮自动跳过）", EditorStyles.helpBox);
            var e = Event.current; // 当前 IMGUI 事件，包含鼠标位置和拖放阶段。
            if (!GUI.enabled || !area.Contains(e.mousePosition) ||
                (e.type != EventType.DragUpdated && e.type != EventType.DragPerform)) return;
            var existing = new HashSet<UnityEngine.Object>(); // 同时排除旧列表重复和本次拖入重复。
            for (int i = 0; i < list.arraySize; i++)
                existing.Add(list.GetArrayElementAtIndex(i).FindPropertyRelative(buttonField).objectReferenceValue);
            var additions = new List<Button>(); // 本次真正需要创建配置的按钮，不含已存在项。
            foreach (var item in DragAndDrop.objectReferences)
            {
                var button = item as Button;
                if (button == null && item is GameObject go) button = go.GetComponent<Button>();
                if (button != null && existing.Add(button)) additions.Add(button);
            }
            DragAndDrop.visualMode = additions.Count > 0 ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool perform = e.type == EventType.DragPerform;
            e.Use(); // 声明本区域已处理此事件，避免其他控件重复消费。
            if (!perform || additions.Count == 0) return;
            DragAndDrop.AcceptDrag();
            foreach (var button in additions)
            {
                Append(list, initialize);
                list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative(buttonField).objectReferenceValue = button;
            }
            changed?.Invoke();
            Commit(list.serializedObject);
        }

        /// <summary>清空复制/扩容时遗留的 Inspector 持久回调，供新项初始化使用。</summary>
        /// <param name="property">输入兼输出：要清空的 UnityEvent 属性。</param>
        /// <remarks>无返回值。操作 UnityEvent 的序列化回调数组，不触发事件。</remarks>
        private static void ClearEvent(SerializedProperty property)
            => property.FindPropertyRelative("m_PersistentCalls.m_Calls").ClearArray();

        /// <summary>初始化空白工序：清按钮、步骤列表与工序事件。</summary>
        /// <param name="item">输入兼输出：新建 MainButtonGroup 的序列化属性。</param>
        /// <remarks>无返回值；不影响其他工序，也不创建或删除场景物体。</remarks>
        internal static void NewGroup(SerializedProperty item)
        {
            item.FindPropertyRelative("mainButton").objectReferenceValue = null;
            item.FindPropertyRelative("subButtons").ClearArray();
            ClearEvent(item.FindPropertyRelative("onMainButtonClicked"));
        }

        /// <summary>初始化空白步骤：无按钮/动画器/Clip，关播放，保底 1 秒、过渡 0.5 秒、无事件。</summary>
        /// <param name="item">输入兼输出：新建 SubButtonConfig 的序列化属性。</param>
        /// <remarks>无返回值；状态名使用占位字符串，之后需用户配置。</remarks>
        internal static void NewStep(SerializedProperty item)
        {
            item.FindPropertyRelative("button").objectReferenceValue = null;
            item.FindPropertyRelative("enableAnimation").boolValue = false;
            item.FindPropertyRelative("animationClip").objectReferenceValue = null;
            item.FindPropertyRelative("fallbackAnimDuration").floatValue = 1f;
            item.FindPropertyRelative("extraTransitionDelay").floatValue = 0.5f;
            ClearAnimationReferences(item);
            ClearEvent(item.FindPropertyRelative("onClicked"));
        }

        /// <summary>初始化空白调用：清调用按钮、显示节点和本遍步骤分配表。</summary>
        /// <param name="item">输入兼输出：新建 SubroutineDefinition 的序列化属性。</param>
        /// <remarks>无返回值；仅建立空配置，不执行一次子程序调用。</remarks>
        internal static void NewCall(SerializedProperty item)
        {
            item.FindPropertyRelative("callButton").objectReferenceValue = null;
            item.FindPropertyRelative("directCall").boolValue = false;
            item.FindPropertyRelative("playbackMode").intValue = (int)SubroutinePlaybackMode.StepByStep;
            item.FindPropertyRelative("showOnCallNodes").ClearArray();
            item.FindPropertyRelative("stepAssignments").ClearArray();
        }

        /// <summary>初始化空白分配步骤：清步骤按钮及本遍动画条目列表。</summary>
        /// <param name="item">输入兼输出：新建 SubroutineStepAssignment 的序列化属性。</param>
        /// <remarks>无返回值；拖入工具随后会给 stepButton 填入对应按钮。</remarks>
        internal static void NewAssignment(SerializedProperty item)
        {
            item.FindPropertyRelative("stepButton").objectReferenceValue = null;
            item.FindPropertyRelative("passEntries").ClearArray();
        }

        /// <summary>初始化本遍动画条目：默认展开编辑，清双动画器和事件，设置状态占位名。</summary>
        /// <param name="item">输入兼输出：新建 SubButtonLoopAnimation 的序列化属性。</param>
        /// <remarks>无返回值。isExpanded 只控制界面展开，不代表启用/播放动画。</remarks>
        internal static void NewAnimation(SerializedProperty item)
        {
            item.isExpanded = true;
            ClearAnimationReferences(item);
            ClearEvent(item.FindPropertyRelative("onPassEvent"));
        }

        /// <summary>两个配置类型共用的动画字段初始化：清引用并恢复状态占位名。</summary>
        /// <param name="item">输入兼输出：含 targetAnimator/secAnimator 及两侧状态名的属性。</param>
        /// <remarks>无返回值；不处理按钮、Clip、时长、事件或 enableAnimation。</remarks>
        private static void ClearAnimationReferences(SerializedProperty item)
        {
            item.FindPropertyRelative("targetAnimator").objectReferenceValue = null;
            item.FindPropertyRelative("secAnimator").objectReferenceValue = null;
            item.FindPropertyRelative("animStateName").stringValue = "StateName";
            item.FindPropertyRelative("secAnimStateName").stringValue = "SecStateName";
        }
    }
}
