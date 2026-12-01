#if UNITY_EDITOR
using UnityEditor;

/// <summary>
/// 按剖切效果切换 Inspector 里的公共材质字段。切面材质分组在两种效果下都能配。
/// </summary>
[CustomEditor(typeof(ModelSection))]
[CanEditMultipleObjects]
internal sealed class ModelSectionEditor : Editor
{
    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        SerializedProperty effect = serializedObject.FindProperty("effect");
        SerializedProperty property = serializedObject.GetIterator();
        bool enterChildren = true;

        while (property.NextVisible(enterChildren))
        {
            enterChildren = false;
            if (!ShouldDraw(property.name, effect)) continue;

            using (new EditorGUI.DisabledScope(property.name == "m_Script"))
            {
                EditorGUILayout.PropertyField(property, true);
            }
        }

        serializedObject.ApplyModifiedProperties();
    }

    /// <summary>决定公共效果的字段是否出现在面板上。</summary>
    /// <param name="propertyName">当前要画的字段名。</param>
    /// <param name="effect">保存剖切效果的序列化属性。</param>
    /// <returns>当前可以显示这个字段时返回 true。</returns>
    private static bool ShouldDraw(string propertyName, SerializedProperty effect)
    {
        // 多选对象的效果不一致时，先统一效果再显示对应字段。
        return propertyName switch
        {
            "capMaterial" or "capColor" => !effect.hasMultipleDifferentValues && effect.enumValueIndex == 0,
            "customCapMaterial" => !effect.hasMultipleDifferentValues && effect.enumValueIndex == 1,
            _ => true
        };
    }
}
#endif
