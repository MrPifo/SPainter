using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SPainter.App.Services;
using SPainter.Core.Document;

namespace SPainter.App.ViewModels;

/// <summary>One project on the start screen.</summary>
public sealed partial class StartProjectViewModel : ObservableObject
{
    public string Path { get; }
    public string Name { get; }
    public Bitmap? Picture { get; }
    public bool HasNoPicture => Picture == null;
    public string Summary { get; }
    public string Resolution { get; }
    public string Workflow { get; }
    public string Mesh { get; }
    public string Sets { get; }
    public string Layers { get; }
    public string Changed { get; }
    public string Size { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    public StartProjectViewModel(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileNameWithoutExtension(path);
        var file = new FileInfo(path);
        Changed = file.LastWriteTime.ToString("g");
        Size = $"{Math.Max(0.1, file.Length / 1024.0 / 1024):0.#} MB";
        (Picture, var info) = ProjectPreviews.Load(path);
        // Projects saved before the preview existed only show what the file system knows.
        (Resolution, Workflow, Mesh, Sets, Layers) = info == null ? ("–", "–", "–", "–", "–")
            : (info.Resolution.ToString(), info.Workflow, info.Mesh, info.Sets.ToString(), info.Layers.ToString());
        Summary = info == null ? file.LastWriteTime.ToString("d") : $"{info.Resolution} · {info.Workflow}";
    }
}

/// <summary>Choices for a new project.</summary>
public sealed record NewProjectOptions(MaterialWorkflow Workflow, int Resolution, string? Mesh);

/// <summary>Recent and all known projects, the selected one, and the settings of a new project.</summary>
public sealed partial class StartViewModel : ObservableObject
{
    const int RecentShown = 4;
    List<StartProjectViewModel> _all = [], _recent = [];
    public ObservableCollection<StartProjectViewModel> Recent { get; } = [];
    public ObservableCollection<StartProjectViewModel> All { get; } = [];
    public static IReadOnlyList<string> Workflows { get; } = Enum.GetNames<MaterialWorkflow>();
    public static IReadOnlyList<string> Resolutions => TextureSetsToolViewModel.Resolutions;
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool Empty { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowDetails))] public partial StartProjectViewModel? Selected { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowDetails))] public partial bool IsNew { get; set; }
    public bool ShowDetails => !IsNew && Selected != null;
    [ObservableProperty] public partial string Workflow { get; set; } = nameof(MaterialWorkflow.Metallic);
    [ObservableProperty] public partial string Resolution { get; set; } = "2048";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MeshName), nameof(HasMesh))] public partial string? MeshPath { get; set; }
    public string MeshName => MeshPath == null ? "Default preview mesh" : System.IO.Path.GetFileName(MeshPath);
    public bool HasMesh => MeshPath != null;

    public NewProjectOptions NewProject => new(Enum.Parse<MaterialWorkflow>(Workflow), int.Parse(Resolution), MeshPath);

    public void Load()
    {
        var state = AppState.Current;
        var items = state.Recent.Concat(state.Projects).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).Select(p => new StartProjectViewModel(p)).ToList();
        _recent = items.Where(i => state.Recent.Contains(i.Path, StringComparer.OrdinalIgnoreCase)).Take(RecentShown).ToList();
        _all = items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        (Search, IsNew, MeshPath) = ("", items.Count == 0, null);
        Filter();
        Select(_recent.FirstOrDefault() ?? _all.FirstOrDefault());
        if (items.Count == 0) IsNew = true;
    }

    public void Select(StartProjectViewModel? project)
    {
        if (Selected != null) Selected.IsSelected = false;
        Selected = project;
        if (project != null) { project.IsSelected = true; IsNew = false; }
    }

    public void Forget()
    {
        if (Selected is not { } project) return;
        AppState.Forget(project.Path);
        Load();
    }

    partial void OnSearchChanged(string value) => Filter();

    void Filter()
    {
        bool Matches(StartProjectViewModel p) => p.Name.Contains(Search, StringComparison.OrdinalIgnoreCase);
        Recent.Clear();
        foreach (var p in _recent.Where(Matches)) Recent.Add(p);
        All.Clear();
        foreach (var p in _all.Where(Matches)) All.Add(p);
        Empty = All.Count == 0;
    }
}
