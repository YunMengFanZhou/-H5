using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace UI.SequentialSystem
{
    /// <summary>从当前工序的按钮容器中补充步骤配置，供 Inspector 的一键添加使用。</summary>
    internal static class SequentialStepButtonImport
    {
        /// <summary>优先沿用已配置步骤所在的 Scroll View。空工序按工序按钮名称查找唯一来源。</summary>
        internal static Transform FindContent(SequentialButtonManager manager, SerializedProperty group)
        {
            Transform existingContent = null;
            var steps = group.FindPropertyRelative("subButtons");
            for (int i = 0; i < steps.arraySize; i++)
            {
                var button = ReadButton(steps.GetArrayElementAtIndex(i), "button");
                if (button == null) continue;
                var scroll = button.GetComponentInParent<ScrollRect>(true);
                var content = scroll != null ? ResolveSource(scroll.transform) : null;
                if (content == null || !button.transform.IsChildOf(content)) continue;
                if (existingContent != null && existingContent != content) return null;
                existingContent = content;
            }
            if (existingContent != null) return existingContent;

            var mainButton = ReadButton(group, "mainButton");
            if (mainButton == null) return null;
            string name = mainButton.name.Trim();
            foreach (string suffix in new[] { "-Button", "_Button", "-btn", "_btn", "btn" })
            {
                if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                name = name.Substring(0, name.Length - suffix.Length).TrimEnd();
                break;
            }
            if (name.Length == 0) return null;

            var canvas = manager.GetComponentInParent<Canvas>(true);
            var scope = canvas != null ? canvas.transform : manager.transform.root;
            Transform match = null;
            foreach (var scroll in scope.GetComponentsInChildren<ScrollRect>(true))
            {
                string scrollName = scroll.name;
                if (!scrollName.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    !scrollName.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase) &&
                    !scrollName.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase) &&
                    !scrollName.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase)) continue;

                var content = ResolveSource(scroll.transform);
                if (content == null) continue;
                if (match != null && match != content) return null;
                match = content;
            }
            return match;
        }

        internal static Transform ResolveSource(Transform source)
        {
            if (source == null) return null;
            var scroll = source.GetComponent<ScrollRect>();
            if (scroll == null) return source;
            return scroll.content != null ? scroll.content : source.Find("Viewport/Content");
        }

        /// <summary>
        /// 收集容器中的按钮，包含隐藏的子程序。共享代码块可能被上一遍调用挪动过，
        /// 收集时仍放在同组第一次调用之后，保证执行顺序，不改变层级。
        /// </summary>
        internal static List<Button> CollectButtons(Transform content, SubroutineController controller)
        {
            var blocksAfterCall = new Dictionary<Transform, List<Transform>>();
            var deferred = new HashSet<Transform>();
            if (controller != null)
                foreach (var definition in controller.Subroutines)
                {
                    if (definition?.callButton == null || definition.showOnCallNodes == null) continue;
                    Transform call = definition.callButton.transform;
                    if (!call.IsChildOf(content)) continue;
                    foreach (var node in definition.showOnCallNodes)
                    {
                        if (node == null || node.transform.parent != call.parent) continue;
                        if (node.TryGetComponent<Button>(out var button) && controller.IsCallButton(button)) continue;
                        if (!deferred.Add(node.transform)) continue;
                        if (!blocksAfterCall.TryGetValue(call, out var blocks))
                            blocksAfterCall.Add(call, blocks = new List<Transform>());
                        blocks.Add(node.transform);
                    }
                }

            var buttons = new List<Button>();
            void Visit(Transform node)
            {
                // 内层独立 Scroll View 属于另一张列表，不把里面的控件收进来。
                if (node.TryGetComponent<ScrollRect>(out _)) return;
                if (node.TryGetComponent<Button>(out var button))
                    buttons.Add(button);
                else
                    foreach (Transform child in node)
                        if (!deferred.Contains(child)) Visit(child);

                if (blocksAfterCall.TryGetValue(node, out var blocks))
                    foreach (var block in blocks) Visit(block);
            }

            foreach (Transform child in content)
                if (!deferred.Contains(child)) Visit(child);
            return buttons;
        }

        /// <summary>只插入尚未绑定的按钮。已有步骤保持相对顺序，新项尽量插在下一个已配置的按钮前。</summary>
        internal static int AddMissing(SerializedProperty groups, int groupIndex, List<Button> buttons, out int firstNewIndex)
        {
            var steps = groups.GetArrayElementAtIndex(groupIndex).FindPropertyRelative("subButtons");
            int count = steps.arraySize;
            var excluded = new HashSet<Button>();
            var existing = new Dictionary<Button, int>();
            for (int i = 0; i < groups.arraySize; i++)
            {
                var group = groups.GetArrayElementAtIndex(i);
                excluded.Add(ReadButton(group, "mainButton"));
                var groupSteps = group.FindPropertyRelative("subButtons");
                for (int j = 0; j < groupSteps.arraySize; j++)
                {
                    var button = ReadButton(groupSteps.GetArrayElementAtIndex(j), "button");
                    if (button == null) continue;
                    excluded.Add(button);
                    if (i == groupIndex && !existing.ContainsKey(button)) existing.Add(button, j);
                }
            }

            var insertions = new List<(Button button, int before)>();
            int before = count;
            for (int i = buttons.Count - 1; i >= 0; i--)
            {
                var button = buttons[i];
                if (button == null) continue;
                if (existing.TryGetValue(button, out int position)) before = position;
                else if (excluded.Add(button)) insertions.Add((button, before));
            }

            firstNewIndex = -1;
            // 从后往前处理插入点，保持旧下标有效。同一个插入点按收集列表倒序插入。
            foreach (var insertion in insertions.OrderByDescending(item => item.before))
            {
                ConfigurationListTools.Append(steps, ConfigurationListTools.NewStep);
                int last = steps.arraySize - 1;
                steps.GetArrayElementAtIndex(last).FindPropertyRelative("button").objectReferenceValue = insertion.button;
                if (last != insertion.before) steps.MoveArrayElement(last, insertion.before);
                firstNewIndex = insertion.before;
            }
            return insertions.Count;
        }

        private static Button ReadButton(SerializedProperty item, string field) =>
            item.FindPropertyRelative(field).objectReferenceValue as Button;
    }
}
