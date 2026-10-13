using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace UI.SequentialSystem
{
    /// <summary>
    /// 自定义 Inspector 字段中文标签显示属性
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class InspectorLabelAttribute : PropertyAttribute
    {
        public string label;
        public InspectorLabelAttribute(string label)
        {
            this.label = label;
        }
    }

    /// <summary>
    /// 按钮系统的操作模式
    /// </summary>
    public enum OperationMode
    {
        [InspectorName("手动单步模式 (Manual Step)")]
        [Tooltip("手动单步模式：允许自由点击任意步骤或顺序点击")]
        ManualStep,

        [InspectorName("自动运行模式 (Auto Run)")]
        [Tooltip("自动运行模式：按步骤过渡时间自动顺序推进")]
        AutoRun
    }

    /// <summary>
    /// 子按钮独立配置类（动画、过渡时间与事件）
    /// </summary>
    [Serializable]
    public class SubButtonConfig
    {
        [Header("基础 UI 组件 (Base UI Component)")]
        [InspectorLabel("子按钮 UI 组件")]
        [Tooltip("子按钮 UI 组件 (Button)")]
        public Button button;

        [Header("动画配置 (Animation Settings)")]
        [InspectorLabel("开启动画")]
        [Tooltip("点击时是否开启/播放对应的额外动画")]
        public bool enableAnimation = false;

        [InspectorLabel("目标 Animator")]
        [Tooltip("目标 Animator 组件 (可选，不填则默认不播放)")]
        public Animator targetAnimator;

        [InspectorLabel("动画状态名称")]
        [Tooltip("播放动画的状态名称 (调用 Animator.Play)")]
        public string animStateName = "StateName";

        [InspectorLabel("动画 Clip")]
        [Tooltip("关联的 AnimationClip (用于精确获取动画时长，可选)")]
        public AnimationClip animationClip;

        [InspectorLabel("保底动画时长(秒)")]
        [Tooltip("若无 AnimationClip 时的保底动画时长（单位：秒）")]
        public float fallbackAnimDuration = 1.0f;

        [Header("时间控制 (Timing Setup)")]
        [InspectorLabel("额外过渡延迟(秒)")]
        [Tooltip("动画播放结束后的额外过渡延迟时间（单位：秒）")]
        public float extraTransitionDelay = 0.5f;

        [InspectorLabel("次级Animator")]
        [Tooltip("次级 Animator 组件 (可选，不填则默认不播放)")]
        public Animator secAnimator;

        [InspectorLabel("次级动画状态名称")]
        [Tooltip("播放次级动画的状态名称 (调用 Animator.Play)")]
        public string secAnimStateName = "SecStateName";

        [Header("点击反馈事件 (Click Event Callback)")]
        [InspectorLabel("点击回调事件 (On Clicked)")]
        [Tooltip("该特定子按钮被点击/激活时调用的事件回调")]
        public UnityEvent onClicked;

        public float GetTotalStepDuration()
        {
            float animDuration = 0f;
            if (enableAnimation)
            {
                if (animationClip != null)
                {
                    animDuration = animationClip.length;
                }
                else
                {
                    animDuration = Mathf.Max(0f, fallbackAnimDuration);
                }
                // 场景中的部分动画状态设有 5/10 倍速度；使用实际播放时长，
                // 并等待演示图、剖面图两者中较慢的一套。
                animDuration = Mathf.Max(GetAnimatorDuration(targetAnimator, animStateName, animDuration),
                    GetAnimatorDuration(secAnimator, secAnimStateName, animDuration));
            }

            return Mathf.Max(0.05f, animDuration + extraTransitionDelay);
        }

        private static float GetAnimatorDuration(Animator animator, string stateName, float fallback)
        {
            if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null)
                return fallback;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (!state.IsName(stateName) || state.length <= 0f) return fallback;
            float speed = Mathf.Abs(animator.speed * state.speed * state.speedMultiplier);
            // 零速度状态用于保持静态剖面姿态，其 StateInfo.length 可能为 Infinity。
            // 使用配置时长，避免自动流程进入无限等待。
            if (speed <= 0.0001f) return fallback;
            // StateInfo.length 已受状态速度影响，不能再按状态速度除一次。
            // 使用当前原始 Clip 长度计算，避免加速状态被二次缩短。
            var clips = animator.GetCurrentAnimatorClipInfo(0);
            float clipLength = 0f;
            foreach (var clip in clips)
                if (clip.clip != null) clipLength = Mathf.Max(clipLength, clip.clip.length);
            if (clipLength > 0f && speed > 0.0001f) return clipLength / speed;
            if (float.IsInfinity(state.length) || float.IsNaN(state.length)) return fallback;
            return animator.speed > 0.0001f ? state.length / animator.speed : fallback;
        }
    }

    /// <summary>
    /// 主按钮分组配置
    /// </summary>
    [Serializable]
    public class MainButtonGroup
    {
        [Header("主按钮配置 (Main Button Setup)")]
        [InspectorLabel("主按钮 UI 组件")]
        [Tooltip("主按钮 UI 组件 (Button)")]
        public Button mainButton;

        [InspectorLabel("主按钮点击事件")]
        [Tooltip("主按钮被点击/激活时的反馈事件")]
        public UnityEvent onMainButtonClicked;

        [Header("下属子按钮列表 (Sub Buttons List)")]
        [InspectorLabel("下属子按钮列表")]
        [Tooltip("该主按钮下属的子按钮（小按钮）配置列表")]
        public List<SubButtonConfig> subButtons = new List<SubButtonConfig>();
    }
}
