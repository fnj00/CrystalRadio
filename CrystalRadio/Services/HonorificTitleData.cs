using System.Numerics;

namespace CrystalRadio.Services;

internal sealed class HonorificTitleData
{
    public string? Title { get; set; }
    public bool IsPrefix { get; set; } = true;
    public bool IsOriginal { get; set; } = false;

    public Vector3? Color { get; set; }
    public Vector3? Glow { get; set; }
    public Vector3? Color3 { get; set; }
    public int? GradientColourSet { get; set; }
    public int? GradientAnimationStyle { get; set; }
}
