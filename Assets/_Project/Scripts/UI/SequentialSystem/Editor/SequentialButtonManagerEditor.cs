using UnityEditor;
using UnityEngine;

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
    public class SequentialButtonManagerEditor : Editor
    {
        public override void OnInspectorGUI()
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

            // —— 使用说明面板：三种触发途径写给使用者看 ——
            EditorGUILayout.HelpBox(
                "【使用说明】\n" +
                "1. 顶部绿色按钮：直接点击上方按钮即可自动完成下属子按钮匹配。\n" +
                "2. 快捷菜单：右键 Inspector 组件标题选择 '⚡ 一键自动索引下属子按钮'。\n" +
                "3. 顶部菜单栏：在 Unity 菜单栏点击 'Tools -> ⚡ 一键自动索引下属子按钮'。",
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
    }
}
