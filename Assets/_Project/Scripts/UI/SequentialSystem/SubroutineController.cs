using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

// ============================================================================
// SubroutineController —— 特殊子按钮（子程序调用）控制器
// ----------------------------------------------------------------------------
// 【模型】场景里的每个"调用按钮"（第一次调用/第二次调用/…）= 子程序的一次调用（一遍）：
//   * 每个调用按钮携带"这一遍"的动画分配表：点它 → 把这一遍的动画赋给
//     子程序代码下的预设步骤按钮（并显示节点清单）
//   * 同一循环组（调用按钮同父容器，如"调用按钮(循环5)"里的五个）链式相连：
//     序列走完一遍子程序按钮 → 自动跳到下一个调用按钮 → 装载下一遍 → 再走一遍
//     → … → 最后一个调用按钮播完 → 序列自然继续（循环组结束）
//   * 循环次数 = 同组调用按钮的个数（不需要单独的 L 值字段）
//
// 【与 Manager 的分工】
//   Manager：序列推进/游标/图标解锁/自动播放协程（在钩子点调用本组件）
//   本组件：当前遍的动画解析、调用按钮反应、显示隐藏、链式推进
//   本组件未挂载时子程序功能整体关闭，普通步骤完全不受影响。
// ============================================================================

namespace UI.SequentialSystem
{
    /// <summary>
    /// 一遍动画条目：一个 Animator 组合 + 该遍的事件。
    /// （一个步骤的一遍调用可以有多条 = 同时播多组动画/触发多个事件）
    /// </summary>
    [Serializable]
    public class SubButtonLoopAnimation
    {
        [InspectorLabel("目标 Animator")]
        [Tooltip("本遍播放的主 Animator（演示图），可选")]
        public Animator targetAnimator;

        [InspectorLabel("动画状态名称")]
        [Tooltip("本遍播放的状态名 (调用 Animator.Play)")]
        public string animStateName = "StateName";

        [InspectorLabel("次级Animator")]
        [Tooltip("本遍播放的次级 Animator（剖面图），可选")]
        public Animator secAnimator;

        [InspectorLabel("次级动画状态名称")]
        [Tooltip("本遍播放的次级状态名 (调用 Animator.Play)")]
        public string secAnimStateName = "SecStateName";

        [InspectorLabel("本轮事件")]
        [Tooltip("本轮执行到本步骤时触发（与该轮动画同帧）。挂：节点显隐/位置变换、模型切换等按轮数区分的变化")]
        public UnityEvent onPassEvent;
    }

    /// <summary>调用按钮 → 某个预设步骤按钮的本遍动画分配</summary>
    [Serializable]
    public class SubroutineStepAssignment
    {
        [InspectorLabel("步骤按钮")]
        [Tooltip("子程序里预设好的步骤按钮（如『子程序代码』下的按钮）")]
        public Button stepButton;

        [InspectorLabel("本遍动画与事件")]
        [Tooltip("本遍调用时该按钮播放的动画/触发的事件（通常一条；多条则全部播放，时长取最长）")]
        public List<SubButtonLoopAnimation> passEntries = new List<SubButtonLoopAnimation>();
    }

    public enum SubroutinePlaybackMode
    {
        [InspectorName("逐步执行")]
        StepByStep = 0,
        [InspectorName("集体高亮")]
        HighlightTogether = 1
    }

    /// <summary>一个调用按钮的定义 = 子程序的"第 N 次调用"（携带该遍的动画分配）</summary>
    [Serializable]
    public class SubroutineDefinition
    {
        [InspectorLabel("调用按钮")]
        [Tooltip("这一遍的调用按钮（如『第一次调用』）——点击它 = 调用一次子程序")]
        public Button callButton;

        [InspectorLabel("直接调用一次")]
        [Tooltip("在主程序中直接绑定 M98 按钮。点击后展开子程序，执行完返回这条 M98 后面的主程序指令。")]
        public bool directCall;

        [InspectorLabel("执行方式")]
        [Tooltip("逐步执行：每行依次高亮。集体高亮：点击调用后整组高亮，按分配顺序播完动画才完成这次调用。")]
        public SubroutinePlaybackMode playbackMode;

        [InspectorLabel("点击时显示的节点")]
        [Tooltip("点击本调用按钮时显示的节点（如『子程序代码』整块容器）。初始/复位时它们是隐藏的")]
        public List<GameObject> showOnCallNodes = new List<GameObject>();

        [InspectorLabel("本轮动画分配")]
        [Tooltip("本轮调用时，各预设步骤按钮要播放的动画与触发的事件")]
        public List<SubroutineStepAssignment> stepAssignments = new List<SubroutineStepAssignment>();
    }

    /// <summary>特殊子按钮（子程序调用）控制器</summary>
    [DisallowMultipleComponent]
    public class SubroutineController : MonoBehaviour
    {
        [Header("子程序调用序列 (Call Sequence)")]
        [InspectorLabel("调用按钮配置列表")]
        [Tooltip("每个条目 = 一次调用（调用按钮 + 该遍的动画分配）。同一循环组的调用按钮按顺序排列（链式推进：走完一遍自动到下一个调用按钮）")]
        [SerializeField] private List<SubroutineDefinition> subroutines = new List<SubroutineDefinition>();

        /// <summary>配置出口（编辑器工具用）</summary>
        public List<SubroutineDefinition> Subroutines => subroutines;

        // —— 运行时状态 ——
        private SubroutineDefinition currentDef;   // 当前生效的调用（最后点击的调用按钮）
        private readonly Dictionary<Button, SubroutineDefinition> callMap = new Dictionary<Button, SubroutineDefinition>();
        private bool indexBuilt;

        private void Awake() => BuildIndex();

        /// <summary>构建"调用按钮 → 定义"索引（配置变化后可手动重建）</summary>
        public void BuildIndex()
        {
            callMap.Clear();
            foreach (var def in subroutines)
                if (def != null && def.callButton != null) callMap[def.callButton] = def;
            indexBuilt = true;
        }

        private void EnsureIndex()
        {
            if (!indexBuilt) BuildIndex();
        }

        // ============================ 查询 ============================

        /// <summary>该按钮是否是某个调用按钮</summary>
        public bool IsCallButton(Button btn) { EnsureIndex(); return btn != null && callMap.ContainsKey(btn); }

        /// <summary>该按钮是否属于"当前生效的调用"（还没点过任何调用按钮时都不是）</summary>
        public bool IsStepButton(Button btn)
        {
            if (currentDef == null || btn == null) return false;
            foreach (var a in currentDef.stepAssignments)
                if (a != null && a.stepButton == btn) return true;
            return false;
        }

        /// <summary>
        /// 该按钮是否是"任何一个"子程序定义的步骤按钮（静态判定，不依赖当前装载）。
        /// 回归检查用它区分子程序步骤按钮：其动画来自装载遍的分配表（passEntries）
        /// 而非自身的基础动画配置——基础动画断言需跳过它们。
        /// </summary>
        public bool IsAnyStepButton(Button btn)
        {
            if (btn == null) return false;
            foreach (var def in subroutines)
            {
                if (def?.stepAssignments == null) continue;
                foreach (var a in def.stepAssignments)
                    if (a != null && a.stepButton == btn) return true;
            }
            return false;
        }
        
        /// <summary>当前生效的调用按钮（还没点过任何调用按钮时为 null）</summary>
        public Button CurrentCallButton => currentDef?.callButton;

        internal SubroutineDefinition CurrentDefinition => currentDef;

        /// <summary>
        /// 该按钮是否是"当前装载那一遍"的最后一个步骤（链式推进的换遍判定）。
        /// AdvancePass 对"中途步骤"和"组播完的最后一步"都返回 null——本方法用于
        /// 区分这两种情况（Manager 据此决定自然 +1 还是跳到最后一次调用的下一步）。
        /// </summary>
        public bool IsLastStepOfCurrentCall(Button stepBtn)
        {
            if (currentDef == null) return false;
            Button last = null;
            foreach (var a in currentDef.stepAssignments)
                if (a != null && a.stepButton != null) last = a.stepButton;
            return stepBtn != null && stepBtn == last;
        }

        /// <summary>按调用按钮反查它的定义（不是调用按钮/未配置时返回 null）</summary>
        public SubroutineDefinition DefinitionOf(Button callBtn)
        {
            EnsureIndex();
            return callBtn != null && callMap.TryGetValue(callBtn, out var def) ? def : null;
        }
        
        /// <summary>当前是第几次调用（同循环组内 1 基序号；无当前调用返回 0）</summary>
        public int GetCurrentCallOrdinal()
        {
            if (currentDef == null) return 0;
            if (currentDef.directCall) return 1;
            var parent = currentDef.callButton != null ? currentDef.callButton.transform.parent : null;
            int ordinal = 0;
            foreach (var def in subroutines)
            {
                if (def?.callButton == null || def.directCall) continue;
                if (def.callButton.transform.parent != parent) continue; 
                ordinal++;
                if (def == currentDef) return ordinal;
            }
            return 0;
        }

        /// <summary>当前循环组共有几次调用（如"循环5"返回 5；无当前调用返回 0）</summary>
        public int GetCurrentLoopTotal()
        {
            if (currentDef == null) return 0;
            if (currentDef.directCall) return 1;
            var parent = currentDef.callButton != null ? currentDef.callButton.transform.parent : null;
            int total = 0;
            foreach (var def in subroutines)
            {
                if (def?.callButton == null || def.directCall) continue;
                if (def.callButton.transform.parent == parent) total++;
            }
            return total;
        }

        // ============================ 点击调用按钮 ============================

        /// <summary>
        /// 点击调用按钮的统一处理（三条规则）：
        ///   ① 点"当前已展开"的调用按钮 → 折叠（隐藏其节点），返回 false（调用方取消高亮）
        ///   ② 点"同循环组"（调用按钮同父容器）的其他调用按钮 → 装载该遍动画+块挪过去，返回 true
        ///      （链式推进：走完一遍到下一个调用按钮时必须装载下一遍，不能折叠）
        ///   ③ 点"跨循环组"的调用按钮：其节点已显示 → 折叠返回 false；隐藏着 → 展开+装载返回 true
        /// firstStep = 展开路径下本遍分配表的第一个步骤按钮（序列跳回去走这一遍）。
        /// </summary>
        public bool HandleCallButton(Button callBtn, out Button firstStep)
        {
            EnsureIndex();
            firstStep = null;
            if (callBtn == null || !callMap.TryGetValue(callBtn, out var def)) return false;

            bool sameGroupAsCurrent = currentDef != null && !currentDef.directCall && currentDef.callButton != null
                && def.callButton != null
                && currentDef.callButton.transform.parent == def.callButton.transform.parent;

            // 规则①：再点当前展开的调用 → 折叠
            if (!def.directCall && currentDef == def && NodesVisible(def))
            {
                HideNodes(def);
                return false;
            }
            // 规则③：跨组点击且该定义的节点已显示（如循环1的块还开着、当前选中循环2）→ 直接收起
            if (!def.directCall && !sameGroupAsCurrent && NodesVisible(def))
            {
                HideNodes(def);
                return false;
            }

            // 规则②/展开：装载该遍动画分配 + 显示 + 排到调用按钮正下方
            currentDef = def;
            ShowNodesIfNeeded(def);
            PlaceNodesBelowCall(def);
            firstStep = FirstStepOf(def);
            return true;
        }

        /// <summary>该定义的节点清单是否处于显示状态（以第一个有效节点为准）</summary>
        private bool NodesVisible(SubroutineDefinition def)
        {
            if (def == null || def.showOnCallNodes == null) return false;
            foreach (var g in def.showOnCallNodes)
                if (g != null) return g.activeSelf;
            return false;
        }

        /// <summary>
        /// 把显示节点依次移到调用按钮正下方（同一容器内 SetSiblingIndex）——
        /// VerticalLayoutGroup 按兄弟顺序排列，块就会紧跟在刚点击的调用按钮下面展开；
        /// 已显示时点别的调用按钮也会走到这里（块跟着挪过去）。
        /// </summary>
        private void PlaceNodesBelowCall(SubroutineDefinition def)
        {
            if (def.callButton == null || def.showOnCallNodes == null) return;
            int callIdx = def.callButton.transform.GetSiblingIndex();
            foreach (var node in def.showOnCallNodes)
            {
                if (node == null) continue;
                if (def.directCall && node.transform.parent != def.callButton.transform.parent) continue;
                // 修正：要挪的块若在调用按钮上方，块挪走后调用按钮的下标会前移一位
                int nodeIdx = node.transform.GetSiblingIndex();
                if (nodeIdx < callIdx) callIdx--;
                node.transform.SetSiblingIndex(callIdx + 1);
                callIdx++;   // 后续节点依次排在后面
            }
        }

        /// <summary>显示节点清单：只在隐藏状态执行一次（已显示跳过，不反复判断）</summary>
        private bool ShowNodesIfNeeded(SubroutineDefinition def)
        {
            if (def.showOnCallNodes == null) return false;
            GameObject first = null;
            foreach (var g in def.showOnCallNodes) { if (g != null) { first = g; break; } }
            if (first == null || first.activeSelf) return false;   // 已显示 → 跳过
            foreach (var g in def.showOnCallNodes)
                if (g != null) g.SetActive(true);
            return true;
        }
        /// <summary>
        /// 折叠节点清单：整块 SetActive(false)（隐藏不销毁，块上的序列化数据原样保留）。
        /// 与 ShowNodesIfNeeded 有意不对称：不做"已隐藏就跳过"判断（重复隐藏无害）；
        /// 只管隐藏——不清 currentDef、不挪回原位（下次展开时 PlaceNodesBelowCall 会重新排位）。
        /// </summary>
        /// <param name="def">点开的调用按钮对应的定义</param>
        private void HideNodes(SubroutineDefinition def)
        {
            if (def == null || def.showOnCallNodes == null) return;
            foreach (var g in def.showOnCallNodes)
                if (g != null) g.SetActive(false);
        }
        /// <summary>
        /// 返回该定义的第一个有效步骤按钮（序列跳回去走这一遍）
        /// "有效" = 条目非空且 stepButton 非空，前面的无效条目一律跳过
        /// </summary>
        /// <param name="def">刚点击的调用按钮对应的子程序定义（展开时会走它这一遍的分配表）</param>
        /// <returns>分配表里第一个有效条目的 stepButton；一个有效条目都没有时返回 null，调用方需判空</returns>
        private Button FirstStepOf(SubroutineDefinition def)
        {
            foreach (var a in def.stepAssignments)
                if (a != null && a.stepButton != null) return a.stepButton;
            return null;
        }

        // ============================ 遍数推进 ============================

        /// <summary>当前生效调用下，该步骤的本遍动画条目集合（无当前调用/不属于它 → null）</summary>
        public List<SubButtonLoopAnimation> GetPassEntries(Button stepBtn)
        {
            if (currentDef == null) return null;
            foreach (var a in currentDef.stepAssignments)
                if (a != null && a.stepButton == stepBtn) return a.passEntries;
            return null;
        }

        /// <summary>
        /// 序列执行完该步骤后调用：若它是当前调用的最后一个步骤，
        /// 返回同一循环组里的下一个调用按钮（序列应跳过去执行它 = 装载下一遍）；
        /// 没有下一个调用（本循环组播完）返回 null（序列自然继续往后）。
        /// </summary>
        public Button AdvancePass(Button stepBtn)
        {
            return IsLastStepOfCurrentCall(stepBtn) ? GetNextCallButton() : null;
        }

        /// <summary>查找紧接当前调用的同组调用。整遍执行结束时也使用相同的换遍规则。</summary>
        internal Button GetNextCallButton()
        {
            if (currentDef == null || currentDef.directCall) return null;
            // 同循环组（调用按钮同父容器）里、列表顺序在当前之后的下一个调用
            var parent = currentDef.callButton != null ? currentDef.callButton.transform.parent : null;
            int idx = subroutines.IndexOf(currentDef);
            for (int i = idx + 1; i < subroutines.Count; i++)
            {
                var d = subroutines[i];
                if (d == null || d.callButton == null) continue;
                if (d.callButton.transform.parent != parent) break; // 跨组了。
                if (!d.directCall) return d.callButton;
            }
            return null;
        }

        // ============================ 时长测算 ============================

        /// <summary>
        /// 该步骤本遍的总停留时长 = 各条目实测动画时长的最大值 + 额外过渡延迟。
        /// extraTransitionDelay 由 Manager 从步骤基础配置传入。
        /// </summary>
        public float GetStepDuration(Button stepBtn, float extraTransitionDelay)
        {
            return Mathf.Max(0.05f, GetPassDuration(GetPassEntries(stepBtn)) + extraTransitionDelay);
        }

        internal static float GetPassDuration(List<SubButtonLoopAnimation> entries)
        {
            if (entries == null) return 0f;
            float maxDur = 0f;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                float d = Mathf.Max(
                    SubButtonConfig.GetAnimatorDuration(entry.targetAnimator, entry.animStateName, 0f),
                    SubButtonConfig.GetAnimatorDuration(entry.secAnimator, entry.secAnimStateName, 0f));
                maxDur = Mathf.Max(maxDur, d);
            }
            return maxDur;
        }

        // ============================ 模块切换 / 复位 ============================

        /// <summary>进入工序（点击/切换主按钮）：当前调用作废 + 属于该工序的定义节点重新隐藏</summary>
        public void OnModuleEnter(MainButtonGroup group)
        {
            currentDef = null;
            if (group == null || group.subButtons == null) return;
            foreach (var def in subroutines)
            {
                if (def == null || def.callButton == null) continue;
                foreach (var s in group.subButtons)
                {
                    if (s != null && s.button == def.callButton)
                    {
                        HideNodes(def);
                        break;
                    }
                }
            }
        }

        /// <summary>整体复位：当前调用作废 + 全部节点隐藏</summary>
        public void ResetAll()
        {
            currentDef = null;
            foreach (var def in subroutines) HideNodes(def);
        }

        /// <summary>
        /// 只复位"当前装载的那一遍"：隐藏它的显示节点（子程序代码块收起）+ 当前调用作废。
        /// 不动任何循环组容器——用于限制②：点同组的其他调用按钮切换装载目标时，
        /// 先把原本启动的子程序复位（组容器保留，目标按钮就在同一个组里）。
        /// </summary>
        public void ResetCurrentCall()
        {
            if (currentDef == null) return;
            HideNodes(currentDef);
            currentDef = null;
        }
        
        /// <summary>
        /// 复位属于某个容器（循环组）的全部定义：隐藏它们的显示节点；
        /// 若"当前生效的调用"也属于该组则一并作废——下次展开是干净的第一遍。
        /// 由 SubroutineGroupController 在收起循环组时调用。
        /// </summary>
        /// <param name="groupRoot">循环组的调用按钮容器（如『调用按钮(循环5)』）</param>
        public void ResetGroup(Transform groupRoot)
        {
            if (groupRoot == null) return;

            foreach (var def in subroutines)
            {
                if (def?.callButton == null) continue;

                // 调用按钮是否藏在这个容器的子树里（逐层向上比对）
                bool inside = false;
                var t = def.callButton.transform;
                while (t != null)
                {
                    if (t == groupRoot) { inside = true; break; }
                    t = t.parent;
                }
                if (!inside) continue;

                HideNodes(def);
                if (currentDef == def) currentDef = null;
            }
        }

        // ============================ 复位收集 ============================

        /// <summary>把全部定义里各遍条目的 Animator 收集进集合（供 Manager 复位冻结/旋转器还原）</summary>
        public void CollectAnimators(HashSet<Animator> into)
        {
            foreach (var def in subroutines)
            {
                if (def == null || def.stepAssignments == null) continue;
                foreach (var asg in def.stepAssignments)
                {
                    if (asg == null || asg.passEntries == null) continue;
                    foreach (var entry in asg.passEntries)
                    {
                        if (entry == null) continue;
                        if (entry.targetAnimator != null) into.Add(entry.targetAnimator);
                        if (entry.secAnimator != null) into.Add(entry.secAnimator);
                    }
                }
            }
        }
    }
}
