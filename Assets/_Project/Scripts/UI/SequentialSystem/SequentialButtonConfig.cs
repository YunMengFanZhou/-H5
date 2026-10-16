using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

// ============================================================================
// SequentialButtonConfig —— 序列按钮系统的"数据契约"层（纯定义，无任何逻辑行为）
// ----------------------------------------------------------------------------
// 【本文件包含】
//   InspectorLabelAttribute —— Inspector 中文标签特性（配合 Editor 目录下的 Drawer）
//   OperationMode           —— 运行模式枚举（手动单步 / 自动运行）
//   SubButtonConfig         —— 单个子按钮（步骤）的全部配置
//   MainButtonGroup         —— 一道工序：主按钮 + 其下属的全部子按钮
//
// 【序列化方式】为什么用 [Serializable] 内联类而不是 ScriptableObject？
//   本项目的按钮树和场景绑定高度耦合（11 工序的按钮引用、动画引用全部指向
//   当前场景里的对象），内联序列化让配置直接存在场景/Prefab 里，所见即所得、
//   无需额外资产文件管理。代价是无法跨场景复用——对单场景教学 H5 是合理取舍。
//
// 【配置流向】SequentialButtonManager（大脑）读取本文件的配置驱动一切行为：
//   MainButtonGroup.subButtons → 按钮绑定 / 图标切换 / 动画播放 / 自动播放节奏
//   SubButtonConfig.GetTotalStepDuration() → 自动播放时每步的停留时长
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// 自定义 Inspector 字段中文标签显示属性
    /// </summary>
    /// <remarks>
    /// 用法：[InspectorLabel("中文标签")] 标注在序列化字段上；
    /// 实际的"改写标签"动作由 Editor 目录下 InspectorLabelDrawer 完成。
    /// 为什么特性放运行时程序集：它要被这里的运行时字段引用标注，
    /// 而 Drawer 只在编辑器里生效，两者必须分家。
    /// </remarks>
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
        // InspectorName：让枚举在 Inspector 下拉框里显示中文名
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
    /// <remarks>
    /// 一个实例 = 一个加工步骤。除了 UI 引用，还携带该步骤的完整"演示剧本"：
    /// 双 Animator 动画（演示图 + 剖面图）、播放时长测算、点击回调事件。
    /// </remarks>
    [Serializable]
    public class SubButtonConfig
    {
        [Header("基础 UI 组件 (Base UI Component)")]
        [InspectorLabel("子按钮 UI 组件")]
        [Tooltip("子按钮 UI 组件 (Button)")]
        public Button button;

        // ==================== 动画剧本（本步骤播放什么）====================
        // 双 Animator 设计：教学场景里每个步骤有"演示图"和"剖面图"两套模型，
        // 各有独立 Animator，需同时播放、且以较慢者为准计时。

        [Header("动画配置 (Animation Settings)")]
        [InspectorLabel("开启动画")]
        [Tooltip("点击时是否开启/播放对应的额外动画")]
        public bool enableAnimation = false;

        [InspectorLabel("目标 Animator")]
        [Tooltip("目标 Animator 组件 (可选，不填则默认不播放)")]
        public Animator targetAnimator;                 // 主动画：演示图（整机加工演示）

        [InspectorLabel("动画状态名称")]
        [Tooltip("播放动画的状态名称 (调用 Animator.Play)")]
        public string animStateName = "StateName";

        [InspectorLabel("动画 Clip")]
        [Tooltip("关联的 AnimationClip (用于精确获取动画时长，可选)")]
        public AnimationClip animationClip;              // 精确计时的首选依据（clip.length）

        [InspectorLabel("保底动画时长(秒)")]
        [Tooltip("若无 AnimationClip 时的保底动画时长（单位：秒）")]
        public float fallbackAnimDuration = 1.0f;         // 拿不到精确时长时的兜底值

        [Header("时间控制 (Timing Setup)")]
        [InspectorLabel("额外过渡延迟(秒)")]
        [Tooltip("动画播放结束后的额外过渡延迟时间（单位：秒）")]
        public float extraTransitionDelay = 0.5f;         // 动画播完后多停留一会再推进下一步

        [InspectorLabel("次级Animator")]
        [Tooltip("次级 Animator 组件 (可选，不填则默认不播放)")]
        public Animator secAnimator;                      // 次动画：剖面图（内部结构演示）

        [InspectorLabel("次级动画状态名称")]
        [Tooltip("播放次级动画的状态名称 (调用 Animator.Play)")]
        public string secAnimStateName = "SecStateName";

        [Header("点击反馈事件 (Click Event Callback)")]
        [InspectorLabel("点击回调事件 (On Clicked)")]
        [Tooltip("该特定子按钮被点击/激活时调用的事件回调")]
        public UnityEvent onClicked;                       // Inspector 里挂：切换剖面、播音效等

        // ==================== 子程序调用设置 ====================
        // 语义对照真实数控：特使子按钮按钮调用子程序（L 值就写在调用指令上，如 M98 P1001 L5），
        // 被标记为"子程序步骤"的连续一排按钮就是该调用的子程序体；
        // 一个工序里可以有多段子程序（多个 M98 各带各的 L 值），
        // 每段按自己代码的 L 值自动回头重播，每遍播各自的动画。

        [InspectorLabel("特殊子程序调用按钮")]
        [Tooltip("勾选后：本按钮被点击/执行时，会把所在工序的子程序循环计数器清零（对应调用特殊子程序，循环从头开始）")]
        public bool isSubroutineCall;

        [InspectorLabel("循环次数(L)")]
        [Tooltip("子程序体自动回头重播的总遍数，对应 M98 P____ L_ 中的 L 值。仅当本按钮被勾选为『子程序调用按钮』时生效；循环范围是本按钮之后最近的一段连续子程序步骤")]
        public int subroutineLoopCount = 1;   // L 值：跟着特殊调用按钮走，一个工序里可有多段不同 L 的子程序

        [InspectorLabel("特殊子程序步骤")]
        [Tooltip("勾选后：本按钮属于子程序体（特殊步骤），动画按循环计数器从下方列表中选取第 N 个")]
        public bool isSubroutineStep;

        [InspectorLabel("按遍数区分的动画列表")]
        [Tooltip("第 N 遍循环播放列表中第 N 个动画（超出数量时重复最后一个）。仅子程序步骤生效；列表为空时回退到上方基础动画字段")]
        public List<SubButtonLoopAnimation> loopAnimations = new List<SubButtonLoopAnimation>();

        /// <summary>
        /// 计算本步骤的"总停留时长"= 动画实际播放时长 + 额外过渡延迟。
        /// 自动播放协程用它决定每步等多久；下限 0.05 秒防止零时长步骤死循环。
        /// </summary>
        public float GetTotalStepDuration()
        {
            float animDuration = 0f;
            if (enableAnimation)
            {
                // 时长基准：优先用关联 Clip 的精确长度，否则用保底值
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
                // （两套动画同时播，只有等都播完才算这一步完成——所以取 Max）
                animDuration = Mathf.Max(GetAnimatorDuration(targetAnimator, animStateName, animDuration),
                    GetAnimatorDuration(secAnimator, secAnimStateName, animDuration));
            }

            return Mathf.Max(0.05f, animDuration + extraTransitionDelay);
        }

        /// <summary>
        /// 特殊子程序步骤的时长测算：按"当前是第几遍"选取 loopAnimations 中对应的动画条目测量。
        /// 无条目时回退到基础动画字段的时长（GetTotalStepDuration）。
        /// 与 GetTotalStepDuration 的另一处不同：配置了循环动画列表就视为启用动画，
        /// 不再要求同时勾选 enableAnimation（避免双开关的配置陷阱）。
        /// </summary>
        public float GetSubroutineStepDuration(int loopIndex)
        {
            if (loopAnimations == null || loopAnimations.Count == 0)
            {
                return GetTotalStepDuration();
            }

            var entry = loopAnimations[Mathf.Clamp(loopIndex, 0, loopAnimations.Count - 1)];
            float animDuration = 0f;
            // 时长基准：优先用关联 Clip 的精确长度，否则用保底值
            if (animationClip != null)
            {
                animDuration = animationClip.length;
            }
            else
            {
                animDuration = Mathf.Max(0f, fallbackAnimDuration);
            }
            // 主/次动画取较慢者（两套同时播，等最慢的）
            animDuration = Mathf.Max(GetAnimatorDuration(entry.targetAnimator, entry.animStateName, animDuration),
                GetAnimatorDuration(entry.secAnimator, entry.secAnimStateName, animDuration));

            return Mathf.Max(0.05f, animDuration + extraTransitionDelay);
        }

        /// <summary>
        /// 从运行中的 Animator 读取"当前状态的实际播放时长"（秒）。
        /// 比 clip.length 更准：它会扣除状态机上 5/10 倍加速的影响。
        /// 任何一步拿不到可靠数据都返回调用方给的 fallback，绝不阻塞自动流程。
        /// </summary>
        private static float GetAnimatorDuration(Animator animator, string stateName, float fallback)
        {
            // 三种直接回退：组件缺失 / 未激活 / 没挂控制器
            if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null)
                return fallback;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            // 当前播放的状态不是要测的那个（或长度无效）→ 没法测，回退
            if (!state.IsName(stateName) || state.length <= 0f) return fallback;
            // 综合播放速度 = 组件速度 × 状态速度 × 状态倍率（三层都可能被加速）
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
            // 首选方案：原始 Clip 长度 ÷ 综合速度 = 真实秒数（对加速/减速状态都成立）
            if (clipLength > 0f && speed > 0.0001f) return clipLength / speed;
            // Clip 信息拿不到时的次选：StateInfo.length 只除组件速度
            if (float.IsInfinity(state.length) || float.IsNaN(state.length)) return fallback;
            return animator.speed > 0.0001f ? state.length / animator.speed : fallback;
        }
    }

    /// <summary>
    /// 特殊子程序步骤"按执行遍数区分"的一个动画条目。
    /// 第 N 遍循环播放列表中第 N 个条目；每个条目独立配置主/次 Animator 与状态名，
    /// 从而实现"每走完一遍子程序，整排特殊步骤的动画全部切换"。
    /// </summary>
    [Serializable]
    public class SubButtonLoopAnimation
    {
        [InspectorLabel("目标 Animator")]
        [Tooltip("本遍循环播放的主 Animator（演示图），可选")]
        public Animator targetAnimator;

        [InspectorLabel("动画状态名称")]
        [Tooltip("本遍循环播放的状态名 (调用 Animator.Play)")]
        public string animStateName = "StateName";

        [InspectorLabel("次级Animator")]
        [Tooltip("本遍循环播放的次级 Animator（剖面图），可选")]
        public Animator secAnimator;

        [InspectorLabel("次级动画状态名称")]
        [Tooltip("本遍循环播放的次级状态名 (调用 Animator.Play)")]
        public string secAnimStateName = "SecStateName";
    }

    /// <summary>
    /// 主按钮分组配置
    /// </summary>
    /// <remarks>
    /// 一个实例 = 一道工序（如"钻中心孔""攻螺纹"）。
    /// 序列结构：mainButtonGroups[i].subButtons[j] = 第 i 道工序的第 j 个步骤。
    /// </remarks>
    [Serializable]
    public class MainButtonGroup
    {
        [Header("主按钮配置 (Main Button Setup)")]
        [InspectorLabel("主按钮 UI 组件")]
        [Tooltip("主按钮 UI 组件 (Button)")]
        public Button mainButton;                      // 顶部工序标签按钮

        [InspectorLabel("主按钮点击事件")]
        [Tooltip("主按钮被点击/激活时的反馈事件")]
        public UnityEvent onMainButtonClicked;           // 工序级事件：通常挂"切换演示面板/模型显隐"

        [Header("下属子按钮列表 (Sub Buttons List)")]
        [InspectorLabel("下属子按钮列表")]
        [Tooltip("该主按钮下属的子按钮（小按钮）配置列表")]
        public List<SubButtonConfig> subButtons = new List<SubButtonConfig>();   // 该工序的全部步骤，按执行顺序排列
    }
}
