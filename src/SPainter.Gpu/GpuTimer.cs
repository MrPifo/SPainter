using SPainter.Core.Config;
using Vortice.Direct3D12;

namespace SPainter.Gpu;

/// <summary>GPU timestamps per named pass. Results come from the previous resolved frame (no stalls).</summary>
public sealed unsafe class GpuTimer : IDisposable
{
    static readonly int MaxPasses = AppConfig.Limits.Gpu.TimerPasses;
    readonly ID3D12QueryHeap _heap;
    readonly ID3D12Resource _readback;
    readonly double _freq;
    readonly List<string> _names = [];
    readonly Dictionary<string, double> _last = [];
    readonly GpuQueue _queue;
    ulong _pendingFence;
    List<string> _pendingNames = [];

    public GpuTimer(ID3D12Device device, GpuQueue queue)
    {
        _queue = queue;
        _freq = queue.TimestampFrequency;
        _heap = device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, (uint)(MaxPasses * 2)));
        _readback = device.CreateCommittedResource(new HeapProperties(HeapType.Readback), HeapFlags.None, ResourceDescription.Buffer((ulong)(MaxPasses * 2 * 8)), ResourceStates.CopyDest);
    }

    /// <summary>Milliseconds of each pass in the last finished frame.</summary>
    public IReadOnlyDictionary<string, double> Last
    {
        get
        {
            Collect();
            return _last;
        }
    }

    public void BeginFrame() => _names.Clear();

    public Scope Measure(ID3D12GraphicsCommandList list, string name)
    {
        if (_names.Count >= MaxPasses) return default;
        var i = _names.Count;
        _names.Add(name);
        list.EndQuery(_heap, QueryType.Timestamp, (uint)(i * 2));
        return new Scope(list, _heap, (uint)(i * 2 + 1));
    }

    /// <summary>Call after the last pass, before closing the list.</summary>
    public void Resolve(ID3D12GraphicsCommandList list)
    {
        Collect();
        if (_names.Count == 0) return;
        list.ResolveQueryData(_heap, QueryType.Timestamp, 0, (uint)(_names.Count * 2), _readback, 0);
        _pendingNames = [.. _names];
    }

    /// <summary>Tell the timer which fence value covers the resolved frame.</summary>
    public void Submitted(ulong fence) { if (_pendingNames.Count > 0) _pendingFence = fence; }

    void Collect()
    {
        if (_pendingFence == 0 || !_queue.IsDone(_pendingFence)) return;
        _pendingFence = 0;
        ulong* t = null;
        _readback.Map(0, null, (void**)&t);
        // Null after a removed device: keep the old values, the real error surfaces at the next GPU call.
        if (t == null) return;
        for (var i = 0; i < _pendingNames.Count; i++) _last[_pendingNames[i]] = (t[i * 2 + 1] - t[i * 2]) * 1000.0 / _freq;
        _readback.Unmap(0);
    }

    public void Dispose() { _readback.Dispose(); _heap.Dispose(); }

    public readonly struct Scope(ID3D12GraphicsCommandList list, ID3D12QueryHeap heap, uint index) : IDisposable
    {
        public void Dispose() => list?.EndQuery(heap, QueryType.Timestamp, index);
    }
}
