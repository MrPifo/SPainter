using SPainter.Core.Document;

namespace SPainter.Core.Commands;

/// <summary>Collects changes while a command runs.</summary>
public sealed class CommandContext
{
    internal readonly List<Change> Changes = [];
    public Project Project { get; }
    internal CommandContext(Project project) => Project = project;

    internal void Report(Change change)
    {
        change.Node.Touch();
        Changes.Add(change);
    }
}

/// <summary>The only way to change the document. UI, MCP, shortcuts and scripts all go through the command bus.</summary>
public interface ICommand
{
    string Label { get; }
    void Execute(CommandContext ctx);
    void Undo(CommandContext ctx);
    /// <summary>Merges a following command into this one (e.g. slider drags). Returns false if not mergeable.</summary>
    bool TryMerge(ICommand next) => false;
}

/// <summary>Several commands as one undo step.</summary>
public sealed class CompositeCommand(string label) : ICommand
{
    internal readonly List<ICommand> Commands = [];
    public string Label { get; } = label;
    public void Execute(CommandContext ctx) { foreach (var c in Commands) c.Execute(ctx); }
    public void Undo(CommandContext ctx) { for (var i = Commands.Count - 1; i >= 0; i--) Commands[i].Undo(ctx); }

    internal void Add(ICommand c)
    {
        if (Commands.Count > 0 && Commands[^1].TryMerge(c)) return;
        Commands.Add(c);
    }
}
