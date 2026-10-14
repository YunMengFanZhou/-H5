using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// ============================================================================
// SequentialButtonVisual —— 单个按钮的悬停/按压视觉表现层（纯表现，不感知序列状态）
// ----------------------------------------------------------------------------
// 【职责边界】只管"这个按钮被悬停/按下时该怎么缩放"，完全不知道序列推进、
//   图标切换、顺序限制这些事——那些都是 SequentialButtonManager 的职责。
//
// 【挂载方式】不由人工添加：Manager 在 RegisterButton 时发现按钮身上没有
//   本组件就 AddComponent 动态挂载，并注入全局缩放参数
//   （SetupAnimationParams：悬停倍率 / 按压倍率 / 时长）。
//
// 【两类动画】
//   ScaleRoutine      —— 单向过渡到目标缩放（悬停进入/退出）
//   ClickPunchRoutine —— 两段式"按压回弹"：先缩到按压尺寸，再弹回
//                        （弹回悬停尺寸还是原始尺寸取决于鼠标是否还悬停着）
//
// 【两个关键设计】
//   * unscaledDeltaTime：用不受 timeScale 影响的时间轴——即使游戏暂停
//     （timeScale=0）按钮反馈也照常流畅，UI 动画的标准做法。
//   * Scale=0 自愈（EnsureValidScale）：历史 bug 中动画被状态机打成 0 后
//     按钮永久消失；本组件在 Awake/OnEnable/每次动画前都做检测复原。
//   * activeCoroutine 单例管理：任何新动画开始前先停掉正在播的，
//     保证同一时刻只有一个缩放协程在跑，动画互相打断而不叠加。
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// UI 按压与悬停视觉组件 (包含 Scale 为 0 的自动修复)
    /// </summary>
    public class SequentialButtonVisual : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private Button button;                       // 所属按钮（悬停/按压的可交互性检查用）
        private Vector3 originalScale = Vector3.one; // 本按钮的"正常"缩放基准（所有动画围绕它）
        private float hoverFactor = 1.1f;             // 悬停放大倍率（Manager 注入）
        private float clickFactor = 0.9f;            // 按压缩小倍率（Manager 注入）
        private float duration = 0.1f;                // 缩放过渡时长（Manager 注入）

        private Coroutine activeCoroutine;            // 当前正在播放的缩放协程（单例，新的顶掉旧的）
        private bool isHovered = false;               // 指针是否正悬停在本按钮上

        private void Awake()
        {
            // 缓存同物体上的 Button；本组件是 Manager 动态挂的，Button 一定先就位
            button = GetComponent<Button>();
            EnsureValidScale();
        }

        private void OnEnable()
        {
            // 反复显隐后兜底一次（隐藏期间 originalScale 可能被外力改坏）
            EnsureValidScale();
        }

        private void OnDisable()
        {
            // 禁用时立即复位：不能带着"半途的放大状态"变成禁用态
            ForceResetScale();
        }

        /// <summary>
        /// Scale=0 自愈：本体缩放或基准缩放接近 0（视为被动画/状态机打坏）时复原为 1。
        /// Manager 在注册、刷新外观、触发动画前都会调用它做防御。
        /// </summary>
        public void EnsureValidScale()
        {
            if (transform.localScale.sqrMagnitude < 0.001f)
            {
                transform.localScale = Vector3.one;
            }
            if (originalScale.sqrMagnitude < 0.001f)
            {
                originalScale = Vector3.one;
            }
        }

        /// <summary>
        /// 由 Manager 在注册按钮时注入全局缩放参数（来自 Manager 的 Inspector 配置）。
        /// </summary>
        public void SetupAnimationParams(float hoverScale, float clickScale, float animDuration)
        {
            hoverFactor = hoverScale;
            clickFactor = clickScale;
            duration = animDuration;
            EnsureValidScale();
        }

        // ==================== 悬停进出（IPointerEnter/ExitHandler）====================

        /// <summary>指针进入：放大到悬停尺寸（不可交互的按钮直接无视）</summary>
        public void OnPointerEnter(PointerEventData eventData)
        {
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            isHovered = true;
            StartScaleAnimation(originalScale * hoverFactor);
        }

        /// <summary>指针离开：缩回原始尺寸（同样只在可交互时响应）</summary>
        public void OnPointerExit(PointerEventData eventData)
        {
            isHovered = false;
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            StartScaleAnimation(originalScale);
        }

        // ==================== 程序化触发 ====================

        /// <summary>
        /// 播放"按压回弹"动画（两段式）。
        /// 自动播放模式下没人真的按按钮，Manager 每推进一步就调用它模拟按压手感。
        /// </summary>
        public void PlayClickAnimation()
        {
            EnsureValidScale();
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ClickPunchRoutine());
        }

        /// <summary>
        /// 立即停止动画并复位到原始缩放。
        /// Manager 在按钮被禁用/隐藏时调用，防止按钮带着放大状态"定格"。
        /// </summary>
        public void ForceResetScale()
        {
            if (activeCoroutine != null)
            {
                StopCoroutine(activeCoroutine);
                activeCoroutine = null;
            }
            isHovered = false;
            EnsureValidScale();
            transform.localScale = originalScale;
        }

        // ==================== 协程实现 ====================

        /// <summary>开始一段缩放过渡（先停掉在播的，保证动画"打断"而非"叠加"）</summary>
        private void StartScaleAnimation(Vector3 targetScale)
        {
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ScaleRoutine(targetScale, duration));
        }

        /// <summary>
        /// 单向缩放过渡协程：从当前缩放线性插值到目标缩放。
        /// unscaledDeltaTime 保证 timeScale=0（教学暂停）时反馈动画依然流畅。
        /// </summary>
        private IEnumerator ScaleRoutine(Vector3 targetScale, float animDuration)
        {
            Vector3 startScale = transform.localScale;
            float elapsed = 0f;

            while (elapsed < animDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / animDuration);
                transform.localScale = Vector3.Lerp(startScale, targetScale, t);
                yield return null;
            }

            transform.localScale = targetScale;   // 收尾精确落在目标值（插值可能差一丝）
            activeCoroutine = null;
        }

        /// <summary>
        /// 按压回弹协程（两段式）：
        ///   前半段：当前缩放 → 按压缩小的"凹陷"尺寸
        ///   后半段：凹陷尺寸 → 回弹目标
        /// 回弹目标的选择：指针还悬停着且可交互 → 回到悬停放大尺寸；
        /// 否则回到原始尺寸。这模拟了真实按钮"按完还停在上面"的手感。
        /// </summary>
        private IEnumerator ClickPunchRoutine()
        {
            EnsureValidScale();
            Vector3 pressedScale = originalScale * clickFactor;
            float halfDuration = duration * 0.5f;

            // —— 前半段：按下去 ——
            Vector3 startScale = transform.localScale;
            float elapsed = 0f;
            while (elapsed < halfDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                transform.localScale = Vector3.Lerp(startScale, pressedScale, elapsed / halfDuration);
                yield return null;
            }
            transform.localScale = pressedScale;

            // —— 决定回弹目标 ——
            bool canInteract = button != null && button.interactable;
            Vector3 targetEndScale = (canInteract && isHovered) ? (originalScale * hoverFactor) : originalScale;

            // —— 后半段：弹回来 ——
            elapsed = 0f;
            while (elapsed < halfDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                transform.localScale = Vector3.Lerp(pressedScale, targetEndScale, elapsed / halfDuration);
                yield return null;
            }
            transform.localScale = targetEndScale;
            activeCoroutine = null;
        }
    }
}
