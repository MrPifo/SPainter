using Vortice.Direct3D12;

namespace SPainter.Gpu;

/// <summary>
/// One shader-visible CBV/SRV/UAV heap. Shaders index it directly (SM 6.6 ResourceDescriptorHeap[i]).
/// Indices are recycled through a free list.
/// </summary>
public sealed class BindlessHeap : IDisposable
{
    public ID3D12DescriptorHeap Heap { get; }
    readonly ID3D12Device _device;
    readonly uint _increment;
    readonly Stack<uint> _free = new();
    readonly Lock _lock = new();
    uint _next;
    public uint Capacity { get; }

    public BindlessHeap(ID3D12Device device, uint capacity)
    {
        _device = device;
        Capacity = capacity;
        Heap = device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, capacity, DescriptorHeapFlags.ShaderVisible));
        _increment = device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
    }

    public uint Allocate()
    {
        lock (_lock)
        {
            if (_free.Count > 0) return _free.Pop();
            if (_next >= Capacity) throw new InvalidOperationException("Bindless heap is full.");
            return _next++;
        }
    }

    public void Free(uint index) { lock (_lock) _free.Push(index); }
    public CpuDescriptorHandle Cpu(uint index) => Heap.GetCPUDescriptorHandleForHeapStart() + (int)(index * _increment);

    public uint CreateSrv(ID3D12Resource resource, ShaderResourceViewDescription? desc = null)
    {
        var i = Allocate();
        _device.CreateShaderResourceView(resource, desc, Cpu(i));
        return i;
    }

    public uint CreateUav(ID3D12Resource resource, UnorderedAccessViewDescription? desc = null)
    {
        var i = Allocate();
        _device.CreateUnorderedAccessView(resource, null, desc, Cpu(i));
        return i;
    }

    public void Dispose() => Heap.Dispose();
}

/// <summary>Non-shader-visible heap for RTVs or DSVs.</summary>
public sealed class CpuDescriptorHeap : IDisposable
{
    readonly ID3D12DescriptorHeap _heap;
    readonly uint _increment;
    readonly Stack<uint> _free = new();
    readonly Lock _lock = new();
    readonly uint _capacity;
    uint _next;

    public CpuDescriptorHeap(ID3D12Device device, DescriptorHeapType type, uint capacity)
    {
        _capacity = capacity;
        _heap = device.CreateDescriptorHeap(new DescriptorHeapDescription(type, capacity));
        _increment = device.GetDescriptorHandleIncrementSize(type);
    }

    public CpuDescriptorHandle Allocate()
    {
        lock (_lock)
        {
            var i = _free.Count > 0 ? _free.Pop() : _next < _capacity ? _next++ : throw new InvalidOperationException("Descriptor heap is full.");
            return _heap.GetCPUDescriptorHandleForHeapStart() + (int)(i * _increment);
        }
    }

    public void Free(CpuDescriptorHandle h)
    {
        lock (_lock) _free.Push((uint)((h.Ptr - _heap.GetCPUDescriptorHandleForHeapStart().Ptr) / _increment));
    }

    public void Dispose() => _heap.Dispose();
}
