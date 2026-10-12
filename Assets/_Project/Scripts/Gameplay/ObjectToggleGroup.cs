using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 按钮与 GameObject 的一对一映射数据结构
/// </summary>
[Serializable]
public class ButtonTargetPair
{
    [Tooltip("触发显示/隐藏逻辑的 UI 按钮")]
    public Button button;

    [Tooltip("点击该按钮时需要显示的 GameObject")]
    public GameObject targetObject;
}

/// <summary>
/// 互斥物体切换控制器：点击指定按钮时仅显示对应的 GameObject，隐藏其他所有 GameObject。
/// 不会对按钮本身进行任何修改。
/// </summary>
public class ObjectToggleGroup : MonoBehaviour
{
    [Header("配置绑定列表")]
    [Tooltip("请在此处添加所有【按钮 - 目标物体】的配对信息")]
    [SerializeField]
    private List<ButtonTargetPair> togglePairs = new List<ButtonTargetPair>();

    [Header("初始显示设置")]
    [Tooltip("是否在游戏启动时自动执行一次初始显示状态")]
    [SerializeField]
    private bool initializeOnStart = true;

    [Tooltip("启动时默认显示的物体索引（从 0 开始；若设为 -1 则默认全部隐藏）")]
    [SerializeField]
    private int defaultSelectedIndex = 0;

    private readonly Dictionary<Button, UnityEngine.Events.UnityAction> listeners =
        new Dictionary<Button, UnityEngine.Events.UnityAction>();

    private void Start()
    {
        // 动态为每个配置好的按钮绑定点击监听器
        for (int i = 0; i < togglePairs.Count; i++)
        {
            int index = i; // 闭包变量捕获，确保 lambda 表达式绑定正确的索引

            if (togglePairs[index] == null) continue;
            if (togglePairs[index].button != null)
            {
                var button = togglePairs[index].button;
                if (listeners.ContainsKey(button)) continue;
                UnityEngine.Events.UnityAction listener = () => OnButtonClicked(index);
                listeners.Add(button, listener);
                button.onClick.AddListener(listener);
            }
            else
            {
                Debug.LogWarning($"[ObjectToggleGroup] 索引 {index} 处的 Button 未赋值！", this);
            }
        }

        // 启动时初始化显示状态
        if (initializeOnStart)
        {
            SelectIndex(defaultSelectedIndex);
        }
    }

    /// <summary>
    /// 按钮点击回调函数
    /// </summary>
    /// <param name="selectedIndex">被点击按钮对应的索引</param>
    private void OnButtonClicked(int selectedIndex)
    {
        SelectIndex(selectedIndex);
    }

    /// <summary>
    /// 核心逻辑：根据传入索引显示对应的 GameObject，隐藏其他所有 GameObject
    /// </summary>
    /// <param name="indexToActivate">需要激活显示的物体索引，若传入 -1 则全部隐藏</param>
    public void SelectIndex(int indexToActivate)
    {
        for (int i = 0; i < togglePairs.Count; i++)
        {
            GameObject target = togglePairs[i]?.targetObject;

            if (target != null)
            {
                // 仅当当前遍历的索引与被选中的索引相等时设为 active，其余全部设为 inactive
                bool shouldBeActive = (i == indexToActivate);
                target.SetActive(shouldBeActive);
            }
        }
    }

    /// <summary>
    /// 隐藏列表中管理的全部 GameObject
    /// </summary>
    public void HideAll()
    {
        SelectIndex(-1);
    }

    /// <summary>
    /// 通过 GameObject 引用直接触发切换（便于从其他脚本或系统调用）
    /// </summary>
    /// <param name="target">要显示的 GameObject</param>
    public void SelectByGameObject(GameObject target)
    {
        for (int i = 0; i < togglePairs.Count; i++)
        {
            if (togglePairs[i] != null && togglePairs[i].targetObject == target)
            {
                SelectIndex(i);
                return;
            }
        }
    }

    private void OnDestroy()
    {
        // 移除注册的监听事件，防止对象销毁后的空引用警告
        foreach (var pair in listeners)
        {
            if (pair.Key != null) pair.Key.onClick.RemoveListener(pair.Value);
        }
        listeners.Clear();
    }
}
