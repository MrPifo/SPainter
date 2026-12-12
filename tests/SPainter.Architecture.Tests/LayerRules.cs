using System.Reflection;
using NetArchTest.Rules;
using Xunit;

namespace SPainter.Architecture.Tests;

/// <summary>Dependency direction: Core ← Gpu ← Rendering ← Engine ← App, Core ← IO ← Application ← App. Lower layers never see UI or GPU types they should not know.</summary>
public class LayerRules
{
    static readonly Assembly Core = typeof(Core.Commands.CommandBus).Assembly;
    static readonly Assembly Gpu = typeof(Gpu.GpuDevice).Assembly;
    static readonly Assembly Rendering = typeof(Rendering.ViewportRenderer).Assembly;
    static readonly Assembly Application = typeof(Application.EditorSession).Assembly;
    static readonly Assembly IO = typeof(IO.Mesh.MeshImporter).Assembly;
    static readonly Assembly Engine = typeof(Engine.MaterialEngine).Assembly;
    static readonly Assembly Export = typeof(Export.Exporter).Assembly;
    static readonly Assembly Mcp = typeof(Mcp.McpHost).Assembly;

    static void AssertNoDependency(Assembly a, params string[] forbidden)
    {
        var r = Types.InAssembly(a).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
        Assert.True(r.IsSuccessful, $"{a.GetName().Name} must not depend on {string.Join(", ", forbidden)}. Offenders: {string.Join(", ", r.FailingTypeNames ?? [])}");
    }

    [Fact] public void Core_IsPure() => AssertNoDependency(Core, "Vortice", "Avalonia", "SPainter.Gpu", "SPainter.Rendering", "SPainter.Application", "SPainter.App", "Microsoft.Extensions.Logging");
    [Fact] public void Gpu_HasNoUiOrRendering() => AssertNoDependency(Gpu, "Avalonia", "SPainter.Rendering", "SPainter.Application", "SPainter.App");
    [Fact] public void Rendering_HasNoUi() => AssertNoDependency(Rendering, "Avalonia", "SPainter.Application", "SPainter.App");
    [Fact] public void Application_HasNoUi() => AssertNoDependency(Application, "Avalonia", "SPainter.App", "SPainter.Engine");
    [Fact] public void IO_HasNoGpuOrUi() => AssertNoDependency(IO, "Avalonia", "Vortice", "SPainter.Gpu", "SPainter.Rendering", "SPainter.Engine", "SPainter.Application", "SPainter.App");
    [Fact] public void Export_HasNoUi() => AssertNoDependency(Export, "Avalonia", "SPainter.Application", "SPainter.App", "SPainter.Mcp");
    [Fact] public void Mcp_HasNoUi() => AssertNoDependency(Mcp, "Avalonia", "SPainter.App");
    [Fact] public void Engine_HasNoUi() => AssertNoDependency(Engine, "Avalonia", "SPainter.Application", "SPainter.App", "SPainter.IO");

    [Fact]
    public void Document_IsChangedOnlyByCommands()
    {
        var setters = Core.GetTypes().Where(t => t.Namespace == "SPainter.Core.Document")
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(p => p.SetMethod is { IsPublic: true } && !p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.Name == "IsExternalInit"))
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}").ToList();
        Assert.True(setters.Count == 0, "Public setters on document types bypass the command bus: " + string.Join(", ", setters));
    }
}
