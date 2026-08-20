using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Unity Toggle Icon Button Script
/// Handles switching between multiple icons/sprites on a Button click.
/// </summary>
public class ToggleIconButton : MonoBehaviour
{
    [Header("UI Icons")]
    public Sprite defaultIcon;
    public Sprite selectedIcon;

    [Header("Mutual Exclusion")]
    [Tooltip("互斥的另一个按钮，选中当前按钮时会自动让该按钮取消选中")]
    public ToggleIconButton otherButton;

    [Header("UI References")]
    [Tooltip("The UI Image component whose sprite will be toggled. If left empty, will search on this GameObject.")]
    [SerializeField] private Image targetImage;

    public bool isSelected = false;

    private void Awake()
    {
        // Auto-get components if not assigned in Inspector
        if (targetImage == null)
        {
            targetImage = GetComponent<Image>();
        }
    }

    private void Start()
    {
        UpdateVisual();
    }

    /// <summary>
    /// 选中当前按钮，并通知互斥按钮恢复默认状态
    /// </summary>
    public void Toggle()
    {
        isSelected = true;
        UpdateVisual();

        // 互斥逻辑：取消另一个按钮的选中
        if (otherButton != null)
        {
            otherButton.Deselect();
        }
    }

    /// <summary>
    /// 取消选中状态（恢复默认图标）
    /// </summary>
    public void Deselect()
    {
        isSelected = false;
        UpdateVisual();
    }

    /// <summary>
    /// 取消选中状态（恢复默认图标）
    /// </summary>
    public void Select()
    {
        isSelected = true;
        UpdateVisual();
    }

    /// <summary>
    /// 根据当前状态刷新 UI 图标
    /// </summary>
    private void UpdateVisual()
    {
        if (targetImage != null)
        {
            Sprite activeSprite = isSelected ? selectedIcon : defaultIcon;
            if (activeSprite != null)
            {
                targetImage.sprite = activeSprite;
            }
        }
    }
}