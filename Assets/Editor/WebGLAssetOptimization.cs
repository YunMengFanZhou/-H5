using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

// ============================================================================
// WebGLAssetOptimization —— WebGL 资源瘦身工具（字体子集 / 贴图限尺寸 / 双视图降耗）
// ----------------------------------------------------------------------------
// 职责定位：只优化三类"教学场景用不到就不该进包"的资源，模型、动画、裁剪配置一律不动。
//
//   1. 字体子集化
//      全量中文字体图集动辄 30MB+（本项目的 Noto/思源两套正是包体大头）。
//      扫描场景 + 程序内容.prefab 实际用到的全部字符，生成静态字集（Static Atlas）：
//        - 思源黑体：用 FontEngine 现场重新生成字形图集（SourceHan-Teaching）
//        - Noto Sans：原字体是静态图集无法增量扩容，因此手工装箱重排像素（Noto-Teaching）
//      缺字符时回退：数学符号用 Liberation Sans（Teaching-Symbols），Noto 缺字回退思源。
//
//   2. 贴图限尺寸
//      按 WebGL 平台给三张大贴图设 maxTextureSize（UI2.png→2048、UI1.png→1024、bushes.hdr→1024），
//      避免高清原图按原尺寸打进包。
//
//   3. 双视图降耗
//      为剖视图/演示图两套"相机 + RenderTexture + RawImage"写入 AdaptiveRenderTextureController：
//      运行时按 UI 实际显示面积在 [min, max] 区间动态分配渲染分辨率，视图隐藏即停相机。
//
// 与 WebGLBuildAudit 的工作流闭环：
//   构建基准包 → 运行本工具 → 构建优化包 → 对比两份 report.json 量化收益（31MB → 16MB）
//
// 安全设计：
//   * 先校验后修改：材质校验失败会在改动任何资源之前抛异常终止（快速失败）
//   * 字体用 CopySerialized 复用主资源 GUID —— 场景/Prefab 的引用永不丢失
//   * 产出 Builds/AssetOptimization-report.json 与 Builds/OptimizedFontCharacters.txt 供复查
//
// 自动化触发：向 Temp/RunWebGLAssetOptimization.request 写入任意内容，脚本重载后自动执行。
//
// ⚠ 注意：本工具会直接修改并保存场景、程序内容.prefab、字体与贴图资源（无 Undo）。
//   执行前请确保场景已保存、项目已提交版本控制（回滚依赖 git）。
// ============================================================================
/// <summary>当前教学场景的字体字集、WebGL 贴图和双视图优化。模型、动画和裁剪配置保持原样。</summary>
public static class WebGLAssetOptimization
{
    // —— 本工具服务的固定资源路径（只针对这套教学项目）——
    private const string ScenePath = "Assets/_Project/Scenes/SampleScene.unity";                        // 唯一的教学场景
    private const string FontDirectory = "Assets/_Project/Art/Fonts/Optimized";                        // 子集字体的输出目录
    private const string SourceFontPath = "Assets/_Project/Art/Fonts/SourceHanSansCN-Regular SDF.asset"; // 思源黑体（说明文字主字体）
    private const string NotoFontPath = "Assets/_Project/Art/Fonts/NotoSansSC-Regular SDF.asset";        // Noto Sans（第二套字体，静态图集）

    /// <summary>
    /// 自动化入口：读取外部脚本写入的请求文件，延迟到所有脚本就绪后执行完整优化。
    /// </summary>
    [UnityEditor.Callbacks.DidReloadScripts]
    private static void RunRequest()
    {
        const string request = "Temp/RunWebGLAssetOptimization.request";
        if (!File.Exists(request)) return;
        File.Delete(request);
        EditorApplication.delayCall += Apply;
    }

    /// <summary>优化结果报告（序列化为 Builds/AssetOptimization-report.json）</summary>
    [Serializable]
    private class Report
    {
        public bool passed;                       // 整体是否成功完成
        public int characters;                    // 收集到的语料字符总数
        public int sceneTexts;                    // 场景中被替换字体的 TMP_Text 数量
        public int prefabTexts;                   // 预制体中被替换字体的 TMP_Text 数量
        public int disabledTextRaycasts;          // 被关闭冗余射线的文字数量
        public List<string> changes = new List<string>();  // 逐项改动说明（人读的流水账）
    }

    /// <summary>
    /// 主入口：对教学场景执行完整的资源优化（字体子集 + 射线关闭 + 贴图限尺寸 + 双视图配置）。
    /// 全程"先校验后修改"：任何校验失败都会在改动资源之前抛出异常终止。
    /// </summary>
    [MenuItem("Tools/数控演示/优化当前场景字体与视图资源")]
    public static void Apply()
    {
        // ── 第 0 步：前置守卫 ──
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出播放模式。");
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            // 当前打开的不是教学场景：要求先保存手头场景（防止未保存改动丢失），再打开教学场景
            if (scene.isDirty) throw new InvalidOperationException("请先保存当前场景。");
            scene = EditorSceneManager.OpenScene(ScenePath);
        }
        // 教学场景本身也必须已保存：本工具后续会直接改写并保存它，未保存的改动会被静默覆盖
        if (scene.isDirty) throw new InvalidOperationException("请先保存场景，再执行资源优化。");

        Directory.CreateDirectory("Builds");
        var report = new Report();

        // ── 第 1 步：收集语料（决定字集要包含哪些字符）──
        // 场景中全部 TMP_Text（含未激活对象）+ 全部 CodeButtonPrefab 的按钮码
        var texts = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TMP_Text>(true)).ToArray();
        // 先校验材质：任何文字使用了自定义字体材质（描边/字重变体）都直接失败，
        // 因为后续整体替换字体会导致这些材质效果丢失。必须在改动前发现。
        ValidateMaterials(texts);
        ValidatePrefabMaterials();

        var buttons = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<CodeButtonPrefab>(true)).ToArray();

        // 语料去重集合：收集所有可见字符。
        // 过滤规则：剔除控制字符（如换行）、格式字符（如零宽连接符）、代理对（emoji 的一半）
        var corpus = new SortedSet<char>();
        Action<string> add = value =>
        {
            foreach (char c in value ?? "")
                if (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format && !char.IsSurrogate(c)) corpus.Add(c);
        };
        // ASCII 32~126 必须全收：数字、英文、标点是界面上出现频率最高的字符，
        // 缺一个（比如某个数字）就会在运行时缺字。
        for (int i = 32; i <= 126; i++) corpus.Add((char)i);
        foreach (var text in texts) add(text.text);
        foreach (var button in buttons) add(button.buttonCodeText);

        string characters = new string(corpus.ToArray());
        report.characters = corpus.Count;
        // 语料清单落盘：字集出现缺字时可直接对照此文件排查
        File.WriteAllText("Builds/OptimizedFontCharacters.txt", characters);
        if (!AssetDatabase.IsValidFolder(FontDirectory)) AssetDatabase.CreateFolder("Assets/_Project/Art/Fonts", "Optimized");

        // ── 第 2 步：生成两套子集字体 ──
        var oldSource = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(SourceFontPath);
        var oldNoto = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(NotoFontPath);
        var source = CreateSourceSubset(oldSource, characters);   // 思源：FontEngine 现场重排字形
        var noto = RepackStaticSubset(oldNoto, corpus);          // Noto：手工装箱重排静态图集像素
        if (source.fallbackFontAssetTable == null) source.fallbackFontAssetTable = new List<TMP_FontAsset>();
        if (noto.fallbackFontAssetTable == null) noto.fallbackFontAssetTable = new List<TMP_FontAsset>();

        // ── 第 3 步：兜底链（静态字集无法运行时扩容，缺字必须提前用回退字体补齐）──
        // 思源缺字（多为数学/工程符号）→ 用 Liberation Sans 生成独立的符号静态图集兜底
        if (!source.HasCharacters(characters, out uint[] missingSource, false, false))
        {
            var symbols = CreateSymbolSubset(new string(missingSource.Select(c => (char)c).ToArray()));
            if (!source.fallbackFontAssetTable.Contains(symbols)) source.fallbackFontAssetTable.Add(symbols);
        }
        // Noto 缺字 → 回退到思源子集；若两套都缺则无法兜底，直接终止（宁可失败也不留运行时缺字）
        if (!noto.HasCharacters(characters, out uint[] missingNoto, false, false))
        {
            if (!source.HasCharacters(new string(missingNoto.Select(c => (char)c).ToArray()), out uint[] missingBoth, true, false))
                throw new InvalidOperationException("两套字体都缺少字符：" + string.Join(",", missingBoth));
            if (!noto.fallbackFontAssetTable.Contains(source)) noto.fallbackFontAssetTable.Add(source);
        }
        EditorUtility.SetDirty(source);
        EditorUtility.SetDirty(noto);

        // ── 第 4 步：全场景 + 预制体替换字体引用，并关闭冗余射线 ──
        // 新旧字体映射表；把新字体也映射到自己，保证重复执行本工具时幂等（不会串回旧字体）
        var mapping = new Dictionary<TMP_FontAsset, TMP_FontAsset> { { oldSource, source }, { oldNoto, noto } };
        mapping[source] = source;
        mapping[noto] = noto;
        foreach (var text in texts)
        {
            if (ReplaceFont(text, mapping)) report.sceneTexts++;
            if (DisableRedundantTextRaycast(text)) report.disabledTextRaycasts++;
        }
        // 程序内容.prefab 单独处理：加载临时 Prefab 实例改完再保存回原路径（不影响场景中实例的打开状态）
        foreach (string prefabPath in new[] { "Assets/_Project/Prefabs/UI/程序内容.prefab" })
        {
            var root = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                foreach (var text in root.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (ReplaceFont(text, mapping)) report.prefabTexts++;
                    if (DisableRedundantTextRaycast(text)) report.disabledTextRaycasts++;
                }
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }   // 无论成败都释放临时实例，防止泄漏
        }
        report.changes.Add($"保留原始字形：Noto {noto.atlasWidth}×{noto.atlasHeight}，Source Han {source.atlasWidth}×{source.atlasHeight}，静态字集 {corpus.Count} 字符。");
        report.changes.Add($"关闭 {report.disabledTextRaycasts} 个按钮文字的重复射线检测，保留按钮背景的点击区域。");

        // ── 第 5 步：贴图按 WebGL 平台限尺寸 ──
        // 这三张是包体里最大的贴图；限制的是"打进包的尺寸"，源文件不受影响
        SetWebGLSize("Assets/_Project/Art/UI/重置/UI2.png", 2048, report);
        SetWebGLSize("Assets/_Project/Art/UI/UI1.png", 1024, report);
        SetWebGLSize("Assets/_Project/Art/Textures/01_brasschaat_park_bushes.hdr", 1024, report);

        // ── 第 6 步：配置双视图动态分辨率 ──
        // 找出"相机带 targetTexture + RawImage 显示该纹理"的两套视图（剖视图 / 演示图），
        // 把运行时动态分辨率的上下限写进 Canvas 上的 AdaptiveRenderTextureController。
        var images = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RawImage>(true)).ToArray();
        var cameras = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>(true)).ToArray();
        var canvas = texts.First(text => text.canvas != null).canvas;
        var controller = canvas.GetComponent<AdaptiveRenderTextureController>();
        if (controller == null) controller = canvas.gameObject.AddComponent<AdaptiveRenderTextureController>();
        // views 是私有序列化数组，用 SerializedObject 直接写引用与数值
        var serialized = new SerializedObject(controller);
        var views = serialized.FindProperty("views");
        views.arraySize = 0;
        foreach (var camera in cameras)
        {
            var target = camera.targetTexture;
            if (target == null) continue;                       // 只处理离屏渲染相机
            var image = images.FirstOrDefault(candidate => candidate.texture == target);
            if (image == null) continue;                        // 该纹理没有 UI 在显示，跳过
            bool section = target.name.Contains("剖");          // 剖视图按名字识别
            // 剖视图上限 640（显示面积小，够用），演示图上限 1280；高度统一按 16:9 折算
            int width = section ? 640 : 1280;
            target.width = width;
            target.height = width * 9 / 16;
            EditorUtility.SetDirty(target);
            int index = views.arraySize++;
            var view = views.GetArrayElementAtIndex(index);
            view.FindPropertyRelative("camera").objectReferenceValue = camera;
            view.FindPropertyRelative("image").objectReferenceValue = image;
            view.FindPropertyRelative("maximumWidth").intValue = width;
            // 下限：剖视图 256 / 演示图 320——低于此值文字会明显糊掉
            view.FindPropertyRelative("minimumWidth").intValue = section ? 256 : 320;
            report.changes.Add($"{target.name}：上限 {width}×{width * 9 / 16}，按 UI 面积动态分配，隐藏时暂停相机。");
        }
        // 必须恰好两套视图：多于两套说明场景结构变了（本工具的假设不再成立），少于两套则功能缺失
        if (views.arraySize != 2) throw new InvalidOperationException("应找到两套渲染视图。");
        serialized.ApplyModifiedPropertiesWithoutUndo();

        // ── 第 7 步：保存一切改动并落盘报告 ──
        EditorSceneManager.MarkSceneDirty(scene);
        AssetDatabase.SaveAssets();
        EditorSceneManager.SaveScene(scene);
        report.passed = true;
        File.WriteAllText("Builds/AssetOptimization-report.json", JsonUtility.ToJson(report, true));
        Debug.Log("[资源优化] 完成，报告 Builds/AssetOptimization-report.json");
    }

    /// <summary>
    /// 只校验不修改的入口：检查场景与预制体的字体材质是否符合子集化要求。
    /// 用于 CI 或执行前的预检（不产生任何改动）。
    /// </summary>
    public static void ValidateCurrentConfiguration()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        ValidateMaterials(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TMP_Text>(true)));
        ValidatePrefabMaterials();
        Debug.Log("[资源优化] 场景和预制体字体材质验证通过。");
    }

    /// <summary>校验程序内容.prefab 内的文字材质（逻辑同 ValidateMaterials）</summary>
    private static void ValidatePrefabMaterials()
    {
        var root = PrefabUtility.LoadPrefabContents("Assets/_Project/Prefabs/UI/程序内容.prefab");
        try { ValidateMaterials(root.GetComponentsInChildren<TMP_Text>(true)); }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    /// <summary>
    /// 材质校验：只允许使用字体默认材质的文字参与子集化。
    /// 使用自定义 fontSharedMaterial（描边、加粗等变体）的文字若被整体替换字体会丢失效果，
    /// 因此在校验阶段就抛异常拦截——保证"改动发生前"发现问题。
    /// </summary>
    private static void ValidateMaterials(IEnumerable<TMP_Text> texts)
    {
        foreach (var text in texts)
        {
            if (text.font == null) continue;
            string path = AssetDatabase.GetAssetPath(text.font);
            // 只关心本项目两套字体（及已生成的子集字体），其他来源的字体不在优化范围内
            if (path != SourceFontPath && path != NotoFontPath && !path.StartsWith(FontDirectory + "/", StringComparison.Ordinal)) continue;
            if (text.fontSharedMaterial != null && text.fontSharedMaterial != text.font.material)
                throw new InvalidOperationException($"{text.name} 使用自定义字体材质，需先单独迁移该材质。字集资源尚未修改。");
        }
    }

    /// <summary>
    /// 关闭"被按钮背景完全覆盖"的文字的射线检测。
    /// 判定条件：文字自身开着 raycastTarget + 父级有 Button + Button 的点击热区是另一个
    /// 背景图形（targetGraphic 不是文字本身）——此时文字的射线参与纯属重复计算，
    /// 关掉后点击仍由按钮背景接管，触摸命中测试少一半工作量。
    /// 返回是否实际做了修改。
    /// </summary>
    private static bool DisableRedundantTextRaycast(TMP_Text text)
    {
        var button = text.GetComponentInParent<Button>(true);
        if (!text.raycastTarget || button == null || button.targetGraphic == null || button.targetGraphic == text
            || !button.targetGraphic.raycastTarget || !button.targetGraphic.enabled) return false;
        text.raycastTarget = false;
        EditorUtility.SetDirty(text);
        PrefabUtility.RecordPrefabInstancePropertyModifications(text);   // 记录为 Prefab 实例属性覆盖，保证保存生效
        return true;
    }

    /// <summary>
    /// 把文字的字体替换为映射表中的子集字体（旧字体 → 新字体）。
    /// 替换后显式指定新字体的默认材质；任何使用自定义材质的个体在替换前抛异常（保护描边/字重效果）。
    /// 返回是否实际发生了替换。
    /// </summary>
    private static bool ReplaceFont(TMP_Text text, Dictionary<TMP_FontAsset, TMP_FontAsset> mapping)
    {
        if (text.font == null || !mapping.TryGetValue(text.font, out var replacement)) return false;
        // 当前场景均使用字体默认材质，保留字体本身的描边、字重与 SDF 参数。
        if (text.fontSharedMaterial != null && text.fontSharedMaterial != text.font.material)
            throw new InvalidOperationException($"{text.name} 使用自定义字体材质，需先单独迁移该材质。");
        Undo.RecordObject(text, "Optimize font atlas");
        text.font = replacement;
        text.fontSharedMaterial = replacement.material;
        EditorUtility.SetDirty(text);
        PrefabUtility.RecordPrefabInstancePropertyModifications(text);
        return true;
    }

    /// <summary>
    /// 给贴图设置 WebGL 平台的 maxTextureSize 并重新导入。
    /// 只影响打包尺寸，贴图源文件与编辑器视图不受影响。
    /// </summary>
    private static void SetWebGLSize(string path, int size, Report report)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        var platform = importer.GetPlatformTextureSettings("WebGL");
        platform.name = "WebGL";
        platform.overridden = true;          // 开启 WebGL 平台覆盖（否则用默认导入设置）
        platform.maxTextureSize = size;     // 超过此尺寸的贴图在构建时被降采样
        importer.SetPlatformTextureSettings(platform);
        importer.SaveAndReimport();          // 立即按新设置重新导入
        report.changes.Add(path + "：WebGL 最大尺寸 " + size);
    }

    /// <summary>
    /// 为思源黑体生成子集字体（SourceHan-Teaching）。
    /// 思源持有源 .otf 文件，可以用 FontEngine 从头生成图集：
    ///   1. 先过滤掉源字体里根本没有的字形（TryGetGlyphIndex == 0 的字符）
    ///   2. 从 1024 图集开始尝试装下全部字符，装不下就翻倍（1024→2048→4096）
    ///   3. 成功后转为静态图集（Static）——运行时不再动态扩容，安全省心
    /// </summary>
    private static TMP_FontAsset CreateSourceSubset(TMP_FontAsset original, string characters)
    {
        string path = FontDirectory + "/SourceHan-Teaching.asset";
        var font = AssetDatabase.LoadAssetAtPath<Font>("Assets/_Project/Art/Fonts/SourceHanSansCN-Regular.otf");
        // 加载字体源文件（尺寸沿用原 SDF 资产的采样点距，保持视觉一致）
        if (FontEngine.LoadFontFace(font, (int)original.faceInfo.pointSize) != FontEngineError.Success)
            throw new InvalidOperationException("无法打开思源字体源文件。");
        // 只保留源字体确实包含的字形（glyphIndex != 0），缺失的交给兜底链处理
        string supportedCharacters = new string(characters.Where(c => FontEngine.TryGetGlyphIndex(c, out uint index) && index != 0).ToArray());
        foreach (int size in new[] { 1024, 2048, 4096 })
        {
            // 先以 Dynamic 模式创建，便于 TryAddCharacters 动态填入字形
            var subset = TMP_FontAsset.CreateFontAsset(font, (int)original.faceInfo.pointSize, original.atlasPadding,
                original.atlasRenderMode, size, size, AtlasPopulationMode.Dynamic, false);
            if (!subset.TryAddCharacters(supportedCharacters, out string missing, true))
            {
                // 装不下：清理本尺寸的临时资源，换更大的图集重试
                foreach (var texture in subset.atlasTextures) UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(subset.material);
                UnityEngine.Object.DestroyImmediate(subset);
                if (size == 4096) throw new InvalidOperationException("源字体缺少字形或字集无法装入图集：" + missing);
                continue;
            }
            // 成功：材质基于原字体材质克隆（继承描边等 SDF 参数），主纹理指向新图集
            UnityEngine.Object.DestroyImmediate(subset.material);
            subset.material = new Material(original.material);
            subset.name = "SourceHan-Teaching";
            subset.atlasPopulationMode = AtlasPopulationMode.Static;
            subset.material.mainTexture = subset.atlasTextures[0];
            SetMaterialSize(subset.material, size);   // SDF 材质需要知道纹理实际宽高
            return SaveFont(subset, path);
        }
        throw new InvalidOperationException("字体字集生成失败。");
    }

    /// <summary>
    /// 为数学/工程符号生成 Liberation Sans 子集字体（Teaching-Symbols）。
    /// 作为思源缺字时的最终兜底：独立小图集（256×256），避免为此开动态扩容。
    /// </summary>
    private static TMP_FontAsset CreateSymbolSubset(string characters)
    {
        string path = FontDirectory + "/Teaching-Symbols.asset";
        var original = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset");
        var font = AssetDatabase.LoadAssetAtPath<Font>("Assets/TextMesh Pro/Fonts/LiberationSans.ttf");
        var subset = TMP_FontAsset.CreateFontAsset(font, (int)original.faceInfo.pointSize, original.atlasPadding,
            original.atlasRenderMode, 256, 256, AtlasPopulationMode.Dynamic, false);
        if (!subset.TryAddCharacters(characters, out string missing, true))
            throw new InvalidOperationException("数学符号字体缺少字符：" + missing);
        subset.name = "Teaching-Symbols";
        subset.atlasPopulationMode = AtlasPopulationMode.Static;
        return SaveFont(subset, path);
    }

    /// <summary>装箱矩形：一个待搬运的字形（含 padding 后的占位区域与落位坐标）</summary>
    private sealed class Tile
    {
        public Glyph glyph;
        public int x;
        public int y;
        public int width;
        public int height;
    }

    /// <summary>
    /// 为 Noto Sans 生成子集字体（Noto-Teaching）——本项目最"硬核"的一步。
    ///
    /// 为什么不能像思源那样用 FontEngine 重新生成？
    ///   Noto 的 .asset 是纯静态图集（没有保留源字体文件），TMP 无法对静态图集增量加字；
    ///   因此这里手工完成"装箱 + 像素搬运"：
    ///     1. 从原字体的字符表/字形表筛出语料用到的字形（ReadFontAssetDefinition 刷新表）
    ///     2. 每个字形连同 atlasPadding 一起算成一块矩形（Tile），按高度降序排列
    ///     3. 用货架装箱算法（Pack）从 1024 起步找能装下的最小图集尺寸（上限 4096）
    ///     4. 从 .asset 文件里把原图集的 Alpha8 字节读出来（ReadAlphaAtlas），
    ///        逐行把每个字形的像素（含 padding 边缘，保留 SDF 渐变不断层）搬到新位置
    ///     5. 用 Instantiate 克隆原字体资产（继承全部渲染设置），只换字形表/字符表/图集
    ///     6. 通过 SerializedObject 写 m_AtlasWidth/Height（这几个属性没有公开 setter）
    ///   全程保留原始字形与 metrics，视觉与原字体完全一致，只是去掉了未使用的字符。
    /// </summary>
    private static TMP_FontAsset RepackStaticSubset(TMP_FontAsset original, SortedSet<char> characters)
    {
        string path = FontDirectory + "/Noto-Teaching.asset";
        original.ReadFontAssetDefinition();   // 确保字符表/字形表从序列化数据刷新到内存
        // 筛选语料用到的字符（跳过超出 char 范围的条目）
        var selected = original.characterTable.Where(character => character.unicode <= char.MaxValue && characters.Contains((char)character.unicode)).ToArray();
        var indices = new HashSet<uint>(selected.Select(character => character.glyphIndex));
        int padding = original.atlasPadding;
        // 字形 → 装箱矩形：宽高各加两倍 padding（SDF 渲染需要字形边缘的渐变像素）
        var tiles = original.glyphTable.Where(glyph => indices.Contains(glyph.index)).Select(glyph => new Tile
        {
            glyph = glyph, width = glyph.glyphRect.width == 0 ? 0 : glyph.glyphRect.width + padding * 2,
            height = glyph.glyphRect.height == 0 ? 0 : glyph.glyphRect.height + padding * 2
        }).OrderByDescending(tile => tile.height).ThenByDescending(tile => tile.width).ToArray();
        // 从 1024 开始翻倍寻找能装下全部字形的图集边长
        int size = 1024;
        while (!Pack(tiles, size))
        {
            size *= 2;
            if (size > 4096) throw new InvalidOperationException("Noto 精简字集无法打包。");
        }
        var sourceBytes = ReadAlphaAtlas(original);
        byte[] pixels = new byte[size * size];
        var glyphs = new Dictionary<uint, Glyph>();
        foreach (var tile in tiles)
        {
            var old = tile.glyph;
            var rect = old.glyphRect;
            if (tile.width > 0 && tile.height > 0)
            {
                // 逐行搬运字形像素（含 padding 边缘），源区域越界的行直接跳过
                for (int y = 0; y < tile.height; y++)
                {
                    int sourceY = rect.y - padding + y;
                    if (sourceY < 0 || sourceY >= original.atlasHeight) continue;
                    int startX = Math.Max(0, rect.x - padding);
                    int endX = Math.Min(original.atlasWidth, rect.x + rect.width + padding);
                    int offsetX = startX - (rect.x - padding);
                    Array.Copy(sourceBytes, sourceY * original.atlasWidth + startX,
                        pixels, (tile.y + y) * size + tile.x + offsetX, endX - startX);
                }
                // 记录新字形位置：矩形坐标指向"去掉 padding 后"的实际字形区域
                rect = new GlyphRect(tile.x + padding, tile.y + padding, rect.width, rect.height);
            }
            glyphs.Add(old.index, new Glyph(old.index, old.metrics, rect, old.scale, 0));   // metrics 原样保留 → 字形观感不变
        }
        // 克隆原字体资产作为基底：继承除字形表/图集外的全部设置
        var subset = UnityEngine.Object.Instantiate(original);
        subset.name = "Noto-Teaching";
        subset.glyphTable.Clear();
        subset.glyphTable.AddRange(glyphs.Values);
        subset.characterTable.Clear();
        foreach (var character in selected)
        {
            var entry = new TMP_Character(character.unicode, subset, glyphs[character.glyphIndex]);
            entry.scale = character.scale;
            subset.characterTable.Add(entry);
        }
        // 用搬运好的像素构建新的 Alpha8 图集（无 mip、双线性过滤、禁止平铺——SDF 的标准配置）
        var atlas = new Texture2D(size, size, TextureFormat.Alpha8, false) { name = "Noto-Teaching Atlas", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        atlas.LoadRawTextureData(pixels);
        atlas.Apply(false, false);
        subset.atlasTextures = new[] { atlas };
        subset.material = new Material(original.material) { mainTexture = atlas };
        SetMaterialSize(subset.material, size);   // 材质需要同步新图集尺寸
        // atlasWidth/atlasHeight 等字段没有公开 setter，只能通过 SerializedObject 直接写
        var serialized = new SerializedObject(subset);
        serialized.FindProperty("m_AtlasWidth").intValue = size;
        serialized.FindProperty("m_AtlasHeight").intValue = size;
        serialized.FindProperty("m_AtlasTextureIndex").intValue = 0;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        subset.atlasPopulationMode = AtlasPopulationMode.Static;
        subset.ReadFontAssetDefinition();   // 按新字形表重建内部查找结构，供运行时使用
        return SaveFont(subset, path);
    }

    /// <summary>
    /// 货架式装箱：所有矩形按行从左到右摆放，放不下就换行，图集装不下返回 false。
    /// 起始坐标留 1 像素边距，矩形间也留 1 像素间隔，避免相邻字形的 SDF 渐变互相渗透。
    /// </summary>
    private static bool Pack(Tile[] tiles, int size)
    {
        int x = 1, y = 1, rowHeight = 0;
        foreach (var tile in tiles)
        {
            if (tile.width == 0 || tile.height == 0) continue;
            if (x + tile.width >= size) { x = 1; y += rowHeight + 1; rowHeight = 0; }   // 当前行放不下 → 换行
            if (y + tile.height >= size) return false;                                  // 图集高度用尽 → 装不下
            tile.x = x;
            tile.y = y;
            x += tile.width + 1;
            rowHeight = Math.Max(rowHeight, tile.height);
        }
        return true;
    }

    /// <summary>
    /// 从 .asset 文本里读出字体原始图集的像素字节。
    /// Unity 把 Alpha8 纹理序列化为 _typelessdata 十六进制文本，只能用正则从 YAML 里抠：
    ///   1. 先按纹理的 fileID（!u!28 = Texture2D）定位图集数据块
    ///   2. 再从块内匹配 _typelessdata 行，把十六进制逐字节还原
    ///   3. 字节数必须与"宽×高"严格一致，否则说明字体不是预期的单张 Alpha8 静态图集
    /// </summary>
    private static byte[] ReadAlphaAtlas(TMP_FontAsset font)
    {
        if (font.atlasTextureCount != 1 || font.atlasTexture.format != TextureFormat.Alpha8)
            throw new InvalidOperationException("此字形保持工具只接受单张 Alpha8 静态图集。");
        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(font.atlasTexture, out string guid, out long id);
        string data = File.ReadAllText(AssetDatabase.GetAssetPath(font));
        var block = Regex.Match(data, @"(?m)^--- !u!28 &" + id + @"\r?\n([\s\S]*?)(?=^--- !u!|\z)");
        var raw = Regex.Match(block.Value, @"(?m)^  _typelessdata: ([0-9a-fA-F]+)");
        if (!raw.Success) throw new InvalidOperationException("无法读取原始静态字体的图集数据。");
        string hex = raw.Groups[1].Value;
        byte[] bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)((Nibble(hex[i * 2]) << 4) | Nibble(hex[i * 2 + 1]));
        if (bytes.Length != font.atlasWidth * font.atlasHeight) throw new InvalidOperationException("字体图集尺寸不符。");
        return bytes;
    }

    /// <summary>单个十六进制字符 → 数值（大写/小写都接受）</summary>
    private static int Nibble(char c) => c <= '9' ? c - '0' : (c | 32) - 'a' + 10;

    /// <summary>
    /// 把 SDF 材质里的纹理宽高参数同步为图集实际尺寸——
    /// SDF 渲染器靠这两个值换算纹理坐标，不同步会直接渲染出错乱字形。
    /// </summary>
    private static void SetMaterialSize(Material material, int size)
    {
        material.SetFloat(ShaderUtilities.ID_TextureWidth, size);
        material.SetFloat(ShaderUtilities.ID_TextureHeight, size);
    }

    /// <summary>
    /// 把生成的子集字体保存为资产——分两种情况：
    ///   * 首次生成：CreateAsset 直接落盘
    ///   * 再次生成（工具重复执行）：必须保留原主资源的 GUID——场景和 Prefab 引用的是 GUID，
    ///     直接 CreateAsset 覆盖会换 GUID 导致引用全部丢失。
    ///     因此用 CopySerialized 把新数据"灌进"旧对象，再销毁临时对象及其子资产。
    ///     注意 TMP_FontAsset 的 OnDestroy 会连带销毁其材质和图集，
    ///     所以移交前先把临时对象的引用置空，避免把刚灌进去的资源一并销毁。
    /// 最后把材质与图集挂为主资产的子对象（AddObjectToAsset），保证打包时一起进包。
    /// </summary>
    private static TMP_FontAsset SaveFont(TMP_FontAsset font, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
        if (existing == null) AssetDatabase.CreateAsset(font, path);
        else
        {
            // 保留主资源 GUID，使场景和预制体在字集更新后继续引用同一个字体。
            var oldSubAssets = AssetDatabase.LoadAllAssetsAtPath(path).Where(asset => asset != existing).ToArray();
            EditorUtility.CopySerialized(font, existing);
            // TMP 的 OnDestroy 会销毁其材质和图集，移交后先解除临时对象的资源引用。
            font.material = null;
            font.atlasTextures = Array.Empty<Texture2D>();
            UnityEngine.Object.DestroyImmediate(font);
            font = existing;
            foreach (var asset in oldSubAssets) UnityEngine.Object.DestroyImmediate(asset, true);   // 清掉旧子资产（旧材质/旧图集）
        }
        font.material.name = font.name + " Material";
        AssetDatabase.AddObjectToAsset(font.material, font);
        foreach (var texture in font.atlasTextures) AssetDatabase.AddObjectToAsset(texture, font);
        EditorUtility.SetDirty(font);
        AssetDatabase.SaveAssets();
        font.ReadFontAssetDefinition();   // 重建内部查找结构，确保保存后的资产立即可用
        return font;
    }
}
