using SPainter.Core.Document;
using SPainter.Core.Geometry;

namespace SPainter.Core.Commands;

/// <summary>
/// Replaces the model (import or auto-reload). Parts keep their visibility by name. Texture sets match material
/// slots by name, then unmatched slots take unmatched sets in order (so the sphere's layers move to the first
/// material). Sets without a slot stay in the project as orphaned, so a later reload can bring them back.
/// </summary>
public sealed class LoadMeshCommand(Project project, ModelData model, string label = "Load Mesh") : ICommand
{
    State? _old, _new;
    public string Label => label;

    sealed record State(string Path, ModelData Model, List<MeshPartNode> Parts, List<TextureSet> Sets, Dictionary<TextureSet, (string Name, bool Orphaned)> SetState);

    State Capture() => new(project.Mesh.SourcePath, project.Mesh.Model, [.. project.Mesh.Parts], [.. project.TextureSets],
        project.TextureSets.ToDictionary(s => s, s => (s.Name, s.IsOrphaned)));

    void Apply(State s)
    {
        project.Mesh.SourcePath = s.Path;
        project.Mesh.Model = s.Model;
        project.Mesh.Parts.Clear(); project.Mesh.Parts.AddRange(s.Parts);
        project.TextureSets.Clear(); project.TextureSets.AddRange(s.Sets);
        foreach (var (set, (name, orphaned)) in s.SetState) { set.Name = name; set.IsOrphaned = orphaned; }
    }

    public void Execute(CommandContext ctx)
    {
        _old ??= Capture();
        if (_new == null)
        {
            Apply(_old);
            Build();
            _new = Capture();
        }
        else Apply(_new);
        ctx.Report(new MeshReplaced(project.Mesh));
    }

    public void Undo(CommandContext ctx)
    {
        Apply(_old!);
        ctx.Report(new MeshReplaced(project.Mesh));
    }

    void Build()
    {
        var mesh = project.Mesh;
        var oldParts = mesh.Parts.ToDictionary(p => p.Name);
        mesh.Parts.Clear();
        foreach (var part in model.Parts)
            mesh.Parts.Add(oldParts.TryGetValue(part.Name, out var existing) ? existing : new MeshPartNode { Name = part.Name, Parent = mesh });
        mesh.Model = model;
        mesh.SourcePath = model.SourcePath;

        var slots = model.MaterialSlots.ToList();
        var byName = project.TextureSets.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var matched = new Dictionary<string, TextureSet>();
        foreach (var slot in slots) if (byName.TryGetValue(slot, out var s)) matched[slot] = s;
        var spare = new Queue<TextureSet>(project.TextureSets.Where(s => !s.IsOrphaned && !matched.ContainsValue(s)));
        foreach (var slot in slots.Where(s => !matched.ContainsKey(s)))
        {
            if (spare.TryDequeue(out var set)) { set.Name = slot; matched[slot] = set; }
            else
            {
                var created = TextureSet.CreateDefault(slot, project);
                project.TextureSets.Add(created);
                matched[slot] = created;
            }
        }
        foreach (var set in project.TextureSets) set.IsOrphaned = !matched.ContainsValue(set);
        // Order sets like the slots, orphaned ones at the end.
        var ordered = slots.Select(s => matched[s]).Concat(project.TextureSets.Where(s => s.IsOrphaned)).ToList();
        project.TextureSets.Clear();
        project.TextureSets.AddRange(ordered);
    }
}
