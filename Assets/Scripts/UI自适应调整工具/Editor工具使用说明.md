# Unity UI 完整适配方案 + Editor 工具（PC + 手机端）

一套脚本同时解决：**整套 UI 等比缩放不裁切、背景铺满全屏、避让刘海安全区**，并附两个 Editor 工具实现「一键搭建结构 + 锚点自动适配」和「一键生成可交互测试界面」。

---

## 一、文件放置（重要）

| 文件 | 类型 | 放置位置 |
|---|---|---|
| `AdaptiveCanvasScaler.cs` | 运行时 | `Assets/任意Scripts目录/` |
| `BackgroundCoverFitter.cs` | 运行时 | 同上 |
| `SafeAreaFitter.cs` | 运行时 | 同上 |
| `MainMenuUIController.cs` | 运行时 | 同上 |
| `UIAdaptationMath.cs` | 运行时公共尺寸校验 | 同上，必须一并导入 |
| `UIAdaptationSetup.cs` | 编辑器 | 建议放 `Assets/.../Editor/` 文件夹 |
| `GameUIBuilder.cs` | 编辑器 | 同上 `Editor/` 文件夹 |

> 两个 Editor 脚本已用 `#if UNITY_EDITOR` 包裹，放哪都能编译；但放进名为 `Editor` 的文件夹是 Unity 标准做法，更稳妥。

导入后等 Unity 编译完成，顶部菜单栏会出现 **Tools/UI适配**。

### Unity 6.0 修复说明（2026-09-14）

- 编辑器中的两处 `FindObjectOfType` 已替换为 `FindFirstObjectByType`。
- 屏幕宽高尚未就绪时，暂停安全区计算，CanvasScaler 暂用固定缩放并在后续帧重试；设计分辨率中的零、负数、NaN、Infinity 会回退到默认有效值。
- 背景在父容器或图片尺寸无效时保留现有布局，待尺寸有效后重算；计算结果也必须是有限正数才写入 RectTransform。
- 安全区通过直接覆盖 sizeDelta 和 anchoredPosition3D 恢复布局，避免旧 NaN 通过 offset 运算继续传播。
- 搭建工具设置设计分辨率后立即应用；背景图片更换后也会重新读取尺寸。

更新时退出 Play 模式，覆盖同名脚本并一并加入 `UIAdaptationMath.cs`，保留原有 `.meta` 文件。无需重新生成整套测试界面。

验证清单：清空 Console 后重新导入，确认两条 CS0618 消失；重复进入/退出 Play 模式，检查 Background 的尺寸、SafeArea 的锚点/位置均为有限值；切换 1920×1080、1080×1920、3440×1440，确认背景等比铺满、安全区有效；尝试将设计分辨率设为 0，确认自动恢复有效值。若其他业务节点此前已将 NaN 保存进场景，应从有效场景版本恢复这些节点的原始布局值，适配器无法推断它们原来的位置。

本次仅进行了代码检查和独立数值边界检查；此文件夹不是完整 Unity 工程，尚未在 Unity 6.0.70f1 中完成编译及 Play 模式验证。

---

## 二、两个 Editor 工具

### ① 适配工具窗口　`Tools/UI适配/① 适配工具窗口`

**A. 一键搭建 / 补全适配结构**
点一下自动生成并**自动分配好组件**：
```
Canvas              ← CanvasScaler + AdaptiveCanvasScaler（已配置设计分辨率）
├── Background       ← Image + BackgroundCoverFitter（铺满，放最底层）
└── SafeArea         ← SafeAreaFitter（功能 UI 容器）
EventSystem          ← 没有会自动补
```
已存在的节点不会重复创建，可反复点用于「补全」。

**B. UI 锚点智能适配**　← 你要的"UI锚点自动适配"
- 选中若干 UI → 点「对选中元素执行智能锚点」：脚本分析每个元素在父容器里的位置，自动把锚点贴到最近的边/角；很宽/很高的元素自动改用拉伸锚点；**视觉位置保持不变**。
- 或选中一个父节点 → 点「递归执行」：一次处理它下面所有子 UI。
- 「拉伸阈值」滑条：元素在某方向占父容器比例 ≥ 阈值时用拉伸锚点（默认 0.75）。
- 所有操作支持 **Ctrl+Z 撤销**。

原理：纯父局部坐标计算 `offsetMin/offsetMax`，兼容任意 pivot 与点/拉伸锚点，所以贴边后位置零偏移。

### ② 生成测试界面　`Tools/UI适配/② 生成第五人格风格测试界面`

一键生成一整套主菜单（自动复用上面的适配结构）：
- 程序化渐变背景（自动存为 `Assets/UIAdaptation/Generated/bg_gradient.png`，可替换成你的立绘）
- 左侧页签：主打/限时/平台/社群/常驻/公告
- 中部功能卡片列表（金色标签 + 标题）
- 右下角：精华馈赠 3 槽位 + 立即前往按钮
- 底部状态栏 + 左上返回键
- 自动挂 `MainMenuUIController` 并赋好引用

**点 ▶ 运行后即可测试**：点页签会切换高亮、点卡片/按钮状态栏与 Console 都有反馈；同时拖动 Game 窗口或在右上角切换分辨率，能直接看到整套 UI 的适配表现。

---

## 三、推荐工作流

1. `Tools/UI适配/① 适配工具窗口` → 填设计分辨率 → 搭建结构。
2. 把你自己的 UI 放进 **SafeArea**（背景类放 Background）。
3. 摆好位置后，选中它们 → 点「智能锚点」让锚点自动贴边。
4. 在 Game 视图切换不同分辨率 / 比例验证；PC 打包后拖窗口验证。
5. 想要一个现成参考界面，就用 `②` 生成测试界面对照学习。

---

## 四、关于中文字体

测试界面用 `Font.CreateDynamicFontFromOSFont` 调用系统中文字体（Windows 微软雅黑 / macOS 苹方）。
若界面中文显示成方块：说明目标设备无对应系统字体，换成你项目里的中文 Font（或 TMP 中文字体资源）即可，正式项目本就应使用自带字体而非系统字体。

---

## 五、常见坑

1. 菜单没出现 → 等编译完成；Editor 脚本确认在工程内且无报错。
2. 背景留黑边 → 背景被放进了 SafeArea，挪到 SafeArea **外面**。
3. UI 变形 → 元素用了不当 stretch；点/边锚点的元素应保持固定尺寸等比缩放。
4. 按钮点不动 → 缺 EventSystem 或 GraphicRaycaster（① 搭建结构会自动补全）。
5. 换比例时元素漂移 → 该元素锚点没贴对边，重选它跑一次「智能锚点」。
