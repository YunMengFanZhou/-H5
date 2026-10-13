using UnityEngine;

// 所有适配器共用的输入/输出校验，禁止 NaN、Infinity 和零尺寸进入布局。
public static class UIAdaptationMath
{
    public static bool IsFinite(float value)
        => !float.IsNaN(value) && !float.IsInfinity(value);

    public static bool IsPositiveSize(Vector2 size)
        => IsFinite(size.x) && IsFinite(size.y) && size.x > 0f && size.y > 0f;

    public static Vector2 SanitizeReference(Vector2 size)
        => new Vector2(IsFinite(size.x) && size.x >= 1f ? size.x : 1920f,
                       IsFinite(size.y) && size.y >= 1f ? size.y : 1080f);
}
