using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 主菜单 UI 控制器（运行时）
///
/// 由 GameUIBuilder 自动生成并挂载、自动赋值引用。
/// 负责让测试界面"真的能点":
///   · 左侧页签：点击切换高亮，并更新状态栏
///   · 功能卡片：点击在状态栏 / Console 输出反馈
///   · 立即前往：点击输出反馈
///
/// 你也可以把它当成自己项目主菜单逻辑的起点继续扩展。
/// </summary>
public class MainMenuUIController : MonoBehaviour
{
    [Header("左侧页签")]
    public List<Button> tabButtons = new List<Button>();
    public List<string> tabNames = new List<string>();

    [Header("功能卡片")]
    public List<Button> featureCards = new List<Button>();
    public List<string> featureNames = new List<string>();

    [Header("其他控件")]
    public Button gotoButton;
    public Text statusText;

    [Header("页签配色")]
    public Color tabNormal   = new Color(0f, 0f, 0f, 0.35f);
    public Color tabSelected = new Color(0.78f, 0.58f, 0.18f, 0.95f);

    private int _current = -1;

    void Start()
    {
        for (int i = 0; i < tabButtons.Count; i++)
        {
            int idx = i;
            if (tabButtons[i] != null)
                tabButtons[i].onClick.AddListener(() => SelectTab(idx));
        }
        for (int i = 0; i < featureCards.Count; i++)
        {
            int idx = i;
            if (featureCards[i] != null)
                featureCards[i].onClick.AddListener(() => OnCard(idx));
        }
        if (gotoButton != null)
            gotoButton.onClick.AddListener(OnGoto);

        SelectTab(0);
    }

    public void SelectTab(int index)
    {
        _current = index;
        for (int k = 0; k < tabButtons.Count; k++)
        {
            if (tabButtons[k] != null && tabButtons[k].targetGraphic is Image img)
                img.color = (k == index) ? tabSelected : tabNormal;
        }

        string n = (index >= 0 && index < tabNames.Count) ? tabNames[index] : index.ToString();
        Set($"当前页签：{n}");
    }

    void OnCard(int index)
    {
        string n = (index >= 0 && index < featureNames.Count) ? featureNames[index] : index.ToString();
        Set($"点击功能卡片：{n}");
    }

    void OnGoto()
    {
        Set("点击了【立即前往】");
    }

    void Set(string msg)
    {
        if (statusText != null) statusText.text = msg;
        Debug.Log("[MainMenuUI] " + msg);
    }
}
