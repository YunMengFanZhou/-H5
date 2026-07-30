using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// 挂载在红框内的每个预制体按钮上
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

        // 在场景中找到控制器引用
        displayController = FindAnyObjectByType<ProgramDisplayController>();
    }

    private void Start()
    {
        // 如果 Label 上已经有文字且未设定 buttonCodeText，自动提取
        if (labelTMP != null && !string.IsNullOrEmpty(labelTMP.text) && string.IsNullOrEmpty(buttonCodeText))
        {
            buttonCodeText = labelTMP.text;
        }

        // 监听按钮点击事件
        if (button != null)
        {
            button.onClick.AddListener(OnButtonClicked);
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

    private void OnButtonClicked()
    {
        if (displayController != null)
        {
            // 点击时向唯一链接的 TextMeshPro 发送文本
            displayController.UpdateDisplayText(buttonCodeText);
        }
        else
        {
            Debug.LogWarning("[CodeButtonPrefab] 场景中未找到 ProgramDisplayController 控件！");
        }
    }
}