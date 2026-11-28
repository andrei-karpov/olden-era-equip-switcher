namespace ArtifactLoadoutPrototype;

// The inactive preset owns no items. Both layouts may reference the same physical ID.
// The real equipment is the editor for Active; command-driven intermediate layouts
// are deliberately excluded from automatic recording.
public sealed class PresetState
{
    private readonly Dictionary<Slot, int>[] _layouts;
    public int Active { get; private set; }
    public int? SwitchingTo { get; private set; }
    public bool Tracking { get; private set; } = true;
    public PresetState(IReadOnlyDictionary<Slot, int> initial)
        => _layouts = new[] { initial.ToDictionary(p => p.Key, p => p.Value), initial.ToDictionary(p => p.Key, p => p.Value) };

    public IReadOnlyDictionary<Slot, int> Layout(int index)
    {
        CheckIndex(index);
        return _layouts[index];
    }

    public bool Observe(IReadOnlyDictionary<Slot, int> current, bool nativePending = false)
    {
        if (!Tracking || SwitchingTo is not null || nativePending) return false;
        if (Same(_layouts[Active], current)) return false;
        if (_layouts[Active].Count != current.Count || current.Keys.Any(k => !_layouts[Active].ContainsKey(k)))
            throw new InvalidOperationException("Схема слотов изменилась. Наборы нужно инициализировать заново.");
        _layouts[Active] = current.ToDictionary(p => p.Key, p => p.Value);
        return true;
    }

    public void Begin(int target)
    {
        CheckIndex(target);
        if (SwitchingTo is not null) throw new InvalidOperationException("Переключение уже выполняется.");
        SwitchingTo = target;
        Tracking = false;
    }

    public void Commit(IReadOnlyDictionary<Slot, int> actual)
    {
        if (SwitchingTo is not int target || !Same(_layouts[target], actual))
            throw new InvalidOperationException("Экипировка не соответствует выбранному набору.");
        Active = target;
        SwitchingTo = null;
        Tracking = true;
    }

    // If an outcome is uncertain, preserve both definitions until an explicit
    // successful selection rather than recording a half-applied layout.
    public void Cancel(bool resumeTracking)
    {
        SwitchingTo = null;
        Tracking = resumeTracking;
    }

    public static bool Same(IReadOnlyDictionary<Slot, int> a, IReadOnlyDictionary<Slot, int> b)
        => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out int id) && id == p.Value);

    private static void CheckIndex(int index)
    {
        if (index is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
