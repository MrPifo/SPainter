using SPainter.Core.Config;
using SPainter.Core.Document;

namespace SPainter.Core.Commands;

/// <summary>
/// Executes commands on the owner thread, records undo history and publishes change sets.
/// Groups make many commands one undo step. Interactions (slider drags) preview live and commit once.
/// </summary>
public sealed class CommandBus
{
    readonly int _ownerThread = Environment.CurrentManagedThreadId;
    readonly List<ICommand> _undo = [];
    readonly Stack<ICommand> _redo = new();
    readonly Queue<string> _journal = new();
    readonly Stack<CompositeCommand> _groups = new();
    CompositeCommand? _interaction;

    public Project Project { get; }
    public int UndoLimit { get; set; } = AppConfig.Limits.History.UndoSteps;
    public int JournalSize { get; init; } = 100;
    public event Action<ChangeSet>? Changed;
    /// <summary>The undo or redo list changed, also by commands that leave the document alone (brush settings).</summary>
    public event Action? HistoryChanged;

    public CommandBus(Project project) => Project = project;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;
    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().Label : null;
    public IReadOnlyList<string> UndoLabels => _undo.Select(c => c.Label).ToList();
    /// <summary>Last executed commands with origin, for crash reports.</summary>
    public IReadOnlyCollection<string> Journal => _journal;

    public void Execute(ICommand command, CommandOrigin origin = CommandOrigin.Ui)
    {
        AssertThread();
        var ctx = new CommandContext(Project);
        command.Execute(ctx);
        Log(origin, command.Label);
        if (_interaction != null)
        {
            _interaction.Add(command);
            Publish(ctx, origin, command.Label, ChangeKind.Preview);
            return;
        }
        if (_groups.Count > 0) _groups.Peek().Add(command);
        else Push(command);
        Publish(ctx, origin, command.Label, ChangeKind.Execute);
    }

    /// <summary>All commands until dispose become one undo step.</summary>
    public IDisposable BeginGroup(string label)
    {
        AssertThread();
        var group = new CompositeCommand(label);
        _groups.Push(group);
        return new Scope(() =>
        {
            _groups.Pop();
            if (group.Commands.Count == 0) return;
            if (_groups.Count > 0) _groups.Peek().Add(group);
            else Push(group);
        });
    }

    /// <summary>Starts a live interaction. Changes are previewed; <see cref="EndInteraction"/> commits one undo step.</summary>
    public void BeginInteraction(string label)
    {
        AssertThread();
        _interaction ??= new CompositeCommand(label);
    }

    public void EndInteraction(bool cancel = false)
    {
        AssertThread();
        var i = _interaction;
        _interaction = null;
        if (i == null || i.Commands.Count == 0) return;
        if (cancel)
        {
            var ctx = new CommandContext(Project);
            i.Undo(ctx);
            Publish(ctx, CommandOrigin.Ui, i.Label, ChangeKind.Undo);
            return;
        }
        if (_groups.Count > 0) _groups.Peek().Add(i);
        else Push(i);
        // The values were already previewed; this tells listeners (unsaved mark, history) that they are now committed.
        Changed?.Invoke(new ChangeSet([], CommandOrigin.Ui, i.Label, ChangeKind.Execute));
    }

    public bool Undo()
    {
        AssertThread();
        if (_interaction != null || _groups.Count > 0 || _undo.Count == 0) return false;
        var c = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        var ctx = new CommandContext(Project);
        c.Undo(ctx);
        _redo.Push(c);
        HistoryChanged?.Invoke();
        Publish(ctx, CommandOrigin.Ui, c.Label, ChangeKind.Undo);
        return true;
    }

    public bool Redo()
    {
        AssertThread();
        if (_interaction != null || _groups.Count > 0 || _redo.Count == 0) return false;
        var c = _redo.Pop();
        var ctx = new CommandContext(Project);
        c.Execute(ctx);
        _undo.Add(c);
        HistoryChanged?.Invoke();
        Publish(ctx, CommandOrigin.Ui, c.Label, ChangeKind.Redo);
        return true;
    }

    void Push(ICommand c)
    {
        _redo.Clear();
        _undo.Add(c);
        if (_undo.Count > UndoLimit) _undo.RemoveRange(0, _undo.Count - UndoLimit);
        HistoryChanged?.Invoke();
    }

    void Publish(CommandContext ctx, CommandOrigin origin, string label, ChangeKind kind)
    {
        if (ctx.Changes.Count > 0) Changed?.Invoke(new ChangeSet(ctx.Changes.ToArray(), origin, label, kind));
    }

    void Log(CommandOrigin origin, string label)
    {
        _journal.Enqueue($"{DateTime.Now:HH:mm:ss.fff} [{origin}] {label}");
        while (_journal.Count > JournalSize) _journal.Dequeue();
    }

    void AssertThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("The document can only be changed on its owner thread. Dispatch to the UI thread first.");
    }

    sealed class Scope(Action onDispose) : IDisposable
    {
        bool _done;
        public void Dispose() { if (_done) return; _done = true; onDispose(); }
    }
}
