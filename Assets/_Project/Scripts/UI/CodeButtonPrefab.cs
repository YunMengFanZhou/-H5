using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UI.SequentialSystem;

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
    private SequentialButtonManager sequenceOwner;

    // 全部代码按钮共享的显示控制器缓存：几十个按钮的初始化不再各跑一次
    // 全场景 FindAnyObjectByType（H5 首屏加载的确定性开销）。
    // Unity 的 == null 语义让场景卸载后的销毁引用自动判空 → 下次重查，天然自愈。
    private static ProgramDisplayController sharedDisplayController;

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
            button.onClick.AddListener(HandleButtonClick);
        }
    }

    // 受序列管理器控制时，由管理器统一执行说明更新；独立按钮仍能直接使用。
    public void SetSequenceOwner(SequentialButtonManager owner)
    {
        sequenceOwner = owner;
    }

    private void HandleButtonClick()
    {
        if (sequenceOwner != null && sequenceOwner.isActiveAndEnabled) return;
        OnButtonClicked();
    }

    private void OnDestroy()
    {
        if (button != null) button.onClick.RemoveListener(HandleButtonClick);
    }

    private void FindController()
    {
        if (displayController == null)
        {
            // 先用共享缓存；没有或已被销毁（场景卸载）才做一次全场景查找
            if (sharedDisplayController == null)
                sharedDisplayController = FindAnyObjectByType<ProgramDisplayController>();
            displayController = sharedDisplayController;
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
        if (string.IsNullOrEmpty(buttonCodeText) && labelTMP != null)
            buttonCodeText = labelTMP.text;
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
