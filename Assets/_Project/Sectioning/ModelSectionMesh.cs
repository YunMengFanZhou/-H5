using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 把原网格沿平面裁开，再用平面轮廓补上切面。原三角形按各自材质保留，补面的三角形放到最后一个子网格。
/// </summary>
internal sealed class ModelSectionMesh
{
    private static readonly Vector4 DefaultTangent = new Vector4(1f, 0f, 0f, 1f);

    internal sealed class FrameBudget
    {
        // WebGL 在主线程算网格。时间到了先让一帧，免得拖动没反应。
        private double deadline;

        internal void BeginFrame(float milliseconds) =>
            deadline = Time.realtimeSinceStartupAsDouble + Mathf.Clamp(milliseconds, 0.5f, 8f) * 0.001d;
        internal bool Exhausted => Time.realtimeSinceStartupAsDouble >= deadline;
    }

    private readonly struct Edge
    {
        internal readonly Vector2 lower;
        internal readonly Vector2 upper;
        internal readonly float slope;

        internal Edge(Vector2 a, Vector2 b)
        {
            lower = a.y <= b.y ? a : b;
            upper = a.y <= b.y ? b : a;
            slope = (upper.x - lower.x) / (upper.y - lower.y);
        }

        internal float At(float height) => lower.x + (height - lower.y) * slope;
    }

    private readonly Vector3[] sourcePositions;
    private readonly Vector3[] sourceNormals;
    private readonly Vector4[] sourceTangents;
    private readonly Color32[] sourceColors;
    private readonly List<Vector4>[] sourceUVs = new List<Vector4>[8];
    private readonly List<int> uvChannels = new();
    private readonly int[][] sourceTriangles;
    private readonly float[] projections;
    private readonly int[] remap;
    private readonly int[] triangle = new int[3];
    private readonly int[] polygon = new int[4];
    private readonly Vector3[] intersections = new Vector3[2];
    private readonly List<Vector3> positions = new();
    private readonly List<Vector3> normals = new();
    private readonly List<Vector4> tangents = new();
    private readonly List<Color32> colors = new();
    private readonly List<Vector4>[] uvs = new List<Vector4>[8];
    private readonly List<int>[] triangles;
    private readonly List<Edge> edges = new();
    private readonly List<Edge> activeEdges = new();
    private readonly List<float> heights = new();
    private readonly Comparison<Edge> compareAtHeight;
    private readonly float epsilon;
    private float middleHeight;
    private float planeOffset;
    private bool hasProjections;
    private Vector3 origin;
    private Vector3 capOrigin;
    private Vector3 normal;
    private Vector3 axisX;
    private Vector3 axisY;

    /// <summary>读取源网格各通道，为每次切面计算留出可复用的列表。</summary>
    /// <param name="source">已开启 Read/Write 的三角形网格。</param>
    internal ModelSectionMesh(Mesh source)
    {
        sourcePositions = source.vertices;
        sourceNormals = source.normals;
        sourceTangents = source.tangents;
        sourceColors = source.colors32;
        sourceTriangles = new int[source.subMeshCount][];
        triangles = new List<int>[source.subMeshCount + 1];
        for (int i = 0; i < sourceTriangles.Length; i++)
        {
            sourceTriangles[i] = source.GetTriangles(i);
            triangles[i] = new List<int>();
        }

        triangles[triangles.Length - 1] = new List<int>();
        for (int channel = 0; channel < sourceUVs.Length; channel++)
        {
            if (source.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel)))
            {
                sourceUVs[channel] = new List<Vector4>();
                source.GetUVs(channel, sourceUVs[channel]);
            }
            // 切面自己生成 UV0。原模型没 UV 也能给切面贴图。
            if (channel == 0 || sourceUVs[channel] != null)
            {
                uvs[channel] = new List<Vector4>();
                uvChannels.Add(channel);
            }
        }

        projections = new float[sourcePositions.Length];
        remap = new int[sourcePositions.Length];
        epsilon = Mathf.Max(1e-9f, source.bounds.extents.magnitude * 1e-7f);
        compareAtHeight = (a, b) => a.At(middleHeight).CompareTo(b.At(middleHeight));
    }

    /// <summary>裁开三角形并封住切口。法线没变时复用原顶点在该轴上的投影。</summary>
    /// <param name="mesh">结果写入的 Mesh。</param>
    /// <param name="plane">网格局部空间的剖切平面。</param>
    /// <param name="sourceBounds">原网格的本地包围盒，供选择截面坐标原点。</param>
    /// <param name="budget">主线程每帧可用于剖切的时间。</param>
    /// <param name="capOffset">只加到补面顶点的本地位置偏移。</param>
    /// <returns>达到时间预算时让出一帧，随后继续的计算序列。</returns>
    internal IEnumerable<object> WriteSection(Mesh mesh, Plane plane, Bounds sourceBounds, FrameBudget budget, Vector3 capOffset)
    {
        positions.Clear();
        normals.Clear();
        tangents.Clear();
        colors.Clear();
        edges.Clear();
        heights.Clear();
        activeEdges.Clear();
        foreach (int channel in uvChannels) uvs[channel].Clear();

        Vector3 newNormal = plane.normal;
        if (!hasProjections || !normal.Equals(newNormal))
        {
            hasProjections = false;
            for (int i = 0; i < projections.Length; i++)
            {
                projections[i] = Vector3.Dot(newNormal, sourcePositions[i]);
                if ((i & 511) == 511 && budget.Exhausted) yield return null;
            }
            normal = newNormal;
            hasProjections = true;
            axisX = Vector3.Cross(Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right, normal).normalized;
            axisY = Vector3.Cross(normal, axisX);
        }
        origin = plane.ClosestPointOnPlane(sourceBounds.center);
        // 防闪偏移只移最终补面的顶点，轮廓和 UV 继续按原平面算。
        capOrigin = origin + capOffset;
        planeOffset = -plane.distance;
        Array.Fill(remap, -1);

        int batch = 0;
        for (int submesh = 0; submesh < sourceTriangles.Length; submesh++)
        {
            List<int> output = triangles[submesh];
            output.Clear();
            int[] indices = sourceTriangles[submesh];
            for (int i = 0; i < indices.Length; i += 3)
            {
                triangle[0] = indices[i];
                triangle[1] = indices[i + 1];
                triangle[2] = indices[i + 2];
                ClipTriangle(output);
                // 每处理一小批三角形就看一下还剩多少帧时间。
                if ((++batch & 127) == 0 && budget.Exhausted) yield return null;
            }
        }

        foreach (object wait in FillCap(triangles[triangles.Length - 1], budget)) yield return wait;
        if (budget.Exhausted) yield return null;

        // 等裁剪和补面都算完再写 Mesh，避免显示一半结果。
        mesh.Clear();
        IndexFormat format = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        if (mesh.indexFormat != format) mesh.indexFormat = format;
        mesh.SetVertices(positions, 0, positions.Count, MeshUpdateFlags.DontRecalculateBounds);
        if (sourceNormals.Length != 0)
        {
            mesh.SetNormals(normals);
        }

        mesh.SetTangents(tangents);
        if (sourceColors.Length != 0) mesh.SetColors(colors);
        foreach (int channel in uvChannels)
        {
            mesh.SetUVs(channel, uvs[channel]);
        }

        mesh.subMeshCount = triangles.Length;
        for (int i = 0; i < triangles.Length; i++)
        {
            mesh.SetIndices(triangles[i], MeshTopology.Triangles, i, false);
        }

        mesh.RecalculateBounds();
        if (sourceNormals.Length == 0 && positions.Count != 0) mesh.RecalculateNormals();
    }

    private void ClipTriangle(List<int> output)
    {
        bool firstKept = projections[triangle[0]] <= planeOffset;
        if (firstKept == (projections[triangle[1]] <= planeOffset) && firstKept == (projections[triangle[2]] <= planeOffset))
        {
            if (firstKept)
            {
                output.Add(MapVertex(triangle[0]));
                output.Add(MapVertex(triangle[1]));
                output.Add(MapVertex(triangle[2]));
            }
            return;
        }

        int count = 0;
        int cuts = 0;
        for (int i = 0; i < 3; i++)
        {
            int a = triangle[i];
            int b = triangle[(i + 1) % 3];
            bool kept = projections[a] <= planeOffset;
            if (kept) polygon[count++] = MapVertex(a);
            if (kept == (projections[b] <= planeOffset)) continue;

            // 相邻三角形共用一条边时，按同一个顶点顺序插值，切口才能接严。
            int start = Mathf.Min(a, b);
            int end = Mathf.Max(a, b);
            float t = (planeOffset - projections[start]) / (projections[end] - projections[start]);
            int vertex = t <= 0f ? MapVertex(start) : t >= 1f ? MapVertex(end) : WriteVertex(start, end, t);
            polygon[count++] = vertex;
            intersections[cuts++] = positions[vertex];
        }

        for (int i = 2; i < count; i++)
        {
            if (polygon[0] == polygon[i - 1] || polygon[0] == polygon[i] || polygon[i - 1] == polygon[i]) continue;
            output.Add(polygon[0]);
            output.Add(polygon[i - 1]);
            output.Add(polygon[i]);
        }

        Vector2 lower = Project(intersections[0]);
        Vector2 upper = Project(intersections[1]);
        if (Mathf.Abs(lower.y - upper.y) > epsilon)
        {
            var edge = new Edge(lower, upper);
            edges.Add(edge);
            heights.Add(edge.lower.y);
            heights.Add(edge.upper.y);
        }
    }

    private int MapVertex(int source)
    {
        int index = remap[source];
        if (index < 0)
        {
            // 留在切面这一侧的原顶点直接用，新切出来的点才插值。
            index = positions.Count;
            remap[source] = index;
            positions.Add(sourcePositions[source]);
            if (sourceNormals.Length != 0) normals.Add(sourceNormals[source]);
            tangents.Add(sourceTangents.Length != 0 ? sourceTangents[source] : DefaultTangent);
            if (sourceColors.Length != 0) colors.Add(sourceColors[source]);
            foreach (int channel in uvChannels) uvs[channel].Add(sourceUVs[channel]?[source] ?? Vector4.zero);
        }
        return index;
    }

    private int WriteVertex(int a, int b, float t)
    {
        int index = positions.Count;
        positions.Add(Vector3.LerpUnclamped(sourcePositions[a], sourcePositions[b], t));
        if (sourceNormals.Length != 0) normals.Add(Vector3.LerpUnclamped(sourceNormals[a], sourceNormals[b], t).normalized);
        tangents.Add(sourceTangents.Length != 0 ? Vector4.LerpUnclamped(sourceTangents[a], sourceTangents[b], t) : DefaultTangent);
        if (sourceColors.Length != 0) colors.Add(Color32.LerpUnclamped(sourceColors[a], sourceColors[b], t));
        foreach (int channel in uvChannels)
        {
            List<Vector4> sourceChannel = sourceUVs[channel];
            uvs[channel].Add(sourceChannel != null ? Vector4.LerpUnclamped(sourceChannel[a], sourceChannel[b], t) : Vector4.zero);
        }
        return index;
    }

    private Vector2 Project(Vector3 point)
    {
        Vector3 offset = point - origin;
        return new Vector2(Vector3.Dot(offset, axisX), Vector3.Dot(offset, axisY));
    }

    /// <summary>按轮廓高度逐行补面。当前行的交点不是成对的时跳过。</summary>
    /// <param name="output">最后一个子网格的索引列表。</param>
    /// <param name="budget">这一帧的计算预算。</param>
    /// <returns>可暂停再继续的补面序列。</returns>
    private IEnumerable<object> FillCap(List<int> output, FrameBudget budget)
    {
        output.Clear();
        edges.Sort((a, b) => a.lower.y.CompareTo(b.lower.y));
        heights.Sort();
        int next = 0;
        for (int row = 1; row < heights.Count; row++)
        {
            if ((row & 31) == 0 && budget.Exhausted) yield return null;
            float bottom = heights[row - 1];
            float top = heights[row];
            if (top - bottom <= epsilon) continue;

            // 横扫一行时，轮廓两两配对，只填配对之间的区域，孔洞和彼此分开的截面可以保留。
            middleHeight = (bottom + top) * 0.5f;
            while (next < edges.Count && edges[next].lower.y < middleHeight)
            {
                activeEdges.Add(edges[next++]);
            }
            for (int i = activeEdges.Count - 1; i >= 0; i--)
            {
                if (activeEdges[i].upper.y <= middleHeight) activeEdges.RemoveAt(i);
            }
            if (activeEdges.Count % 2 != 0) continue;

            activeEdges.Sort(compareAtHeight);
            for (int i = 0; i < activeEdges.Count; i += 2)
            {
                Edge left = activeEdges[i];
                Edge right = activeEdges[i + 1];
                if (right.At(middleHeight) - left.At(middleHeight) <= epsilon) continue;

                int index = positions.Count;
                AddCapVertex(left.At(bottom), bottom);
                AddCapVertex(right.At(bottom), bottom);
                AddCapVertex(right.At(top), top);
                AddCapVertex(left.At(top), top);
                output.Add(index);
                output.Add(index + 1);
                output.Add(index + 2);
                output.Add(index);
                output.Add(index + 2);
                output.Add(index + 3);
            }
        }
    }

    private void AddCapVertex(float x, float y)
    {
        positions.Add(capOrigin + axisX * x + axisY * y);
        if (sourceNormals.Length != 0) normals.Add(normal);
        // 切线沿 UV 的 X 轴，切面材质的法线贴图要用。
        tangents.Add(new Vector4(axisX.x, axisX.y, axisX.z, 1f));
        if (sourceColors.Length != 0) colors.Add(new Color32(255, 255, 255, 255));
        foreach (int channel in uvChannels)
        {
            uvs[channel].Add(new Vector4(x, y, 0f, 0f));
        }
    }
}
