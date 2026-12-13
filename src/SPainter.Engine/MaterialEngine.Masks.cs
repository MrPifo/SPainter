using System.Numerics;
using System.Runtime.InteropServices;
using SPainter.Core.Document;
using SPainter.Core.Parameters;
using SPainter.Gpu;
using SPainter.Rendering;
using Vortice.Direct3D12;
using Vortice.Dxc;
using Vortice.DXGI;

namespace SPainter.Engine;

/// <summary>Where a mask pass evaluates: the position, normal and bake maps of a texture set, or the flat preview plane.</summary>
readonly record struct MaskSpace(uint Position, uint Normal, uint Bake, uint Thickness, uint Ids, int Size, Vector3 BMin, float InvExtent, Vector3 InvSize);

/// <summary>Mask effects: one dispatch per effect, procedural categories compile on first use.</summary>
public sealed unsafe partial class MaterialEngine
{
    /// <summary>Settings every generator carries; same layout as MaskShared in mask_common.hlsli.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MaskShared
    {
        public uint Invert; public float Contrast, Balance, Breakup;
        public uint BreakupMap; public float Warp, Rotation, Stretch;
        public uint Axis, Uv, Pad1, Pad2;
    }

    const int SharedSlots = 256;
    readonly List<(UploadBuffer Buffer, uint Srv)> _shared = [];
    int _sharedSlot;
    readonly Dictionary<MaskCategory, (ShaderProgram Program, ID3D12PipelineState Pso, int Version)> _maskGen = [];
    (GpuTexture Position, GpuTexture Normal, GpuTexture Mask, GpuTexture Breakup)? _preview;
    ID3D12PipelineState? _previewPlane;

    int MaskShaderReloads() => _maskGen.Values.Sum(v => v.Program.Version - 1);

    ID3D12PipelineState MaskPipeline(MaskType type)
    {
        if (!type.IsProcedural && type.Category != MaskCategory.Images) return _mask!;
        var program = _shaders.Get("mask_gen.hlsl", "CSMaskGen", DxcShaderStage.Compute, "MASK_" + type.Category.ToString().ToUpperInvariant());
        if (_maskGen.TryGetValue(type.Category, out var hit))
        {
            if (hit.Version == program.Version) return hit.Pso;
            _gpu.Queue.Flush();
            hit.Pso.Dispose();
        }
        var pso = _gpu.Device.CreateComputePipelineState<ID3D12PipelineState>(new ComputePipelineStateDescription { RootSignature = _rs, ComputeShader = program.Bytecode });
        _maskGen[type.Category] = (program, pso, program.Version);
        return pso;
    }

    /// <summary>Slots are never reused within one command list: more effects than a chunk holds add another chunk.</summary>
    (uint Srv, uint Slot) WriteShared(in MaskShared value)
    {
        var slot = _sharedSlot++;
        if (slot / SharedSlots >= _shared.Count)
        {
            var buffer = new UploadBuffer(_gpu.Device, SharedSlots * sizeof(MaskShared), "mask settings");
            _shared.Add((buffer, buffer.Srv(_gpu, sizeof(MaskShared), SharedSlots)));
        }
        var (chunk, srv) = _shared[slot / SharedSlots];
        ((MaskShared*)chunk.Ptr)[slot % SharedSlots] = value;
        return (srv, (uint)(slot % SharedSlots));
    }

    void EffectOp(ID3D12GraphicsCommandList4 list, in MaskSpace space, GpuTexture dst, GpuTexture breakupTarget, MaskType type, ParameterBag bag, MaskBlend blend, float opacity, uint parentSrv, MaskEffect? breakup = null, uint breakupSrv = NoTexture)
    {
        (uint Srv, uint Slot) extra = (NoTexture, 0);
        if (type.HasSharedBlock)
        {
            var shared = new MaskShared
            {
                Invert = bag.Get<bool>(MaskTypes.Invert) ? 1u : 0u, Contrast = bag.GetFloat(MaskTypes.Contrast), Balance = bag.GetFloat(MaskTypes.Balance),
                Breakup = bag.GetFloat(MaskTypes.Breakup), BreakupMap = NoTexture, Stretch = 1,
            };
            if (type.Schema.Contains(MaskTypes.Warp))
            {
                shared.Warp = bag.GetFloat(MaskTypes.Warp);
                shared.Rotation = bag.GetFloat(MaskTypes.Rotation) * MathF.PI / 180;
                shared.Stretch = bag.GetFloat(MaskTypes.Stretch);
            }
            shared.Axis = type.Schema.Contains(MaskTypes.RotationAxis) ? (uint)MaskTypes.IndexOf(MaskTypes.Axes, bag.Get<string>(MaskTypes.RotationAxis)) : 1u;
            // In UV mode the pattern lies flat in the XY plane, so it also turns around Z.
            if (type.Schema.Contains(MaskTypes.Mapping) && bag.Get<string>(MaskTypes.Mapping) == "UV") { shared.Uv = 1; shared.Axis = 2; }
            if (shared.Breakup > 0 && breakup != null)
            {
                // The breakup is a generator with its own settings, rendered into a helper texture first (it has no breakup itself).
                breakupTarget.ToUav(list);
                EffectOp(list, space, breakupTarget, breakupTarget, breakup.Type, breakup.Parameters, MaskBlend.Replace, 1, breakupSrv);
                breakupTarget.ToSrv(list);
                shared.BreakupMap = breakupTarget.Srv;
            }
            extra = WriteShared(shared);
        }
        Dispatch(list, space, dst, MaskPipeline(type), type.OpCode, blend, opacity, MaskTypes.Pack(type, bag), parentSrv, extra);
    }

    void InitMask(ID3D12GraphicsCommandList4 list, in MaskSpace space, GpuTexture dst, float value) =>
        Dispatch(list, space, dst, _mask!, 0, MaskBlend.Replace, 1, [value], NoTexture, (NoTexture, 0));
    /// <summary>Internal operations on a mask: 30 multiplies with a parent mask, 31 scales by the value.</summary>
    void MaskOp(ID3D12GraphicsCommandList4 list, in MaskSpace space, GpuTexture dst, uint op, uint parentSrv, float value = 0) =>
        Dispatch(list, space, dst, _mask!, op, MaskBlend.Replace, 1, [value], parentSrv, (NoTexture, 0));

    void Dispatch(ID3D12GraphicsCommandList4 list, in MaskSpace space, GpuTexture dst, ID3D12PipelineState pso, uint op, MaskBlend blend, float opacity, float[] prm, uint parentSrv, (uint Srv, uint Slot) extra)
    {
        var k = stackalloc uint[32];
        var f = (float*)k;
        k[0] = space.Position; k[1] = space.Normal; k[2] = space.Bake; k[3] = dst.Uav;
        k[4] = (uint)space.Size; k[5] = op; k[6] = (uint)blend; f[7] = opacity;
        f[8] = space.BMin.X; f[9] = space.BMin.Y; f[10] = space.BMin.Z; f[11] = space.InvExtent;
        for (var i = 0; i < MaskTypes.MaxParams; i++) f[12 + i] = i < prm.Length ? prm[i] : 0;
        k[24] = parentSrv; f[25] = space.InvSize.X; f[26] = space.InvSize.Y; f[27] = space.InvSize.Z;
        k[28] = space.Thickness; k[29] = space.Ids; k[30] = extra.Srv; k[31] = extra.Slot;
        list.SetPipelineState(pso);
        list.SetComputeRoot32BitConstants(0, 32, k, 0);
        list.Dispatch((uint)(space.Size + 7) / 8, (uint)(space.Size + 7) / 8, 1);
        list.ResourceBarrierUnorderedAccessView(dst.Resource);
    }

    /// <summary>One generator on a flat plane (positions 0..1 facing +Z) as 8 bit gray, row 0 on top.</summary>
    public byte[] PreviewMask(MaskType type, ParameterBag bag, int size)
    {
        BuildPipelines();
        if (_preview is { } old && old.Mask.Size != size) DisposePreview();
        _preview ??= (new GpuTexture(_gpu, Format.R32G32B32A32_Float, size, "Preview position"), new GpuTexture(_gpu, Format.R16G16B16A16_Float, size, "Preview normal"),
            new GpuTexture(_gpu, Format.R16_Float, size, "Preview mask"), new GpuTexture(_gpu, Format.R16_Float, size, "Preview breakup"));
        var t = _preview.Value;
        var space = new MaskSpace(t.Position.Srv, t.Normal.Srv, NoTexture, NoTexture, NoTexture, size, Vector3.Zero, 1, Vector3.One);
        var image = type.Category == MaskCategory.Images ? ImageSrv(bag.Get<string>("image")) : NoTexture;
        Upload.OneShot(_gpu, list =>
        {
            list.SetComputeRootSignature(_rs);
            _sharedSlot = 0;
            t.Position.ToUav(list); t.Normal.ToUav(list);
            list.SetPipelineState(_previewPlane!);
            var k = stackalloc uint[4] { t.Position.Uav, t.Normal.Uav, (uint)size, 0 };
            list.SetComputeRoot32BitConstants(0, 4, k, 0);
            list.Dispatch((uint)(size + 7) / 8, (uint)(size + 7) / 8, 1);
            t.Position.ToSrv(list); t.Normal.ToSrv(list);
            t.Mask.ToUav(list);
            InitMask(list, space, t.Mask, 0);
            EffectOp(list, space, t.Mask, t.Breakup, type, bag, MaskBlend.Replace, 1, image);
        });
        var raw = Readback.Texture(_gpu, t.Mask, 2);
        var gray = new byte[size * size];
        for (var i = 0; i < gray.Length; i++) gray[i] = (byte)Math.Clamp((float)BitConverter.ToHalf(raw, i * 2) * 255 + 0.5f, 0, 255);
        return gray;
    }

    void DisposePreview()
    {
        if (_preview is not { } t) return;
        _gpu.Queue.Flush();
        t.Position.Dispose(); t.Normal.Dispose(); t.Mask.Dispose(); t.Breakup.Dispose();
        _preview = null;
    }

    void DisposeMasks()
    {
        DisposePreview();
        foreach (var (buffer, srv) in _shared) { _gpu.Bindless.Free(srv); buffer.Dispose(); }
        foreach (var m in _maskGen.Values) m.Pso.Dispose();
    }
}
