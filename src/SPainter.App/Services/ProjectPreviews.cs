using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SPainter.Application;

namespace SPainter.App.Services;

/// <summary>What the start screen knows about a project without opening it.</summary>
public sealed record ProjectInfo(int Resolution, string Workflow, string Mesh, int Sets, int Layers);

/// <summary>A small picture and a few facts per project file, written when the project is saved.</summary>
public static class ProjectPreviews
{
    const int Width = 640, Height = 480;
    static string Folder => Path.Combine(AppServices.DataDir, "previews");
    static string Base(string project) => Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant()))));

    public static void Capture(EditorSession session)
    {
        // Right away on the UI thread: saving on the way out closes the window directly afterwards.
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => Capture(session)); return; }
        if (session.FilePath is not { } file || session != AppServices.Session || AppServices.IsBaking || AppServices.Gpu?.Engine.IsStroking == true) return;
        if (Path.GetFullPath(file).Equals(Path.GetFullPath(AppServices.RecoveryFile), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if (AppServices.Viewport?.RenderThumbnail(Width, Height) is not { } png) return;
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Base(file) + ".png", png);
            var project = session.Project;
            var mesh = project.Mesh.IsDefaultMesh ? "Default preview mesh" : Path.GetFileName(project.Mesh.SourcePath) ?? "";
            var info = new ProjectInfo(project.ActiveSets.Max(s => s.Resolution), project.Workflow.ToString(), mesh, project.ActiveSets.Count(),
                project.Descendants().OfType<SPainter.Core.Document.Layer>().Count());
            File.WriteAllText(Base(file) + ".json", JsonSerializer.Serialize(info));
        }
        catch (Exception e) { AppServices.Log<EditorSession>().LogWarning(e, "Project preview failed: {Path}", file); }
    }

    public static (Bitmap? Picture, ProjectInfo? Info) Load(string project)
    {
        var path = Base(project);
        try
        {
            return (File.Exists(path + ".png") ? new Bitmap(path + ".png") : null,
                File.Exists(path + ".json") ? JsonSerializer.Deserialize<ProjectInfo>(File.ReadAllText(path + ".json")) : null);
        }
        catch (Exception) { return (null, null); }
    }
}
