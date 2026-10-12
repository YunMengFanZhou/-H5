using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TMPro;
using UI.SequentialSystem;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

// 仅在编辑器执行真实场景回归；测试中的配置和时间缩放随退出播放模式恢复。
[InitializeOnLoad]
public static class SequentialSceneRegression
{
    private const string PendingKey = "SequentialSceneRegression.Pending";
    private const string ScenePath = "Assets/_Project/Scenes/SampleScene.unity";
    private static readonly string ReportPath = Path.GetFullPath("Temp/SequentialSceneRegression.json");
    private static IEnumerator checks;
    private static Report report;
    private static double deadline;
    private static float originalTimeScale;

    [Serializable]
    private class Report
    {
        public bool passed;
        public List<string> checks = new List<string>();
        public List<string> errors = new List<string>();
    }

    static SequentialSceneRegression()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    [MenuItem("Tools/数控演示/运行场景回归检查")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
            throw new InvalidOperationException("请在编辑模式且编译完成后运行检查。");
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath || scene.isDirty)
            throw new InvalidOperationException("请先保存并打开 SampleScene，检查不会覆盖未保存的场景。");
        SessionState.SetBool(PendingKey, true);
        EditorApplication.EnterPlaymode();
    }

    // 自动化验证可创建此一次性标记并刷新脚本；普通编译不会启动检查。
    [UnityEditor.Callbacks.DidReloadScripts]
    private static void RunRequestedCheck()
    {
        const string requestPath = "Temp/RunSequentialSceneRegression.request";
        if (!File.Exists(requestPath)) return;
        File.Delete(requestPath);
        EditorApplication.delayCall += Run;
    }

    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(PendingKey, false))
        {
            SessionState.SetBool(PendingKey, false);
            report = new Report();
            originalTimeScale = Time.timeScale;
            deadline = EditorApplication.timeSinceStartup + 240;
            Application.logMessageReceived += CaptureError;
            checks = CheckScene();
            EditorApplication.update += Tick;
        }
        else if (state == PlayModeStateChange.ExitingPlayMode && checks != null)
            Finish(new InvalidOperationException("回归检查被提前停止。"));
    }

    private static void CaptureError(string message, string trace, LogType type)
    {
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            report.errors.Add(message + "\n" + trace);
    }

    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("场景回归超时。");
            if (!checks.MoveNext()) Finish(null);
        }
        catch (Exception error) { Finish(error); }
    }

    private static void Finish(Exception error)
    {
        EditorApplication.update -= Tick;
        Application.logMessageReceived -= CaptureError;
        checks = null;
        if (error != null) report.errors.Add(error.ToString());
        report.passed = report.errors.Count == 0;
        Time.timeScale = originalTimeScale;
        File.WriteAllText(ReportPath, JsonUtility.ToJson(report, true));
        Debug.Log($"[场景回归] {(report.passed ? "通过" : "失败")}：{report.checks.Count} 项；报告 {ReportPath}");
        if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static T Read<T>(object target, string field)
    {
        return (T)target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
    }

    private static IEnumerator CheckScene()
    {
        // 等所有启用对象完成 Start，以及首帧布局。
        int firstFrame = Time.frameCount;
        while (Time.frameCount < firstFrame + 3) yield return null;

        var manager = UnityEngine.Object.FindAnyObjectByType<SequentialButtonManager>();
        var display = UnityEngine.Object.FindAnyObjectByType<ProgramDisplayController>();
        Require(manager != null && display != null, "缺少流程管理器或说明框。");
        var groups = manager.GetMainButtonGroups();
        var tmp = Read<TMP_Text>(display, "displayTMP");
        Require(groups.Count == 11 && groups.Sum(g => g.subButtons.Count) == 86, "工序或步骤总数发生变化。");
        Require(manager.CurrentMainIndex == 0 && manager.CurrentSubIndex == -1 && !manager.IsAutoPlaying,
            "启动时未进入机床准备状态。");
        report.checks.Add("启动状态、11 工序 / 86 步骤及说明框引用");

        int completed = 0;
        int stepEvents = 0;
        int textChanges = 0;
        manager.onSequenceCompleted.AddListener(() => completed++);
        manager.onSubButtonCompleted.AddListener((m, s) => stepEvents++);
        Action<UnityEngine.Object> onTextChanged = obj => { if (obj == tmp) textChanges++; };
        TMPro_EventManager.TEXT_CHANGED_EVENT.Add(onTextChanged);

        try
        {
            for (int m = 0; m < groups.Count; m++)
            {
                Require(groups[m].mainButton != null && groups[m].mainButton.interactable, "工序按钮不可点击。");
                groups[m].mainButton.onClick.Invoke();
                Require(manager.CurrentMainIndex == m && manager.CurrentSubIndex == -1, "工序切换状态错误。");
                // 隐藏面板中实例化的按钮首次激活后需要完成 Start。
                int frame = Time.frameCount;
                while (Time.frameCount <= frame) yield return null;
                for (int s = 0; s < groups[m].subButtons.Count; s++)
                {
                    var config = groups[m].subButtons[s];
                    Require(config.button != null && config.button.gameObject.activeInHierarchy && config.button.interactable,
                        $"工序 {m} 步骤 {s} 未显示或不可点击。");
                    int oldEvents = stepEvents;
                    textChanges = 0;
                    config.button.onClick.Invoke();
                    Require(stepEvents == oldEvents + 1, "步骤执行事件重复或丢失。");
                    Require(textChanges == 1, $"工序 {m} 步骤 {s} 说明框更新 {textChanges} 次，应为 1 次。");
                    Require(manager.CurrentMainIndex == m && manager.CurrentSubIndex == s, "子步骤索引错误。");
                    Require(tmp.text == config.button.GetComponent<CodeButtonPrefab>().buttonCodeText, "说明文字与当前步骤不符。");
                    if (config.enableAnimation)
                    {
                        foreach (var animator in new[] { config.targetAnimator, config.secAnimator })
                        {
                            if (animator == null) continue;
                            string state = animator == config.targetAnimator ? config.animStateName : config.secAnimStateName;
                            Require(animator.isActiveAndEnabled && animator.GetCurrentAnimatorStateInfo(0).IsName(state),
                                $"工序 {m} 步骤 {s} 动画 {state} 未进入正确状态。");
                        }
                    }
                }
            }
            Require(completed == 1, "自由手动流程未恰好完成一次。");
            groups[10].subButtons[2].button.onClick.Invoke();
            Require(completed == 1, "重复点击末步重复触发完成事件。");
            groups[10].subButtons[1].button.onClick.Invoke();
            Require(groups[10].subButtons[1].enableAnimation, "G28 返回参考点动画未开启。");
            groups[10].subButtons[2].button.onClick.Invoke();
            Require(completed == 2, "回退后再完成未再次发出完成事件。");
            report.checks.Add("86 步手动遍历：面板可见、说明更新一次、步骤事件一次、双视图动画状态");
            report.checks.Add("自由手动完成、重复末步去重、回退后再次完成、G28 返回参考点");

            manager.ResetSequence();
            Require(manager.CurrentMainIndex == 0 && manager.CurrentSubIndex == -1, "重置未返回准备工序。");
            foreach (var rotator in UnityEngine.Object.FindObjectsByType<VisualUtils.SmoothAxisRotator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                Require(rotator.IsFullyStopped && Mathf.Abs(rotator.AccumulatedAngle) < 0.001f, "重置后仍有主轴旋转或残留角度。");
                var rotation = rotator.transform.localRotation;
                Require(Mathf.Abs(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w - 1f) < 0.01f,
                    "隐藏模型的初始旋转无效。");
            }
            report.checks.Add("重置恢复准备面板、模型和旋转状态");

            Time.timeScale = 20f;
            groups[1].mainButton.onClick.Invoke();
            groups[1].subButtons[16].button.onClick.Invoke();
            groups[1].subButtons[1].button.onClick.Invoke();
            manager.SwitchToAutoRunMode();
            Require(!groups[1].subButtons[2].button.interactable, "自动模式未禁用步骤按钮。");
            double timeout = EditorApplication.timeSinceStartup + 30;
            while (manager.CurrentSubIndex == 1 && manager.CurrentMainIndex == 1 && EditorApplication.timeSinceStartup < timeout)
                yield return null;
            Require(manager.CurrentMainIndex == 1 && manager.CurrentSubIndex == 2, "完成后回退再自动运行跳过当前工序。");
            manager.SwitchToManualMode();
            Require(!manager.IsAutoPlaying && groups[1].subButtons[2].button.interactable, "切回手动后协程或交互状态错误。");
            report.checks.Add("完成后回退接续自动运行、禁用按钮、切回手动停止推进");

            // 手动启动动作后立即切自动，确保剩余动作不会被下一步骤抢占。
            Time.timeScale = 1f;
            groups[1].mainButton.onClick.Invoke();
            groups[1].subButtons[0].button.onClick.Invoke();
            manager.SwitchToAutoRunMode();
            Require(manager.CurrentSubIndex == 0, "切自动立即覆盖当前手动动作。");
            Time.timeScale = 0f;
            int pausedFrame = Time.frameCount;
            while (Time.frameCount < pausedFrame + 3) yield return null;
            Require(manager.CurrentSubIndex == 0, "暂停时自动流程仍在推进。");
            manager.SwitchToManualMode();
            report.checks.Add("手动动作接续等待、时间暂停不跳步");

            manager.ResetSequence();
            Time.timeScale = 20f;
            var autoSteps = new List<string>();
            int autoMainEvents = 0;
            int previousMain = -1;
            SubButtonConfig previousStep = null;
            manager.onMainButtonChanged.AddListener(m => { if (manager.CurrentMode == OperationMode.AutoRun) autoMainEvents++; });
            manager.onSubButtonCompleted.AddListener((m, s) =>
            {
                if (manager.CurrentMode != OperationMode.AutoRun) return;
                autoSteps.Add(m + ":" + s);
                previousMain = m;
                previousStep = groups[m].subButtons[s];
            });
            // 步骤事件在下一动画 Play 之前执行；实际检查上一段动画是否已经播完。
            for (int m = 0; m < groups.Count; m++)
            {
                int mainIndex = m;
                for (int s = 0; s < groups[m].subButtons.Count; s++)
                {
                    int subIndex = s;
                    groups[m].subButtons[s].onClicked.AddListener(() =>
                    {
                        if (manager.CurrentMode != OperationMode.AutoRun || previousMain != mainIndex || previousStep == null || !previousStep.enableAnimation) return;
                        // M30 的持久化事件已经重绑定动画器，不能再读取上一状态。
                        if (mainIndex == 10 && subIndex == 2) return;
                        foreach (var animator in new[] { previousStep.targetAnimator, previousStep.secAnimator })
                        {
                            if (animator == null || !animator.isActiveAndEnabled) continue;
                            var state = animator.GetCurrentAnimatorStateInfo(0);
                            string expectedState = animator == previousStep.targetAnimator ? previousStep.animStateName : previousStep.secAnimStateName;
                            // 攻丝动画完成后自动过渡到持续旋转状态；其进度不能当作加工段进度。
                            if (state.IsName(expectedState + "_spin") && !animator.IsInTransition(0)) continue;
                            if (!state.IsName(expectedState) || state.normalizedTime < 0.99f || animator.IsInTransition(0))
                                report.errors.Add($"自动步骤 {mainIndex}:{subIndex} 提前切换，上一动画进度 {state.normalizedTime}");
                        }
                    });
                }
            }
            int completionBaseline = completed;
            manager.SwitchToAutoRunMode();
            timeout = EditorApplication.timeSinceStartup + 150;
            while (manager.IsAutoPlaying && EditorApplication.timeSinceStartup < timeout) yield return null;
            Require(!manager.IsAutoPlaying && manager.CurrentMode == OperationMode.ManualStep, "全自动未结束或未切回手动。");
            var expected = groups.SelectMany((g, m) => g.subButtons.Select((sub, s) => m + ":" + s)).ToList();
            Require(autoSteps.SequenceEqual(expected), "全自动步骤丢失、重复或顺序错误：" + string.Join(",", autoSteps));
            Require(completed == completionBaseline + 1, "全自动完成回调不是一次。");
            Require(autoMainEvents == 10, "已初始化的准备工序重复执行或工序切换事件丢失。");
            report.checks.Add("全自动 86 步顺序遍历、完成回调一次、末尾自动切回手动");
            report.checks.Add("工序初始化去重、两套动画播放完成后再推进");

            manager.SwitchToAutoRunMode();
            Require(manager.CurrentMainIndex == 0 && manager.CurrentSubIndex == -1 && manager.IsAutoPlaying,
                "完成后再次自动运行未从头开始。");
            manager.ResetSequence();
            Require(manager.CurrentMainIndex == 0 && manager.IsAutoPlaying, "自动运行中重置未重新开始。");
            manager.SwitchToManualMode();
            manager.ResetSequence();
            report.checks.Add("完成后重新运行、自动运行中重置");

            // 同一真实场景验证受限顺序模式，配置仅在播放期间改动。
            typeof(SequentialButtonManager).GetField("allowFreeClickInManual", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(manager, false);
            manager.ResetSequence();
            Require(groups[0].subButtons[0].button.interactable && !groups[0].subButtons[1].button.interactable,
                "顺序模式未正确限制后续步骤。");
            foreach (var sub in groups[0].subButtons) sub.button.onClick.Invoke();
            Require(groups[1].mainButton.interactable && !groups[2].mainButton.interactable, "完成工序后未只解锁下一工序。");
            groups[1].mainButton.onClick.Invoke();
            Require(manager.CurrentMainIndex == 1 && groups[1].subButtons[0].button.interactable, "顺序模式下一工序无法执行。");
            report.checks.Add("受限顺序模式逐步解锁和工序解锁");
        }
        finally { TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(onTextChanged); }
    }
}
