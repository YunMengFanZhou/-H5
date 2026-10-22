using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UI;

namespace UI.SequentialSystem
{
    /// <summary>
    /// 编辑器绑定工具的数据与规则。只编辑已有序列化字段，不增加运行时配置或播放逻辑。
    /// Window 负责显示，本类负责收集、匹配、检查和写回，避免 Inspector 越写越大。
    /// </summary>
    internal static class SequentialAnimationBindingTools
    {
        /// <summary>一侧动画的预览行；path 指向原组件的步骤/条目，应用前始终重新查找属性。</summary>
        internal sealed class Row
        {
            internal UnityEngine.Object owner; // 实际保存配置的 Manager 或 SubroutineController。
            internal string path, title, animatorField, stateField, buttonPath;
            internal Button button;
            internal Animator originalAnimator, proposedAnimator;
            internal string originalState, keyword, proposedState;
            internal List<string> states, candidates;
            internal bool selected;
        }

        internal sealed class Issue
        {
            internal string title, message;
            internal UnityEngine.Object owner;
            internal Button button;
        }

        /// <summary>收集指定工序（-1 为全部）的普通动画和该工序调用表，返回独立预览数据，不写组件。</summary>
        internal static List<Row> Collect(SequentialButtonManager manager, int groupIndex, bool includeCalls)
        {
            var result = new List<Row>();
            var controller = manager.GetComponent<SubroutineController>();
            var calls = controller != null ? controller.Subroutines : null;
            var callButtons = new HashSet<Button>();
            var sharedButtons = new HashSet<Button>();
            if (calls != null)
                foreach (var call in calls)
                {
                    if (call?.callButton != null) callButtons.Add(call.callButton);
                    if (call?.stepAssignments == null) continue;
                    foreach (var step in call.stepAssignments)
                        if (step?.stepButton != null) sharedButtons.Add(step.stepButton);
                }
            var includedButtons = new HashSet<Button>();
            using (var so = new SerializedObject(manager))
            {
                var groups = so.FindProperty("mainButtonGroups");
                for (int g = 0; g < groups.arraySize; g++)
                {
                    if (groupIndex >= 0 && g != groupIndex) continue;
                    var group = groups.GetArrayElementAtIndex(g);
                    var steps = group.FindPropertyRelative("subButtons");
                    for (int s = 0; s < steps.arraySize; s++)
                    {
                        var step = steps.GetArrayElementAtIndex(s);
                        var button = step.FindPropertyRelative("button").objectReferenceValue as Button;
                        if (button != null) includedButtons.Add(button);
                        if (button != null && (callButtons.Contains(button) || sharedButtons.Contains(button))) continue;
                        // 纯说明项不报缺少动画；关闭播放但配置了参考状态的检查点仍纳入。
                        if (!step.FindPropertyRelative("enableAnimation").boolValue &&
                            IsEmpty(step.FindPropertyRelative("animStateName").stringValue) &&
                            IsEmpty(step.FindPropertyRelative("secAnimStateName").stringValue)) continue;
                        AddPair(result, step, button, step.propertyPath + ".button", $"工序 {g + 1} / 步骤 {s + 1}");
                    }
                }
            }
            if (includeCalls && controller != null)
                using (var so = new SerializedObject(controller))
                {
                    var list = so.FindProperty("subroutines");
                    for (int c = 0; c < list.arraySize; c++)
                    {
                        var call = list.GetArrayElementAtIndex(c);
                        var callButton = call.FindPropertyRelative("callButton").objectReferenceValue as Button;
                        if (groupIndex >= 0 && !includedButtons.Contains(callButton)) continue;
                        var steps = call.FindPropertyRelative("stepAssignments");
                        for (int s = 0; s < steps.arraySize; s++)
                        {
                            var step = steps.GetArrayElementAtIndex(s);
                            var button = step.FindPropertyRelative("stepButton").objectReferenceValue as Button;
                            var entries = step.FindPropertyRelative("passEntries");
                            for (int e = 0; e < entries.arraySize; e++)
                                AddPair(result, entries.GetArrayElementAtIndex(e), button, step.propertyPath + ".stepButton",
                                    $"调用 {c + 1} ({(callButton != null ? callButton.name : "未绑定")}) / 步骤 {s + 1} / 条目 {e + 1}");
                        }
                    }
                }
            return result;
        }

        private static void AddPair(List<Row> rows, SerializedProperty entry, Button button, string buttonPath, string title)
        {
            foreach (bool secondary in new[] { false, true })
            {
                string animatorField = secondary ? "secAnimator" : "targetAnimator";
                string stateField = secondary ? "secAnimStateName" : "animStateName";
                string state = entry.FindPropertyRelative(stateField).stringValue;
                // 一侧已有状态、另一侧为空时，借用已配一侧的名称作为搜索词，减少重复输入。
                string pairedState = entry.FindPropertyRelative(secondary ? "animStateName" : "secAnimStateName").stringValue;
                string keyword = !IsEmpty(state) ? Leaf(state) : !IsEmpty(pairedState) ? Leaf(pairedState) : (button != null ? button.name : "");
                rows.Add(new Row {
                    owner = entry.serializedObject.targetObject, path = entry.propertyPath, buttonPath = buttonPath,
                    title = title + (secondary ? " / 俯视（次）" : " / 演示（主）"), button = button,
                    animatorField = animatorField, stateField = stateField,
                    originalAnimator = entry.FindPropertyRelative(animatorField).objectReferenceValue as Animator,
                    originalState = state, keyword = keyword
                });
            }
        }

        internal static bool IsEmpty(string value) => string.IsNullOrWhiteSpace(value) || value == "StateName" || value == "SecStateName";
        internal static string Leaf(string state) => string.IsNullOrEmpty(state) ? "" : state.Substring(state.LastIndexOf('.') + 1);

        /// <summary>返回第 0 层完整状态路径，支持 OverrideController 和嵌套状态机，不依赖模型是否激活。</summary>
        internal static List<string> States(Animator animator)
        {
            var result = new List<string>();
            RuntimeAnimatorController runtime = animator != null ? animator.runtimeAnimatorController : null;
            while (runtime is AnimatorOverrideController overrides) runtime = overrides.runtimeAnimatorController;
            if (runtime is AnimatorController controller && controller.layers.Length > 0)
                SequentialButtonManagerEditor.CollectStates(controller.layers[0].stateMachine, controller.layers[0].name + ".", result);
            return result.Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>名称完全一致优先，其次忽略大小写的片段匹配；返回多个候选时不擅自选择。</summary>
        internal static List<string> Match(List<string> states, string keyword)
        {
            keyword = (keyword ?? "").Trim();
            if (keyword.Length == 0) return new List<string>();
            var exact = states.Where(s => string.Equals(s, keyword, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Leaf(s), keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            return exact.Count > 0 ? exact : states.Where(s => Leaf(s).IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        /// <summary>只生成建议。备用动画器只用于空引用，不替换已有绑定；默认不覆盖已有状态。</summary>
        internal static void Preview(Row row, Animator fallback, bool onlyEmpty)
        {
            row.proposedAnimator = row.originalAnimator != null ? row.originalAnimator : fallback;
            row.states = States(row.proposedAnimator);
            row.candidates = Match(row.states, row.keyword);
            row.proposedState = row.candidates.Count == 1 ? row.candidates[0] : "";
            row.selected = (!onlyEmpty || IsEmpty(row.originalState)) && row.button != null && row.proposedState.Length > 0 &&
                (row.originalAnimator != row.proposedAnimator || row.originalState != row.proposedState);
        }

        /// <summary>检查现有配置，不把“次视图完全未配置”当作错误，也不将两侧状态不同直接判错。</summary>
        internal static List<Issue> Check(List<Row> rows)
        {
            var result = new List<Issue>();
            foreach (var row in rows)
            {
                string message = null;
                if (row.button == null) message = "未绑定步骤按钮";
                else if (row.originalAnimator == null && !IsEmpty(row.originalState)) message = "填写了状态，但没有 Animator";
                else if (row.originalAnimator != null && row.originalAnimator.runtimeAnimatorController == null) message = "Animator 未设置控制器";
                else if (row.originalAnimator != null && IsEmpty(row.originalState)) message = "已绑定 Animator，但动画状态为空";
                else if (!IsEmpty(row.originalState))
                {
                    var states = States(row.originalAnimator);
                    int matches = states.Count(s => s == row.originalState || s.EndsWith("." + row.originalState, StringComparison.Ordinal));
                    if (matches == 0) message = "第 0 层找不到该状态：" + row.originalState;
                    else if (matches > 1) message = "短状态名存在重名，请选择完整状态路径";
                }
                else if (row.animatorField == "targetAnimator") message = "主动画未配置，请确认是否仅使用事件或次动画";
                if (message != null) result.Add(new Issue { title = row.title, message = message, owner = row.owner, button = row.button });
            }
            foreach (var pair in rows.GroupBy(r => new { r.owner, r.path }))
            {
                var sides = pair.ToArray();
                if (sides.Length != 2 || IsEmpty(sides[0].originalState) || IsEmpty(sides[1].originalState)) continue;
                if (!string.Equals(Leaf(sides[0].originalState), Leaf(sides[1].originalState), StringComparison.Ordinal))
                    result.Add(new Issue { title = sides[0].title, owner = sides[0].owner, button = sides[0].button,
                        message = $"双视图状态名称不同：{sides[0].originalState} / {sides[1].originalState}。请确认是否为有意配置，不会自动修改。" });
            }
            return result;
        }

        /// <summary>
        /// 将勾选建议写回原组件，返回修改行数。先验证全部行，配置变化/状态失效则整体取消。
        /// SerializedObject 自动记录 Undo 和 Prefab 覆盖；本方法不保存场景或资源。
        /// </summary>
        internal static int Apply(List<Row> rows)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("播放期间不能应用绑定。");
            var chosen = rows.Where(r => r.selected).ToList();
            foreach (var row in chosen)
            {
                if (row.owner == null || row.button == null || !States(row.proposedAnimator).Contains(row.proposedState))
                    throw new InvalidOperationException("建议已失效，请重新生成预览。");
                using (var so = new SerializedObject(row.owner))
                {
                    var entry = so.FindProperty(row.path);
                    if (entry == null || so.FindProperty(row.buttonPath)?.objectReferenceValue != row.button ||
                        entry.FindPropertyRelative(row.animatorField).objectReferenceValue != row.originalAnimator ||
                        entry.FindPropertyRelative(row.stateField).stringValue != row.originalState)
                        throw new InvalidOperationException("配置已发生变化，请重新生成预览。");
                }
            }
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("批量绑定动画状态");
            foreach (var ownerGroup in chosen.GroupBy(r => r.owner))
                using (var so = new SerializedObject(ownerGroup.Key))
                {
                    foreach (var row in ownerGroup)
                    {
                        var entry = so.FindProperty(row.path);
                        entry.FindPropertyRelative(row.animatorField).objectReferenceValue = row.proposedAnimator;
                        entry.FindPropertyRelative(row.stateField).stringValue = row.proposedState;
                    }
                    so.ApplyModifiedProperties();
                }
            Undo.CollapseUndoOperations(undo);
            return chosen.Count;
        }
    }
}
