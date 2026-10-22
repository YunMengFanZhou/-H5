using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// SubroutineGroupController —— 子程序「循环组」管理器（三层结构的中间层）
// ----------------------------------------------------------------------------
// 【最终概念模型（2026-10-20 定稿）】
//   Z2 与 L5 本质是同一类东西——都是流程里的步骤按钮（已一起纳回序列，
//   由 Manager 统一注册点击、统一走步骤执行路径）；L5 唯一的特殊性 =
//   额外管理它名下的循环组：
//     ① 循环组入口按钮（btn-5_01 / btn-6_02）—— 流程步骤 + 组管理
//     ② 调用按钮（第一次调用 / 第二次调用 …）—— 开关：打开子程序按钮 +
//        赋予"这一遍"的动画分配（分配表在 SubroutineController 上）
//     ③ 子程序按钮（子程序btn-5_0 …）—— 特殊按钮，播放被赋予的那遍动画
//   本组件只负责"组的展开/收起"与高亮链的"父级"查询；
//   点击路由/游标/图标刷新全部由 Manager 统一处理（入口按钮已在序列里）。
//
// 【展开收起规则（点击入口步骤时由 Manager 调用）】
//   * 点入口（组收着）→ 展开；再点（组摊着）→ 收起（toggle）
//   * 同一时刻只摊开一个组：切到哪个组，其他组连容器带子程序收起复位
//   * 收起/切换时当前遍复位（块隐藏 + currentDef 作废，由 Manager 驱动）
//   * 姿态还原到"流程上一步"（定位与定格逻辑在 Manager）
//
// 【高亮链（CollectHighlight，纯查询）】
//   游标是调用按钮   → 加它所属组的入口按钮（父级）
//   游标是子程序按钮 → 加当前遍的调用按钮 + 该组入口（三层链的父级）
//   游标是普通/入口按钮 → 不加任何链高亮（游标分量由 Manager 自己亮）
//
// 【为什么要 EnsureGroupOpen】
//   容器默认关闭，自动播放/严格模式推进到调用按钮前必须先展开所属组，
//   否则会点到隐藏按钮（Manager 在执行链按钮前调用兜底）。
// ============================================================================
namespace UI.SequentialSystem
{
    /// <summary>
    /// 一个循环组 = 组入口按钮 + 装着该组调用按钮的容器
    /// </summary>
    /// <remarks>
    /// 入口按钮与容器都显式配：入口在序列里与普通步骤同级（Z2 之后），
    /// 从层级推不出它对应哪个容器，直接配引用最稳。
    /// </remarks>
    [Serializable]
    public class SubroutineGroup
    {
        [InspectorLabel("循环组入口按钮")]
        [Tooltip("流程步骤之一（如 btn-5_01，程序里写 M98 调用的那一行）。点击 = 走一步 + 展开/收起它名下的调用按钮容器")]
        public Button entryButton;

        [InspectorLabel("调用按钮容器")]
        [Tooltip("装着该组全部调用按钮（以及子程序代码块）的父节点，平时处于隐藏状态")]
        public GameObject callGroupRoot;
    }

    /// <summary>子程序循环组的展开/收起管理器与高亮链父级查询器</summary>
    [DisallowMultipleComponent]
    public class SubroutineGroupController : MonoBehaviour
    {
        [Header("循环组配置 (Call Groups)")]
        [InspectorLabel("循环组列表")]
        [Tooltip("每个条目 = 一个循环组（入口按钮 + 调用按钮容器）。同一时刻只摊开一个组")]
        [SerializeField] private List<SubroutineGroup> groups = new List<SubroutineGroup>();

        [Header("关联组件 (References)")]
        [InspectorLabel("子程序控制器")]
        [Tooltip("留空时自动取同物体上的 SubroutineController（本项目三个组件都挂在 Canvas 上）")]
        [SerializeField] private SubroutineController subroutineController;

        /// <summary>
        /// 子程序控制器的懒加载入口。
        /// 为什么不在 Awake 里取：Manager.Awake 可能比本组件的 Awake 先执行
        /// （MonoBehaviour 之间的 Awake 顺序不保证），那时调进来会拿到 null。
        /// 改成"用到时才取一次"，就不依赖任何执行顺序。
        /// </summary>
        private SubroutineController Controller
        {
            get
            {
                if (!controllerResolved)
                {
                    if (subroutineController == null) subroutineController = GetComponent<SubroutineController>();
                    controllerResolved = true;
                }
                return subroutineController;
            }
        }
        private bool controllerResolved;

        // ============================ 查询 ============================

        /// <summary>该按钮是否是某个循环组的入口按钮（入口现在也是序列步骤，点击由 Manager 统一路由）</summary>
        public bool IsEntryButton(Button btn) => btn != null && GroupOfEntry(btn) != null;

        /// <summary>是否有任何一个循环组处于展开状态</summary>
        public bool HasAnyOpenGroup()
        {
            if (groups == null) return false;
            foreach (var g in groups)
            {
                if (IsOpen(g)) return true;
            }
            return false;
        }

        // ============================ 展开 / 收起 ============================

        /// <summary>
        /// 切换该入口按钮对应的循环组，返回切换后是否处于展开状态。
        /// 收起时连组内已展开的子程序代码块一起复位（下次展开是干净的第一遍）。
        /// 由 Manager 在执行"入口步骤"时调用。
        /// </summary>
        public bool ToggleGroup(Button entryBtn)
        {
            var g = GroupOfEntry(entryBtn);
            if (g == null || g.callGroupRoot == null) return false;

            if (g.callGroupRoot.activeSelf)
            {
                CloseGroup(g);
                return false;
            }

            g.callGroupRoot.SetActive(true);
            return true;
        }

        /// <summary>全部循环组收起并复位（复位流程、切换工序时调用）</summary>
        public void ResetAll()
        {
            if (groups == null) return;
            foreach (var g in groups) CloseGroup(g);
        }

        /// <summary>
        /// 自动播放/严格顺序模式的兜底：若该按钮藏在某个循环组容器里、且容器还收着，就展开它。
        /// 返回 true 表示"这一下真的展开了"（调用方据此决定要不要重建布局）。
        /// </summary>
        public bool EnsureGroupOpen(Transform buttonTransform)
        {
            var g = GroupContaining(buttonTransform);
            if (g == null || g.callGroupRoot == null) return false;
            if (g.callGroupRoot.activeSelf) return false;   // 已经开着 → 不动

            g.callGroupRoot.SetActive(true);
            return true;
        }

        /// <summary>
        /// 收起"除指定按钮所属组以外"的全部循环组（容器隐藏 + 组内子程序块复位）。
        /// 用于切换装载目标/点击入口步骤时：界面上同一时刻只摊开一个组。
        /// 指定按钮可以是入口按钮，也可以是组里的调用/子程序按钮（EntryOf 解析）。
        /// 解析不到所属组时不做任何动作（防御：绝不误收全部）。
        /// </summary>
        public void CloseGroupsExcept(Button anyBtn)
        {
            if (groups == null || anyBtn == null) return;
            var keepEntry = EntryOf(anyBtn);
            if (keepEntry == null) return;   // 不属于任何组 → 什么都不动

            foreach (var g in groups)
            {
                if (g?.entryButton == null || g.entryButton == keepEntry) continue;
                CloseGroup(g);
            }
        }

        /// <summary>
        /// 任意按钮 → 它所属循环组的入口按钮。
        /// 按钮本身是入口 → 直接返回；在组容器子树里（调用/子程序按钮）→ 按祖先反查。
        /// 都不是 → null。
        /// </summary>
        public Button EntryOf(Button anyBtn)
        {
            if (anyBtn == null) return null;
            if (GroupOfEntry(anyBtn) != null) return anyBtn;
            return GroupContaining(anyBtn.transform)?.entryButton;
        }

        // ============================ 高亮链（父级查询） ============================

        /// <summary>
        /// 收集高亮链上的"父级"按钮，写进调用方给的集合（纯查询）：
        ///   游标是调用按钮   → 加它所属组的入口按钮（父级）
        ///   游标是子程序按钮 → 加当前遍的调用按钮 + 该组入口按钮（三层链的父级）
        ///   游标是普通/入口按钮 → 不加（游标分量由 Manager 统一处理）
        /// 游标自身不在这里加——Manager 的游标分量已覆盖。
        /// </summary>
        public void CollectHighlight(HashSet<Button> into, Button cursorButton)
        {
            if (into == null) return;

            var chainCall = ResolveChainCall(cursorButton);
            if (chainCall == null) return;

            var g = GroupContaining(chainCall.transform);
            if (g == null) return;

            if (g.entryButton != null) into.Add(g.entryButton);   // 组入口（父级）
            if (chainCall != cursorButton) into.Add(chainCall);   // 游标是子程序按钮 → 当前调用按钮
        }

        /// <summary>
        /// 游标按钮 → 它在当前链上对应的调用按钮：
        ///   游标就是调用按钮               → 它自己
        ///   游标是当前装载那一遍的子程序按钮 → 那一遍的调用按钮
        ///   其余（普通步骤 / 入口按钮）    → null
        /// </summary>
        private Button ResolveChainCall(Button cursor)
        {
            if (cursor == null) return null;
            var ctl = Controller;
            if (ctl == null) return null;

            if (ctl.IsCallButton(cursor)) return cursor;
            if (ctl.IsStepButton(cursor)) return ctl.CurrentCallButton;
            return null;
        }

        // ============================ 内部辅助 ============================

        /// <summary>收起一个组：容器隐藏 + 该组里的子程序块复位（含作废当前第几遍）</summary>
        private void CloseGroup(SubroutineGroup g)
        {
            if (g == null || g.callGroupRoot == null) return;
            g.callGroupRoot.SetActive(false);
            Controller?.ResetGroup(g.callGroupRoot.transform);
        }

        /// <summary>按入口按钮反查它所属的组配置</summary>
        private SubroutineGroup GroupOfEntry(Button entryBtn)
        {
            if (entryBtn == null || groups == null) return null;
            foreach (var g in groups)
                if (g != null && g.entryButton == entryBtn) return g;
            return null;
        }

        /// <summary>按任意子节点反查它所在的组容器（向上逐层比对）</summary>
        private SubroutineGroup GroupContaining(Transform t)
        {
            if (t == null || groups == null) return null;
            foreach (var g in groups)
            {
                if (g?.callGroupRoot == null) continue;
                if (IsDescendantOf(t, g.callGroupRoot.transform)) return g;
            }
            return null;
        }

        private static bool IsOpen(SubroutineGroup g) => g?.callGroupRoot != null && g.callGroupRoot.activeSelf;

        /// <summary>t 是否就是 root 本身，或位于 root 的子树里</summary>
        private static bool IsDescendantOf(Transform t, Transform root)
        {
            while (t != null)
            {
                if (t == root) return true;
                t = t.parent;
            }
            return false;
        }
    }
}
