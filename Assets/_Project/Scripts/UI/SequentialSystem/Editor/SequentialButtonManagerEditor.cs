using UnityEditor;
using UnityEngine;

namespace UI.SequentialSystem
{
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
}
