using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;

/// <summary>
/// 挂载在代码按钮预制体上，负责响应点击并通知显示控制器更新文本
/// </summary>
[RequireComponent(typeof(Button))]
public class CodeButtonPrefab : MonoBehaviour
{
    [Header("按钮对应的代码文本内容")]
    [TextArea(1, 3)]
    public string buttonCodeText;

    [Header("UI 引用")]
    [SerializeField] private TMP_Text labelTMP;

    private Button button;
    private ProgramDisplayController displayController;

    private void Awake()
    {
        button = GetComponent<Button>();
        if (labelTMP == null) labelTMP = GetComponentInChildren<TMP_Text>();

        // 尝试自动寻找控制器
        FindController();
    }

    private void Start()
    {
        // 如果 Label 上已有文字且未设定 buttonCodeText，自动提取
        if (labelTMP != null && !string.IsNullOrEmpty(labelTMP.text) && string.IsNullOrEmpty(buttonCodeText))
        {
            buttonCodeText = labelTMP.text;
        }

        // 绑定按钮点击事件
        if (button != null)
        {
            button.onClick.AddListener(OnButtonClicked);
        }
    }

    private void FindController()
    {
        if (displayController == null)
        {
            displayController = FindAnyObjectByType<ProgramDisplayController>();
        }
    }

    /// <summary>
    /// 动态生成按钮时调用的初始化方法
    /// </summary>
    public void Setup(string codeText, ProgramDisplayController controller)
    {
        this.buttonCodeText = codeText;
        this.displayController = controller;
        if (labelTMP != null) labelTMP.text = codeText;
    }

    public void OnButtonClicked()
    {
        if (displayController == null) FindController();

        if (displayController != null)
        {
            displayController.UpdateDisplayText(buttonCodeText);
        }
        else
        {
            Debug.LogWarning("[CodeButtonPrefab] 场景中未找到 ProgramDisplayController 控件！", this);
        }
    }
}