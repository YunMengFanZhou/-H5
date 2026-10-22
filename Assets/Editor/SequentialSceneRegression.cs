using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TMPro;
using UI.SequentialSystem;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// 仅在编辑器执行真实场景回归；测试中的配置和时间缩放随退出播放模式恢复。
[InitializeOnLoad]
public static class SequentialSceneRegression
{
    private const string PendingKey = "SequentialSceneRegression.Pending";
    private const string ScenePath = "Assets/_Project/Scenes/SampleScene.unity";
    private const string BatchKey = "SequentialSceneRegression.Batch";
    private static readonly string ReportPath = Path.GetFullPath("Temp/SequentialSceneRegression.json");
    private static IEnumerator checks;
    private static Report report;
    private static double deadline;
    private static float originalTimeScale;
    private static float originalMaximumDeltaTime;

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

    // 隔离项目中的命令行检查，完成后通过退出码报告结果。
    public static void RunBatch()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("此入口仅用于命令行检查。");
        EditorSceneManager.OpenScene(ScenePath);
        SessionState.SetBool(BatchKey, true);
        Run();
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
            originalMaximumDeltaTime = Time.maximumDeltaTime;
            // 后台批量检查的帧间隔更长，避免默认时间步上限抵消测试加速。
            if (Application.isBatchMode) Time.maximumDeltaTime = 2f;
            deadline = EditorApplication.timeSinceStartup + 240;
            Application.logMessageReceived += CaptureError;
            checks = CheckScene();
            EditorApplication.update += Tick;
        }
        else if (state == PlayModeStateChange.ExitingPlayMode && checks != null)
            Finish(new InvalidOperationException("回归检查被提前停止。"));
        else if (state == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(BatchKey, false))
        {
            SessionState.SetBool(BatchKey, false);
            EditorApplication.Exit(SessionState.GetInt(BatchKey + ".ExitCode", 1));
        }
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
            if (Application.isBatchMode) EditorApplication.QueuePlayerLoopUpdate();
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
        SessionState.SetInt(BatchKey + ".ExitCode", report.passed ? 0 : 1);
        Time.timeScale = originalTimeScale;
        Time.maximumDeltaTime = originalMaximumDeltaTime;
        File.WriteAllText(ReportPath, JsonUtility.ToJson(report, true));
        if (Application.isBatchMode)
        {
            Directory.CreateDirectory("Builds");
            File.WriteAllText("Builds/SequentialSceneRegression.json", JsonUtility.ToJson(report, true));
        }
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
        var subroutine = UnityEngine.Object.FindAnyObjectByType<SubroutineController>();
        Require(manager != null && display != null, "缺少流程管理器或说明框。");
        var groups = manager.GetMainButtonGroups();
        var tmp = Read<TMP_Text>(display, "displayTMP");
        Require(groups.Count == 4 && groups.Sum(g => g.subButtons.Count) == 54, "工序或步骤总数发生变化（应为 4 工序 / 54 步，含两个循环组入口步骤）。");
        Require(manager.CurrentMainIndex == 0 && manager.CurrentSubIndex == -1 && !manager.IsAutoPlaying,
            "启动时未进入机床准备状态。");
        report.checks.Add("启动状态、4 工序 / 54 步骤及说明框引用");

        var viewController = UnityEngine.Object.FindAnyObjectByType<AdaptiveRenderTextureController>();
        if (viewController != null)
        {
            var views = Read<List<AdaptiveRenderTextureController.View>>(viewController, "views");
            Require(views.Count == 2, "自适应双视图配置缺失。");
            foreach (var view in views)
            {
                Require(view.runtimeTexture != null && view.runtimeTexture.IsCreated(), "运行时视图纹理未创建。");
                Require(view.runtimeTexture.width <= view.maximumWidth && view.runtimeTexture.height > 0, "视图尺寸超出上限。");
                Require(view.image.texture == view.runtimeTexture && view.camera.targetTexture == view.runtimeTexture, "相机和 UI 纹理不同步。");
                float sourceRatio = (float)view.originalCameraTexture.width / view.originalCameraTexture.height;
                Require(Mathf.Abs((float)view.runtimeTexture.width / view.runtimeTexture.height - sourceRatio) < 0.01f, "视图比例发生变化。");
                bool imageEnabled = view.image.enabled;
                view.image.enabled = false;
                firstFrame = Time.frameCount;
                while (Time.frameCount < firstFrame + 3) yield return null;
                Require(!view.camera.enabled, "隐藏视图后相机仍在渲染。");
                view.image.enabled = imageEnabled;
                firstFrame = Time.frameCount;
                while (Time.frameCount < firstFrame + 3) yield return null;
                Require(view.camera.enabled == view.originalCameraEnabled, "恢复视图后相机状态错误。");
            }
            var originals = views.Select(view => view.originalCameraTexture).ToArray();
            var owned = views.Select(view => view.runtimeTexture).ToArray();
            viewController.enabled = false;
            for (int i = 0; i < views.Count; i++)
                Require(views[i].camera.targetTexture == originals[i] && views[i].image.texture == originals[i] && views[i].runtimeTexture == null,
                    "禁用组件后未恢复原始视图资源。");
            firstFrame = Time.frameCount;
            while (Time.frameCount < firstFrame + 3) yield return null;
            Require(owned.All(texture => texture == null), "运行时纹理未释放。");
            viewController.enabled = true;
            firstFrame = Time.frameCount;
            while (Time.frameCount < firstFrame + 3) yield return null;
            Require(views.All(view => view.runtimeTexture != null && view.runtimeTexture.IsCreated()), "重新启用后未恢复渲染。");
            report.checks.Add("双视图尺寸上限、比例、隐藏相机暂停、资源释放及重新启用");

            var allTexts = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TMP_Text>(true)).ToArray();
            var allButtons = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<CodeButtonPrefab>(true)).ToArray();
            string allCharacters = string.Concat(allTexts.Select(text => text.text)) + string.Concat(allButtons.Select(button => button.buttonCodeText));
            allCharacters = new string(allCharacters.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)
                && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Distinct().ToArray());
            var fonts = allTexts.Select(text => text.font).Where(font => font != null && font.name.EndsWith("-Teaching")).Distinct().ToArray();
            Require(fonts.Length == 2, "精简字体未正确绑定场景。");
            foreach (var font in fonts)
            {
                Require(font.atlasPopulationMode == AtlasPopulationMode.Static && font.sourceFontFile == null, "精简字体仍依赖运行时源字体。");
                Require(font.HasCharacters(allCharacters, out uint[] missing, true, false), "精简字体缺少字符：" + string.Join(",", missing ?? Array.Empty<uint>()));
            }
            var originalNoto = UnityEditor.AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/_Project/Art/Fonts/NotoSansSC-Regular SDF.asset");
            var subsetNoto = fonts.First(font => font.name == "Noto-Teaching");
            originalNoto.ReadFontAssetDefinition();
            foreach (var character in subsetNoto.characterTable)
                Require(originalNoto.characterLookupTable.TryGetValue(character.unicode, out var originalCharacter)
                    && originalCharacter.glyph.metrics.Equals(character.glyph.metrics) && originalCharacter.scale == character.scale,
                    "Noto 字形度量或字符缩放发生变化。");
            report.checks.Add("全部界面和程序字符覆盖、静态字体无源文件依赖、Noto 字形度量保持");
        }

        int completed = 0;
        int stepEvents = 0;
        manager.onSequenceCompleted.AddListener(() => completed++);
        manager.onSubButtonCompleted.AddListener((m, s) => stepEvents++);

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
                    int oldUpdates = display.UpdateCount;
                    config.button.onClick.Invoke();
                    Require(stepEvents == oldEvents + 1, "步骤执行事件重复或丢失。");
                    int updates = display.UpdateCount - oldUpdates;
                    Require(updates == 1, $"工序 {m} 步骤 {s} 说明框更新 {updates} 次，应为 1 次。");
                    Require(manager.CurrentMainIndex == m && manager.CurrentSubIndex == s, "子步骤索引错误。");
                    Require(tmp.text == config.button.GetComponent<CodeButtonPrefab>().buttonCodeText, "说明文字与当前步骤不符。");
                    // 子程序步骤按钮的动画来自装载遍的分配表（passEntries），不是自身基础配置——跳过基础动画断言
                    bool isSubStep = subroutine != null && subroutine.IsAnyStepButton(config.button);
                    if (config.enableAnimation && !isSubStep)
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
            groups[3].subButtons[1].button.onClick.Invoke();
            Require(completed == 1, "重复点击末步重复触发完成事件。");
            groups[3].subButtons[0].button.onClick.Invoke();
            Require(groups[3].subButtons[0].enableAnimation, "G28 返回参考点动画未开启。");
            float referenceDuration = groups[3].subButtons[0].GetTotalStepDuration();
            Require(referenceDuration > 0f && !float.IsInfinity(referenceDuration) && !float.IsNaN(referenceDuration),
                "零速度剖面状态导致 G28 等待时长无限或无效。");
            groups[3].subButtons[1].button.onClick.Invoke();
            Require(completed == 2, "回退后再完成未再次发出完成事件。");
            report.checks.Add("54 步手动遍历：面板可见、说明更新一次、步骤事件一次、双视图动画状态");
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
            groups[1].subButtons[8].button.onClick.Invoke();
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
            manager.onMainButtonChanged.AddListener(m =>
            {
                if (manager.CurrentMode != OperationMode.AutoRun) return;
                autoMainEvents++;
                if (Application.isBatchMode) Debug.Log($"[自动回归] 进入工序 {m}，帧 {Time.frameCount}，模拟时间 {Time.time:F1}");
            });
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
                        if (mainIndex == 3 && subIndex == 1) return;
                        // 子程序步骤按钮的动画来自装载遍的分配表，不是自身基础配置——跳过
                        if (subroutine != null && subroutine.IsAnyStepButton(previousStep.button)) return;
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
            Require(!manager.IsAutoPlaying && manager.CurrentMode == OperationMode.ManualStep,
                $"全自动未结束或未切回手动：工序 {manager.CurrentMainIndex}，步骤 {manager.CurrentSubIndex}，已完成 {autoSteps.Count}/54 步，剩余等待 {Read<float>(manager, "remainingStepDuration"):F2} 秒。");
            // 期望序列按链式推进规则生成（不能简单平铺：子程序按钮每遍重播）：
            //   调用按钮 → 其分配表全部子程序步骤 → 同组下一个调用（重复上述）；
            //   组播完 → 跳到最后一次调用的下一序列步。
            var flat = new List<(int m, int s, Button btn)>();
            for (int fm = 0; fm < groups.Count; fm++)
                for (int fs = 0; fs < groups[fm].subButtons.Count; fs++)
                    flat.Add((fm, fs, groups[fm].subButtons[fs]?.button));
            int FlatIndexOf(Button btn)
            {
                for (int i = 0; i < flat.Count; i++)
                    if (flat[i].btn == btn) return i;
                return -1;
            }
            var expected = new List<string>();
            var defs = subroutine.Subroutines;
            for (int pos2 = 0; pos2 < flat.Count;)
            {
                var cur = flat[pos2];
                expected.Add(cur.m + ":" + cur.s);
                if (cur.btn != null && subroutine.IsCallButton(cur.btn))
                {
                    // 该遍的全部子程序步骤（按分配表顺序）
                    var def = subroutine.DefinitionOf(cur.btn);
                    if (def?.stepAssignments != null)
                    {
                        foreach (var asg in def.stepAssignments)
                        {
                            if (asg?.stepButton == null) continue;
                            int stepIdx = FlatIndexOf(asg.stepButton);
                            if (stepIdx >= 0) expected.Add(flat[stepIdx].m + ":" + flat[stepIdx].s);
                        }
                    }
                    // 同组下一个调用（复刻 AdvancePass 的查找口径，只读不改状态）
                    Button nextCall = null;
                    var parent = cur.btn.transform.parent;
                    for (int di = defs.IndexOf(def) + 1; di < defs.Count; di++)
                    {
                        var d = defs[di];
                        if (d?.callButton == null) continue;
                        if (d.callButton.transform.parent == parent) nextCall = d.callButton;
                        break;
                    }
                    int curIdx = FlatIndexOf(cur.btn);
                    int nextPos = nextCall != null ? FlatIndexOf(nextCall) : curIdx + 1;
                    if (nextPos > curIdx) pos2 = nextPos; else pos2++;   // 防御倒退
                }
                else pos2++;
            }
            Require(autoSteps.SequenceEqual(expected), "全自动步骤丢失、重复或顺序错误：" + string.Join(",", autoSteps));
            Require(completed == completionBaseline + 1, "全自动完成回调不是一次。");
            Require(autoMainEvents == 3, "已初始化的准备工序重复执行或工序切换事件丢失。");
            report.checks.Add("全自动 54 步顺序遍历、完成回调一次、末尾自动切回手动");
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
    }
}
