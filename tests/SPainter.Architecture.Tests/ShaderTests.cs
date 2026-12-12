using Microsoft.Extensions.Logging.Abstractions;
using SPainter.Core.Document;
using SPainter.Gpu;
using Vortice.Dxc;
using Xunit;

namespace SPainter.Architecture.Tests;

/// <summary>Mask shaders compile without a GPU. Category shaders are only built on first use in the app, so errors would show late.</summary>
public class ShaderTests
{
    static ShaderLibrary Library()
    {
        var dir = DirectoryShaderSource.FindRepoShaders() ?? throw new DirectoryNotFoundException("shaders folder");
        return new ShaderLibrary(new DirectoryShaderSource(dir), NullLogger.Instance);
    }

    [Theory]
    [InlineData("CSMaskOp")]
    [InlineData("CSPreviewPlane")]
    public void CompositeMaskShaders_Compile(string entry) => Assert.NotEmpty(Library().Get("composite.hlsl", entry, DxcShaderStage.Compute).Bytecode);

    [Fact]
    public void EveryGeneratorCategory_Compiles()
    {
        var shaders = Library();
        foreach (var category in MaskTypes.All.Where(t => t.IsProcedural || t.Category == MaskCategory.Images).Select(t => t.Category).Distinct())
            Assert.NotEmpty(shaders.Get("mask_gen.hlsl", "CSMaskGen", DxcShaderStage.Compute, "MASK_" + category.ToString().ToUpperInvariant()).Bytecode);
    }
}
