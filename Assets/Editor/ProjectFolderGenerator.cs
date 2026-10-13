#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Unity 一键快速生成项目标准目录结构工具
/// </summary>
public static class ProjectFolderGenerator
{
    [MenuItem("Tools/Project Setup/Generate Folder Structure")]
    public static void GenerateFolders()
    {
        // 定义根路径（Assets 下的 _Project）
        string rootPath = "Assets/_Project";

        // 定义需要创建的相对路径列表（对应标准目录结构，已深度集成关卡场景美术子包与 Shaders 子包）
        string[] foldersToCreate = new string[]
        {
            "Art/Characters",
            "Art/场景模型/关卡合集/Level_01/Models",
            "Art/场景模型/关卡合集/Level_01/Materials",
            "Art/Materials",
            "Art/Shaders/Includes",
            "Art/Shaders/ShaderGraphs",
            "Art/Shaders/Standard",
            "Art/Textures",
            "Art/UI",
            "Audio/BGM",
            "Audio/SFX",
            "Prefabs/Characters",
            "Prefabs/Props",
            "Prefabs/UI",
            "Scenes",
            "Scripts/Framework",
            "Scripts/Gameplay",
            "Scripts/UI",
            "Scripts/UI/SequentialSystem",
            "Settings"
        };

        int createdCount = 0;

        // 开始创建文件夹
        foreach (string folder in foldersToCreate)
        {
            string fullPath = Path.Combine(rootPath, folder);
            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
                createdCount++;
                Debug.Log($"[Folder Generator] 成功创建文件夹: {fullPath}");
            }
        }

        // 刷新资源数据库，使新建的文件夹在 Unity Project 视图中可见
        AssetDatabase.Refresh();

        if (createdCount > 0)
        {
            Debug.Log($"[Folder Generator] 目录结构生成成功！共新建了 {createdCount} 个目录。");
        }
        else
        {
            Debug.Log("[Folder Generator] 所有标准目录结构已存在，无需重复创建。");
        }
    }
}
#endif