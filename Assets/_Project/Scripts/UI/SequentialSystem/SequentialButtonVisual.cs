using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UI.SequentialSystem
{
    /// <summary>
    /// UI 按压与悬停视觉组件 (包含 Scale 为 0 的自动修复)
    /// </summary>
    public class SequentialButtonVisual : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private Button button;
        private Vector3 originalScale = Vector3.one;
        private float hoverFactor = 1.1f;
        private float clickFactor = 0.9f;
        private float duration = 0.1f;

        private Coroutine activeCoroutine;
        private bool isHovered = false;

        private void Awake()
        {
            button = GetComponent<Button>();
            EnsureValidScale();
        }

        private void OnEnable()
        {
            EnsureValidScale();
        }

        private void OnDisable()
        {
            ForceResetScale();
        }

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

        public void SetupAnimationParams(float hoverScale, float clickScale, float animDuration)
        {
            hoverFactor = hoverScale;
            clickFactor = clickScale;
            duration = animDuration;
            EnsureValidScale();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            isHovered = true;
            StartScaleAnimation(originalScale * hoverFactor);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            isHovered = false;
            if (button != null && !button.interactable) return;
            EnsureValidScale();
            StartScaleAnimation(originalScale);
        }

        public void PlayClickAnimation()
        {
            EnsureValidScale();
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ClickPunchRoutine());
        }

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

        private void StartScaleAnimation(Vector3 targetScale)
        {
            if (activeCoroutine != null) StopCoroutine(activeCoroutine);
            activeCoroutine = StartCoroutine(ScaleRoutine(targetScale, duration));
        }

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

            transform.localScale = targetScale;
            activeCoroutine = null;
        }

        private IEnumerator ClickPunchRoutine()
        {
            EnsureValidScale();
            Vector3 pressedScale = originalScale * clickFactor;
            float halfDuration = duration * 0.5f;

            Vector3 startScale = transform.localScale;
            float elapsed = 0f;
            while (elapsed < halfDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                transform.localScale = Vector3.Lerp(startScale, pressedScale, elapsed / halfDuration);
                yield return null;
            }
            transform.localScale = pressedScale;

            bool canInteract = button != null && button.interactable;
            Vector3 targetEndScale = (canInteract && isHovered) ? (originalScale * hoverFactor) : originalScale;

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
