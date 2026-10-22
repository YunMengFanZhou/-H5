# 数控编程交互 H5 项目导航

核对日期：2026-10-20。依据当前磁盘源码、场景 YAML、构建设置和已有回归报告整理。本轮仅做结构梳理，没有修改业务代码，也没有重新运行 Unity 回归。

## 项目与入口

- Unity 6 项目，`ProjectSettings/ProjectVersion.txt` 记录 `6000.0.70f1`；用户已明确确认使用 Unity 6 开发。
- 当前 Build Settings 唯一启用场景：`Assets/_Project/Scenes/SampleScene.unity`。
- `Assets/_Project/Scenes/Main.unity` 与备案场景存在，但未列入当前发布入口。
- UGUI + TextMeshPro；动画使用 Animator；教学内容和事件大量内联序列化在场景/Prefab 中，不是一个独立的通用 G-code 解释器。
- `Packages/manifest.json` 含团结相关插件和本机 `file:../.codely-cli/extensions/...` 包依赖。这些是插件依赖，不能据此判断开发引擎为团结引擎。换机器时需要核对依赖可用性。

## 目录职责

| 路径 | 职责 |
| --- | --- |
| `Assets/_Project/Scripts/UI/SequentialSystem/` | 序列、模式、调用遍动画、循环组、高亮和 Inspector |
| `Assets/_Project/Scripts/UI/` | 程序说明、按钮文字、双视图 RenderTexture、图标切换 |
| `Assets/_Project/Scripts/Gameplay/` | 模型显隐、两组对象切换、轴旋转 |
| `Assets/Scripts/UI自适应调整工具/` | 画布、安全区、背景、容器高度及编辑器搭建工具 |
| `Assets/Editor/` | 真实场景回归、WebGL 构建与资源优化工具 |
| `Assets/_Project/Prefabs/`、`Art/`、`Materials/` | UI/模型预制体、字体与美术、材质等资产 |
| `Assets/WebGLTemplates/Webhep5/` | 当前选用的浏览器外壳 |
| `ProjectSettings/`、`Packages/` | 引擎、发布配置与依赖 |
| `Builds/` | 本地构建产物、报告与预览服务 |
| `Library/`、`Temp/`、`obj/`、生成的 csproj | 缓存、临时报告和生成文件，不是业务源码入口 |

## 真实场景结构

直接核对 SampleScene 中 Manager 的序列化列表，当前是 **4 工序、54 个配置步骤**，不是部分旧注释中的 11 工序/86 步。

| 工序索引（从 0 开始） | 场景主按钮 | 配置步骤数 |
| --- | --- | --- |
| 0 | 机床准备-btn | 4 |
| 1 | 铣平面-btn | 9 |
| 2 | 铣凸台-btn | 39 |
| 3 | 程序结束-btn | 2 |

54 是静态配置数。自动运行会重复执行共享子程序步骤，实际执行次数不能按 54 次简单断言。

铣凸台工序的关键序列位置（从 0 开始）：

- `[5]` L5 入口 `btn-5_01`；`[6]` 第一次调用；共享子程序步骤 `[7..17]`；后四次调用 `[18..21]`。
- `[22]` L3 入口 `btn-6_02`；`[23]` 第一次调用；共享子程序步骤 `[24..35]`；后两次调用 `[36..37]`。
- 循环组结束后分别跳到 `[22]`、`[38]`，不能从共享子程序末步直接加一，否则会绕回组内。

## 核心模块与调用链

### 工序/步骤状态机

`SequentialButtonManager.cs` 是控制中心。主要状态：`currentMainIndex`、`currentSubIndex`、`nextSubIndexOverride`、`remainingStepDuration`、`autoPlayVersion`。

初始化注册按钮监听，并通过 `CodeButtonPrefab.SetSequenceOwner` 接管说明更新。手动点击经 `OnMainButtonClicked` / `OnSubButtonClicked`；自动播放经 `AutoPlayRoutine`；两者共用 `ExecuteMainButtonStep` / `ExecuteSubButtonStep`。

步骤执行负责跨工序激活、循环组管理、调用装载、游标与跳转、说明、事件、双 Animator 播放、时长与外观刷新。修改这些行为先定位此处，再追到专用控制器。

手动自由模式可任意定位；手动受限模式按 override 或下一位置解锁；自动模式禁用按钮交互，依据动画与延迟推进。切换/停止以版本号防止旧协程继续执行。`ResetSequence` 同时恢复流程、组、Animator 和旋转初始姿态。

`SequentialButtonConfig.cs` 定义 `MainButtonGroup`、`SubButtonConfig`、`OperationMode` 和标签特性。每步含按钮、主/次 Animator、状态名、时长与 UnityEvent；时长以双动画较慢者为准，并考虑实际播放速度。

### 子程序和循环组

`SubroutineController.cs` 管理每次调用定义：`callButton` → `stepAssignments` → `passEntries`，后者包含双动画与本遍事件。它并非在每遍复制按钮，而是让共享步骤读取当前调用的动画分配。

同组以调用按钮的直接父容器识别，遍数与下一调用按定义列表顺序解析。改层级或定义顺序会影响运行。`HandleCallButton` 装载/折叠并把代码块排到调用按钮下方；`AdvancePass` 返回下一调用；`IsLastStepOfCurrentCall` 用于区分中途步骤与整个循环结束。

`SubroutineGroupController.cs` 管理入口与调用容器映射、展开收起和高亮链父级查询。当前模型：入口本身也是序列步骤；点击入口会走一步，同时切换组并还原入口前一步结束姿态。Manager 负责关闭其他组；普通步骤离开循环时收起组。高亮由唯一游标和其父链共同构成。

注意：控制器内部支持的点击规则必须结合 Manager 的前置复位逻辑理解，不能只看单个方法注释。

### 文字、视觉与模型

- `CodeButtonPrefab.cs`：按钮说明 `buttonCodeText`，没有设置时可取 TMP 标签；序列接管后抑制自身直点更新，避免同一步更新两次。
- `ProgramDisplayController.cs`：`UpdateDisplayText` 测量 TMP、限制宽度、换行和背景尺寸，默认 0.2 秒平滑过渡；禁用同容器 ContentSizeFitter 以防尺寸争抢。`UpdateCount` 为实际更新调用计数。
- `SequentialButtonVisual.cs`：悬停/点击缩放及缩放复原，运行时由 Manager 注册配置。
- `AdaptiveRenderTextureController.cs`：Camera → RenderTexture → RawImage 双视图；按显示面积控制分辨率，隐藏时暂停相机，禁用时恢复引用并释放运行时纹理。
- `SmoothAxisRotator.cs`（`VisualUtils` 命名空间）：轴向旋转、启停、速度与初始姿态恢复；初始姿态捕获要先于 Animator 重绑定。
- `ObjectToggleGroup.cs`：按钮对应对象的互斥显隐，也提供 `SelectIndex`、`SelectByGameObject` 供事件调用。
- `ObjectListSwitcher.cs`：两组对象切换。
- `ToggleIconButton.cs`：独立图标选中切换，具体联动需核对场景事件。

### 布局与浏览器

- `AdaptiveCanvasScaler`：按屏幕与参考比例选择画布缩放；`SafeAreaFitter`：安全区锚点；`BackgroundCoverFitter`：背景覆盖；`UIAdaptationMath`：输入有效性工具。
- `VerticalLayoutAutoHeight`：配合 VerticalLayoutGroup，只计算可见子物体高度，尊重 spacing/padding/ignoreLayout/childControlHeight，并缓存 LayoutElement。
- Manager 的 `TryForceRebuildGroupScrollView` / `ForceRebuildLayoutRecursive`：激活、折叠与重排之后的布局修正。
- `MainMenuUIController` 仍被 `Editor/GameUIBuilder.cs` 引用，不能仅因场景未挂载就判定为可删除代码。
- 当前模板 `PROJECT:Webhep5`：浏览器画布尺寸、DPR、横屏提示、内嵌浏览器提示、加载/失败反馈与生命周期处理在 `Assets/WebGLTemplates/Webhep5/index.html`。

## 任务定位表

| 用户描述 | 优先核对 |
| --- | --- |
| 点错步骤、自动播放跳步/卡住、模式切换 | Manager 的执行方法、自动协程、override 与场景步骤列表 |
| 第 N 遍动画不对、L5/L3 循环结束不退出 | SubroutineController 分配表/AdvancePass + Manager 跳转处理 |
| 展开收起、调用块位置、父子高亮 | GroupController、HandleCallButton、UpdateAllButtonStates、场景层级 |
| 说明文字错误或更新两次 | 按钮 buttonCodeText、SequenceOwner、UpdateDisplayText、场景事件 |
| 模型/剖面错误、复位位置异常 | 双 Animator 配置/状态机、UnityEvent、旋转器及 ResetSequence |
| 手机裁切、留白、安全区 | 三个适配组件、Canvas 层级与 Webhep5 模板 |
| 展开后重叠、ScrollView 高度错误 | VerticalLayoutAutoHeight、VLG、布局重建与真实父子结构 |
| 模糊、渲染内存、隐藏视图仍渲染 | AdaptiveRenderTextureController 与视图引用 |
| 包体、字体缺字、加载失败 | WebGLAssetOptimization、字体字符集、WebGLBuildAudit、模板和构建配置 |
| Inspector 显示或一键索引问题 | SequentialButtonManagerEditor、AutoIndexSubButtons；重新索引后检查序列顺序 |

## 验证入口与修改注意

- 2026-10-22 Inspector 空目标清理：本轮在内存中发现 4 个 HideAndDontSave 内置 Editor 的 targets 全部已销毁（GameObjectInspector、TransformInspector、MeshRendererEditor、GenericInspector），与启动/域重载阶段的内置 Inspector 堆栈对应；已清理。新增 `Assets/Editor/InspectorReferenceCleanup.cs`，在域重载前/退出前清理同类残留，加载后延迟复查；仅处理上述内置类型且目标数组非空、全部失效的实例，不清 Console、不改选择/布局/场景，不处理仍含有效目标的多选检查器。独立预览场景 7 项检查通过，报告 `Temp/InspectorReferenceCleanupRegression.txt`；已验证本次脚本重载，尚未关闭并重新启动整个编辑器。

- 动画工具窗口布局：单独设置 ExpandHeight 没有解决列表只占最小高度的问题；现由 `BeginContentList` 按窗口实际高度减去头部实测起点和底部预留空间，显式设置滚动区高度。长文本仍使用自适应换行的 GUILayout.Label。2026-10-22 本轮通过 Unity Layout/Repaint 实测：480×650/480×800 窗口中，检查列表高度 425/575，匹配列表高度 309/459，底部预留分别为 6/40。窗口最小 480×480；未修改实际教学配置。

- 2026-10-22 动画绑定与检查第一版：Manager 步骤面板及 SubroutineController 面板增加“动画绑定与检查…”入口，独立窗口 `Editor/SequentialAnimationToolsWindow.cs` 负责界面，`Editor/SequentialAnimationBindingTools.cs` 负责收集、匹配、检查与写回。按工序或全部范围扫描普通步骤/调用表；备用双 Animator 仅填空引用，关键词优先已有状态名，其次另一侧状态名，再取按钮名。唯一候选生成建议，多候选手选；默认只填空状态，应用勾选项才写现有字段，支持一次撤销、Prefab 覆盖，拒绝失效预览；不改播放开关、步骤顺序或运行代码。检查提示包含空引用/状态、控制器、无效/重名短状态、双视图名称差异（后者仅待核对）。本轮 Unity 独立预览场景 16 项定向检查通过，报告 `Temp/AnimationBindingToolRegression.txt`；真实 SampleScene 只读扫描 222 侧动画、31 条待核对（含有意留空项，不等于 31 个错误），报告 `Temp/AnimationBindingSceneAudit.txt`。工具窗口已打开；未应用真实配置或保存场景。

- 2026-10-22 手动步骤姿态定位：Manager 在当前步骤事件执行后、播放目标动画前调用 `RestoreManualStepStartPose`。按当前工序的逻辑调用链采样前置动画结束姿态；子程序按当前调用分配表定位，忽略扁平列表中重复的共享步骤。不补触发历史 UnityEvent，不自动恢复由历史事件修改的显隐/材质等非动画状态；自动运行不走此还原路径。定向检查菜单为 `Tools/数控演示/检查手动步骤姿态`，在独立预览场景验证双动画器、中途切换、回点与跨遍定位，报告 `Temp/ManualStepPoseRegression.json`。全场景回归仍使用已有 SequentialSceneRegression，其固定工序/步骤数量断言需与最新教学内容核对。
- 手动调用装载的姿态复位：共用入口为 `RestoreManualPose`（原两参数 `RestoreManualStepStartPose` 保留给定向检查）。点击调用成功装载后，恢复该遍开始前的流程姿态；既停止旧调用独有的动画器，也恢复新调用涉及的动画器。点击第一次调用回到首遍起点，点击第二次调用回到第一遍结束姿态；折叠分支仍提前返回，不复位，自动运行保持原推进逻辑。
- 手动循环入口（L5/L3）：同样走 `RestoreManualPose`，本步事件执行后清理后续残留，并按完整前置流程（含前置工序、各遍调用）采样结束姿态。入口前普通步骤即使关闭动画播放，只要配置参考动画仍可用于检查点；转速沿用步骤定位恢复。自动模式保留原 `RestoreGroupCheckpointPose`，组展开/收起规则不变。2026-10-22 本轮 Unity 独立预览回归重跑为 18 项通过，新增 L5、L3、L3 回点 L5 三项；这是本轮结果，不等同于完整教学场景播放验证。
- 手动主标题定位（2026-10-22 按用户最新确认）：`ExecuteMainButtonStep` 先执行本标题事件激活模型，再由 `RestoreManualMainStartPose` 清理动画残留，恢复**前一个主按钮流程全部完成后的姿态**并冻结。通过 `CollectCompletedGroupPoses` 累积前置工序及全部调用遍的结束姿态，保留不同动画控制的节点；不触发历史事件。前置没有有效动画时，才回退到当前模块首个有效动画开始帧。重复点击同一主标题也采用这一规则。
- 手动转速定位：`SequenceRotationState` 首次定位前捕获关联 `SmoothAxisRotator` 基准，解释前面流程和目标步骤中持久化 UnityEvent 的转速、启停命令，调用 `RestoreMotionState` 清除后续转速及加减速惯性残留；不 Invoke 历史事件。主标题承接前面流程的主轴状态，当前标题的停转回调不会覆盖承接结果；步骤在本步/本遍事件全部执行后对齐状态，避免 Toggle 二次翻转。支持 Inspector 持久事件中的 Start/Stop/Toggle/SetRotating/SetTargetSpeed 等命令，不推断运行时 AddListener 或其他脚本内部的间接主轴修改。自动运行保持实际事件推进。
- 本次验证：2026-10-22 本轮在 Unity 编辑器重新实跑 `ManualStepPoseRegression`，15 项通过，覆盖主标题恢复前置结束姿态、重复点击同一标题、调用最后一遍、双视图转速承接、停转、回点及本遍 Toggle 顺序。报告 `Temp/ManualStepPoseRegression.json`；这是独立预览场景定向验证，不等同于完整教学场景回归。未保存或重载用户当前场景。

- 2026-10-21 新增编辑器面板：`SequentialSystem/Editor/SequentialButtonManagerPanel.cs`。Manager Inspector 提供步骤配置、全局设置、原始面板三个页签；支持名称搜索、类型标签、对象定位、勾选批量赋予动画器/延迟与第 0 层动画状态选择。子程序控制器提供按调用、步骤选择的配置视图。新面板支持工序、步骤、调用、分配步骤、动画条目的新增/复制/删除/上下移动；步骤和分配步骤可批量拖入 Button 或直接挂有 Button 的物体，跳过列表已有按钮。新建清空引用和事件，复制保留配置但清空该项自身的按钮引用。结构操作通过 SerializedProperty 写回，支持 Undo；只移除配置，不删除场景对象，也不自动修改其他组件引用。面板不迁移已有配置、不改变运行流程。

- 现有回归：`Assets/Editor/SequentialSceneRegression.cs`；菜单 `Tools/数控演示/运行场景回归检查`。要求打开并保存 SampleScene，编辑器编译完成且不在播放模式。
- 动画状态选择使用可搜索的 AdvancedDropdown，支持输入名称片段筛选及方向键/回车选择；保留手动输入和完整状态路径，普通步骤与子程序动画条目共用此选择器。
- 面板布局第二版：步骤和子程序分配以两行摘要列表显示（名称/类型及双动画配置）；添加入口在对应列表末尾，当前项操作位于详情区；工序设置、时间、事件、批量工具默认折叠。动画状态输入框旁直接搜索，避免另占一行。
- 回归通过真实场景播放验证：手动与自动、调用链、说明更新次数、双视图/字体、复位、完成事件去重、接续等待与受限模式等。报告：`Temp/SequentialSceneRegression.json`。
- 本次读取的既有报告是 `passed=true`、12 项检查、0 错误；这是已有结果，不代表本轮新运行，也不保证报告生成后代码未变。
- 构建工具：`WebGLBuildAudit.cs`；资源优化：`WebGLAssetOptimization.cs`。优化会改资产与配置，不能把它当作只读检查随意执行。
- 预览：`node Builds/serve-build.js`，服务 `Builds/WebGL-Optimized`，端口 8080。构建产物不自动跟随源码更新。
- `.meta` GUID、场景 fileID、序列化字段名、UnityEvent 方法名均是连接契约。修改前搜索源码与 `.unity/.prefab/.controller/.anim` 引用，优先保留兼容性。
- 工作区已有大量未提交源码/场景/字体/配置改动，以及未跟踪的新控制器和 Prefab；这些都是现状，不能擅自清理。
- 文档与代码旧注释发生冲突时，核对最新实现与场景数据。后续每个任务都重新检查相关差异与依赖，不能用一次阅读承诺绝对无误。
