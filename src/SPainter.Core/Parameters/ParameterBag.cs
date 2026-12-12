namespace SPainter.Core.Parameters;

/// <summary>Ordered set of parameter descriptors for one type (layer, generator, filter).</summary>
public sealed class ParameterSchema
{
    readonly Dictionary<string, ParameterDescriptor> _byId;
    public IReadOnlyList<ParameterDescriptor> Parameters { get; }

    public ParameterSchema(params ParameterDescriptor[] parameters)
    {
        Parameters = parameters;
        _byId = parameters.ToDictionary(p => p.Id);
    }

    public ParameterDescriptor this[string id] => _byId.TryGetValue(id, out var p) ? p
        : throw new ParameterException($"Unknown parameter '{id}'. Known: {string.Join(", ", _byId.Keys)}.");

    public bool Contains(string id) => _byId.ContainsKey(id);
}

/// <summary>Parameter values of one instance. Values are always valid for the schema. Mutated only by commands.</summary>
public sealed class ParameterBag
{
    readonly Dictionary<string, object> _values = [];
    public ParameterSchema Schema { get; }

    public ParameterBag(ParameterSchema schema)
    {
        Schema = schema;
        foreach (var p in schema.Parameters) _values[p.Id] = p.Default;
    }

    public object this[string id] => _values.TryGetValue(id, out var v) ? v : Schema[id].Default;
    public T Get<T>(string id) => (T)this[id];
    public float GetFloat(string id) => Get<float>(id);
    public ColorRgba GetColor(string id) => Get<ColorRgba>(id);

    /// <summary>Sets a value after validation. Returns the stored (coerced) value.</summary>
    internal object Set(string id, object? value)
    {
        var v = Schema[id].Coerce(value);
        _values[id] = v;
        return v;
    }
}
