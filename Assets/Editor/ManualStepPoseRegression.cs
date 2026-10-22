using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UI.SequentialSystem;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>在独立预览场景检查手动步骤姿态，不修改用户的场景、Prefab 或动画资产。</summary>
public static class ManualStepPoseRegression
{
    private const string RequestPath = "Temp/RunManualStepPoseRegression.request";
    private const string ReportPath = "Temp/ManualStepPoseRegression.json";

    [Serializable]
    private class Report
    {
        public bool passed;
        public List<string> checks = new List<string>();
        public string error;
    }

    [UnityEditor.Callbacks.DidReloadScripts]
    private static void OnReload()
    {
        if (!File.Exists(RequestPath)) return;
        File.Delete(RequestPath);
        EditorApplication.delayCall += Run;
    }

    [MenuItem("Tools/数控演示/检查手动步骤姿态")]
    public static void Run()
    {
        var report = new Report();
        Scene preview = default;
        var assets = new List<UnityEngine.Object>();
        try
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请先退出播放模式后执行姿态检查。");
            preview = EditorSceneManager.NewPreviewScene();
            var root = new GameObject("Manual pose regression") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(root, preview);
            var manager = root.AddComponent<SequentialButtonManager>();
            var controller = root.AddComponent<SubroutineController>();
            typeof(SequentialButtonManager).GetField("subroutineController", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(manager, controller);

            var machine = new AnimatorController();
            assets.Add(machine);
            machine.AddLayer("Base Layer");
            assets.Add(machine.layers[0].stateMachine);
            AddState(machine, assets, "D", "m_LocalPosition.x", 0, 10);
            AddState(machine, assets, "E", "m_LocalPosition.y", 0, 20);
            AddState(machine, assets, "D2", "m_LocalPosition.x", 10, 30);
            var primary = MakeAnimator(root.transform, machine, "Primary");
            var secondary = MakeAnimator(root.transform, machine, "Secondary");
            var d = MakeButton(root.transform, "D");
            var e = MakeButton(root.transform, "E");
            var group = new MainButtonGroup();
            group.subButtons.Add(Config(d, primary, secondary, "D"));
            group.subButtons.Add(Config(e, primary, secondary, "E"));
            manager.GetMainButtonGroups().Add(group);

            // D、E 分别控制不同节点，检验稀疏动画之间的姿态保留。
            // Unity 会将同一 Transform 的 xyz 位置曲线作为一组采样，不能当作独立绑定测试。
            Play(primary, "D", 0.4f);
            Play(secondary, "D", 0.4f);
            Require(Mathf.Abs(primary.transform.GetChild(0).localPosition.x - 4f) < 0.01f, "测试动画未正确初始化。");
            Restore(manager, group, 1);
            AssertPosition(primary, 10, 0);
            AssertPosition(secondary, 10, 0);
            Play(primary, "E", 0f);
            Play(secondary, "E", 0f);
            AssertPosition(primary, 10, 0);
            AssertPosition(secondary, 10, 0);
            report.checks.Add("D 播到 40% 切 E：双视图先到 D 结束姿态，再开始 E");

            Play(primary, "E", 0.8f);
            Restore(manager, group, 0);
            Play(primary, "D", 0f);
            AssertPosition(primary, 0, 0);
            report.checks.Add("从 E 回点第一步 D：不残留后续动画修改的 y");

            var firstCall = MakeButton(root.transform, "First call");
            var secondCall = MakeButton(root.transform, "Second call");
            var first = Definition(firstCall, d, e, primary, secondary, "D");
            var second = Definition(secondCall, d, e, primary, secondary, "D2");
            int historicalEvents = 0;
            first.stepAssignments[0].passEntries[0].onPassEvent.AddListener(() => historicalEvents++);
            controller.Subroutines.Add(first);
            controller.Subroutines.Add(second);
            controller.BuildIndex();
            group.subButtons.Clear();
            group.subButtons.Add(new SubButtonConfig { button = firstCall });
            group.subButtons.Add(Config(d, primary, secondary, "D"));
            group.subButtons.Add(Config(e, primary, secondary, "E"));
            group.subButtons.Add(new SubButtonConfig { button = secondCall });
            controller.HandleCallButton(secondCall, out _);
            Restore(manager, group, 2);
            Play(primary, "E", 0f);
            Play(secondary, "E", 0f);
            AssertPosition(primary, 30, 0);
            AssertPosition(secondary, 30, 0);
            Require(historicalEvents == 0, "还原姿态不应补触发历史事件。");
            report.checks.Add("第二次调用跳到 E：使用本遍 D2，并且不触发历史事件");

            // 点击第二次调用本身时，应该回到第一次调用完成后的姿态，而不是第二遍结尾。
            Restore(manager, group, 3);
            AssertPosition(primary, 10, 20);
            AssertPosition(secondary, 10, 20);
            Require(primary.speed == 0f && secondary.speed == 0f, "装载调用后应冻结复位姿态。");
            report.checks.Add("重新装载第二次调用：双视图回到第一遍结束姿态并冻结");

            controller.HandleCallButton(firstCall, out _);
            Restore(manager, group, 0);
            AssertPosition(primary, 0, 0);
            AssertPosition(secondary, 0, 0);
            Require(historicalEvents == 0, "调用复位不应补触发历史事件。");
            report.checks.Add("点击第一次调用：立即清除上一遍动画残留，不用再点子程序步骤");
            Restore(manager, group, 1);
            Play(primary, "D", 0f);
            AssertPosition(primary, 0, 0);
            report.checks.Add("切回第一次调用的首步：清除第二遍留下的模型姿态");

            var oldOnly = MakeAnimator(root.transform, machine, "Old call only");
            second.stepAssignments[0].passEntries.Add(new SubButtonLoopAnimation {
                targetAnimator = oldOnly, animStateName = "Base Layer.D2" });
            Play(oldOnly, "D2", 0.4f);
            typeof(SequentialButtonManager).GetMethod("RestoreManualPose", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(manager, new object[] { group, 0, second });
            AssertPosition(oldOnly, 0, 0);
            Require(oldOnly.speed == 0f, "旧调用独有动画器应停止播放。");
            report.checks.Add("旧调用独有动画器也会复位并冻结，避免切换后继续运动");

            // 标题恢复前置工序完成姿态；用不同首帧/末帧区分两种定位语义。
            var spindle = primary.transform.Find("Model").gameObject.AddComponent<VisualUtils.SmoothAxisRotator>();
            var topSpindle = secondary.transform.Find("Model").gameObject.AddComponent<VisualUtils.SmoothAxisRotator>();
            var preparation = new MainButtonGroup();
            preparation.subButtons.Add(Config(MakeButton(root.transform, "Preparation D"), primary, secondary, "D2"));
            int oldStepEvents = 0;
            preparation.subButtons[0].onClicked = new UnityEvent();
            preparation.subButtons[0].onClicked.AddListener(() => oldStepEvents++);
            foreach (var rotator in new[] { spindle, topSpindle })
            {
                UnityEditor.Events.UnityEventTools.AddFloatPersistentListener(preparation.subButtons[0].onClicked, rotator.SetTargetSpeed, 240f);
                UnityEditor.Events.UnityEventTools.AddPersistentListener(preparation.subButtons[0].onClicked, rotator.StartRotation);
            }
            group.onMainButtonClicked = new UnityEvent();
            group.subButtons[1].onClicked = new UnityEvent();
            foreach (var rotator in new[] { spindle, topSpindle })
            {
                UnityEditor.Events.UnityEventTools.AddPersistentListener(group.onMainButtonClicked, rotator.StopRotation);
                UnityEditor.Events.UnityEventTools.AddFloatPersistentListener(group.subButtons[1].onClicked, rotator.SetTargetSpeed, 360f);
                UnityEditor.Events.UnityEventTools.AddPersistentListener(group.subButtons[1].onClicked, rotator.StartRotation);
            }
            var ending = new MainButtonGroup();
            ending.subButtons.Add(Config(MakeButton(root.transform, "Ending D"), primary, secondary, "D2"));
            ending.subButtons[0].onClicked = new UnityEvent();
            foreach (var rotator in new[] { spindle, topSpindle })
                UnityEditor.Events.UnityEventTools.AddPersistentListener(ending.subButtons[0].onClicked, rotator.StopRotation);
            manager.GetMainButtonGroups().Clear();
            manager.GetMainButtonGroups().Add(preparation);
            manager.GetMainButtonGroups().Add(group);
            manager.GetMainButtonGroups().Add(ending);
            var activateMain = typeof(SequentialButtonManager).GetMethod("ExecuteMainButtonStep", BindingFlags.Instance | BindingFlags.NonPublic);
            activateMain.Invoke(manager, new object[] { 1 });
            AssertPosition(primary, 30, 0);
            AssertPosition(secondary, 30, 0);
            report.checks.Add("点第二主标题：恢复前一工序结束姿态，不被本模块首帧覆盖");
            Require(spindle.TargetSpeed == 240f && spindle.IsRotating && topSpindle.CurrentSpeed == 240f,
                "第二模块应承接前面 240 度/秒的启转状态，不能被标题停转回调覆盖。");
            report.checks.Add("模块起点的双视图转速与启停按前面流程命令恢复");
            Require(manager.CurrentMainIndex == 1 && manager.CurrentSubIndex == -1, "主标题定位不应推进步骤。");

            activateMain.Invoke(manager, new object[] { 2 });
            AssertPosition(primary, 30, 20);
            AssertPosition(secondary, 30, 20);
            Require(oldStepEvents == 0 && historicalEvents == 0, "主标题补姿态不能重放历史事件。");
            Require(spindle.TargetSpeed == 360f && spindle.IsRotating && topSpindle.CurrentSpeed == 360f,
                "第三模块应承接前面子程序中的 360 度/秒命令。");
            report.checks.Add("点第三主标题：前一工序最后一遍调用的结束姿态与转速正确还原");

            typeof(SequentialButtonManager).GetMethod("ExecuteSubButtonStep", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(manager, new object[] { 2, 0 });
            Require(!spindle.IsRotating && spindle.CurrentSpeed == 0f && !topSpindle.IsRotating,
                "手动定位停转步骤时必须清除上一工步的转动惯性。");
            report.checks.Add("手动停转步骤同步还原主轴状态，不残留后续或之前的惯性");

            activateMain.Invoke(manager, new object[] { 2 });
            AssertPosition(primary, 30, 20);
            AssertPosition(secondary, 30, 20);
            Require(spindle.TargetSpeed == 360f && spindle.IsRotating && historicalEvents == 0 && oldStepEvents == 0,
                "本工序执行后重点击标题，应回到前置完成状态，且不重放历史事件。");
            report.checks.Add("同一主标题再次点击：撤销本模块姿态并还原前置完成状态及转速");

            activateMain.Invoke(manager, new object[] { 0 });
            AssertPosition(primary, 10, 0);
            AssertPosition(secondary, 10, 0);
            Require(!spindle.IsRotating && spindle.TargetSpeed == 90f && topSpindle.CurrentSpeed == 0f,
                "回到首模块不应残留后面设置的转速或启转状态。");
            report.checks.Add("回点第一主标题：清除后续姿态并恢复初始帧");

            // 本遍 Toggle 事件只能影响最终状态一次，不能因还原顺序而再次翻转。
            foreach (var rotator in new[] { spindle, topSpindle })
                UnityEditor.Events.UnityEventTools.AddPersistentListener(second.stepAssignments[0].passEntries[0].onPassEvent, rotator.ToggleRotation);
            activateMain.Invoke(manager, new object[] { 1 });
            var activateStep = typeof(SequentialButtonManager).GetMethod("ExecuteSubButtonStep", BindingFlags.Instance | BindingFlags.NonPublic);
            activateStep.Invoke(manager, new object[] { 1, 3 });
            activateStep.Invoke(manager, new object[] { 1, 1 });
            Require(spindle.TargetSpeed == 360f && !spindle.IsRotating && !topSpindle.IsRotating,
                "本遍 ToggleRotation 不应在定位还原后再次翻转。");
            report.checks.Add("本遍启停翻转事件与转速定位顺序正确，不重复翻转最终状态");

            typeof(SequentialButtonManager).GetField("currentMode", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(manager, OperationMode.AutoRun);
            activateMain.Invoke(manager, new object[] { 2 });
            Require(Mathf.Abs(primary.transform.Find("Model").localPosition.x - 10f) < 0.01f,
                "自动模式应保留原来的新工序首帧初始化。");
            report.checks.Add("自动模式主标题激活保持原来的首帧逻辑");

            // 循环入口应恢复完整前置流程，不残留后续动画，也不重放历史事件。
            typeof(SequentialButtonManager).GetField("currentMode", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(manager, OperationMode.ManualStep);
            var groups = root.AddComponent<SubroutineGroupController>();
            typeof(SequentialButtonManager).GetField("subroutineGroupController", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(manager, groups);
            var l5 = MakeButton(root.transform, "L5 entry");
            var l3 = MakeButton(root.transform, "L3 entry");
            var l5Root = new GameObject("L5 calls"); l5Root.transform.SetParent(root.transform);
            var l3Root = new GameObject("L3 calls"); l3Root.transform.SetParent(root.transform);
            typeof(SubroutineGroupController).GetField("groups", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(groups, new List<SubroutineGroup> {
                    new SubroutineGroup { entryButton = l5, callGroupRoot = l5Root },
                    new SubroutineGroup { entryButton = l3, callGroupRoot = l3Root } });
            var entryGroup = new MainButtonGroup();
            var reference = Config(MakeButton(root.transform, "Entry reference D"), primary, secondary, "D");
            reference.enableAnimation = false; // 入口检查点允许配置不直接播放的参考动画。
            entryGroup.subButtons.Add(reference);
            entryGroup.subButtons.Add(new SubButtonConfig { button = l5 });
            entryGroup.subButtons.Add(new SubButtonConfig { button = secondCall });
            entryGroup.subButtons.Add(Config(d, primary, secondary, "D2"));
            entryGroup.subButtons.Add(Config(e, primary, secondary, "E"));
            entryGroup.subButtons.Add(new SubButtonConfig { button = l3 });
            manager.GetMainButtonGroups().Clear();
            manager.GetMainButtonGroups().Add(entryGroup);
            Play(primary, "E", 1f); Play(secondary, "E", 1f);
            activateStep.Invoke(manager, new object[] { 0, 1 });
            AssertPosition(primary, 10, 0); AssertPosition(secondary, 10, 0);
            Require(primary.speed == 0f && secondary.speed == 0f, "L5 检查点应冻结。");
            report.checks.Add("点击 L5：清理后续残留，恢复前一步参考动画的结束姿态");
            activateStep.Invoke(manager, new object[] { 0, 5 });
            AssertPosition(primary, 30, 20); AssertPosition(secondary, 30, 20);
            Require(historicalEvents == 0 && oldStepEvents == 0, "入口定位不能触发历史事件。");
            report.checks.Add("点击 L3：展开前置调用全部步骤，双视图定位到最后一遍结束姿态");
            activateStep.Invoke(manager, new object[] { 0, 1 });
            AssertPosition(primary, 10, 0); AssertPosition(secondary, 10, 0);
            Require(l5Root.activeSelf && !l3Root.activeSelf, "回点 L5 时循环组展开关系应保持正确。");
            report.checks.Add("从 L3 回点 L5：清除后续调用姿态，组展开与复位同时正确");
            report.passed = true;
        }
        catch (Exception error) { report.error = error.ToString(); }
        finally
        {
            if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
            for (int i = assets.Count - 1; i >= 0; i--)
                if (assets[i] != null) UnityEngine.Object.DestroyImmediate(assets[i]);
            File.WriteAllText(ReportPath, JsonUtility.ToJson(report, true));
        }
        if (report.passed) Debug.Log($"[手动姿态回归] {report.checks.Count} 项检查通过。");
        else Debug.LogError("[手动姿态回归] " + report.error);
    }

    private static void AddState(AnimatorController controller, List<UnityEngine.Object> assets,
        string name, string property, float from, float to)
    {
        var clip = new AnimationClip { name = name, frameRate = 30 };
        clip.SetCurve(name == "E" ? "ModelY" : "Model", typeof(Transform), property, AnimationCurve.Linear(0, from, 1, to));
        var state = controller.layers[0].stateMachine.AddState(name);
        state.motion = clip;
        state.writeDefaultValues = false;
        assets.Add(clip);
        assets.Add(state);
    }

    private static Animator MakeAnimator(Transform parent, AnimatorController controller, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent);
        new GameObject("Model").transform.SetParent(go.transform);
        new GameObject("ModelY").transform.SetParent(go.transform);
        var animator = go.AddComponent<Animator>();
        animator.runtimeAnimatorController = controller;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.Rebind();
        animator.Update(0);
        return animator;
    }

    private static Button MakeButton(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Button));
        go.transform.SetParent(parent);
        return go.GetComponent<Button>();
    }

    private static SubButtonConfig Config(Button button, Animator primary, Animator secondary, string state)
        => new SubButtonConfig { button = button, enableAnimation = true, targetAnimator = primary,
            secAnimator = secondary, animStateName = "Base Layer." + state, secAnimStateName = "Base Layer." + state };

    private static SubroutineDefinition Definition(Button call, Button d, Button e, Animator primary, Animator secondary, string dState)
    {
        var definition = new SubroutineDefinition { callButton = call };
        foreach (var pair in new[] { new KeyValuePair<Button, string>(d, dState), new KeyValuePair<Button, string>(e, "E") })
            definition.stepAssignments.Add(new SubroutineStepAssignment { stepButton = pair.Key,
                passEntries = new List<SubButtonLoopAnimation> { new SubButtonLoopAnimation {
                    targetAnimator = primary, secAnimator = secondary, animStateName = "Base Layer." + pair.Value,
                    secAnimStateName = "Base Layer." + pair.Value, onPassEvent = new UnityEvent() } } });
        return definition;
    }

    private static void Restore(SequentialButtonManager manager, MainButtonGroup group, int index)
        => typeof(SequentialButtonManager).GetMethod("RestoreManualStepStartPose", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(manager, new object[] { group, index });

    private static void Play(Animator animator, string state, float time)
    {
        animator.speed = 0;
        animator.Play("Base Layer." + state, 0, time);
        animator.Update(0);
    }

    private static void AssertPosition(Animator animator, float x, float y)
    {
        float actualX = animator.transform.Find("Model").localPosition.x;
        float actualY = animator.transform.Find("ModelY").localPosition.y;
        Require(Mathf.Abs(actualX - x) < 0.01f && Mathf.Abs(actualY - y) < 0.01f,
            $"{animator.name} 姿态应为 ({x}, {y})，实际为 ({actualX}, {actualY})。");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
