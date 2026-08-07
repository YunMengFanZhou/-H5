using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 简易 Unity Toggle 图标切换脚本
/// </summary>
public class ToggleIconButton : MonoBehaviour
{
    [Header("图标设置")]
    public Sprite defaultIcon;
    public Sprite selectedIcon;

    private Image buttonImage;
    private bool isToggled;

    private void Awake()
    {
        buttonImage = GetComponent<Image>();
    }

    /// <summary>
    /// 切换按钮状态和图标
    /// </summary>
    public void Toggle()
    {
        isToggled = !isToggled;

        if (buttonImage != null)
        {
            buttonImage.sprite = isToggled ? selectedIcon : defaultIcon;
        }
    }
}