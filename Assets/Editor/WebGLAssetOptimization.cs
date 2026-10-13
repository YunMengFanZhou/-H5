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

/// <summary>当前教学场景的字体字集、WebGL 贴图和双视图优化。模型、动画和裁剪配置保持原样。</summary>
public static class WebGLAssetOptimization
{
    private const string ScenePath = "Assets/_Project/Scenes/SampleScene.unity";
    private const string FontDirectory = "Assets/_Project/Art/Fonts/Optimized";
    private const string SourceFontPath = "Assets/_Project/Art/Fonts/SourceHanSansCN-Regular SDF.asset";
    private const string NotoFontPath = "Assets/_Project/Art/Fonts/NotoSansSC-Regular SDF.asset";

    [UnityEditor.Callbacks.DidReloadScripts]
    private static void RunRequest()
    {
        const string request = "Temp/RunWebGLAssetOptimization.request";
        if (!File.Exists(request)) return;
        File.Delete(request);
        EditorApplication.delayCall += Apply;
    }

    [Serializable]
    private class Report
    {
        public bool passed;
        public int characters;
        public int sceneTexts;
        public int prefabTexts;
        public int disabledTextRaycasts;
        public List<string> changes = new List<string>();
    }

    [MenuItem("Tools/数控演示/优化当前场景字体与视图资源")]
    public static void Apply()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出播放模式。");
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            if (scene.isDirty) throw new InvalidOperationException("请先保存当前场景。");
            scene = EditorSceneManager.OpenScene(ScenePath);
        }
        if (scene.isDirty) throw new InvalidOperationException("请先保存场景，再执行资源优化。");
        Directory.CreateDirectory("Builds");
        var report = new Report();
        var texts = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TMP_Text>(true)).ToArray();
        ValidateMaterials(texts);
        ValidatePrefabMaterials();
        var buttons = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<CodeButtonPrefab>(true)).ToArray();
        var corpus = new SortedSet<char>();
        Action<string> add = value =>
        {
            foreach (char c in value ?? "")
                if (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format && !char.IsSurrogate(c)) corpus.Add(c);
        };
        for (int i = 32; i <= 126; i++) corpus.Add((char)i);
        foreach (var text in texts) add(text.text);
        foreach (var button in buttons) add(button.buttonCodeText);
        string characters = new string(corpus.ToArray());
        report.characters = corpus.Count;
        File.WriteAllText("Builds/OptimizedFontCharacters.txt", characters);
        if (!AssetDatabase.IsValidFolder(FontDirectory)) AssetDatabase.CreateFolder("Assets/_Project/Art/Fonts", "Optimized");

        var oldSource = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(SourceFontPath);
        var oldNoto = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(NotoFontPath);
        var source = CreateSourceSubset(oldSource, characters);
        var noto = RepackStaticSubset(oldNoto, corpus);
        if (source.fallbackFontAssetTable == null) source.fallbackFontAssetTable = new List<TMP_FontAsset>();
        if (noto.fallbackFontAssetTable == null) noto.fallbackFontAssetTable = new List<TMP_FontAsset>();
        // 数学符号使用原项目 Liberation Sans 字体，独立静态图集避免动态扩容。
        if (!source.HasCharacters(characters, out uint[] missingSource, false, false))
        {
            var symbols = CreateSymbolSubset(new string(missingSource.Select(c => (char)c).ToArray()));
            if (!source.fallbackFontAssetTable.Contains(symbols)) source.fallbackFontAssetTable.Add(symbols);
        }
        if (!noto.HasCharacters(characters, out uint[] missingNoto, false, false))
        {
            if (!source.HasCharacters(new string(missingNoto.Select(c => (char)c).ToArray()), out uint[] missingBoth, true, false))
                throw new InvalidOperationException("两套字体都缺少字符：" + string.Join(",", missingBoth));
            if (!noto.fallbackFontAssetTable.Contains(source)) noto.fallbackFontAssetTable.Add(source);
        }
        EditorUtility.SetDirty(source);
        EditorUtility.SetDirty(noto);

        var mapping = new Dictionary<TMP_FontAsset, TMP_FontAsset> { { oldSource, source }, { oldNoto, noto } };
        mapping[source] = source;
        mapping[noto] = noto;
        foreach (var text in texts)
        {
            if (ReplaceFont(text, mapping)) report.sceneTexts++;
            if (DisableRedundantTextRaycast(text)) report.disabledTextRaycasts++;
        }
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
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        report.changes.Add($"保留原始字形：Noto {noto.atlasWidth}×{noto.atlasHeight}，Source Han {source.atlasWidth}×{source.atlasHeight}，静态字集 {corpus.Count} 字符。");
        report.changes.Add($"关闭 {report.disabledTextRaycasts} 个按钮文字的重复射线检测，保留按钮背景的点击区域。");
        SetWebGLSize("Assets/_Project/Art/UI/重置/UI2.png", 2048, report);
        SetWebGLSize("Assets/_Project/Art/UI/UI1.png", 1024, report);
        SetWebGLSize("Assets/_Project/Art/Textures/01_brasschaat_park_bushes.hdr", 1024, report);

        var images = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RawImage>(true)).ToArray();
        var cameras = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>(true)).ToArray();
        var canvas = texts.First(text => text.canvas != null).canvas;
        var controller = canvas.GetComponent<AdaptiveRenderTextureController>();
        if (controller == null) controller = canvas.gameObject.AddComponent<AdaptiveRenderTextureController>();
        var serialized = new SerializedObject(controller);
        var views = serialized.FindProperty("views");
        views.arraySize = 0;
        foreach (var camera in cameras)
        {
            var target = camera.targetTexture;
            if (target == null) continue;
            var image = images.FirstOrDefault(candidate => candidate.texture == target);
            if (image == null) continue;
            bool section = target.name.Contains("剖");
            int width = section ? 640 : 1280;
            target.width = width;
            target.height = width * 9 / 16;
            EditorUtility.SetDirty(target);
            int index = views.arraySize++;
            var view = views.GetArrayElementAtIndex(index);
            view.FindPropertyRelative("camera").objectReferenceValue = camera;
            view.FindPropertyRelative("image").objectReferenceValue = image;
            view.FindPropertyRelative("maximumWidth").intValue = width;
            view.FindPropertyRelative("minimumWidth").intValue = section ? 256 : 320;
            report.changes.Add($"{target.name}：上限 {width}×{width * 9 / 16}，按 UI 面积动态分配，隐藏时暂停相机。");
        }
        if (views.arraySize != 2) throw new InvalidOperationException("应找到两套渲染视图。");
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.MarkSceneDirty(scene);
        AssetDatabase.SaveAssets();
        EditorSceneManager.SaveScene(scene);
        report.passed = true;
        File.WriteAllText("Builds/AssetOptimization-report.json", JsonUtility.ToJson(report, true));
        Debug.Log("[资源优化] 完成，报告 Builds/AssetOptimization-report.json");
    }

    public static void ValidateCurrentConfiguration()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        ValidateMaterials(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TMP_Text>(true)));
        ValidatePrefabMaterials();
        Debug.Log("[资源优化] 场景和预制体字体材质验证通过。");
    }

    private static void ValidatePrefabMaterials()
    {
        var root = PrefabUtility.LoadPrefabContents("Assets/_Project/Prefabs/UI/程序内容.prefab");
        try { ValidateMaterials(root.GetComponentsInChildren<TMP_Text>(true)); }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    private static void ValidateMaterials(IEnumerable<TMP_Text> texts)
    {
        foreach (var text in texts)
        {
            if (text.font == null) continue;
            string path = AssetDatabase.GetAssetPath(text.font);
            if (path != SourceFontPath && path != NotoFontPath && !path.StartsWith(FontDirectory + "/", StringComparison.Ordinal)) continue;
            if (text.fontSharedMaterial != null && text.fontSharedMaterial != text.font.material)
                throw new InvalidOperationException($"{text.name} 使用自定义字体材质，需先单独迁移该材质。字集资源尚未修改。");
        }
    }

    private static bool DisableRedundantTextRaycast(TMP_Text text)
    {
        var button = text.GetComponentInParent<Button>(true);
        if (!text.raycastTarget || button == null || button.targetGraphic == null || button.targetGraphic == text
            || !button.targetGraphic.raycastTarget || !button.targetGraphic.enabled) return false;
        text.raycastTarget = false;
        EditorUtility.SetDirty(text);
        PrefabUtility.RecordPrefabInstancePropertyModifications(text);
        return true;
    }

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

    private static void SetWebGLSize(string path, int size, Report report)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        var platform = importer.GetPlatformTextureSettings("WebGL");
        platform.name = "WebGL";
        platform.overridden = true;
        platform.maxTextureSize = size;
        importer.SetPlatformTextureSettings(platform);
        importer.SaveAndReimport();
        report.changes.Add(path + "：WebGL 最大尺寸 " + size);
    }

    private static TMP_FontAsset CreateSourceSubset(TMP_FontAsset original, string characters)
    {
        string path = FontDirectory + "/SourceHan-Teaching.asset";
        var font = AssetDatabase.LoadAssetAtPath<Font>("Assets/_Project/Art/Fonts/SourceHanSansCN-Regular.otf");
        if (FontEngine.LoadFontFace(font, (int)original.faceInfo.pointSize) != FontEngineError.Success)
            throw new InvalidOperationException("无法打开思源字体源文件。");
        string supportedCharacters = new string(characters.Where(c => FontEngine.TryGetGlyphIndex(c, out uint index) && index != 0).ToArray());
        foreach (int size in new[] { 1024, 2048, 4096 })
        {
            var subset = TMP_FontAsset.CreateFontAsset(font, (int)original.faceInfo.pointSize, original.atlasPadding,
                original.atlasRenderMode, size, size, AtlasPopulationMode.Dynamic, false);
            if (!subset.TryAddCharacters(supportedCharacters, out string missing, true))
            {
                foreach (var texture in subset.atlasTextures) UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(subset.material);
                UnityEngine.Object.DestroyImmediate(subset);
                if (size == 4096) throw new InvalidOperationException("源字体缺少字形或字集无法装入图集：" + missing);
                continue;
            }
            UnityEngine.Object.DestroyImmediate(subset.material);
            subset.material = new Material(original.material);
            subset.name = "SourceHan-Teaching";
            subset.atlasPopulationMode = AtlasPopulationMode.Static;
            subset.material.mainTexture = subset.atlasTextures[0];
            SetMaterialSize(subset.material, size);
            return SaveFont(subset, path);
        }
        throw new InvalidOperationException("字体字集生成失败。");
    }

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

    private sealed class Tile
    {
        public Glyph glyph;
        public int x;
        public int y;
        public int width;
        public int height;
    }

    private static TMP_FontAsset RepackStaticSubset(TMP_FontAsset original, SortedSet<char> characters)
    {
        string path = FontDirectory + "/Noto-Teaching.asset";
        original.ReadFontAssetDefinition();
        var selected = original.characterTable.Where(character => character.unicode <= char.MaxValue && characters.Contains((char)character.unicode)).ToArray();
        var indices = new HashSet<uint>(selected.Select(character => character.glyphIndex));
        int padding = original.atlasPadding;
        var tiles = original.glyphTable.Where(glyph => indices.Contains(glyph.index)).Select(glyph => new Tile
        {
            glyph = glyph, width = glyph.glyphRect.width == 0 ? 0 : glyph.glyphRect.width + padding * 2,
            height = glyph.glyphRect.height == 0 ? 0 : glyph.glyphRect.height + padding * 2
        }).OrderByDescending(tile => tile.height).ThenByDescending(tile => tile.width).ToArray();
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
                rect = new GlyphRect(tile.x + padding, tile.y + padding, rect.width, rect.height);
            }
            glyphs.Add(old.index, new Glyph(old.index, old.metrics, rect, old.scale, 0));
        }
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
        var atlas = new Texture2D(size, size, TextureFormat.Alpha8, false) { name = "Noto-Teaching Atlas", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        atlas.LoadRawTextureData(pixels);
        atlas.Apply(false, false);
        subset.atlasTextures = new[] { atlas };
        subset.material = new Material(original.material) { mainTexture = atlas };
        SetMaterialSize(subset.material, size);
        var serialized = new SerializedObject(subset);
        serialized.FindProperty("m_AtlasWidth").intValue = size;
        serialized.FindProperty("m_AtlasHeight").intValue = size;
        serialized.FindProperty("m_AtlasTextureIndex").intValue = 0;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        subset.atlasPopulationMode = AtlasPopulationMode.Static;
        subset.ReadFontAssetDefinition();
        return SaveFont(subset, path);
    }

    private static bool Pack(Tile[] tiles, int size)
    {
        int x = 1, y = 1, rowHeight = 0;
        foreach (var tile in tiles)
        {
            if (tile.width == 0 || tile.height == 0) continue;
            if (x + tile.width >= size) { x = 1; y += rowHeight + 1; rowHeight = 0; }
            if (y + tile.height >= size) return false;
            tile.x = x;
            tile.y = y;
            x += tile.width + 1;
            rowHeight = Math.Max(rowHeight, tile.height);
        }
        return true;
    }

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

    private static int Nibble(char c) => c <= '9' ? c - '0' : (c | 32) - 'a' + 10;
    private static void SetMaterialSize(Material material, int size)
    {
        material.SetFloat(ShaderUtilities.ID_TextureWidth, size);
        material.SetFloat(ShaderUtilities.ID_TextureHeight, size);
    }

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
            foreach (var asset in oldSubAssets) UnityEngine.Object.DestroyImmediate(asset, true);
        }
        font.material.name = font.name + " Material";
        AssetDatabase.AddObjectToAsset(font.material, font);
        foreach (var texture in font.atlasTextures) AssetDatabase.AddObjectToAsset(texture, font);
        EditorUtility.SetDirty(font);
        AssetDatabase.SaveAssets();
        font.ReadFontAssetDefinition();
        return font;
    }
}
