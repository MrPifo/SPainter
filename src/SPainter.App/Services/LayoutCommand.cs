using SPainter.Core.Commands;
using SPainter.Core.Layout;

namespace SPainter.App.Services;

/// <summary>A change of the window areas as an undo step. It leaves the document alone.</summary>
public sealed class LayoutCommand(List<Area> before, List<Area> after, Action<List<Area>> show) : ICommand
{
    bool _done = true; // the change is on screen already when the command is recorded
    public string Label => "Window Layout";
    public void Execute(CommandContext ctx)
    {
        if (_done) { _done = false; return; }
        show(after);
    }
    public void Undo(CommandContext ctx) => show(before);
}
