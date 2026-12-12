using Vortice.Direct3D12;

namespace SPainter.Gpu;

/// <summary>Frames in flight: one allocator per frame, reused once the GPU finished that frame.</summary>
public sealed class CommandRing : IDisposable
{
    readonly GpuQueue _queue;
    readonly ID3D12CommandAllocator[] _allocators;
    readonly ulong[] _fences;
    int _frame;
    public ID3D12GraphicsCommandList4 List { get; }

    public CommandRing(ID3D12Device device, GpuQueue queue, int framesInFlight = 3)
    {
        _queue = queue;
        _allocators = [.. Enumerable.Range(0, framesInFlight).Select(_ => device.CreateCommandAllocator(CommandListType.Direct))];
        _fences = new ulong[framesInFlight];
        List = device.CreateCommandList<ID3D12GraphicsCommandList4>(0, CommandListType.Direct, _allocators[0]);
        List.Close();
    }

    /// <summary>Waits for the slot's previous frame, then resets the list for recording.</summary>
    public ID3D12GraphicsCommandList4 Begin()
    {
        _frame = (_frame + 1) % _allocators.Length;
        _queue.WaitCpu(_fences[_frame]);
        _allocators[_frame].Reset();
        List.Reset(_allocators[_frame]);
        return List;
    }

    public ulong Submit()
    {
        List.Close();
        return _fences[_frame] = _queue.Execute(List);
    }

    public void Dispose()
    {
        _queue.Flush();
        List.Dispose();
        foreach (var a in _allocators) a.Dispose();
    }
}
