#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

/// <summary>
/// UI 适配工具（Editor）
///
/// 菜单：Tools/UI适配/① 适配工具窗口
///
/// 功能：
///   1. 一键搭建 / 补全适配结构：自动创建 Canvas（含 CanvasScaler + AdaptiveCanvasScaler）、
///      EventSystem、Background（含 BackgroundCoverFitter）、SafeArea（含 SafeAreaFitter），
///      并把组件自动分配好。已存在的部分不会重复创建。
///   2. UI 锚点智能适配：分析选中元素在父物体中的位置/尺寸，自动把锚点贴到
///      最近的边/角，或对很宽很高的元素改成拉伸锚点，同时保持视觉位置不变。
///      —— 这样 PC 拖窗口 / 手机换比例时，每个元素都会"钉"在正确的边上。
/// </summary>
public class UIAdaptationSetup : EditorWindow
{
    private Vector2 _refResolution = new Vector2(1920, 1080);
    private float _stretchThreshold = 0.75f; // 占父容器比例超过该值 → 用拉伸锚点
    private bool _recurseSkipFitters = true;

    [MenuItem("Tools/UI适配/① 适配工具窗口")]
    public static void Open()
    {
        var win = GetWindow<UIAdaptationSetup>("UI适配工具");
        win.minSize = new Vector2(320, 320);
    }

    void OnGUI()
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("一、搭建适配结构", EditorStyles.boldLabel);
        _refResolution = EditorGUILayout.Vector2Field("设计分辨率", _refResolution);
        EditorGUILayout.HelpBox("横屏 1920x1080 / 竖屏 1080x1920。会创建并自动分配三个适配组件。", MessageType.None);
        if (GUILayout.Button("一键搭建 / 补全适配结构", GUILayout.Height(32)))
            EnsureAdaptiveStructure(_refResolution);

        EditorGUILayout.Space(12);
        EditorGUILayout.LabelField("二、UI 锚点智能适配", EditorStyles.boldLabel);
        _stretchThreshold = EditorGUILayout.Slider("拉伸阈值", _stretchThreshold, 0.5f, 0.98f);
        EditorGUILayout.HelpBox("元素在某方向占父容器比例 ≥ 阈值时用拉伸锚点，否则贴最近的边/角。操作可 Ctrl+Z 撤销。", MessageType.None);

        using (new EditorGUI.DisabledScope(Selection.transforms.Length == 0))
        {
            if (GUILayout.Button($"对选中的 {Selection.transforms.Length} 个元素执行智能锚点", GUILayout.Height(28)))
                SmartAnchorSelection(_stretchThreshold);
        }

        _recurseSkipFitters = EditorGUILayout.ToggleLeft("递归时跳过 Background / SafeArea 等适配容器", _recurseSkipFitters);
        using (new EditorGUI.DisabledScope(Selection.activeTransform == null))
        {
            if (GUILayout.Button("对选中物体下所有子UI递归执行智能锚点", GUILayout.Height(28)))
                SmartAnchorRecursive(Selection.activeTransform, _stretchThreshold, _recurseSkipFitters);
        }

        EditorGUILayout.Space(8);
        if (GUILayout.Button("锚点包裹自身（Anchors To Corners）"))
            AnchorsToCornersSelection();
    }

    // ─────────────────────────────────────────────────────────────
    // 一、搭建适配结构
    // ─────────────────────────────────────────────────────────────

    /// <summary>确保场景中存在完整适配结构，返回关键节点。GameUIBuilder 也会调用它。</summary>
    public static (Canvas canvas, RectTransform background, RectTransform safeArea) EnsureAdaptiveStructure(Vector2 reference)
    {
        // EventSystem
        if (Object.FindFirstObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            Undo.RegisterCreatedObjectUndo(es, "Create EventSystem");
        }

        // Canvas
        var canvas = Object.FindFirstObjectByType<Canvas>();
        if (canvas == null)
        {
            var go = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            Undo.RegisterCreatedObjectUndo(go, "Create Canvas");
            canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        }
        if (canvas.GetComponent<CanvasScaler>() == null) canvas.gameObject.AddComponent<CanvasScaler>();
        if (canvas.GetComponent<GraphicRaycaster>() == null) canvas.gameObject.AddComponent<GraphicRaycaster>();

        // AdaptiveCanvasScaler（自动分配）
        var ada = canvas.GetComponent<AdaptiveCanvasScaler>();
        if (ada == null) ada = Undo.AddComponent<AdaptiveCanvasScaler>(canvas.gameObject);
        Undo.RecordObject(ada, "Configure AdaptiveCanvasScaler");
        ada.referenceResolution = UIAdaptationMath.SanitizeReference(reference);
        ada.Apply();

        // Background（适配容器外层、最底层）
        var background = FindChild(canvas.transform, "Background");
        if (background == null)
        {
            var go = new GameObject("Background", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            Undo.RegisterCreatedObjectUndo(go, "Create Background");
            go.transform.SetParent(canvas.transform, false);
            go.transform.SetAsFirstSibling();
            Stretch(go.GetComponent<RectTransform>());
            var img = go.GetComponent<Image>();
            img.color = new Color(0.10f, 0.10f, 0.12f, 1f);
            background = go.GetComponent<RectTransform>();
        }
        if (background.GetComponent<BackgroundCoverFitter>() == null)
            Undo.AddComponent<BackgroundCoverFitter>(background.gameObject);

        // SafeArea（功能 UI 容器）
        var safe = FindChild(canvas.transform, "SafeArea");
        if (safe == null)
        {
            var go = new GameObject("SafeArea", typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create SafeArea");
            go.transform.SetParent(canvas.transform, false);
            Stretch(go.GetComponent<RectTransform>());
            safe = go.GetComponent<RectTransform>();
        }
        if (safe.GetComponent<SafeAreaFitter>() == null)
            Undo.AddComponent<SafeAreaFitter>(safe.gameObject);

        Selection.activeGameObject = canvas.gameObject;
        EditorUtility.SetDirty(canvas);
        Debug.Log("[UI适配] 适配结构已就绪：Canvas → Background(铺满) + SafeArea(功能UI)");
        return (canvas, background, safe);
    }

    // ─────────────────────────────────────────────────────────────
    // 二、锚点智能适配
    // ─────────────────────────────────────────────────────────────

    static void SmartAnchorSelection(float threshold)
    {
        foreach (var t in Selection.transforms)
            if (t is RectTransform rt) SmartAnchor(rt, threshold);
        Debug.Log($"[UI适配] 已对 {Selection.transforms.Length} 个元素执行智能锚点。");
    }

    static void SmartAnchorRecursive(Transform root, float threshold, bool skipFitters)
    {
        int count = 0;
        void Walk(Transform t)
        {
            foreach (Transform c in t)
            {
                bool isFitter = c.GetComponent<BackgroundCoverFitter>() ||
                                c.GetComponent<SafeAreaFitter>();
                if (!(skipFitters && isFitter) && c is RectTransform rc)
                {
                    SmartAnchor(rc, threshold);
                    count++;
                }
                Walk(c);
            }
        }
        Walk(root);
        Debug.Log($"[UI适配] 递归处理了 {count} 个子UI元素。");
    }

    static void AnchorsToCornersSelection()
    {
        foreach (var t in Selection.transforms)
            if (t is RectTransform rt && rt.parent is RectTransform)
            {
                Undo.RecordObject(rt, "Anchors To Corners");
                GetNormalizedRect(rt, out var nMin, out var nMax);
                ApplyAnchors(rt, nMin, nMax);
            }
    }

    /// <summary>核心：根据元素在父容器中的位置/尺寸，选择最合适的锚点并保持视觉位置。</summary>
    static void SmartAnchor(RectTransform rt, float threshold)
    {
        if (!(rt.parent is RectTransform)) return;
        Undo.RecordObject(rt, "Smart Anchor");

        GetNormalizedRect(rt, out var nMin, out var nMax);
        float wRatio = nMax.x - nMin.x;
        float hRatio = nMax.y - nMin.y;
        float cx = (nMin.x + nMax.x) * 0.5f;
        float cy = (nMin.y + nMax.y) * 0.5f;

        Vector2 aMin, aMax;

        // 水平
        if (wRatio >= threshold) { aMin.x = Snap(nMin.x); aMax.x = Snap(nMax.x); }
        else { float ax = cx < 1f / 3f ? 0f : (cx > 2f / 3f ? 1f : 0.5f); aMin.x = aMax.x = ax; }

        // 垂直
        if (hRatio >= threshold) { aMin.y = Snap(nMin.y); aMax.y = Snap(nMax.y); }
        else { float ay = cy < 1f / 3f ? 0f : (cy > 2f / 3f ? 1f : 0.5f); aMin.y = aMax.y = ay; }

        ApplyAnchors(rt, aMin, aMax);
    }

    // ─────────────────────────────────────────────────────────────
    // 工具函数
    // ─────────────────────────────────────────────────────────────

    /// <summary>取元素四角在父容器中的归一化坐标(0~1)。</summary>
    static void GetNormalizedRect(RectTransform rt, out Vector2 nMin, out Vector2 nMax)
    {
        var parent = (RectTransform)rt.parent;
        Rect p = parent.rect;
        Vector2 size = rt.rect.size;
        Vector2 pivotPos = (Vector2)rt.localPosition; // 元素 pivot 在父局部空间的位置
        Vector2 elemMin = pivotPos - new Vector2(rt.pivot.x * size.x, rt.pivot.y * size.y);
        Vector2 elemMax = elemMin + size;
        nMin = new Vector2(Mathf.InverseLerp(p.xMin, p.xMax, elemMin.x),
                           Mathf.InverseLerp(p.yMin, p.yMax, elemMin.y));
        nMax = new Vector2(Mathf.InverseLerp(p.xMin, p.xMax, elemMax.x),
                           Mathf.InverseLerp(p.yMin, p.yMax, elemMax.y));
    }

    /// <summary>设置锚点为指定值，并重算 offset 使元素视觉位置保持不变（兼容点锚点与拉伸锚点）。</summary>
    static void ApplyAnchors(RectTransform rt, Vector2 newMin, Vector2 newMax)
    {
        var parent = (RectTransform)rt.parent;
        Rect p = parent.rect;
        Vector2 size = rt.rect.size;
        Vector2 pivotPos = (Vector2)rt.localPosition;
        Vector2 elemMin = pivotPos - new Vector2(rt.pivot.x * size.x, rt.pivot.y * size.y);
        Vector2 elemMax = elemMin + size;

        rt.anchorMin = newMin;
        rt.anchorMax = newMax;

        Vector2 anchorMinLocal = new Vector2(Mathf.Lerp(p.xMin, p.xMax, newMin.x), Mathf.Lerp(p.yMin, p.yMax, newMin.y));
        Vector2 anchorMaxLocal = new Vector2(Mathf.Lerp(p.xMin, p.xMax, newMax.x), Mathf.Lerp(p.yMin, p.yMax, newMax.y));

        rt.offsetMin = elemMin - anchorMinLocal;
        rt.offsetMax = elemMax - anchorMaxLocal;
    }

    static float Snap(float v)
    {
        if (v < 0.02f) return 0f;
        if (v > 0.98f) return 1f;
        return v;
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    static RectTransform FindChild(Transform parent, string name)
    {
        var t = parent.Find(name);
        return t ? t as RectTransform : null;
    }
}
#endif
