using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UI.SequentialSystem
{
    /// <summary>
    /// 动画配置辅助窗口：预览在内存中，只有点击“应用勾选项”才改原配置。
    /// 不塞进步骤列表，避免日常 Inspector 被批量工具挤满。
    /// </summary>
    internal sealed class SequentialAnimationToolsWindow : EditorWindow
    {
        [SerializeField] private SequentialButtonManager manager; // 当前编辑的配置来源。
        [SerializeField] private int groupIndex = -1;             // -1 全部工序，其余为工序下标。
        [SerializeField] private Animator primary, secondary;     // 仅给尚未绑定 Animator 的项提供备用引用。
        [SerializeField] private bool includeCalls = true, onlyEmpty = true;
        private int tab;
        private Vector2 scroll;
        // IMGUI 顶层布局不会始终把剩余高度分配给 ExpandHeight，因此显式计算列表高度。
        // 各页分别缓存起点，Repaint 时读取真实头部高度，下一次 Layout 使用同一个值。
        private readonly float[] listTop = { 360f, 240f };
        internal Rect ContentViewport { get; private set; } // 实际绘制区域，便于核对窗口缩放效果。
        private string feedback = "";
        private List<SequentialAnimationBindingTools.Row> rows = new List<SequentialAnimationBindingTools.Row>();
        private List<SequentialAnimationBindingTools.Issue> issues = new List<SequentialAnimationBindingTools.Issue>();
        // 预览对应组件的快照：其他 Inspector 改过配置时，不允许把旧预览写到新列表位置上。
        private readonly Dictionary<UnityEngine.Object, string> snapshots = new Dictionary<UnityEngine.Object, string>();

        internal static void Open(SequentialButtonManager target, int selectedGroup = -1)
        {
            var window = GetWindow<SequentialAnimationToolsWindow>("动画绑定与检查");
            window.minSize = new Vector2(480, 480);
            window.manager = target;
            window.groupIndex = selectedGroup;
            window.ClearPreview();
            window.Show();
        }

        private void OnEnable()
        {
            minSize = new Vector2(480, 480);
            Undo.undoRedoPerformed += OnUndoRedo;
        }
        private void OnDisable() => Undo.undoRedoPerformed -= OnUndoRedo;
        private void OnUndoRedo() { ClearPreview(); Repaint(); }
        private void ClearPreview()
        {
            rows.Clear(); issues.Clear(); snapshots.Clear(); feedback = "";
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("动画绑定与检查", EditorStyles.boldLabel);
            GUILayout.Label("先预览，再应用。已有配置仍保存在原组件，支持 Ctrl+Z 撤销。", EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUI.BeginChangeCheck();
                manager = (SequentialButtonManager)EditorGUILayout.ObjectField("序列管理器", manager, typeof(SequentialButtonManager), true);
                if (EditorGUI.EndChangeCheck()) ClearPreview();
                if (manager == null) { EditorGUILayout.HelpBox("请指定要编辑的序列管理器。", MessageType.Info); return; }

                var groups = manager.GetMainButtonGroups();
                var labels = new List<string> { "全部工序" };
                for (int i = 0; i < groups.Count; i++)
                    labels.Add($"{i + 1}. {(groups[i]?.mainButton != null ? groups[i].mainButton.name : "未绑定主按钮")}");
                EditorGUI.BeginChangeCheck();
                groupIndex = EditorGUILayout.Popup("范围", Mathf.Clamp(groupIndex + 1, 0, labels.Count - 1), labels.ToArray()) - 1;
                includeCalls = EditorGUILayout.Toggle("包含子程序调用表", includeCalls);
                if (EditorGUI.EndChangeCheck()) ClearPreview();

                int nextTab = GUILayout.Toolbar(tab, new[] { "名称匹配", "配置检查" });
                if (nextTab != tab) { tab = nextTab; scroll = Vector2.zero; }
                if (tab == 0) DrawMatching(); else DrawChecks();
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                EditorGUILayout.HelpBox("播放期间不能修改配置，请停止播放后使用。", MessageType.Info);
        }

        /// <summary>批量匹配页面：备用动画器只拖一次，各行可编辑关键词、搜索并勾选具体结果。</summary>
        private void DrawMatching()
        {
            EditorGUI.BeginChangeCheck();
            primary = (Animator)EditorGUILayout.ObjectField("演示 Animator（空项用）", primary, typeof(Animator), true);
            secondary = (Animator)EditorGUILayout.ObjectField("俯视 Animator（空项用）", secondary, typeof(Animator), true);
            onlyEmpty = EditorGUILayout.Toggle("只填写空状态", onlyEmpty);
            if (EditorGUI.EndChangeCheck()) ClearPreview();
            EditorGUILayout.HelpBox("关键词默认取已有状态名或按钮名。名称无对应关系时可直接修改关键词；多个候选需要手动选择。不会开启动画播放，也不替换已有 Animator。", MessageType.Info);
            if (GUILayout.Button("生成匹配预览", GUILayout.Height(26))) Refresh();
            if (snapshots.Count == 0) return;

            int chosen = rows.Count(r => r.selected);
            EditorGUILayout.LabelField($"共 {rows.Count} 侧动画 · 已勾选 {chosen} 项", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("勾选可用建议"))
                    foreach (var row in rows) row.selected = CanChoose(row);
                if (GUILayout.Button("取消勾选")) foreach (var row in rows) row.selected = false;
            }
            // 明确预留底部应用按钮和反馈文字的高度，其余空间全部给列表。
            float footer = 34f + (string.IsNullOrEmpty(feedback) ? 0f :
                EditorStyles.helpBox.CalcHeight(new GUIContent(feedback), Mathf.Max(100f, position.width - 8f)) + 4f);
            BeginContentList(footer);
            foreach (var row in rows) DrawRow(row);
            EndContentList();
            using (new EditorGUI.DisabledScope(chosen == 0))
                if (GUILayout.Button($"应用勾选项（{chosen}）", GUILayout.Height(28))) Apply();
            if (!string.IsNullOrEmpty(feedback)) EditorGUILayout.HelpBox(feedback, MessageType.Info);
        }

        private bool CanChoose(SequentialAnimationBindingTools.Row row) => row.button != null && row.proposedAnimator != null &&
            !string.IsNullOrEmpty(row.proposedState) && (!onlyEmpty || SequentialAnimationBindingTools.IsEmpty(row.originalState)) &&
            (row.originalAnimator != row.proposedAnimator || row.originalState != row.proposedState);

        /// <summary>每个视图单独一张自适应高度卡片，避免多行名称被固定行高遮挡。</summary>
        private void DrawRow(SequentialAnimationBindingTools.Row row)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                // GUILayout.Label 会根据当前可用宽度计算换行高度，长名称不再挤进单行高度。
                GUILayout.Label(row.title, EditorStyles.wordWrappedMiniLabel);
                GUILayout.Label(row.button != null ? row.button.name : "未绑定按钮", EditorStyles.wordWrappedLabel);
                GUILayout.Label("当前：" + (row.originalAnimator != null ? row.originalAnimator.name : "未绑定 Animator") + " → " +
                    (SequentialAnimationBindingTools.IsEmpty(row.originalState) ? "空状态" : row.originalState), EditorStyles.wordWrappedMiniLabel);
                EditorGUI.BeginChangeCheck();
                row.keyword = EditorGUILayout.TextField("匹配关键词", row.keyword);
                if (EditorGUI.EndChangeCheck())
                    SequentialAnimationBindingTools.Preview(row, row.animatorField == "targetAnimator" ? primary : secondary, onlyEmpty);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!CanChoose(row))) row.selected = EditorGUILayout.Toggle(row.selected, GUILayout.Width(18));
                    string status = row.proposedAnimator == null ? "缺少 Animator" : row.states.Count == 0 ? "控制器没有可用状态" :
                        !string.IsNullOrEmpty(row.proposedState) ? row.proposedState : row.candidates.Count > 1 ? $"{row.candidates.Count} 个候选，请选择" : "未匹配，请修改关键词或搜索";
                    GUILayout.Label(status, EditorStyles.wordWrappedLabel, GUILayout.ExpandWidth(true));
                    Rect picker = GUILayoutUtility.GetRect(new GUIContent("搜索"), EditorStyles.miniButton, GUILayout.Width(48));
                    using (new EditorGUI.DisabledScope(row.states.Count == 0))
                        if (GUI.Button(picker, "搜索", EditorStyles.miniButton))
                        {
                            // 使用已有可搜索状态弹窗，不再新增一套选择器。
                            var list = row.candidates.Count > 0 ? row.candidates : row.states;
                            new AnimationStateSearchDropdown(list, state =>
                            {
                                row.proposedState = state;
                                row.selected = CanChoose(row);
                                Repaint();
                            }).Show(picker);
                        }
                }
                if (onlyEmpty && !SequentialAnimationBindingTools.IsEmpty(row.originalState))
                    GUILayout.Label("保留已有状态；需要更换时取消“只填写空状态”。", EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void DrawChecks()
        {
            EditorGUILayout.HelpBox("检查现有配置，不修改任何内容。提示仅供核对：次视图可以不配置，两侧也允许使用不同状态。", MessageType.Info);
            if (GUILayout.Button("检查当前范围", GUILayout.Height(26))) Refresh();
            if (snapshots.Count == 0) return;
            EditorGUILayout.LabelField($"扫描 {rows.Count} 侧动画 · {issues.Count} 条待核对项", EditorStyles.boldLabel);
            BeginContentList(0f);
            foreach (var issue in issues)
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label(issue.title, EditorStyles.wordWrappedMiniLabel);
                    GUILayout.Label((issue.button != null ? issue.button.name + "：" : "") + issue.message, EditorStyles.wordWrappedLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("配置组件")) Selection.activeObject = issue.owner;
                        using (new EditorGUI.DisabledScope(issue.button == null))
                            if (GUILayout.Button("定位按钮")) EditorGUIUtility.PingObject(issue.button.gameObject);
                    }
                }
            if (issues.Count == 0) EditorGUILayout.HelpBox("当前范围未发现上述配置问题。", MessageType.Info);
            EndContentList();
        }

        /// <summary>用窗口实际高度减去头部、底部，列表随窗口增减，避免只得到最小行高。</summary>
        private void BeginContentList(float footerHeight)
        {
            float top = listTop[tab];
            if (Event.current.type == EventType.Repaint)
            {
                float measured = GUILayoutUtility.GetLastRect().yMax + EditorGUIUtility.standardVerticalSpacing;
                if (Mathf.Abs(measured - top) > 0.5f)
                {
                    listTop[tab] = measured;
                    Repaint(); // 宽度变化引起头部换行时，让下一次布局重新计算。
                }
            }
            float playingHint = EditorApplication.isPlayingOrWillChangePlaymode ? 42f : 0f;
            float height = Mathf.Max(40f, position.height - top - footerHeight - playingHint - 6f);
            scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(height), GUILayout.ExpandWidth(true));
        }

        private void EndContentList()
        {
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) ContentViewport = GUILayoutUtility.GetLastRect();
        }

        /// <summary>重新读取组件并生成预览/检查；所有备用引用仍只存于窗口。</summary>
        private void Refresh()
        {
            ClearPreview();
            rows = SequentialAnimationBindingTools.Collect(manager, groupIndex, includeCalls);
            foreach (var row in rows)
            {
                SequentialAnimationBindingTools.Preview(row, row.animatorField == "targetAnimator" ? primary : secondary, onlyEmpty);
                if (!snapshots.ContainsKey(row.owner)) snapshots.Add(row.owner, EditorJsonUtility.ToJson(row.owner));
            }
            // 空列表也保留 Manager 快照，让界面能显示“0 项”。
            if (!snapshots.ContainsKey(manager)) snapshots.Add(manager, EditorJsonUtility.ToJson(manager));
            issues = SequentialAnimationBindingTools.Check(rows);
            scroll = Vector2.zero;
        }

        private void Apply()
        {
            try
            {
                if (snapshots.Any(pair => pair.Key == null || EditorJsonUtility.ToJson(pair.Key) != pair.Value))
                    throw new InvalidOperationException("配置在预览后已改变，请重新生成预览再应用。");
                int count = SequentialAnimationBindingTools.Apply(rows);
                Refresh();
                feedback = $"已更新 {count} 侧动画绑定，可用 Ctrl+Z 撤销。场景未自动保存。";
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
            catch (InvalidOperationException error) { feedback = error.Message; }
        }
    }
}
