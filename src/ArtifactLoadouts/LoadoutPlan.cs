namespace ArtifactLoadoutPrototype;

public readonly record struct Slot(int Type, int Index);
public readonly record struct PlannedMove(int ItemId, Slot? Destination);
public sealed record ItemIdentity(int Id, string Sid, int Level);

public static class LoadoutPlan
{
    // A null destination means the shared backpack. Physical item IDs are never copied.
    // Resolve the source index by item ID immediately before each native command because
    // removing an item from the infinite backpack can shift every following index.
    public static IReadOnlyList<PlannedMove> Create(
        IReadOnlyDictionary<Slot, int> current,
        IReadOnlyDictionary<Slot, int> desired,
        IReadOnlyCollection<int> owned)
    {
        if (current.Count != desired.Count || current.Keys.Any(k => !desired.ContainsKey(k)))
            throw new InvalidOperationException("Схема слотов героя изменилась. Эти наборы сейчас недоступны.");
        if (owned.Count != owned.Distinct().Count())
            throw new InvalidOperationException("В инвентаре обнаружены повторяющиеся ID. Операция отменена.");
        var wanted = desired.Values.Where(id => id >= 0).ToArray();
        if (wanted.Length != wanted.Distinct().Count())
            throw new InvalidOperationException("Один предмет указан в нескольких слотах.");
        var ownedSet = owned.ToHashSet();
        if (wanted.Any(id => !ownedSet.Contains(id)))
            throw new InvalidOperationException("Часть сохранённых артефактов больше не у этого героя. Ничего не изменено.");
        if (current.Values.Any(id => id >= 0 && !ownedSet.Contains(id)))
            throw new InvalidOperationException("Экипировка и инвентарь не согласованы.");

        var moves = new List<PlannedMove>();
        foreach (var pair in current.OrderBy(p => p.Key.Type).ThenBy(p => p.Key.Index))
            if (pair.Value >= 0 && pair.Value != desired[pair.Key])
                moves.Add(new PlannedMove(pair.Value, null));
        foreach (var pair in desired.OrderBy(p => p.Key.Type).ThenBy(p => p.Key.Index))
            if (pair.Value >= 0 && pair.Value != current[pair.Key])
                moves.Add(new PlannedMove(pair.Value, pair.Key));
        return moves;
    }
}
