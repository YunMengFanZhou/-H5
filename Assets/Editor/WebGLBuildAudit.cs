using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// 正式 WebGL 基准构建及体积报告；不调整项目压缩、字体、模型等优化参数。
[InitializeOnLoad]
public static class WebGLBuildAudit
{
    private const string PendingKey = "WebGLBuildAudit.Pending";
    private const string OutputKey = "WebGLBuildAudit.Output";
    private static string OutputDirectory => SessionState.GetString(OutputKey, "Builds/WebGL-Baseline");
    private const string RequestPath = "Temp/RunWebGLBuildAudit.request";
    private static string StatusPath => OutputDirectory + "-status.json";

    [Serializable]
    private class Entry
    {
        public string path;
        public long bytes;
    }

    [Serializable]
    private class Audit
    {
        public string result;
        public string unityVersion;
        public string compression;
        public bool decompressionFallback;
        public bool developmentBuild;
        public string[] scenes;
        public long buildSummaryBytes;
        public long outputDirectoryBytes;
        public double buildSeconds;
        public string completedUtc;
        public List<Entry> files;
        public List<Entry> packedAssets;
    }

    static WebGLBuildAudit()
    {
        if (SessionState.GetBool(PendingKey, false)) EditorApplication.delayCall += Resume;
    }

    [UnityEditor.Callbacks.DidReloadScripts]
    private static void ReadRequest()
    {
        if (!File.Exists(RequestPath)) return;
        File.Delete(RequestPath);
        SessionState.SetString(OutputKey, "Builds/WebGL-Baseline");
        SessionState.SetBool(PendingKey, true);
        EditorApplication.delayCall += Resume;
    }

    [MenuItem("Tools/数控演示/构建 WebGL 基准包并统计体积")]
    public static void Run()
    {
        SessionState.SetString(OutputKey, "Builds/WebGL-Baseline");
        SessionState.SetBool(PendingKey, true);
        Resume();
    }

    [MenuItem("Tools/数控演示/构建优化后的 WebGL 包并统计体积")]
    public static void RunOptimized()
    {
        SessionState.SetString(OutputKey, "Builds/WebGL-Optimized");
        SessionState.SetBool(PendingKey, true);
        Resume();
    }

    private static void WriteStatus(string phase, string detail)
    {
        Directory.CreateDirectory("Builds");
        File.WriteAllText(StatusPath, JsonUtility.ToJson(new Status { phase = phase, detail = detail }, true));
    }

    [Serializable]
    private class Status { public string phase; public string detail; }

    private static void Resume()
    {
        if (!SessionState.GetBool(PendingKey, false)) return;
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += Resume;
            return;
        }
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            SessionState.SetBool(PendingKey, false);
            WriteStatus("failed", "请先退出播放模式。");
            return;
        }
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            {
                WriteStatus("switching", "正在切换到 WebGL 并导入资源；脚本重新加载后继续构建。");
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WebGL, BuildTarget.WebGL))
                    throw new InvalidOperationException("无法切换到 WebGL 构建平台。");
                // 平台切换后的程序集重载会通过静态初始化继续。
                EditorApplication.delayCall += Resume;
                return;
            }
            SessionState.SetBool(PendingKey, false);
            Build();
        }
        catch (Exception error)
        {
            SessionState.SetBool(PendingKey, false);
            WriteStatus("failed", error.ToString());
            Debug.LogException(error);
        }
    }

    private static void Build()
    {
        string[] scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
        if (scenes.Length == 0) throw new InvalidOperationException("构建列表没有启用的场景。");
        if (Directory.Exists(OutputDirectory) && Directory.EnumerateFileSystemEntries(OutputDirectory).Any())
            throw new InvalidOperationException("输出目录已有内容；请先归档现有构建包，避免覆盖。");
        WriteStatus("building", "正在构建正式 WebGL 包并收集 DetailedBuildReport。");
        Directory.CreateDirectory(OutputDirectory);
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = OutputDirectory,
            target = BuildTarget.WebGL,
            options = BuildOptions.DetailedBuildReport
        });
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
            files = Directory.GetFiles(OutputDirectory, "*", SearchOption.AllDirectories)
                .Select(path => new Entry { path = path.Substring(OutputDirectory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/'), bytes = new FileInfo(path).Length })
                .OrderByDescending(file => file.bytes).ToList(),
            packedAssets = report.packedAssets.SelectMany(asset => asset.contents)
                .GroupBy(asset => asset.sourceAssetPath)
                .Select(group => new Entry { path = group.Key, bytes = group.Sum(asset => (long)asset.packedSize) })
                .OrderByDescending(asset => asset.bytes).ToList()
        };
        audit.outputDirectoryBytes = audit.files.Sum(file => file.bytes);
        File.WriteAllText(OutputDirectory + "-report.json", JsonUtility.ToJson(audit, true));
        WriteStatus(report.summary.result == BuildResult.Succeeded ? "succeeded" : "failed", audit.result);
        Debug.Log($"[WebGL 构建] {audit.result}，输出目录 {audit.outputDirectoryBytes / 1048576.0:F2} MiB。");
    }
}
