using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 清理目标已经销毁、却仍驻留内存的 Unity 内置 Inspector。
/// 这类检查器在域重载恢复 OnEnable 时会读取空目标，导致启动/重载阶段报错。
/// 仅处理已确认出现问题的内置类型；不修改场景、资源、选择或窗口布局。
/// </summary>
[InitializeOnLoad]
internal static class InspectorReferenceCleanup
{
    private static readonly HashSet<string> BuiltInInspectors = new HashSet<string>
    {
        "UnityEditor.GameObjectInspector",
        "UnityEditor.TransformInspector",
        "UnityEditor.MeshRendererEditor",
        "UnityEditor.GenericInspector"
    };

    static InspectorReferenceCleanup()
    {
        // 重载前移除无效实例，避免它们被备份后再次恢复；退出前也清理一次。
        AssemblyReloadEvents.beforeAssemblyReload += RemoveInvalidInspectors;
        EditorApplication.quitting += RemoveInvalidInspectors;
        // 启动/重载完成后再检查一次，不在静态初始化中触发 Inspector 重建。
        EditorApplication.delayCall += RepairAfterLoad;
    }

    private static void RemoveInvalidInspectors() => Cleanup();

    /// <summary>返回本次清理的数量。只销毁隐藏且所有目标均已失效的内置 Editor 实例。</summary>
    internal static int Cleanup()
    {
        int removed = 0;
        foreach (var editor in Resources.FindObjectsOfTypeAll<Editor>())
        {
            if (editor == null || editor.hideFlags != HideFlags.HideAndDontSave ||
                !BuiltInInspectors.Contains(editor.GetType().FullName)) continue;

            var targets = editor.targets;
            // 空数组可能是尚未初始化的 Editor，不动它；多选中只要还有有效目标也保留。
            if (targets == null || targets.Length == 0) continue;
            bool allDestroyed = true;
            foreach (var target in targets)
                if (target != null) { allDestroyed = false; break; }
            if (!allDestroyed) continue;

            Object.DestroyImmediate(editor);
            removed++;
        }
        return removed;
    }

    private static void RepairAfterLoad()
    {
        if (Cleanup() == 0) return;
        ActiveEditorTracker.sharedTracker.ForceRebuild();
        UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
    }
}
