using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// ============================================================================
// WebGLBuildAudit —— WebGL 正式构建 + 包体体积审计工具
// ----------------------------------------------------------------------------
// 职责定位：
//   只负责"构建 + 测量"，不修改任何优化参数（压缩格式、字体、贴图、模型均不动）。
//   与 WebGLAssetOptimization.cs 构成"基准包 → 资源优化 → 优化包"的对比工作流，
//   用于量化每轮优化对包体的实际收益（如 31MB → 16MB 的度量依据）。
//
// 菜单入口（Tools/数控演示/）：
//   1. 构建 WebGL 基准包并统计体积 —— 输出到 Builds/WebGL-Baseline
//   2. 构建优化后的 WebGL 包并统计体积 —— 输出到 Builds/WebGL-Optimized
//
// 产物：
//   Builds/<目录名>-report.json —— 构建元信息 + 逐文件体积清单 + 按源资源聚合的体积归因
//   Builds/<目录名>-status.json —— 各阶段（切换平台/构建中/成功/失败）状态，供自动化轮询
//
// 自动化触发：向 Temp/RunWebGLBuildAudit.request 写入任意内容，脚本重载后自动执行。
//
// 跨域重载续跑设计：
//   切换构建平台会触发域重载（所有脚本内存状态清空），普通静态变量不可用；
//   因此用 SessionState（编辑器会话级存储）保存"待执行"标记与输出目录，
//   域重载完成后由静态构造函数 / DidReloadScripts 回调把流程接续下去。
// ============================================================================
[InitializeOnLoad]
public static class WebGLBuildAudit
{
    // SessionState 键：域重载后仍存续的运行状态（SessionState 生命周期 = 当前编辑器会话）
    private const string PendingKey = "WebGLBuildAudit.Pending";   // "有待执行的构建"标记
    private const string OutputKey = "WebGLBuildAudit.Output";    // 本次构建的输出目录
    private static string OutputDirectory => SessionState.GetString(OutputKey, "Builds/WebGL-Baseline");

    // 自动化请求文件：批处理脚本启动前写入即可触发一次默认（基准包）构建；读取后立即删除防止重复触发
    private const string RequestPath = "Temp/RunWebGLBuildAudit.request";

    // 阶段状态文件：与输出目录同名、加 -status.json 后缀，写入 Builds/ 下
    private static string StatusPath => OutputDirectory + "-status.json";

    /// <summary>report.json 中的单个条目：文件或源资源的路径 + 字节数</summary>
    [Serializable]
    private class Entry
    {
        public string path;
        public long bytes;
    }

    /// <summary>体积审计报告的完整结构（序列化为 Builds/*-report.json）</summary>
    [Serializable]
    private class Audit
    {
        public string result;                // 构建结果（Succeeded / Failed / Cancelled ...）
        public string unityVersion;         // 打包所用 Unity 版本，便于报告溯源
        public string compression;          // PlayerSettings 里的 WebGL 压缩格式（Gzip/Brotly/Disabled）
        public bool decompressionFallback;  // 是否启用解压回退（影响低版本浏览器兼容性）
        public bool developmentBuild;       // 是否开发包（本工具固定打正式包，恒为 false）
        public string[] scenes;             // 本次参与构建的场景清单
        public long buildSummaryBytes;      // BuildReport 汇总的总体积
        public long outputDirectoryBytes;    // 输出目录落盘后的实际字节数（含全部文件）
        public double buildSeconds;         // 构建耗时（秒）
        public string completedUtc;         // 完成时间（UTC，ISO 8601 格式）
        public List<Entry> files;           // 逐文件体积清单（降序，定位最大的文件）
        public List<Entry> packedAssets;    // 按源资源聚合的打包体积（回答"是谁撑大了包体"）
    }

    // 编辑器启动/域重载完成时执行：若上次因平台切换中断了构建，则在这里接续
    static WebGLBuildAudit()
    {
        if (SessionState.GetBool(PendingKey, false)) EditorApplication.delayCall += Resume;
    }

    /// <summary>
    /// 自动化入口：读取外部脚本写入的请求文件并触发默认（基准包）构建。
    /// 挂在 DidReloadScripts 上是为了确保所有脚本编译就绪后再执行，
    /// 避免请求文件在编辑器启动早期被处理时依赖尚未加载。
    /// </summary>
    [UnityEditor.Callbacks.DidReloadScripts]
    private static void ReadRequest()
    {
        if (!File.Exists(RequestPath)) return;
        File.Delete(RequestPath);
        SessionState.SetString(OutputKey, "Builds/WebGL-Baseline");
        SessionState.SetBool(PendingKey, true);
        EditorApplication.delayCall += Resume;
    }

    /// <summary>菜单入口：构建基准包（未做资源优化时的对照物）</summary>
    [MenuItem("Tools/数控演示/构建 WebGL 基准包并统计体积")]
    public static void Run()
    {
        SessionState.SetString(OutputKey, "Builds/WebGL-Baseline");
        SessionState.SetBool(PendingKey, true);
        Resume();
    }

    /// <summary>菜单入口：构建优化包（跑完 WebGLAssetOptimization 之后使用）</summary>
    [MenuItem("Tools/数控演示/构建优化后的 WebGL 包并统计体积")]
    public static void RunOptimized()
    {
        SessionState.SetString(OutputKey, "Builds/WebGL-Optimized");
        SessionState.SetBool(PendingKey, true);
        Resume();
    }

    /// <summary>把当前阶段写入 status.json（供自动化脚本轮询判断进度与失败原因）</summary>
    private static void WriteStatus(string phase, string detail)
    {
        Directory.CreateDirectory("Builds");
        File.WriteAllText(StatusPath, JsonUtility.ToJson(new Status { phase = phase, detail = detail }, true));
    }

    [Serializable]
    private class Status { public string phase; public string detail; }

    /// <summary>
    /// 构建流程的唯一实际入口，也是所有"中断后接续"路径的汇合点：
    /// 菜单点击、平台切换后的域重载、编译等待，最终都会回到这里。
    /// </summary>
    private static void Resume()
    {
        if (!SessionState.GetBool(PendingKey, false)) return;   // 没有待执行的构建则直接退出

        // 正在编译/导入资源时执行构建有风险，推迟到下一拍再试
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += Resume;
            return;
        }

        // 播放模式下拒绝构建（避免与运行时状态互相干扰），并落盘失败状态供自动化感知
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            SessionState.SetBool(PendingKey, false);
            WriteStatus("failed", "请先退出播放模式。");
            return;
        }

        try
        {
            // 当前平台不是 WebGL：先切平台。切换会触发域重载，当前调用栈随之销毁，
            // 所以这里只负责发起切换并重新登记 Resume；真正的构建由重载后的
            // 静态构造函数（见上）读取 SessionState 标记后接续执行。
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            {
                WriteStatus("switching", "正在切换到 WebGL 并导入资源；脚本重新加载后继续构建。");
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WebGL, BuildTarget.WebGL))
                    throw new InvalidOperationException("无法切换到 WebGL 构建平台。");
                // 平台切换后的程序集重载会通过静态初始化继续。
                EditorApplication.delayCall += Resume;
                return;
            }

            // 已在 WebGL 平台：消耗掉"待执行"标记，正式开始构建
            SessionState.SetBool(PendingKey, false);
            Build();
        }
        catch (Exception error)
        {
            // 任何异常都落盘 status.json 并打印完整堆栈，方便自动化与人工排查；
            // 同时清掉待执行标记，避免下次域重载后意外重启构建
            SessionState.SetBool(PendingKey, false);
            WriteStatus("failed", error.ToString());
            Debug.LogException(error);
        }
    }

    /// <summary>
    /// 正式构建并产出体积审计报告。
    /// 使用 BuildOptions.DetailedBuildReport（构建会略慢），换取"按源资源归因"的体积明细。
    /// </summary>
    private static void Build()
    {
        // 前置守卫 1：Build Settings 里必须有启用的场景，否则打出空包
        string[] scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        if (scenes.Length == 0) throw new InvalidOperationException("构建列表没有启用的场景。");

        // 前置守卫 2：输出目录必须为空——防止静默覆盖上一次的基准/优化包，导致对照数据丢失
        if (Directory.Exists(OutputDirectory) && Directory.EnumerateFileSystemEntries(OutputDirectory).Any())
            throw new InvalidOperationException("输出目录已有内容；请先归档现有构建包，避免覆盖。");

        WriteStatus("building", "正在构建正式 WebGL 包并收集 DetailedBuildReport。");
        Directory.CreateDirectory(OutputDirectory);

        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = OutputDirectory,
            target = BuildTarget.WebGL,
            options = BuildOptions.DetailedBuildReport   // 关键：收集逐资源的打包体积明细
        });

        // 组装审计报告：构建元信息 + 逐文件清单 + 按源资源聚合的体积归因
        var audit = new Audit
        {
            result = report.summary.result.ToString(),
            unityVersion = Application.unityVersion,
            compression = PlayerSettings.WebGL.compressionFormat.ToString(),
            decompressionFallback = PlayerSettings.WebGL.decompressionFallback,
            developmentBuild = false,
            scenes = scenes,
            buildSummaryBytes = (long)report.summary.totalSize,
            buildSeconds = report.summary.totalTime.TotalSeconds,
            completedUtc = DateTime.UtcNow.ToString("O"),

            // 逐文件清单：扫描输出目录全部文件，转为相对路径并按体积降序（最大的文件一眼可见）
            files = Directory.GetFiles(OutputDirectory, "*", SearchOption.AllDirectories)
                .Select(path => new Entry { path = path.Substring(OutputDirectory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/'), bytes = new FileInfo(path).Length })
                .OrderByDescending(file => file.bytes).ToList(),

            // 体积归因：把 DetailedBuildReport 的 packedAssets 按"源资源路径"分组求和，
            // 得到每个源资产（贴图/字体/模型/...）最终在包内占用的字节数。
            packedAssets = report.packedAssets.SelectMany(asset => asset.contents)
                .GroupBy(asset => asset.sourceAssetPath)
                .Select(group => new Entry { path = group.Key, bytes = group.Sum(asset => (long)asset.packedSize) })
                .OrderByDescending(asset => asset.bytes).ToList()
        };
        audit.outputDirectoryBytes = audit.files.Sum(file => file.bytes);

        // 报告与最终状态落盘；对比"基准包/优化包"两份 report.json 即可量化优化收益
        File.WriteAllText(OutputDirectory + "-report.json", JsonUtility.ToJson(audit, true));
        WriteStatus(report.summary.result == BuildResult.Succeeded ? "succeeded" : "failed", audit.result);
        Debug.Log($"[WebGL 构建] {audit.result}，输出目录 {audit.outputDirectoryBytes / 1048576.0:F2} MiB。");
    }
}
