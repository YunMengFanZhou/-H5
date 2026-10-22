# 项目协作导航

开始处理本项目任务时，先阅读 `PROJECT_MAP.md`，再核对相关脚本、当前场景/Prefab 序列化配置和工作区差异。文档描述的是 2026-10-20 的磁盘状态，不能替代对最新代码的检查。

- 当前发布场景是 `Assets/_Project/Scenes/SampleScene.unity`，不是 `Main.unity`。
- 用户确认使用 Unity 6（版本记录 `6000.0.70f1`）；不要根据团结相关插件依赖将开发引擎判断为团结引擎。
- 核心流程位于 `Assets/_Project/Scripts/UI/SequentialSystem/`。
- 场景、Prefab、Animator 与 Inspector UnityEvent 共同决定行为；修改前同时检查代码引用和序列化引用。
- 保留用户已有未提交修改；不要顺手回退、格式化或重建无关资源。
- 保留 `.meta` GUID。序列化字段改名需通过 `FormerlySerializedAs` 或明确迁移保护现有数据。
- 修改序列推进后，优先使用已有 `SequentialSceneRegression` 进行匹配范围的验证，并明确区分旧报告与本次运行结果。
