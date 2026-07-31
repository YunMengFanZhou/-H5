#if UNITY_EDITOR
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 完整游戏 UI 生成器（Editor）
///
/// 菜单：Tools/UI适配/② 生成第五人格风格测试界面
///
/// 一键生成一整套主菜单测试界面（自动复用适配结构）：
///   · 程序化渐变背景（BackgroundCoverFitter 铺满，可替换为你的立绘）
///   · 左侧页签：主打/限时/平台/社群/常驻/公告（点击切换高亮）
///   · 中部功能卡片列表（点击有反馈）
///   · 右下角：精华馈赠 3 个槽位 + 立即前往按钮
///   · 底部状态栏 + 左上返回按钮
///   · 自动挂 MainMenuUIController 并赋值，运行后可直接点击测试
///
/// 所有功能 UI 都放在 SafeArea 内，锚点已按"贴边"原则设好，
/// 换分辨率 / 拖窗口 / 刘海屏均自动适配。
/// </summary>
public static class GameUIBuilder
{
    // 主题色
    static readonly Color PanelDark   = new Color(0f, 0f, 0f, 0.35f);
    static readonly Color CardDark     = new Color(0f, 0f, 0f, 0.45f);
    static readonly Color Gold         = new Color(0.85f, 0.66f, 0.28f, 1f);
    static readonly Color TextLight     = new Color(0.95f, 0.93f, 0.88f, 1f);
    static readonly Color TagGold       = new Color(0.78f, 0.58f, 0.18f, 0.95f);

    static Font _font;
    static Font CJK
    {
        get
        {
            if (_font == null)
                _font = Font.CreateDynamicFontFromOSFont(new[]
                {
                    "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC",
                    "Hiragino Sans GB", "Heiti SC", "SimHei",
                    "Noto Sans CJK SC", "Source Han Sans CN", "Arial"
                }, 24);
            return _font;
        }
    }

    static Sprite UISprite => AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");

    [MenuItem("Tools/UI适配/② 生成第五人格风格测试界面")]
    public static void Build()
    {
        // 1. 适配结构
        var (canvas, background, safe) = UIAdaptationSetup.EnsureAdaptiveStructure(new Vector2(1920, 1080));

        // 2. 背景立绘（程序化渐变占位）
        var bgImg = background.GetComponent<Image>();
        bgImg.sprite = CreateGradientSprite();
        bgImg.color = new Color(0.5f, 0.58f, 0.07f, 0.07f);
        bgImg.type = Image.Type.Simple;
        var fitter = background.GetComponent<BackgroundCoverFitter>();
        if (fitter != null) { fitter.autoReadFromImage = true; }

        var ctrl = safe.GetComponent<MainMenuUIController>();
        if (ctrl == null) ctrl = Undo.AddComponent<MainMenuUIController>(safe.gameObject);

        // 3. 左上返回按钮
        var back = MakeButton("BackButton", safe, "←", 40, PanelDark, 76, 76);
        Anchor(back, new Vector2(0, 1), new Vector2(70, -70));

        // 4. 左侧页签
        string[] tabs = { "主打", "限时", "平台", "社群", "常驻", "公告" };
        var tabPanel = NewUI("TabPanel", safe);
        Anchor(tabPanel, new Vector2(0, 0.5f), new Vector2(115, 0), new Vector2(150, 660));
        AddVLayout(tabPanel, 10, new RectOffset(0, 0, 0, 0));
        var tabButtons = new List<Button>();
        foreach (var t in tabs)
        {
            var b = MakeButton("Tab_" + t, tabPanel.transform, t, 26, PanelDark, 150, 96);
            tabButtons.Add(b);
        }

        // 5. 中部功能卡片
        var cards = new (string tag, string title)[]
        {
            ("精华", "第四十三赛季精华3开启"),
            ("商城", "前锋·五号球员礼包上架商城"),
            ("商城", "第五人格X镰田光司联动时装返场"),
            ("联动", "镰田光司联动家具限时获得"),
            ("活动", "“金靴先生”应援计划"),
            ("公告", "MRC战队、ZETA 赛事公告"),
        };
        var cardPanel = NewUI("CardPanel", safe);
        Anchor(cardPanel, new Vector2(0, 0.5f), new Vector2(380, 40), new Vector2(330, 720));
        AddVLayout(cardPanel, 12, new RectOffset(0, 0, 0, 0));
        var cardButtons = new List<Button>();
        var cardNames = new List<string>();
        foreach (var c in cards)
        {
            var b = MakeCard(cardPanel.transform, c.tag, c.title);
            cardButtons.Add(b);
            cardNames.Add($"{c.tag}·{c.title}");
        }

        // 6. 中下标题
        var titleGroup = NewUI("TitleGroup", safe);
        Anchor(titleGroup, new Vector2(0.5f, 0), new Vector2(60, 250), new Vector2(900, 160));
        var subT = MakeText("Subtitle", titleGroup.transform, "今夜相会于美好时代", 30, TextAnchor.MiddleCenter, TextLight);
        Anchor(subT, new Vector2(0.5f, 0.5f), new Vector2(0, 50), new Vector2(880, 50));
        var bigT = MakeText("Title", titleGroup.transform, "第四十三赛季  精华3 开放", 44, TextAnchor.MiddleCenter, Gold);
        bigT.fontStyle = FontStyle.Bold;
        Anchor(bigT, new Vector2(0.5f, 0.5f), new Vector2(0, -10), new Vector2(880, 64));

        // 7. 右下：精华馈赠 + 立即前往
        var rightPanel = NewUI("RightPanel", safe);
        Anchor(rightPanel, new Vector2(1, 0), new Vector2(-60, 200), new Vector2(440, 280));
        var giftLabel = MakeText("GiftLabel", rightPanel.transform, "精华馈赠：", 24, TextAnchor.MiddleRight, TextLight);
        Anchor(giftLabel, new Vector2(1, 1), new Vector2(-340, -20), new Vector2(160, 40));
        var slots = NewUI("Slots", rightPanel.transform);
        Anchor(slots, new Vector2(1, 1), new Vector2(-10, -30), new Vector2(330, 130));
        AddHLayout(slots, 12, new RectOffset(0, 0, 0, 0));
        for (int i = 0; i < 3; i++)
            MakeImage("Slot" + i, slots.transform, UISprite, CardDark, 96, 120);
        var gotoBtn = MakeButton("GotoButton", rightPanel.transform, "立即前往", 28, TagGold, 240, 72);
        Anchor(gotoBtn, new Vector2(1, 0), new Vector2(-130, 40), new Vector2(240, 72));

        // 8. 底部状态栏（测试反馈）
        var status = MakeText("StatusBar", safe, "（点击左侧页签 / 卡片 / 立即前往 查看反馈）", 22, TextAnchor.MiddleCenter, TextLight);
        Anchor(status, new Vector2(0.5f, 0), new Vector2(0, 40), new Vector2(1200, 40));
        var statusBg = status.gameObject.AddComponent<Outline>();
        statusBg.effectColor = new Color(0, 0, 0, 0.6f);
        statusBg.effectDistance = new Vector2(1.5f, -1.5f);

        // 9. 赋值控制器
        Undo.RecordObject(ctrl, "Wire MainMenuUIController");
        ctrl.tabButtons = tabButtons;
        ctrl.tabNames = new List<string>(tabs);
        ctrl.featureCards = cardButtons;
        ctrl.featureNames = cardNames;
        ctrl.gotoButton = gotoBtn;
        ctrl.statusText = status;
        EditorUtility.SetDirty(ctrl);

        Selection.activeGameObject = canvas.gameObject;
        Debug.Log("[UI适配] 测试界面已生成。点击 ▶ 运行后可点击页签/卡片/按钮测试，拖动 Game 窗口或切换分辨率查看适配效果。");
    }

    // ─────────────────────── 控件工厂 ───────────────────────

    static GameObject NewUI(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(go, "Create " + name);
        go.transform.SetParent(parent, false);
        return go;
    }
    static GameObject NewUI(string name, GameObject parent) => NewUI(name, parent.transform);

    static Text MakeText(string name, Transform parent, string content, int size, TextAnchor align, Color color)
    {
        var go = NewUI(name, parent);
        var txt = go.AddComponent<Text>();
        txt.text = content;
        txt.font = CJK;
        txt.fontSize = size;
        txt.alignment = align;
        txt.color = color;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.raycastTarget = false;
        SetSize(go.GetComponent<RectTransform>(), 200, size + 8);
        return txt;
    }

    static Image MakeImage(string name, Transform parent, Sprite sprite, Color color, float w, float h)
    {
        var go = NewUI(name, parent);
        var img = go.AddComponent<Image>();
        img.sprite = sprite;
        img.type = Image.Type.Sliced;
        img.color = color;
        SetSize(go.GetComponent<RectTransform>(), w, h);
        return img;
    }

    static Button MakeButton(string name, Transform parent, string label, int fontSize, Color bg, float w, float h)
    {
        var img = MakeImage(name, parent, UISprite, bg, w, h);
        var btn = img.gameObject.AddComponent<Button>();
        btn.targetGraphic = img;
        var t = MakeText("Label", img.transform, label, fontSize, TextAnchor.MiddleCenter, TextLight);
        Stretch(t.GetComponent<RectTransform>());
        return btn;
    }

    /// <summary>功能卡片：左侧金色标签 + 标题文字，整体可点击。</summary>
    static Button MakeCard(Transform parent, string tag, string title)
    {
        var img = MakeImage("Card_" + tag, parent, UISprite, CardDark, 330, 100);
        var btn = img.gameObject.AddComponent<Button>();
        btn.targetGraphic = img;
        var le = img.gameObject.AddComponent<LayoutElement>();
        le.minHeight = 100; le.preferredHeight = 100;

        var tagImg = MakeImage("Tag", img.transform, UISprite, TagGold, 70, 36);
        Anchor(tagImg, new Vector2(0, 1), new Vector2(45, -26), new Vector2(70, 36));
        var tagTxt = MakeText("TagTxt", tagImg.transform, tag, 20, TextAnchor.MiddleCenter, Color.white);
        Stretch(tagTxt.GetComponent<RectTransform>());

        var titleTxt = MakeText("Title", img.transform, title, 22, TextAnchor.UpperLeft, TextLight);
        titleTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
        Anchor(titleTxt, new Vector2(0, 0), new Vector2(165, 28), new Vector2(300, 56));
        return btn;
    }

    // ─────────────────────── 布局/锚点工具 ───────────────────────

    static void AddVLayout(GameObject go, float spacing, RectOffset padding)
    {
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.spacing = spacing; v.padding = padding;
        v.childControlWidth = false; v.childControlHeight = false;
        v.childForceExpandWidth = false; v.childForceExpandHeight = false;
        v.childAlignment = TextAnchor.UpperCenter;
    }

    static void AddHLayout(GameObject go, float spacing, RectOffset padding)
    {
        var h = go.AddComponent<HorizontalLayoutGroup>();
        h.spacing = spacing; h.padding = padding;
        h.childControlWidth = false; h.childControlHeight = false;
        h.childForceExpandWidth = false; h.childForceExpandHeight = false;
        h.childAlignment = TextAnchor.MiddleRight;
    }

    /// <summary>点锚点定位（anchorMin==anchorMax）。</summary>
    static void Anchor(Component c, Vector2 anchor, Vector2 anchoredPos)
    {
        var rt = c.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
    }
    static void Anchor(Component c, Vector2 anchor, Vector2 anchoredPos, Vector2 size)
    {
        Anchor(c, anchor, anchoredPos);
        SetSize(c.GetComponent<RectTransform>(), size.x, size.y);
    }

    // GameObject 重载（NewUI 返回的是 GameObject，需要这两个入口）
    static void Anchor(GameObject go, Vector2 anchor, Vector2 anchoredPos)
        => Anchor((Component)go.transform, anchor, anchoredPos);
    static void Anchor(GameObject go, Vector2 anchor, Vector2 anchoredPos, Vector2 size)
        => Anchor((Component)go.transform, anchor, anchoredPos, size);

    static void SetSize(RectTransform rt, float w, float h) => rt.sizeDelta = new Vector2(w, h);

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
    }

    // ─────────────────────── 程序化背景 ───────────────────────

    static Sprite CreateGradientSprite()
    {
        const string dir = "Assets/UIAdaptation/Generated";
        Directory.CreateDirectory(dir);
        string path = dir + "/bg_gradient.png";

        int w = 320, h = 180;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        Color a = new Color(0.14f, 0.07f, 0.20f); // 深紫
        Color b = new Color(0.55f, 0.40f, 0.14f); // 暖金
        Color c = new Color(0.08f, 0.16f, 0.22f); // 墨蓝
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float t = (x / (float)w * 0.6f) + (y / (float)h * 0.4f);
                Color col = t < 0.5f ? Color.Lerp(a, b, t * 2f) : Color.Lerp(b, c, (t - 0.5f) * 2f);
                // 叠加一点暗角
                float vx = (x - w * 0.5f) / (w * 0.5f);
                float vy = (y - h * 0.5f) / (h * 0.5f);
                float vig = 1f - Mathf.Clamp01((vx * vx + vy * vy) * 0.35f);
                col *= vig;
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path);

        var imp = (TextureImporter)AssetImporter.GetAtPath(path);
        imp.textureType = TextureImporterType.Sprite;
        imp.mipmapEnabled = false;
        imp.SaveAndReimport();

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }
}
#endif
