using ArtifactLoadoutPrototype;

var tests = new (string Name, Action Run)[]
{
    ("Stable equipment produces no moves", Stable),
    ("Two physical rings exchange exact slots", RingSwap),
    ("Saved empty slots remove current equipment", EmptySlots),
    ("Equal SID and level retain physical item identity", EqualSid),
    ("Missing saved item rejects before execution", Missing),
    ("Duplicate saved IDs reject before execution", DuplicateSaved),
    ("Slot schema mismatch rejects before execution", Schema),
    ("Duplicate ownership rejects before execution", DuplicateOwned),
    ("Dynamic backpack compaction preserves all items", BagCompaction),
    ("250 deterministic rearrangements conserve ownership", Randomized),
    ("Both presets copy initial real equipment independently", PresetInitialCopies),
    ("Manual changes update only active preset when native is idle", PresetManualChanges),
    ("Inactive preset does not reserve shared physical items", PresetSharedItems),
    ("Beginning switch freezes intermediate automatic observations", PresetBeginFreezes),
    ("Exact completed switch alone changes active preset", PresetCommit),
    ("Rejected commit retains pending target and original active preset", PresetRejectedCommit),
    ("Successful rollback resumes original active preset", PresetCancelRollback),
    ("Uncertain partial switch freezes both saved definitions", PresetCancelUncertain),
    ("Round trips preserve independent manual edits and physical ownership", PresetRoundTrips),
    ("Invalid preset indexes and overlapping switches reject", PresetInvalidIndexes),
    ("Changed slot schema rejects without corrupting presets", PresetInvalidSchema)
};
int failures = 0;
foreach (var (name, run) in tests)
{
    try { run(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex); }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} checks passed");
return failures == 0 ? 0 : 1;

static Dictionary<Slot, int> Worn(params int[] ids) =>
    ids.Select((id, index) => new KeyValuePair<Slot, int>(new Slot(9, index), id))
       .ToDictionary(pair => pair.Key, pair => pair.Value);

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static void Reject(Action action, string expectedMessage)
{
    try { action(); }
    catch (InvalidOperationException ex)
    {
        Assert(ex.Message.Contains(expectedMessage, StringComparison.Ordinal),
            "Unexpected rejection: " + ex.Message);
        return;
    }
    throw new Exception("Invalid loadout was accepted");
}

static void Stable()
{
    var current = Worn(10, -1, 12, -1);
    var plan = LoadoutPlan.Create(current, Worn(10, -1, 12, -1), new[] { 10, 12, 14 });
    Assert(plan.Count == 0, "Unchanged loadout should be a no-op");
}

static void RingSwap()
{
    var current = Worn(101, 102);
    var desired = Worn(102, 101);
    var plan = LoadoutPlan.Create(current, desired, new[] { 101, 102 });
    Assert(plan.Count == 4, "Swap must release both occupied slots first");
    Assert(plan.Take(2).All(move => move.Destination == null), "All removals precede equip");
    Execute(current, desired, new List<int>(), plan);
}

static void EmptySlots()
{
    var current = Worn(1, 2, 3);
    var desired = Worn(-1, 2, -1);
    var plan = LoadoutPlan.Create(current, desired, new[] { 1, 2, 3, 4 });
    Assert(plan.Count == 2 && plan.All(move => move.Destination == null),
        "Empty saved slots should only unequip");
    Execute(current, desired, new List<int> { 4 }, plan);
}

static void EqualSid()
{
    var owned = new[] { new ItemIdentity(51, "ring_same", 1), new ItemIdentity(52, "ring_same", 1) };
    var current = Worn(51);
    var desired = Worn(52);
    var plan = LoadoutPlan.Create(current, desired, owned.Select(item => item.Id).ToArray());
    Assert(plan.Count == 2 && plan[0].ItemId == 51 && plan[1].ItemId == 52,
        "Same SID must not substitute a different physical item");
    Execute(current, desired, new List<int> { 52 }, plan);
}

static void Missing()
{
    var current = Worn(1, 2);
    var before = current.ToArray();
    Reject(() => LoadoutPlan.Create(current, Worn(3, -1), new[] { 1, 2 }), "больше не у этого героя");
    Assert(before.SequenceEqual(current), "Rejected planning mutated equipment");
}

static void DuplicateSaved() => Reject(
    () => LoadoutPlan.Create(Worn(1, 2), Worn(1, 1), new[] { 1, 2 }),
    "нескольких слотах");

static void Schema()
{
    Reject(() => LoadoutPlan.Create(Worn(1, 2), Worn(1), new[] { 1, 2 }), "Схема слотов");
    var changedKeys = new Dictionary<Slot, int> { [new Slot(8, 0)] = 1, [new Slot(9, 0)] = 2 };
    Reject(() => LoadoutPlan.Create(Worn(1, 2), changedKeys, new[] { 1, 2 }), "Схема слотов");
}

static void DuplicateOwned() => Reject(
    () => LoadoutPlan.Create(Worn(1), Worn(1), new[] { 1, 1 }), "повторяющиеся ID");

static void BagCompaction()
{
    var current = Worn(1, 2, -1, 3);
    var desired = Worn(8, 7, 6, 5);
    var bag = new List<int> { 5, 6, 7, 8, 9 };
    var plan = LoadoutPlan.Create(current, desired, new[] { 1, 2, 3, 5, 6, 7, 8, 9 });
    Execute(current, desired, bag, plan);
    Assert(bag.Order().SequenceEqual(new[] { 1, 2, 3, 9 }), "Unexpected residual backpack");
}

static void Randomized()
{
    var random = new Random(20261127);
    for (int iteration = 0; iteration < 250; iteration++)
    {
        var owned = Enumerable.Range(100, 12).ToArray();
        var shuffled = owned.OrderBy(_ => random.Next()).ToArray();
        var current = Worn(shuffled.Take(4).Select(id => random.Next(3) == 0 ? -1 : id).ToArray());
        var bag = shuffled.Where(id => !current.Values.Contains(id)).ToList();
        var desired = Worn(owned.OrderBy(_ => random.Next()).Take(4)
            .Select(id => random.Next(3) == 0 ? -1 : id).ToArray());
        Execute(current, desired, bag, LoadoutPlan.Create(current, desired, owned));
    }
}

static void PresetInitialCopies()
{
    var initial = Worn(11, 12, -1);
    var presets = new PresetState(initial);
    Assert(presets.Active == 0 && presets.SwitchingTo is null && presets.Tracking,
        "Initial active/tracking state is wrong");
    Assert(PresetState.Same(initial, presets.Layout(0)) && PresetState.Same(initial, presets.Layout(1)),
        "Both definitions must begin as real equipment");
    initial[new Slot(9, 0)] = 99;
    Assert(presets.Layout(0)[new Slot(9, 0)] == 11 && presets.Layout(1)[new Slot(9, 0)] == 11,
        "Definitions retained a mutable input reference");
}

static void PresetManualChanges()
{
    var initial = Worn(1, 2);
    var presets = new PresetState(initial);
    Assert(!presets.Observe(initial), "Unchanged equipment should be a no-op");
    var edited = Worn(1, 3);
    Assert(presets.Observe(edited), "Manual edit was not recorded");
    Assert(PresetState.Same(presets.Layout(0), edited), "Active preset lost manual edit");
    Assert(PresetState.Same(presets.Layout(1), initial), "Inactive preset followed active edit");
    edited[new Slot(9, 0)] = 90;
    Assert(presets.Layout(0)[new Slot(9, 0)] == 1, "Observation retained mutable input");
    Assert(!presets.Observe(Worn(-1, -1), nativePending: true), "Pending native state was recorded");
    Assert(PresetState.Same(presets.Layout(0), Worn(1, 3)), "Pending state overwrote definition");
}

static void PresetSharedItems()
{
    var presets = new PresetState(Worn(42, 7));
    var actual = Worn(42, 8);
    presets.Observe(actual);
    Assert(presets.Layout(0)[new Slot(9, 0)] == 42 && presets.Layout(1)[new Slot(9, 0)] == 42,
        "Same physical item cannot be referenced by both presets");
    var owned = new[] { 42, 7, 8 };
    var desired = presets.Layout(1);
    var plan = LoadoutPlan.Create(actual, desired, owned);
    Assert(plan.All(move => move.ItemId != 42), "Shared unchanged item should remain equipped");
    presets.Begin(1);
    Execute(actual, desired, new List<int> { 7 }, plan);
    presets.Commit(actual);
    Assert(presets.Active == 1, "Shared-item switch did not commit");
}

static void PresetBeginFreezes()
{
    var presets = new PresetState(Worn(1, 2));
    presets.Observe(Worn(3, 4));
    presets.Begin(1);
    Assert(presets.Active == 0 && presets.SwitchingTo == 1 && !presets.Tracking,
        "Begin must keep previous active definition while freezing observation");
    Assert(!presets.Observe(Worn(-1, -1)), "Intermediate unequip layout was recorded");
    Assert(!presets.Observe(Worn(1, -1), nativePending: true), "Pending intermediate layout was recorded");
    Assert(PresetState.Same(presets.Layout(0), Worn(3, 4)) &&
           PresetState.Same(presets.Layout(1), Worn(1, 2)), "Switch intermediates corrupted definitions");
}

static void PresetCommit()
{
    var presets = new PresetState(Worn(1, 2));
    presets.Observe(Worn(3, 4));
    presets.Begin(1);
    Assert(presets.Active == 0, "Target became active before actual equipment matched");
    // Equal entries in a different enumeration order still represent the same layout.
    var actual = Worn(1, 2).Reverse().ToDictionary(pair => pair.Key, pair => pair.Value);
    presets.Commit(actual);
    Assert(presets.Active == 1 && presets.SwitchingTo is null && presets.Tracking,
        "Completed switch did not activate target and resume recording");
    Assert(presets.Observe(Worn(1, 5)), "Manual edit after switch was not recorded");
    Assert(PresetState.Same(presets.Layout(0), Worn(3, 4)) &&
           PresetState.Same(presets.Layout(1), Worn(1, 5)), "Manual edit updated wrong preset");
}

static void PresetRejectedCommit()
{
    var presets = new PresetState(Worn(1, 2));
    presets.Observe(Worn(3, 4));
    presets.Begin(1);
    Reject(() => presets.Commit(Worn(1, -1)), "Экипировка не соответствует");
    Assert(presets.Active == 0 && presets.SwitchingTo == 1 && !presets.Tracking,
        "Rejected commit changed active or abandoned pending target");
    Assert(!presets.Observe(Worn(1, -1)), "Rejected partial outcome was automatically saved");
    Assert(PresetState.Same(presets.Layout(0), Worn(3, 4)) &&
           PresetState.Same(presets.Layout(1), Worn(1, 2)), "Rejected commit corrupted definitions");
}

static void PresetCancelRollback()
{
    var presets = new PresetState(Worn(1, 2));
    presets.Observe(Worn(3, 4));
    presets.Begin(1);
    presets.Observe(Worn(-1, -1));
    presets.Cancel(resumeTracking: true);
    Assert(presets.Active == 0 && presets.SwitchingTo is null && presets.Tracking,
        "Successful rollback should resume previous active preset");
    Assert(!presets.Observe(Worn(3, 4)), "Rolled-back equipment should match original definition");
    Assert(PresetState.Same(presets.Layout(0), Worn(3, 4)) &&
           PresetState.Same(presets.Layout(1), Worn(1, 2)), "Rollback changed saved definitions");
    Assert(presets.Observe(Worn(3, 5)), "Manual edits did not resume after rollback");
}

static void PresetCancelUncertain()
{
    var presets = new PresetState(Worn(1, 2));
    presets.Observe(Worn(3, 4));
    presets.Begin(1);
    presets.Cancel(resumeTracking: false);
    Assert(presets.Active == 0 && presets.SwitchingTo is null && !presets.Tracking,
        "Uncertain cancellation must freeze automatic tracking");
    Assert(!presets.Observe(Worn(1, -1)) && !presets.Observe(Worn(-1, -1)),
        "Uncertain partial equipment was recorded");
    Assert(PresetState.Same(presets.Layout(0), Worn(3, 4)) &&
           PresetState.Same(presets.Layout(1), Worn(1, 2)), "Uncertain cancellation lost definitions");
    presets.Begin(1);
    presets.Commit(Worn(1, 2));
    Assert(presets.Active == 1 && presets.Tracking, "Explicit successful selection did not recover tracking");
}

static void PresetRoundTrips()
{
    var actual = Worn(101, 102);
    var presets = new PresetState(actual);
    var owned = new[] { 101, 102, 103, 104, 105, 106 };
    void Manual(params int[] ids)
    {
        actual = Worn(ids);
        Assert(presets.Observe(actual), "Round-trip manual change was not recorded");
    }
    void SelectPreset(int target)
    {
        var desired = presets.Layout(target).ToDictionary(pair => pair.Key, pair => pair.Value);
        var bag = owned.Where(id => !actual.Values.Contains(id)).ToList();
        var plan = LoadoutPlan.Create(actual, desired, owned);
        int previousActive = presets.Active;
        presets.Begin(target);
        Assert(presets.Active == previousActive, "Selection prematurely changed active definition");
        Execute(actual, desired, bag, plan);
        presets.Commit(actual);
        Assert(presets.Active == target && PresetState.Same(actual, presets.Layout(target)),
            "Round-trip did not finish on exact selected layout");
    }
    Manual(101, 103); // Set 1 differs from initially cloned set 2.
    SelectPreset(1);
    Manual(104, 102); // Independently edit set 2.
    SelectPreset(0);
    Assert(PresetState.Same(actual, Worn(101, 103)), "Set 1 was overwritten by set 2 edit");
    Manual(105, -1);
    SelectPreset(1);
    Assert(PresetState.Same(actual, Worn(104, 102)), "Set 2 was overwritten by set 1 edit");
    Manual(104, 106);
    for (int round = 0; round < 3; round++)
    {
        SelectPreset(0);
        Assert(PresetState.Same(actual, Worn(105, -1)), "Set 1 drifted during repeated switches");
        SelectPreset(1);
        Assert(PresetState.Same(actual, Worn(104, 106)), "Set 2 drifted during repeated switches");
    }
}

static void PresetInvalidIndexes()
{
    var presets = new PresetState(Worn(1));
    foreach (int index in new[] { -1, 2, int.MinValue, int.MaxValue })
    {
        try { presets.Layout(index); throw new Exception("Invalid layout index accepted"); }
        catch (ArgumentOutOfRangeException) { }
        try { presets.Begin(index); throw new Exception("Invalid switch index accepted"); }
        catch (ArgumentOutOfRangeException) { }
        Assert(presets.Active == 0 && presets.SwitchingTo is null && presets.Tracking,
            "Invalid index mutated selection state");
    }
    presets.Begin(1);
    Reject(() => presets.Begin(0), "уже выполняется");
    Assert(presets.Active == 0 && presets.SwitchingTo == 1 && !presets.Tracking,
        "Overlapping switch replaced pending target");
}

static void PresetInvalidSchema()
{
    var initial = Worn(1, 2);
    var presets = new PresetState(initial);
    Reject(() => presets.Observe(Worn(1)), "Схема слотов");
    var changedKeys = new Dictionary<Slot, int> { [new Slot(8, 0)] = 1, [new Slot(9, 0)] = 2 };
    Reject(() => presets.Observe(changedKeys), "Схема слотов");
    Assert(PresetState.Same(presets.Layout(0), initial) && PresetState.Same(presets.Layout(1), initial),
        "Rejected schema replaced a saved layout");
    Reject(() => presets.Commit(initial), "Экипировка не соответствует");
    presets.Begin(1);
    Reject(() => presets.Commit(changedKeys), "Экипировка не соответствует");
    Assert(presets.Active == 0 && presets.SwitchingTo == 1 && !presets.Tracking,
        "Schema-invalid commit changed selection");
}

// Model the real infinite backpack as a compacting list. Every source is found
// again by physical item ID immediately before executing its move.
static void Execute(Dictionary<Slot, int> current, IReadOnlyDictionary<Slot, int> desired,
    List<int> bag, IReadOnlyList<PlannedMove> moves)
{
    int[] Owned() => current.Values.Where(id => id >= 0).Concat(bag).Order().ToArray();
    var original = Owned();
    Assert(original.Distinct().Count() == original.Length, "Invalid test ownership");
    foreach (var move in moves)
    {
        var wornSource = current.Where(pair => pair.Value == move.ItemId).ToArray();
        int bagIndex = bag.IndexOf(move.ItemId);
        Assert(wornSource.Length + (bagIndex >= 0 ? 1 : 0) == 1, "Physical item not uniquely owned");
        if (wornSource.Length == 1) current[wornSource[0].Key] = -1;
        else bag.RemoveAt(bagIndex);
        if (move.Destination is Slot target)
        {
            Assert(current[target] == -1, "Planner tried to equip into occupied slot");
            current[target] = move.ItemId;
        }
        else bag.Add(move.ItemId);
        Assert(Owned().SequenceEqual(original), "A move duplicated or lost an item");
    }
    Assert(current.Count == desired.Count && desired.All(pair => current[pair.Key] == pair.Value),
        "Final equipment differs from saved loadout");
    Assert(Owned().SequenceEqual(original), "Final owned item IDs changed");
}
