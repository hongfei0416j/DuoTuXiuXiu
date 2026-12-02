using Avalonia;

namespace DuoTuXiuXiu.Models;

/// <summary>
/// 一次排版请求的参数。与具体渲染无关，便于单独测试与扩展。
/// </summary>
public sealed record LayoutSpec(
    CollageLayoutKind Kind,
    int Columns = 0,
    int Rows = 0,
    double HeroFraction = 0.6,
    int SideColumns = 0,
    bool HeroOnLeft = true,
    bool Manual = false,
    LayoutDefinition? Definition = null,
    /// <summary>
    /// 用户在预览里拖动分隔线后得到的自定义格子矩形，归一化到 0~1（相对整个画布）。
    /// 数量必须与图片格子数一致；为空时走正常的版式算法。
    /// </summary>
    IReadOnlyList<Rect>? CustomRects = null);
