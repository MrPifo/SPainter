using System.Numerics;

namespace SPainter.Core.Document;

/// <summary>
/// How a project describes surfaces. Metallic: base color + metalness. Specular: albedo (diffuse) + specular color.
/// Roughness is stored in both; specular projects show and export it as smoothness.
/// </summary>
public enum MaterialWorkflow { Metallic, Specular }

public static class Workflows
{
    /// <summary>Reflection of a non-metal (linear), also the default specular color.</summary>
    public const float Dielectric = 0.04f;

    /// <summary>A base color with metalness as albedo and specular color (linear).</summary>
    public static (Vector3 Albedo, Vector3 Specular) ToSpecular(Vector3 baseColor, float metallic) =>
        (baseColor * (1 - metallic), Vector3.Lerp(new Vector3(Dielectric), baseColor, metallic));
    /// <summary>The way back: a bright specular color means metal.</summary>
    public static (Vector3 BaseColor, float Metallic) ToMetallic(Vector3 albedo, Vector3 specular) =>
        Math.Max(specular.X, Math.Max(specular.Y, specular.Z)) > 0.2f ? (specular, 1) : (albedo, 0);
}
