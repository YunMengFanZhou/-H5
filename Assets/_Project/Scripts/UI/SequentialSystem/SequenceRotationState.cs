using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using VisualUtils;

namespace UI.SequentialSystem
{
    /// <summary>
    /// 根据流程中的主轴控制事件，计算手动定位点应有的转速和启停状态。
    /// 只解释 SmoothAxisRotator 的控制命令，不 Invoke 历史 UnityEvent，避免重放其他事件。
    /// </summary>
    internal sealed class SequenceRotationState
    {
        private struct Motion
        {
            public float speed;
            public bool rotating;
        }

        // 保存第一次定位前的基准，回点时不能把后面步骤的转速当作初始转速。
        private readonly Dictionary<SmoothAxisRotator, Motion> initial = new Dictionary<SmoothAxisRotator, Motion>();

        /// <summary>在工序事件修改主轴之前，捕获所有关联旋转器的初始状态。</summary>
        internal void Capture(List<MainButtonGroup> groups, SubroutineController controller)
        {
            var animators = new HashSet<Animator>();
            foreach (var group in groups)
            {
                if (group == null) continue;
                CaptureEvent(group.onMainButtonClicked);
                if (group.subButtons == null) continue;
                foreach (var step in group.subButtons)
                {
                    if (step == null) continue;
                    if (step.targetAnimator != null) animators.Add(step.targetAnimator);
                    if (step.secAnimator != null) animators.Add(step.secAnimator);
                    CaptureEvent(step.onClicked);
                }
            }
            if (controller != null)
            {
                controller.CollectAnimators(animators);
                foreach (var definition in controller.Subroutines)
                    if (definition?.stepAssignments != null)
                        foreach (var assignment in definition.stepAssignments)
                            if (assignment?.passEntries != null)
                                foreach (var entry in assignment.passEntries)
                                    if (entry != null) CaptureEvent(entry.onPassEvent);
            }
            foreach (var animator in animators)
                if (animator != null)
                    foreach (var rotator in animator.GetComponentsInChildren<SmoothAxisRotator>(true)) Capture(rotator);
        }

        private void CaptureEvent(UnityEvent evt)
        {
            if (evt == null) return;
            for (int i = 0; i < evt.GetPersistentEventCount(); i++)
                Capture(evt.GetPersistentTarget(i) as SmoothAxisRotator);
        }

        private void Capture(SmoothAxisRotator rotator)
        {
            if (rotator != null && !initial.ContainsKey(rotator))
                initial.Add(rotator, new Motion { speed = rotator.TargetSpeed, rotating = rotator.IsRotating });
        }

        /// <summary>
        /// mainIndex 为目标模块；stepIndex=-1 表示模块起点，其他值表示执行该步骤后的主轴状态。
        /// 当前模块标题的显隐/停转事件已经由 Manager 执行，此处按流程位置纠正转速。
        /// </summary>
        internal void Restore(List<MainButtonGroup> groups, SubroutineController controller, int mainIndex, int stepIndex = -1)
        {
            var states = new Dictionary<SmoothAxisRotator, Motion>(initial);
            for (int m = 0; m < mainIndex; m++) EvaluateGroup(groups[m], controller, states, null, null, true);
            if (stepIndex >= 0 && mainIndex >= 0 && mainIndex < groups.Count)
            {
                var group = groups[mainIndex];
                if (group?.subButtons != null && stepIndex < group.subButtons.Count)
                {
                    var target = group.subButtons[stepIndex]?.button;
                    var selectedCall = controller != null && controller.IsStepButton(target) ? controller.CurrentCallButton : null;
                    EvaluateGroup(group, controller, states, target, selectedCall, false);
                }
            }
            foreach (var pair in states)
                if (pair.Key != null) pair.Key.RestoreMotionState(pair.Value.speed, pair.Value.rotating);
        }

        private static void EvaluateGroup(MainButtonGroup group, SubroutineController controller,
            Dictionary<SmoothAxisRotator, Motion> states, UnityEngine.UI.Button stop, UnityEngine.UI.Button selectedCall, bool includeMain)
        {
            if (group == null) return;
            if (includeMain) EvaluateEvent(group.onMainButtonClicked, states);
            if (group.subButtons == null) return;
            foreach (var config in group.subButtons)
            {
                if (config?.button == null) continue;
                var definition = controller != null ? controller.DefinitionOf(config.button) : null;
                if (definition != null)
                {
                    EvaluateEvent(config.onClicked, states);
                    if (config.button == stop) return; // 点击调用只装载，不执行本遍步骤。
                    if (definition.stepAssignments != null)
                        foreach (var assignment in definition.stepAssignments)
                        {
                            if (assignment?.stepButton == null) continue;
                            foreach (var baseStep in group.subButtons)
                                if (baseStep != null && baseStep.button == assignment.stepButton)
                                { EvaluateEvent(baseStep.onClicked, states); break; }
                            if (assignment.passEntries != null)
                                foreach (var entry in assignment.passEntries)
                                    if (entry != null) EvaluateEvent(entry.onPassEvent, states);
                            if (config.button == selectedCall && assignment.stepButton == stop) return;
                        }
                    if (config.button == selectedCall) return;
                    continue;
                }
                if (controller != null && controller.IsAnyStepButton(config.button)) continue;
                EvaluateEvent(config.onClicked, states);
                if (config.button == stop) return;
            }
        }

        // 通过 Unity 自己的 JSON 序列化读取静态 float/bool 参数；对象引用仍由公开 API 获取。
        [Serializable] private class EventData { public Calls m_PersistentCalls; }
        [Serializable] private class Calls { public Call[] m_Calls; }
        [Serializable] private class Call { public int m_Mode; public Arguments m_Arguments; }
        [Serializable] private class Arguments { public float m_FloatArgument; public bool m_BoolArgument; }

        private static void EvaluateEvent(UnityEvent evt, Dictionary<SmoothAxisRotator, Motion> states)
        {
            if (evt == null) return;
            EventData data = null;
            for (int i = 0; i < evt.GetPersistentEventCount(); i++)
            {
                if (evt.GetPersistentListenerState(i) == UnityEventCallState.Off) continue;
                var rotator = evt.GetPersistentTarget(i) as SmoothAxisRotator;
                if (rotator == null || !states.TryGetValue(rotator, out var state)) continue;
                switch (evt.GetPersistentMethodName(i))
                {
                    case nameof(SmoothAxisRotator.StartRotation): state.rotating = true; break;
                    case nameof(SmoothAxisRotator.StopRotation):
                    case nameof(SmoothAxisRotator.StopImmediately):
                    case nameof(SmoothAxisRotator.ResetRotation): state.rotating = false; break;
                    case nameof(SmoothAxisRotator.ToggleRotation): state.rotating = !state.rotating; break;
                    case nameof(SmoothAxisRotator.SetTargetSpeed):
                    case "set_TargetSpeed":
                    case nameof(SmoothAxisRotator.SetRotating):
                        if (data == null) data = JsonUtility.FromJson<EventData>(JsonUtility.ToJson(evt));
                        var calls = data?.m_PersistentCalls?.m_Calls;
                        if (calls == null || i >= calls.Length || calls[i]?.m_Arguments == null) break;
                        // Unity 持久事件模式：4=float，6=bool。UnityEvent 本身无动态参数。
                        if (calls[i].m_Mode == 4) state.speed = calls[i].m_Arguments.m_FloatArgument;
                        if (calls[i].m_Mode == 6) state.rotating = calls[i].m_Arguments.m_BoolArgument;
                        break;
                }
                states[rotator] = state;
            }
        }
    }
}
