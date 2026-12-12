using SPainter.Core.Document;

namespace SPainter.Core.Commands;

/// <summary>One typed document change. Engine proxy and view models update from these, never by polling the document.</summary>
public abstract record Change(Node Node);
public sealed record NodeAdded(Node Node, Node Parent, int Index) : Change(Node);
public sealed record NodeRemoved(Node Node, Node Parent, int Index) : Change(Node);
public sealed record NodeMoved(Node Node, int From, int To) : Change(Node);
public sealed record PropertyChanged(Node Node, string Property) : Change(Node);
public sealed record ParameterChanged(Node Node, string ParameterId) : Change(Node);
/// <summary>The model, its parts or the texture set list changed. Consumers rebuild their mesh-dependent state.</summary>
public sealed record MeshReplaced(Node Node) : Change(Node);
/// <summary>Painted pixels of a paint layer or paint mask changed.</summary>
public sealed record PixelsChanged(Node Node) : Change(Node);

/// <summary>All changes caused by one command execution, undo or redo.</summary>
public sealed record ChangeSet(IReadOnlyList<Change> Changes, CommandOrigin Origin, string Label, ChangeKind Kind);

public enum ChangeKind { Execute, Undo, Redo, Preview }

public enum CommandOrigin { Ui, Mcp, Shortcut, System, Script }
