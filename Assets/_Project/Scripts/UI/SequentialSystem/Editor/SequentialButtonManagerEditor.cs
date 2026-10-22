using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// SequentialButtonManagerEditor —— SequentialButtonManager 的编辑器扩展层
// ----------------------------------------------------------------------------
// 【本文件包含】（Editor 文件夹 → 只进编辑器程序集，不进 WebGL 构建）
//   InspectorLabelDrawer        —— 配合 InspectorLabelAttribute，把 Inspector
//                                  里的英文变量名换成中文标签
//   SequentialButtonManagerEditor —— 自定义 Inspector：顶部绿色"一键自动索引"
//                                  按钮 + 使用说明 HelpBox + 默认字段面板
//   （菜单入口）                —— Tools/⚡ 一键自动索引下属子按钮 (Auto Index)
//
// 【三个触发自动索引的途径】
//   1. Inspector 顶部绿色大按钮（本文件的 OnInspectorGUI）
//   2. 组件右键菜单 [ContextMenu]（定义在 SequentialButtonManager 上）
//   3. 顶部菜单栏 Tools → ⚡ 一键自动索引（本文件 AutoIndexAllSelected）
//
// 实际的索引逻辑全部在 SequentialButtonManager.AutoIndexSubButtons() 里，
// 本文件只负责编辑器 UI 与"找到要处理的管理器"。
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// 自动将 C# 变量名重映射为中文 Label 显示在 Unity Inspector 编辑器中
    /// </summary>
    /// <remarks>
    /// 工作原理：Unity 绘制每个序列化字段时会查找该字段类型上挂的
    /// CustomPropertyDrawer——本 Drawer 正是绑定在 InspectorLabelAttribute 上。
    /// 绘制时把传入的 label.text 替换成特性里写的中文，其余绘制逻辑不变
    /// （includeChildren=true 保证 List 等复杂字段完整展开）。
    /// </remarks>
    [CustomPropertyDrawer(typeof(InspectorLabelAttribute))]
    public class InspectorLabelDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            InspectorLabelAttribute customLabel = (InspectorLabelAttribute)attribute;
            label.text = customLabel.label;                      // 核心：只改标签文字
            EditorGUI.PropertyField(position, property, label, true);
        }

        // 高度按"是否含子字段"计算，保证折叠/展开时 Inspector 布局正确
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUI.GetPropertyHeight(property, label, true);
        }
    }

    /// <summary>
    /// 自动索引编辑器拓展：为 Inspector 增加一键自动填充/绑定子按钮的功能
    /// </summary>
    /// <remarks>
    /// [CanEditMultipleObjects]：多选几个管理器时，绿色按钮会对每一个依次执行，
    /// 批量场景（如多套教学场景备份）不用一个个点。
    /// </remarks>
    [CustomEditor(typeof(SequentialButtonManager))]
    [CanEditMultipleObjects]
    public partial class SequentialButtonManagerEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawConfigurationInspector();
        }

        private void DrawLegacyInspector()
        {
            serializedObject.Update();   // 拉取目标对象的最新序列化数据

            // —— 绿色大按钮：一键自动索引（视觉上做得显眼，降低使用门槛）——
            EditorGUILayout.Space(6);
            GUI.backgroundColor = new Color(0.2f, 0.85f, 0.4f);
            if (GUILayout.Button("⚡ 一键自动索引下属子按钮 (Auto Index Sub Buttons)", GUILayout.Height(42)))
            {
                // targets 而非 target：配合 CanEditMultipleObjects，逐个执行
                foreach (var t in targets)
                {
                    if (t is SequentialButtonManager mgr)
                    {
                        mgr.AutoIndexSubButtons();
                    }
                }
            }
            GUI.backgroundColor = Color.white;   // 还原背景色，别影响后面的字段绘制

            // —— 橙色按钮：一键获取子程序按钮（按名字含"子程序"匹配，填到各子程序定义的显示清单）——
            EditorGUILayout.Space(4);
            GUI.backgroundColor = new Color(0.95f, 0.65f, 0.2f);
            if (GUILayout.Button("⚡ 一键获取子程序按钮 (按名字含「子程序」)", GUILayout.Height(32)))
            {
                foreach (var t in targets)
                {
                    if (t is SequentialButtonManager mgr)
                    {
                        AutoCollectSubroutineButtons(mgr);
                    }
                }
            }
            GUI.backgroundColor = Color.white;

            // —— 使用说明面板：三种触发途径写给使用者看 ——
            EditorGUILayout.HelpBox(
                "【使用说明】\n" +
                "1. 顶部绿色按钮：直接点击上方按钮即可自动完成下属子按钮匹配。\n" +
                "2. 快捷菜单：右键 Inspector 组件标题选择 '⚡ 一键自动索引下属子按钮'。\n" +
                "3. 顶部菜单栏：在 Unity 菜单栏点击 'Tools -> ⚡ 一键自动索引下属子按钮'。\n" +
                "4. 橙色按钮：把名字含「子程序」的按钮收集进各子程序定义的『需要显示的按钮列表』\n" +
                "   （按调用按钮的位置分段：每个调用按钮拿它自己和下一个调用按钮之间的那些）。\n" +
                "   子程序本体（L 值/动画分配表/每遍事件）配置在 SubroutineController 组件上。",
                MessageType.Info);
            EditorGUILayout.Space(6);

            // —— 默认字段面板（中文标签由 InspectorLabelDrawer 负责渲染）——
            DrawDefaultInspector();

            serializedObject.ApplyModifiedProperties();   // 写回修改（含 Undo 支持）
        }

        /// <summary>
        /// 顶部菜单入口：对当前选中的管理器执行自动索引；
        /// 没选中任何管理器时兜底扫描全场景（含未激活对象）。
        /// </summary>
        [MenuItem("Tools/⚡ 一键自动索引下属子按钮 (Auto Index)")]
        public static void AutoIndexAllSelected()
        {
            // 只取"场景中可编辑的实例"，排除纯 Prefab 资产视图里的对象
            var managers = Selection.GetFiltered<SequentialButtonManager>(SelectionMode.Editable | SelectionMode.ExcludePrefab);
            if (managers == null || managers.Length == 0)
            {
                // 没选中 → 全场景扫描（Include 未激活的；本项目管理器挂在 Canvas 上始终激活）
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

        /// <summary>
        /// 一键获取子程序按钮：对控制器里的每个子程序定义，按"调用按钮的位置"收集
        /// 名字含「子程序」的节点（按钮及其父容器）填进它的 showOnCallNodes 清单——
        /// 每个调用按钮拿【它自己】和【下一个调用按钮】之间的那些，多段互不混淆。
        /// </summary>
        private static void AutoCollectSubroutineButtons(SequentialButtonManager mgr)
        {
            var controller = mgr.GetComponent<SubroutineController>();
            if (controller == null)
            {
                EditorUtility.DisplayDialog("提示", "该管理器上没有 SubroutineController 组件。\n请先点蓝色按钮『迁移旧子程序配置到控制器』。", "确定");
                return;
            }
            controller.BuildIndex();
            var defs = controller.Subroutines;
            if (defs == null || defs.Count == 0)
            {
                EditorUtility.DisplayDialog("提示", "控制器的子程序列表为空，请先点蓝色按钮迁移。", "确定");
                return;
            }

            var groups = mgr.GetMainButtonGroups();
            Undo.RecordObject(controller, "Auto Collect Subroutine Buttons");

            int filledCalls = 0;
            int matchedTotal = 0;
            foreach (var def in defs)
            {
                if (def == null || def.callButton == null) continue;

                // 找调用按钮所在分组的步骤列表和下标
                int callIdx = -1;
                List<SubButtonConfig> subs = null;
                foreach (var g in groups)
                {
                    if (g?.subButtons == null) continue;
                    for (int i = 0; i < g.subButtons.Count; i++)
                    {
                        if (g.subButtons[i] != null && g.subButtons[i].button == def.callButton)
                        {
                            callIdx = i;
                            subs = g.subButtons;
                            break;
                        }
                    }
                    if (callIdx >= 0) break;
                }
                if (callIdx < 0) continue;

                // 右边界：同组内、位置在调用按钮之后的其他定义的调用按钮里最近的一个
                int nextCallIndex = subs.Count;
                foreach (var other in defs)
                {
                    if (other == null || other == def || other.callButton == null) continue;
                    for (int j = callIdx + 1; j < subs.Count; j++)
                    {
                        if (subs[j] != null && subs[j].button == other.callButton)
                        {
                            nextCallIndex = Mathf.Min(nextCallIndex, j);
                            break;
                        }
                    }
                }

                // 收集辖区 (callIdx, nextCallIndex) 内名字含"子程序"的节点：
                //   ① 子程序按钮本身（subButtons 引用的）
                //   ② 它们的父容器（如"子程序代码"整块——激活容器 = 整块出现，隐藏容器 = 整块消失）
                var list = new List<GameObject>();
                for (int j = callIdx + 1; j < nextCallIndex; j++)
                {
                    var s = subs[j];
                    if (s?.button == null) continue;
                    if (!s.button.gameObject.name.Contains("子程序")) continue;

                    if (!list.Contains(s.button.gameObject)) list.Add(s.button.gameObject);
                    // 向上收集名字含"子程序"的父容器（去重）——容器隐藏/显示时整块生效
                    var walk = s.button.transform.parent;
                    while (walk != null && walk.name.Contains("子程序"))
                    {
                        if (!list.Contains(walk.gameObject)) list.Add(walk.gameObject);
                        walk = walk.parent;
                    }
                }
                if (list.Count == 0) continue;

                def.showOnCallNodes = list;
                filledCalls++;
                matchedTotal += list.Count;
                Debug.Log($"[子程序节点收集] '{def.callButton.name}' ← {list.Count} 个节点");
            }

            EditorUtility.SetDirty(controller);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(mgr.gameObject.scene);
            if (filledCalls == 0)
            {
                EditorUtility.DisplayDialog("未匹配到",
                    "没有为任何子程序定义填充清单。\n" +
                    "请确认：\n" +
                    "1. 子程序按钮的 GameObject 名字里含「子程序」三个字；\n" +
                    "2. 子程序列表已有定义（蓝色按钮迁移或手动添加）；\n" +
                    "3. 子程序按钮已通过绿色按钮索引进分组列表。", "确定");
            }
            else
            {
                EditorUtility.DisplayDialog("一键获取完成",
                    $"共为 {filledCalls} 个调用按钮填充了显示清单（合计 {matchedTotal} 个按钮）。", "确定");
            }
        }

    }
}
