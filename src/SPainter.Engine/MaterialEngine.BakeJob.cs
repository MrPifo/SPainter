using Microsoft.Extensions.Logging;
using SPainter.Core.Document;

namespace SPainter.Engine;

/// <summary>
/// The bake as a process: sets are queued, the app calls <see cref="PumpBake"/> (one GPU step per call) and shows the progress.
/// Nothing bakes by itself when settings change: the app starts a bake on purpose (<see cref="Rebake"/>). Only maps that
/// do not exist yet, or belong to another model or shader, are queued automatically.
/// </summary>
public sealed partial class MaterialEngine
{
    sealed class BakeJob(TextureSet set, SetMaps maps)
    {
        public TextureSet Set { get; } = set;
        public SetMaps Maps { get; } = maps;
        public IEnumerator<float>? Steps;
        public float Progress;
    }

    readonly Queue<BakeJob> _bakeQueue = [];
    BakeJob? _bakeJob;
    int _bakeTotal, _bakeDone;

    /// <summary>While true no bake starts (the high poly is still loading).</summary>
    public bool HoldBake { get; set; }

    /// <summary>A bake is queued or running.</summary>
    public bool IsBaking => _bakeJob != null || _bakeQueue.Count > 0;

    /// <summary>0..1 over all queued sets.</summary>
    public float BakeProgress => _bakeTotal == 0 ? 0 : (_bakeDone + (_bakeJob?.Progress ?? 0)) / _bakeTotal;

    /// <summary>Name of the set that is baking, or empty.</summary>
    public string BakeLabel => (_bakeJob ?? _bakeQueue.FirstOrDefault())?.Set.Name ?? "";

    /// <summary>Raised when a bake ends (done or cancelled).</summary>
    public event Action? BakeFinished;

    string StructKey() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_model!.Source).ToString();

    bool IsQueued(SetMaps maps) => _bakeJob?.Maps == maps || _bakeQueue.Any(j => j.Maps == maps);

    void QueueBake(TextureSet set, SetMaps maps)
    {
        if (IsQueued(maps)) return;
        if (!IsBaking) { _bakeTotal = 0; _bakeDone = 0; }
        _bakeQueue.Enqueue(new BakeJob(set, maps));
        _bakeTotal++;
    }

    /// <summary>One GPU step of the running bake. False when nothing is left to do.</summary>
    public bool PumpBake()
    {
        if (_bakeJob == null)
        {
            if (!_bakeQueue.TryDequeue(out _bakeJob)) { EndBatch(); return false; }
            BuildPipelines();
            _bakeJob.Steps = BakeSteps(_bakeJob.Set, _bakeJob.Maps).GetEnumerator();
        }
        var job = _bakeJob;
        try
        {
            if (job.Steps!.MoveNext()) { job.Progress = job.Steps.Current; return true; }
            Complete(job, incomplete: false);
        }
        catch (Exception e)
        {
            _log.LogError(e, "Bake failed for {Set}", job.Set.Name);
            Complete(job, incomplete: true);
        }
        _bakeJob = null; _bakeDone++;
        if (_bakeQueue.Count == 0) EndBatch();
        return IsBaking;
    }

    /// <summary>Runs everything that is queued to the end (export, painting and scripts need finished maps).</summary>
    public void FinishBake() { while (PumpBake()) { } }

    /// <summary>Stops the bake. The maps stay as they are (partly filled) and are not queued again until a bake is started.</summary>
    public void CancelBake()
    {
        var jobs = _bakeQueue.ToList();
        if (_bakeJob != null) jobs.Insert(0, _bakeJob);
        _bakeQueue.Clear(); _bakeJob = null;
        foreach (var j in jobs) Complete(j, incomplete: true);
        EndBatch();
    }

    void Complete(BakeJob job, bool incomplete)
    {
        job.Steps?.Dispose();
        var maps = job.Maps;
        maps.BakedFor = BakeKey();
        maps.StructKey = StructKey();
        maps.ShaderStamp = _stamp;
        maps.BakeIncomplete = incomplete;
        maps.CompositedSignature = -1;
    }

    void EndBatch()
    {
        var was = _bakeTotal > 0;
        _bakeTotal = 0; _bakeDone = 0;
        if (was) BakeFinished?.Invoke();
    }

    /// <summary>True when a set's last bake was cancelled or failed.</summary>
    public bool HasIncompleteBake(IEnumerable<TextureSet> sets) => sets.Any(s => _sets.TryGetValue(s, out var m) && m.BakeIncomplete);

    /// <summary>Forgets queued work for maps that are about to be disposed or invalid (model change).</summary>
    void DropBakeJobs(Func<BakeJob, bool> match)
    {
        if (_bakeJob != null && match(_bakeJob)) { _bakeJob.Steps?.Dispose(); _bakeJob = null; }
        var keep = _bakeQueue.Where(j => !match(j)).ToList();
        _bakeQueue.Clear();
        foreach (var j in keep) _bakeQueue.Enqueue(j);
        if (!IsBaking) { _bakeTotal = 0; _bakeDone = 0; }
    }
}
