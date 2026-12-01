using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

/// <summary>
/// 在 Inspector 选要剖切的模型、按钮和滑条。拖动时先用 Shader 显示切口，停下后才生成完整切面。
/// 没配分组的零件用公共效果。一组可以填一个材质和多个模型。
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("模型拼接/模型剖切")]
public sealed class ModelSection : MonoBehaviour
{
    private enum Effect
    {
        [InspectorName("彩色切面")] Colored,
        [InspectorName("材质切面")] CustomMaterial
    }

    private enum Surface { Original, Hidden, Preview, Cut }

    // 等滑条停一会儿再算切面，免得一次拖动反复重建。
    private const double SettleSeconds = 0.12;
    private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
    private static readonly int PlaneId = Shader.PropertyToID("_SectionPlane");
    private static readonly string[] BaseMapProperties = { "_BASE_COLOR_MAP", "_BaseMap", "_MainTex" };
    private static readonly string[] PreviewLightingKeywords =
    {
        "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_FORWARD_PLUS",
        "_SCREEN_SPACE_OCCLUSION", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION",
        "_SHADOWS_SOFT", "_SHADOWS_SOFT_LOW", "_SHADOWS_SOFT_MEDIUM", "_SHADOWS_SOFT_HIGH"
    };

    /// <summary>普通剖切列表和材质分组共用的模型配置。</summary>
    [System.Serializable]
    private sealed class Target
    {
        [InspectorName("模型节点"), Tooltip("拖入需要剖切的网格节点。齿轮、轴等需要完整显示的节点留在列表之外。")]
        public GameObject model = null;

        [InspectorName("包含子节点"), Tooltip("勾选后剖切该节点及其所有网格子节点。")]
        public bool includeChildren = false;
    }

    /// <summary>把一个切面材质资产关联到一组模型，组内共用同一份引用。</summary>
    [Serializable]
    private sealed class CapMaterialGroup
    {
        [InspectorName("组切面材质"), Tooltip("同组模型共用此材质。留空时使用剖切效果的默认材质。")]
        public Material material = null;

        [InspectorName("组内模型")]
        public Target[] models = Array.Empty<Target>();
    }

    [SerializeField, InspectorName("需要剖切的模型")]
    private Target[] targets = Array.Empty<Target>();

    // 开剖切时记下每件用的材质，拖滑条时直接用。
    [SerializeField, InspectorName("切面材质分组"),
     Tooltip("已经在剖切列表里的模型只更换切面材质，新模型也会加入剖切。同一网格以最后配置的非空组材质为准。重新开启剖切时应用。")]
    private CapMaterialGroup[] capMaterialGroups = Array.Empty<CapMaterialGroup>();

    [SerializeField, InspectorName("方向参考"), Tooltip("沿该节点的局部轴剖切。留空时使用本组件的 Transform。")]
    private Transform directionReference = null;

    [SerializeField, InspectorName("剖切方向"), Tooltip("剖切面的法线，默认沿 Z 轴。取相反方向可从另一侧剖开。")]
    private Vector3 localDirection = Vector3.forward;

    [SerializeField, InspectorName("剖切效果"), Tooltip("未指定组材质的切面使用此效果，可按颜色填充或使用公共材质。")]
    private Effect effect = Effect.Colored;

    [SerializeField, InspectorName("截面材质"), Tooltip("彩色切面使用的材质模板，推荐不透明的 URP Lit 材质。")]
    private Material capMaterial = null;

    [SerializeField, InspectorName("截面颜色"), ColorUsage(false)]
    private Color capColor = new Color(0.08f, 0.48f, 0.85f);

    [SerializeField, InspectorName("切面材质"), Tooltip("直接使用拖入的材质。留空时沿用原来的透明切面。")]
    private Material customCapMaterial = null;

    // 旧场景没填切面材质时，继续用这个透明度。
    [SerializeField, HideInInspector]
    private float transparency = 0.75f;

    [SerializeField, HideInInspector]
    private Shader transparentShader = null;

    [SerializeField, HideInInspector]
    private Shader previewShader = null;

    [SerializeField, InspectorName("开始按钮")]
    private Button startButton = null;

    [SerializeField, InspectorName("剖切滑条"), Tooltip("拖入 UI Slider，两种效果下都控制剖切位置。")]
    private Slider positionSlider = null;

    [SerializeField, InspectorName("初始剖切比例"), Range(0f, 1f)]
    private float initialProgress = 0.5f;

    [SerializeField, InspectorName("切面防闪偏移（%）"), Range(0f, 0.2f),
     Tooltip("按模型在剖切方向上的尺寸，让生成的切面沿法线微量错开。两个切面重叠时，列表后面的部件优先显示。0 恢复到原剖切平面。")]
    private float capSeparationPercent = 0.02f;

    [SerializeField, InspectorName("每帧剖切时间预算（毫秒）"), Range(0.5f, 8f),
     Tooltip("限制松手后每帧用于计算精确切面的时间。调小可减轻单帧卡顿，复杂截面会多等几帧。")]
    private float sectionWorkMilliseconds = 3f;

    private sealed class Part
    {
        internal MeshFilter filter;
        internal MeshRenderer renderer;
        internal Mesh source;
        internal bool exists;
        internal Bounds bounds;
        internal Material[] materials;
        // 开启剖切时解析出的组材质。为 null 时由当前剖切效果提供材质。
        internal Material capOverride;
        internal Material[] sectionMaterials;
        internal Material[] previewMaterials;
        internal Mesh section;
        internal Surface displayed;
        internal Surface result;
        internal Matrix4x4 localToWorld;
        internal Vector3 localNormal;
        internal float translation;
        internal float lower;
        internal float upper;
        internal Vector4 lastPlane;
        internal Vector3 lastCapOffset;
    }

    private readonly List<Part> parts = new();
    private readonly Dictionary<Mesh, ModelSectionMesh> geometry = new();
    private readonly Dictionary<Material, Material> previewMaterials = new();
    private readonly ModelSectionMesh.FrameBudget frameBudget = new();
    private IEnumerator<object> sectionBuild;
    private Coroutine preparingPreview;
    private ShaderVariantCollection warmingVariants;
    private Material coloredCapMaterial;
    private Material transparentCapMaterial;
    private Material activeCapMaterial;
    private Material appliedCustomCapMaterial;
    private Shader activePreviewShader;
    private bool sectionActive;
    private bool showingPreview;
    private Effect activeEffect;
    private float progress;
    private double settleUntil;
    private float lastRequestedProgress;
    private float lastRequestedCapSeparation;
    private Vector3 lastAxis;
    private Vector3 lastOrigin;
    private Color lastCapColor;
    private float lastTransparency;

    private void OnEnable()
    {
        if (startButton != null) startButton.onClick.AddListener(ToggleSection);
        if (positionSlider != null)
        {
            positionSlider.onValueChanged.AddListener(SetSectionProgress);
            positionSlider.gameObject.SetActive(false);
        }
    }

    private void OnDisable()
    {
        if (startButton != null) startButton.onClick.RemoveListener(ToggleSection);
        if (positionSlider != null) positionSlider.onValueChanged.RemoveListener(SetSectionProgress);
        EndSection();
    }

    /// <summary>打开或关闭剖切，适合绑定到自定义的按钮。</summary>
    public void ToggleSection()
    {
        if (sectionActive) EndSection();
        else BeginSection();
    }

    /// <summary>打开剖切并显示位置滑条。</summary>
    public void BeginSection()
    {
        if (sectionActive || !isActiveAndEnabled) return;

        CollectParts();
        if (parts.Count == 0)
        {
            Debug.LogWarning("请在「需要剖切的模型」或「切面材质分组」中指定可读的 MeshFilter 网格。", this);
            return;
        }
        if (!ApplyEffect())
        {
            parts.Clear();
            return;
        }

        sectionActive = true;
        progress = Mathf.Clamp01(initialProgress);
        lastRequestedProgress = float.NaN;
        Shader shader = previewShader != null ? previewShader : Shader.Find("MyAssets/Model Section Preview");
        activePreviewShader = shader != null && shader.isSupported ? shader : null;
        if (positionSlider != null)
        {
            positionSlider.minValue = 0f;
            positionSlider.maxValue = 1f;
            positionSlider.wholeNumbers = false;
            positionSlider.SetValueWithoutNotify(progress);
            if (activePreviewShader == null) positionSlider.gameObject.SetActive(true);
        }
        if (activePreviewShader != null) preparingPreview = StartCoroutine(PreparePreview());
    }

    /// <summary>恢复完整模型并释放剖切期间使用的网格缓冲。</summary>
    public void EndSection()
    {
        sectionActive = false;
        showingPreview = false;
        settleUntil = 0;
        if (positionSlider != null) positionSlider.gameObject.SetActive(false);
        if (preparingPreview != null) StopCoroutine(preparingPreview);
        preparingPreview = null;
        if (warmingVariants != null) Destroy(warmingVariants);
        warmingVariants = null;
        CancelBuild();
        foreach (Part part in parts)
        {
            if (part.filter != null && part.renderer != null) SetSurface(part, Surface.Original);
            if (part.section != null) Destroy(part.section);
        }
        parts.Clear();
        geometry.Clear();
        foreach (Material material in previewMaterials.Values) Destroy(material);
        previewMaterials.Clear();
        activePreviewShader = null;
        if (coloredCapMaterial != null) Destroy(coloredCapMaterial);
        if (transparentCapMaterial != null) Destroy(transparentCapMaterial);
        coloredCapMaterial = null;
        transparentCapMaterial = null;
        activeCapMaterial = null;
        appliedCustomCapMaterial = null;
    }

    /// <summary>改变剖切平面的位置。可直接绑到 Slider 的 Value Changed。</summary>
    /// <param name="value">0 显示完整模型，1 隐藏所有剖切目标。</param>
    public void SetSectionProgress(float value)
    {
        float next = Mathf.Clamp01(value);
        if (next == progress) return;
        progress = next;
        if (positionSlider != null) positionSlider.SetValueWithoutNotify(progress);
        if (sectionActive && activePreviewShader != null) RequestNewSection();
    }

    /// <summary>沿方向参考的 X 轴开启或切换剖切。</summary>
    public void SectionAlongX() => SetSectionAxis(Vector3.right);

    /// <summary>沿方向参考的 Y 轴开启或切换剖切。</summary>
    public void SectionAlongY() => SetSectionAxis(Vector3.up);

    /// <summary>沿方向参考的 Z 轴开启或切换剖切。</summary>
    public void SectionAlongZ() => SetSectionAxis(Vector3.forward);

    private void SetSectionAxis(Vector3 axis)
    {
        bool changed = localDirection != axis;
        localDirection = axis;
        if (!sectionActive) BeginSection();
        else if (changed) RequestNewSection();
    }

    private void RequestNewSection()
    {
        CancelBuild();
        lastRequestedProgress = float.NaN;
        if (activePreviewShader != null) settleUntil = Time.realtimeSinceStartupAsDouble + SettleSeconds;
    }

    /// <summary>改默认透明切面的透明度。自己指定的材质仍按材质资产显示。</summary>
    /// <param name="value">0 不透明，1 全透明，超出范围会截到边界。</param>
    public void SetTransparency(float value) => transparency = Mathf.Clamp01(value);

    /// <summary>切换未指定组材质的零件使用的公共剖切效果，可绑定到 UI 下拉框。</summary>
    /// <param name="value">0 为彩色切面，1 为材质切面。其他值会被忽略。</param>
    public void SetEffect(int value)
    {
        if (value >= 0 && value <= 1) effect = (Effect)value;
    }

    private void LateUpdate()
    {
        if (!sectionActive) return;
        if (effect != activeEffect ||
            (effect == Effect.CustomMaterial && !ReferenceEquals(customCapMaterial, appliedCustomCapMaterial)))
        {
            ApplyEffect();
        }
        UpdateCapAppearance();
        if (Time.realtimeSinceStartupAsDouble < settleUntil)
        {
            if (preparingPreview != null) return;
            if (CaptureSectionRequest(out Vector3 previewAxis, out Vector3 previewOrigin))
            {
                ShowPreview(previewAxis, previewOrigin);
            }
            return;
        }

        if (sectionBuild == null)
        {
            if (!CaptureSectionRequest(out Vector3 axis, out Vector3 origin) && !showingPreview) return;
            sectionBuild = BuildSection(axis, origin, lastRequestedProgress).GetEnumerator();
        }

        // 等所有切面算完再一起换画面，免得有些件先切、有些还留在原处。
        frameBudget.BeginFrame(sectionWorkMilliseconds);
        if (!sectionBuild.MoveNext())
        {
            CancelBuild();
            foreach (Part part in parts)
            {
                if (part.filter != null && part.renderer != null) SetSurface(part, part.result);
            }
            showingPreview = false;
        }
    }

    private void CancelBuild()
    {
        sectionBuild?.Dispose();
        sectionBuild = null;
    }

    /// <summary>准备公共效果，刷新已生成切面的材质槽。</summary>
    /// <returns>切面材质可用时返回 true。缺少必须的 Shader 时返回 false。</returns>
    private bool ApplyEffect()
    {
        activeEffect = effect;
        appliedCustomCapMaterial = customCapMaterial;
        if (!parts.Exists(static part => part.capOverride == null))
        {
            // 各件都填了组材质就不用创建公共材质。
            activeCapMaterial = null;
        }
        else if (activeEffect == Effect.CustomMaterial && customCapMaterial != null)
        {
            activeCapMaterial = customCapMaterial;
        }
        else if (activeEffect == Effect.CustomMaterial)
        {
            if (transparentCapMaterial == null)
            {
                Shader shader = transparentShader != null ? transparentShader : Shader.Find("MyAssets/Model Section Transparent");
                if (shader == null)
                {
                    Debug.LogWarning("未找到透明切面 Shader。", this);
                    return false;
                }
                transparentCapMaterial = new Material(shader);
            }
            activeCapMaterial = transparentCapMaterial;
        }
        else
        {
            if (coloredCapMaterial == null)
            {
                Shader shader = capMaterial != null ? capMaterial.shader : Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null)
                {
                    Debug.LogWarning("请为彩色切面指定截面材质。", this);
                    return false;
                }
                coloredCapMaterial = capMaterial != null ? new Material(capMaterial) : new Material(shader);
            }
            activeCapMaterial = coloredCapMaterial;
        }

        lastCapColor = new Color(float.NaN, 0f, 0f);
        lastTransparency = float.NaN;
        UpdateCapAppearance();

        // 换效果只动最后一个材质槽。已经在算的网格继续算。
        foreach (Part part in parts)
        {
            if (part.sectionMaterials == null) continue;
            int capSlot = part.sectionMaterials.Length - 1;
            Material material = GetCapMaterial(part);
            if (part.sectionMaterials[capSlot] == material) continue;
            part.sectionMaterials[capSlot] = material;
            if (part.filter != null && part.renderer != null && part.filter.sharedMesh == part.section)
            {
                part.renderer.sharedMaterials = part.sectionMaterials;
            }
        }
        return true;
    }

    /// <summary>取零件组里的材质。没指定就用当前的公共效果。</summary>
    /// <param name="part">正在准备切面的零件。</param>
    /// <returns>要放到最后一个材质槽的材质。</returns>
    private Material GetCapMaterial(Part part) => part.capOverride != null ? part.capOverride : activeCapMaterial;

    /// <summary>把颜色和透明度写入控制器生成的默认材质实例，避免改到场景共用的材质资产。</summary>
    private void UpdateCapAppearance()
    {
        if (activeCapMaterial == null ||
            (activeCapMaterial != coloredCapMaterial && activeCapMaterial != transparentCapMaterial)) return;

        if (!lastCapColor.Equals(capColor))
        {
            lastCapColor = capColor;
            Color color = capColor;
            color.a = 1f;
            activeCapMaterial.color = color;
        }

        if (activeCapMaterial == transparentCapMaterial && lastTransparency != transparency)
        {
            lastTransparency = transparency;
            activeCapMaterial.SetFloat(OpacityId, 1f - Mathf.Clamp01(transparency));
        }
    }

    /// <summary>合并普通剖切列表和分组列表，结果用到本轮剖切结束。</summary>
    private void CollectParts()
    {
        // 两个对象可能引用同一份 Mesh。按 MeshFilter 去重，两个对象仍能用不同材质。
        var byFilter = new Dictionary<MeshFilter, Part>();
        foreach (Target target in targets) AddTarget(target, null);
        foreach (CapMaterialGroup group in capMaterialGroups)
        {
            if (group?.models == null) continue;
            foreach (Target target in group.models) AddTarget(target, group.material);
        }

        // target 决定剖切范围是本节点还是整棵子树。capOverride 是这次登记关联的组材质。
        void AddTarget(Target target, Material capOverride)
        {
            if (target == null || target.model == null) return;
            if (target.includeChildren)
            {
                foreach (MeshFilter filter in target.model.GetComponentsInChildren<MeshFilter>(true)) Add(filter, capOverride);
            }
            else if (target.model.TryGetComponent(out MeshFilter filter))
            {
                Add(filter, capOverride);
            }
        }

        // filter 是要登记的网格实例。capOverride 为 null 时表示本次登记没有指定新材质。
        void Add(MeshFilter filter, Material capOverride)
        {
            if (byFilter.TryGetValue(filter, out Part part))
            {
                // 同一网格后填的非空材质会覆盖前一组，空材质跳过。
                if (part != null && capOverride != null) part.capOverride = capOverride;
                return;
            }

            // 记住跳过的网格，避免同一网格被多个列表引用时反复检查和提示。
            byFilter.Add(filter, null);
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !filter.TryGetComponent(out MeshRenderer renderer)) return;

            if (!mesh.isReadable)
            {
                Debug.LogWarning($"请为「{filter.name}」对应的模型开启 Read/Write，以读取剖切网格。", filter);
                return;
            }
            if (renderer.isPartOfStaticBatch)
            {
                Debug.LogWarning($"请取消「{filter.name}」的 Batching Static，以使用运行时剖切。", filter);
                return;
            }
            if (mesh.subMeshCount == 0) return;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                if (mesh.GetTopology(i) != MeshTopology.Triangles) return;
            }

            part = new Part
            {
                filter = filter, renderer = renderer, source = mesh, bounds = mesh.bounds,
                materials = renderer.sharedMaterials, capOverride = capOverride
            };
            byFilter[filter] = part;
            parts.Add(part);
        }
    }

    /// <summary>记录当前剖切位置、轴向和零件变换，用来判断网格要不要重算。</summary>
    /// <param name="axis">剖切平面的世界法线。</param>
    /// <param name="origin">方向参考点的世界位置。</param>
    /// <returns>和上次相比有变化时返回 true。</returns>
    private bool CaptureSectionRequest(out Vector3 axis, out Vector3 origin)
    {
        Transform frame = directionReference != null ? directionReference : transform;
        axis = (frame.rotation * localDirection).normalized;
        if (axis == Vector3.zero) axis = frame.forward;
        origin = frame.position;
        bool changed = progress != lastRequestedProgress || capSeparationPercent != lastRequestedCapSeparation ||
            !lastAxis.Equals(axis) || !lastOrigin.Equals(origin);
        foreach (Part part in parts)
        {
            bool exists = part.filter != null && part.renderer != null;
            Matrix4x4 matrix = exists ? part.filter.transform.localToWorldMatrix : default;
            changed |= exists != part.exists || !part.localToWorld.Equals(matrix);
            part.exists = exists;
            part.localToWorld = matrix;
        }
        lastRequestedProgress = progress;
        lastRequestedCapSeparation = capSeparationPercent;
        lastAxis = axis;
        lastOrigin = origin;
        return changed;
    }

    /// <summary>沿剖切轴找模型的两端，把滑条比例换成剖切位置。</summary>
    /// <param name="axis">剖切平面的世界法线。</param>
    /// <param name="origin">用于量距离的世界参考点。</param>
    /// <param name="requestedProgress">从模型一端扫到另一端的比例。</param>
    /// <param name="offset">从参考点沿轴量到剖切面的距离。</param>
    /// <param name="span">所有目标在这条轴上占的长度。</param>
    /// <returns>还有可参与剖切的零件时返回 true。</returns>
    private bool TryGetCutOffset(Vector3 axis, Vector3 origin, float requestedProgress, out float offset, out float span)
    {
        float minimum = float.PositiveInfinity;
        float maximum = float.NegativeInfinity;
        foreach (Part part in parts)
        {
            if (!part.exists) continue;
            Matrix4x4 localToWorld = part.localToWorld;
            part.localNormal = localToWorld.transpose.MultiplyVector(axis);
            part.translation = Vector3.Dot(axis, (Vector3)localToWorld.GetColumn(3) - origin);
            float center = part.translation + Vector3.Dot(part.localNormal, part.bounds.center);
            Vector3 n = part.localNormal;
            float radius = Vector3.Dot(part.bounds.extents, new Vector3(Mathf.Abs(n.x), Mathf.Abs(n.y), Mathf.Abs(n.z)));
            part.lower = center - radius;
            part.upper = center + radius;
            minimum = Mathf.Min(minimum, part.lower);
            maximum = Mathf.Max(maximum, part.upper);
        }

        bool hasParts = minimum <= maximum;
        offset = hasParts ? Mathf.Lerp(maximum, minimum, requestedProgress) : 0f;
        span = hasParts ? maximum - minimum : 0f;
        return hasParts;
    }

    private void ShowPreview(Vector3 axis, Vector3 origin)
    {
        if (!TryGetCutOffset(axis, origin, progress, out float offset, out _)) return;

        showingPreview = true;
        foreach (Part part in parts)
        {
            if (!part.exists) continue;
            Surface surface = ClassifySurface(part, offset, progress, Surface.Preview);
            if (surface == Surface.Preview) PreparePartMaterials(part);
            SetSurface(part, surface);
        }

        // 预览材质吃同一个世界剖切平面。拖动只改这个参数。
        var plane = new Vector4(axis.x, axis.y, axis.z, -Vector3.Dot(axis, origin) - offset);
        foreach (Material material in previewMaterials.Values) material.SetVector(PlaneId, plane);
    }

    private IEnumerator PreparePreview()
    {
        // 逐件准备预览材质和当前光照需要的 Shader 变体。
        // 材质就绪再显示滑条，免得第一次拖动时停一下。
        foreach (Part part in parts)
        {
            yield return null;
            PreparePartMaterials(part);
        }

        warmingVariants = new ShaderVariantCollection();
        var lighting = new List<string>();
        foreach (string keyword in PreviewLightingKeywords)
        {
            if (Shader.IsKeywordEnabled(keyword)) lighting.Add(keyword);
        }
        foreach (Material material in previewMaterials.Values)
        {
            var keywords = new List<string>(lighting);
            keywords.AddRange(material.shaderKeywords);
            AddPreviewVariant(PassType.ScriptableRenderPipeline, keywords.ToArray());
            string[] alphaKeywords = material.IsKeywordEnabled("_ALPHATEST_ON")
                ? new[] { "_ALPHATEST_ON" } : Array.Empty<string>();
            // 深度法线和主光阴影使用较少的关键字，也在滑条出现前一同准备。
            AddPreviewVariant(PassType.ScriptableRenderPipeline, alphaKeywords);
            if (material.GetShaderPassEnabled("ShadowCaster"))
            {
                AddPreviewVariant(PassType.ShadowCaster, alphaKeywords);
            }
        }
        while (warmingVariants.variantCount > 0 && !warmingVariants.WarmUpProgressively(1)) yield return null;
        Destroy(warmingVariants);
        warmingVariants = null;
        preparingPreview = null;
        if (positionSlider != null) positionSlider.gameObject.SetActive(true);
    }

    private void AddPreviewVariant(PassType pass, string[] keywords)
    {
        try
        {
            warmingVariants.Add(new ShaderVariantCollection.ShaderVariant(activePreviewShader, pass, keywords));
        }
        catch (ArgumentException)
        {
            // 这个变体不可用时跳过，继续预热其余变体。
        }
    }

    private void PreparePartMaterials(Part part)
    {
        if (part.previewMaterials != null) return;
        part.previewMaterials = new Material[part.materials.Length];
        for (int i = 0; i < part.materials.Length; i++)
        {
            Material source = part.materials[i];
            if (source == null) continue;
            if (!previewMaterials.TryGetValue(source, out Material material))
            {
                material = CreatePreviewMaterial(source);
                previewMaterials.Add(source, material);
            }
            part.previewMaterials[i] = material;
        }
    }

    private Material CreatePreviewMaterial(Material source)
    {
        var material = new Material(activePreviewShader) { renderQueue = source.renderQueue };
        material.CopyMatchingPropertiesFromMaterial(source);
        material.SetShaderPassEnabled("ShadowCaster", source.GetShaderPassEnabled("ShadowCaster"));
        if (source.shader.name == "Universal Render Pipeline/Lit") return material;

        // 其他材质按常用属性名适配到剖切预览的 URP Lit 参数。
        if (source.HasColor("_BASE_COLOR")) material.color = source.GetColor("_BASE_COLOR");
        else if (source.HasColor("_BaseColor")) material.color = source.GetColor("_BaseColor");
        else if (source.HasColor("_Color")) material.color = source.GetColor("_Color");

        foreach (string property in BaseMapProperties)
        {
            if (!source.HasTexture(property)) continue;
            Texture texture = source.GetTexture(property);
            if (texture == null) continue;
            material.mainTexture = texture;
            material.mainTextureScale = source.GetTextureScale(property);
            material.mainTextureOffset = source.GetTextureOffset(property);
            break;
        }

        if (source.HasFloat("_METALNESS")) material.SetFloat("_Metallic", Mathf.Clamp01(source.GetFloat("_METALNESS")));
        if (source.HasFloat("_SPECULAR_ROUGHNESS"))
        {
            material.SetFloat("_Smoothness", 1f - Mathf.Clamp01(source.GetFloat("_SPECULAR_ROUGHNESS")));
        }
        if (source.renderQueue >= (int)RenderQueue.Transparent)
        {
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0);
        }
        if (source.IsKeywordEnabled("_ALPHATEST_ON") && source.HasFloat("_Cutoff"))
        {
            material.EnableKeyword("_ALPHATEST_ON");
            material.SetFloat("_Cutoff", source.GetFloat("_Cutoff"));
        }
        return material;
    }

    private static Surface ClassifySurface(Part part, float offset, float requestedProgress, Surface intersection)
    {
        if (requestedProgress <= 0f) return Surface.Original;
        if (requestedProgress >= 1f || part.lower >= offset) return Surface.Hidden;
        return part.upper <= offset ? Surface.Original : intersection;
    }

    /// <summary>只给剖切面碰到的零件建网格，整个结果算好后再切换显示。</summary>
    /// <param name="axis">剖切平面的世界法线。</param>
    /// <param name="origin">用于量距离的世界参考点。</param>
    /// <param name="requestedProgress">本轮要计算的滑条位置。</param>
    /// <returns>超出当帧预算时暂停的构建序列。</returns>
    private IEnumerable<object> BuildSection(Vector3 axis, Vector3 origin, float requestedProgress)
    {
        if (!TryGetCutOffset(axis, origin, requestedProgress, out float offset, out float span)) yield break;
        // 让不同零件的切面稍微错开，所有件加起来仍只偏移指定的百分比。
        float capDepthStep = span * (capSeparationPercent * 0.01f) / parts.Count;
        for (int index = 0; index < parts.Count; index++)
        {
            Part part = parts[index];
            if (!part.exists || part.filter == null || part.renderer == null) continue;
            if (frameBudget.Exhausted) yield return null;
            if (part.filter == null || part.renderer == null) continue;

            part.result = ClassifySurface(part, offset, requestedProgress, Surface.Cut);
            if (part.result == Surface.Cut)
            {
                Vector3 worldCapOffset = axis * (capDepthStep * (index + 1));
                foreach (object wait in BuildPartSection(part, offset, worldCapOffset)) yield return wait;
            }
        }
    }

    /// <summary>按显示状态设置网格及材质。生成切面后使用含切面材质槽的材质列表。</summary>
    /// <param name="part">要更新显示的零件。</param>
    /// <param name="surface">完整模型、隐藏、拖动预览或生成后的剖切状态。</param>
    private static void SetSurface(Part part, Surface surface)
    {
        if (part.displayed == surface) return;
        part.displayed = surface;
        Mesh mesh = surface switch
        {
            Surface.Hidden => null,
            Surface.Cut => part.section,
            _ => part.source
        };
        if (part.filter.sharedMesh != mesh) part.filter.sharedMesh = mesh;
        if (surface != Surface.Hidden)
        {
            part.renderer.sharedMaterials = surface switch
            {
                Surface.Preview => part.previewMaterials,
                Surface.Cut => part.sectionMaterials,
                _ => part.materials
            };
        }
    }

    /// <summary>准备一个零件的切面材质槽。平面或防闪偏移变了才重算网格。</summary>
    /// <param name="part">保存原网格和上次切面结果的零件。</param>
    /// <param name="offset">沿剖切轴从参考点量到切面的距离。</param>
    /// <param name="worldCapOffset">防止切面重叠闪烁的世界偏移。</param>
    /// <returns>可跨帧继续的网格计算序列。</returns>
    private IEnumerable<object> BuildPartSection(Part part, float offset, Vector3 worldCapOffset)
    {
        float length = part.localNormal.magnitude;
        if (length < 1e-8f)
        {
            part.result = Surface.Original;
            yield break;
        }
        Vector3 normal = part.localNormal / length;
        float distance = (part.translation - offset) / length;
        Vector4 currentPlane = new Vector4(normal.x, normal.y, normal.z, distance);
        // 用世界距离算偏移再转回本地，模型各轴缩放不一样时也不会偏歪。
        Vector3 capOffset = part.localToWorld.inverse.MultiplyVector(worldCapOffset);
        bool needsRebuild = part.section == null || !part.lastPlane.Equals(currentPlane) ||
            !part.lastCapOffset.Equals(capOffset);
        if (part.section == null)
        {
            part.section = new Mesh { name = part.source.name + " 剖切" };
            part.section.MarkDynamic();
            int count = part.source.subMeshCount;
            part.sectionMaterials = new Material[count + 1];
            for (int i = 0; i < count && part.materials.Length > 0; i++)
            {
                part.sectionMaterials[i] = part.materials[Mathf.Min(i, part.materials.Length - 1)];
            }
            // 材质槽直接引用组里的资产，一件只占一个切面槽。
            part.sectionMaterials[count] = GetCapMaterial(part);
        }

        if (needsRebuild)
        {
            if (!geometry.TryGetValue(part.source, out ModelSectionMesh builder))
            {
                builder = new ModelSectionMesh(part.source);
                geometry.Add(part.source, builder);
            }
            foreach (object wait in builder.WriteSection(part.section, new Plane(normal, distance), part.bounds, frameBudget, capOffset))
            {
                yield return wait;
            }
            part.lastPlane = currentPlane;
            part.lastCapOffset = capOffset;
        }
    }
}
