extern alias Unity;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Hex.Session.Data;
using Hex.Session.HeroProfile;
using Hex.Session.UI.HeroProfile;
using Unity::UnityEngine;
using Unity::UnityEngine.EventSystems;
using Hero = Hex.Session.Logic.Hero;

namespace ArtifactLoadoutPrototype;

[BepInPlugin("local.oldenera.artifact-loadout-prototype", "Artifact Loadout Prototype", "0.6.1")]
public sealed class Plugin : BasePlugin
{
    internal static Plugin Instance = null!;
    internal static Binding? Bound;
    internal string DataDir = "";
    internal string Status = "Открой окно героя. Изменения экипировки автоматически сохраняются в активном наборе.";
    internal string Phase = "ready";
    private HeroLoadoutUi _ui = null!;
    private readonly Dictionary<string, HeroPresets> _presets = new();
    private Job? _job;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastPoll;
    private double _lastResume;
    private double _lastUiPoll;
    private int _lastFrame = -1;
    private Canvas.WillRenderCanvases? _canvasCallback;
    private BhHeroProfileWindow? _window;
    private long _canvasFrames, _eventFrames;
    private double _lastDiagnostic;
    private string _windowSearch = "not attempted";
    private readonly HashSet<string> _traceStages = new();
    private string? _lastFrameError;
    private string? _lastUiErrorKey;
    private double _retryUiAfter;

    public override void Load()
    {
        Instance = this;
        DataDir = Path.Combine(Paths.PluginPath, "ArtifactLoadoutPrototype");
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(Path.Combine(DataDir, "runtime.trace.log"), "");
        Trace("load", "v0.6.1; process=" + Environment.ProcessId);
        _ui = new HeroLoadoutUi(this);
        // Fail closed: the obfuscated API names below were inspected in this exact build.
        if (!Matches(Path.Combine(Paths.GameRootPath, "GameAssembly.dll"), "caadfd5a5b07afdde2c60b17082cbb3d29a11d84a2137932043335807c733ab6") ||
            !Matches(Path.Combine(Paths.GameRootPath, "HeroesOldenEra_Data", "il2cpp_data", "Metadata", "global-metadata.dat"), "5f7bf8b11b69e4185b3ff392b67aa5ef7a781d2189b164463d50c7c4b2635f81"))
        {
            Report("Мод отключён: версия игры изменилась. Нужна проверка совместимости.", "disabled");
            return;
        }
        var harmony = new Harmony("local.oldenera.artifact-loadout-prototype");
        var init = AccessTools.Method(typeof(BhHeroSlotViews), "Init", new[] { typeof(Hero), typeof(bool), typeof(bool) });
        if (init is null) throw new MissingMethodException("BhHeroSlotViews.Init(Hero,bool,bool)");
        harmony.Patch(init, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterInventoryInit)));
        // Use an engine render callback; native virtual Update hooks alone did not
        // establish a working frame loop in the user's previous run.
        _canvasCallback = (Action)(() => OnFrame("canvas"));
        var addCanvasCallback = AccessTools.Method(typeof(Canvas), "add_preWillRenderCanvases",
            new[] { typeof(Canvas.WillRenderCanvases) });
        if (addCanvasCallback is null) throw new MissingMethodException("Canvas.preWillRenderCanvases");
        addCanvasCallback.Invoke(null, new object[] { _canvasCallback });
        Trace("canvas-hook", "Canvas.preWillRenderCanvases registered");
        try
        {
            var update = AccessTools.Method(typeof(EventSystem), "Update", Type.EmptyTypes);
            if (update is null) throw new MissingMethodException("EventSystem.Update()");
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterUiUpdate)));
            Trace("event-hook", "EventSystem.Update fallback registered");
        }
        catch (Exception ex) { Trace("event-hook-error", ex.ToString()); }
        Report(Status, "ready");
        SaveRuntimeState();
        Log.LogInfo("v0.6.1 clean Unity UI.Button controls; plain tooltips without separators or control sequences.");
    }

    private static bool Matches(string path, string hash)
    {
        using var stream = File.OpenRead(path);
        using var algorithm = SHA256.Create();
        return Convert.ToHexString(algorithm.ComputeHash(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    private static void AfterInventoryInit(BhHeroSlotViews __instance,
        [HarmonyArgument(0)] Hero hero, [HarmonyArgument(1)] bool arena, [HarmonyArgument(2)] bool fight)
    {
        try
        {
            if (hero is not null && __instance != null)
            {
                Instance.Bind(__instance, hero, arena, fight);
                // This callback is proven to run in the installed game. Do not
                // make initial construction depend on any per-frame hook.
                Instance.RefreshBoundWindow(true);
                Instance.SaveRuntimeState();
            }
        }
        catch (Exception ex) { Instance.UiError(ex); }
    }

    private static void AfterUiUpdate()
    {
        Instance.OnFrame("event-system");
    }

    private void OnFrame(string source)
    {
        try
        {
            if (source == "canvas") _canvasFrames++; else _eventFrames++;
            TraceOnce("first-" + source, "First callback received");
            OnNativeFrame();
        }
        catch (Exception ex) { UiError(ex); }
    }

    private void Bind(BhHeroSlotViews views, Hero hero, bool arena, bool fight)
    {
        if (_job is not null && (_job.WorldPointer != hero.cjrp.Pointer || _job.WorldDataPointer != hero.cjrp.cjww.Pointer))
        {
            _job.Presets.Model.Cancel(false);
            _job = null;
            Log.LogInfo("Cancelled stale preset switch after session change.");
        }
        if (Bound is not null && Bound.Hero.Pointer == hero.Pointer && Bound.Views.Pointer == views.Pointer && Bound.Arena == arena && Bound.Fight == fight) return;
        Bound = new Binding(views, hero, arena, fight);
        Trace("inventory-bind", $"hero={hero.cjqu.id}; views={views.Pointer}; active={views.gameObject.activeInHierarchy}");
        Report("Изменения экипировки автоматически сохраняются в активном наборе.", "ready");
        Log.LogInfo($"Hero inventory bound: hero={hero.cjqu.id}, arena={arena}, fight={fight}");
    }

    private void OnNativeFrame()
    {
        if (_lastFrame == Time.frameCount) return;
        _lastFrame = Time.frameCount;
        if (_clock.Elapsed.TotalSeconds - _lastUiPoll > 0.15)
        {
            _lastUiPoll = _clock.Elapsed.TotalSeconds;
            try
            {
                RefreshBoundWindow(false);
            }
            catch (Exception ex)
            {
                // A layout/donor failure must not stop queued native commands.
                UiError(ex);
            }
        }
        if (_clock.Elapsed.TotalSeconds - _lastDiagnostic > 2) SaveRuntimeState();
        try
        {
            if (_clock.Elapsed.TotalSeconds - _lastPoll > 0.25)
            {
                _lastPoll = _clock.Elapsed.TotalSeconds;
                string commandFile = Path.Combine(DataDir, "command.txt");
                if (File.Exists(commandFile))
                {
                    if (new FileInfo(commandFile).Length > 128) throw new InvalidOperationException("Слишком длинная команда.");
                    var command = File.ReadAllText(commandFile).Trim().ToLowerInvariant();
                    File.Delete(commandFile);
                    RunCommand(command);
                }
            }
            TickJob();
        }
        catch (Exception ex)
        {
            // Never repeat a native command after an exception with an unknown outcome.
            _job?.Presets.Model.Cancel(false);
            _job = null;
            Log.LogError(ex);
            Report("Операция остановлена: " + ex.Message, "error");
        }
    }

    internal void RunCommand(string command)
    {
        Log.LogInfo("Loadout command received: " + command);
        try { Execute(command); }
        catch (Exception ex)
        {
            Log.LogWarning(ex);
            Report(ex.Message, "error");
        }
    }

    private UiDescription DescribeUi()
    {
        if (_job is not null) return Describe(_job.Presets, false);
        try
        {
            var binding = RequireContext();
            if (binding.Hero.cjrb.cjwc || binding.Hero.cjrc.cjwc)
            {
                int active = _presets.TryGetValue(Snapshot.KeyFor(binding.Hero), out var cached) ? cached.Model.Active : 0;
                return new(false, active, null, "Дождись завершения перемещения предметов", "pending");
            }
            var state = Read(binding.Hero);
            return Describe(Track(binding.Hero, state), true);
        }
        catch (Exception ex) { return new(false, 0, null, ex.Message, "unavailable"); }
    }

    private UiDescription Describe(HeroPresets sets, bool enabled)
        => new(enabled, sets.Model.Active, sets.Model.SwitchingTo, Status, Phase);

    private HeroPresets Track(Hero hero, State state)
    {
        string key = Snapshot.KeyFor(hero);
        if (!_presets.TryGetValue(key, out var sets) || !sets.Identity.MatchesHero(hero))
        {
            sets = new HeroPresets(Snapshot.Capture(hero, state));
            _presets[key] = sets;
            Report("Активен набор 1. Меняй артефакты обычным способом: изменения сохраняются автоматически.", "automatic");
            WritePresets(sets);
        }
        else if (sets.Model.Observe(state.Equipment, state.Gear.cjwc || state.Bag.cjwc))
        {
            sets.Items[sets.Model.Active] = new(state.Items);
            Report($"Набор {sets.Model.Active + 1}: изменения сохранены автоматически.", "automatic");
            WritePresets(sets);
        }
        return sets;
    }

    private void WritePresets(HeroPresets sets)
    {
        try
        {
            WriteJson("last-presets.json", new
            {
                version = 1, pluginVersion = "0.6.1", sets.Identity.HeroId, sets.Identity.HeroSid,
                active = sets.Model.Active + 1, lifetime = "current game session only",
                presets = Enumerable.Range(0, 2).Select(index => new
                {
                    number = index + 1,
                    slots = sets.Model.Layout(index).OrderBy(p => p.Key.Type).ThenBy(p => p.Key.Index)
                        .Select(p => new { slotType = p.Key.Type, slotIndex = p.Key.Index, itemId = p.Value })
                })
            });
        }
        catch (Exception ex) { Log.LogWarning("Could not write preset diagnostics: " + ex.Message); }
    }

    private void RefreshBoundWindow(bool allowHidden)
    {
        var binding = Bound;
        if (binding is null || binding.Views == null) { _ui.Hide(); return; }
        if (!allowHidden && !binding.Views.gameObject.activeInHierarchy) { _ui.Hide(); return; }
        if (_clock.Elapsed.TotalSeconds < _retryUiAfter) return;
        var window = ResolveWindow(binding.Views);
        if (window is null) { _ui.Hide(); return; }
        // The slot component is the authoritative binding: the separate window
        // controller's cstl field need not be populated at this lifecycle stage.
        var hero = binding.Views.clnb;
        if (hero is not null) Bind(binding.Views, hero, binding.Views.clnd, binding.Views.clne);
        TraceOnce("ui-attempt", "Creating native preset controls");
        _ui.Refresh(window, DescribeUi());
        if (_lastUiErrorKey is not null && _ui.IsCreatedFor(window))
        {
            _lastFrameError = _lastUiErrorKey = null;
            if (Phase == "error" && Status.StartsWith("Ошибка интерфейса:", StringComparison.Ordinal))
                Report("Интерфейс наборов доступен. Изменения экипировки сохраняются автоматически.", "ready");
        }
    }

    private BhHeroProfileWindow? ResolveWindow(BhHeroSlotViews views)
    {
        if (_window != null && _window.slotViews != null && _window.slotViews.Pointer == views.Pointer) return _window;
        // Resources includes inactive screens and objects excluded from a normal
        // FindObjectsOfType search. Match the proven view pointer, not a guessed
        // controller visibility/hero field or transform hierarchy.
        var windows = Resources.FindObjectsOfTypeAll(Il2CppType.Of<BhHeroProfileWindow>());
        _windowSearch = $"candidates={windows.Length}; boundViews={views.Pointer}";
        for (int i = 0; i < windows.Length; i++)
        {
            var window = windows[i].Cast<BhHeroProfileWindow>();
            if (window != null && window.slotViews != null && window.slotViews.Pointer == views.Pointer)
            {
                _window = window;
                _windowSearch += "; matched=" + window.name;
                Trace("window-match", _windowSearch);
                return window;
            }
        }
        TraceOnce("window-not-found-" + views.Pointer, _windowSearch);
        return null;
    }

    private void Execute(string command)
    {
        if (command == "status") { Report(Status, _job is null ? "idle" : "restoring"); return; }
        if (_job is not null) { Report("Дождись завершения переключения набора.", "restoring"); return; }
        int target = command switch { "set1" => 0, "set2" => 1, _ => throw new InvalidOperationException("Доступны команды set1, set2, status. Экипировка сохраняется автоматически.") };
        var binding = RequireContext();
        var current = Read(binding.Hero);
        RequireIdle(current);
        var sets = Track(binding.Hero, current);
        foreach (int id in sets.Model.Layout(target).Values.Where(id => id >= 0))
        {
            if (!current.Items.TryGetValue(id, out var item) || item.Sid != sets.Items[target][id].Sid)
                throw new InvalidOperationException($"Один из артефактов набора {target + 1} больше не у этого героя. Переключение отменено.");
        }
        var steps = LoadoutPlan.Create(current.Equipment, sets.Model.Layout(target), current.Items.Keys.ToArray());
        var before = Snapshot.Capture(binding.Hero, current);
        var desired = before with { Equipment = sets.Model.Layout(target).ToDictionary(p => p.Key, p => p.Value) };
        sets.Model.Begin(target);
        if (steps.Count == 0)
        {
            sets.Model.Commit(current.Equipment);
            Report($"Активен набор {target + 1}. Изменения экипировки сохраняются автоматически.", "selected");
            WritePresets(sets);
            return;
        }
        _job = new Job(binding.Hero, desired, before, current.Items.Keys.ToHashSet(), steps, sets);
        Report($"Переключение на набор {target + 1}: 0/{steps.Count}.", "restoring");
    }

    private Binding RequireContext(bool requireActionPermission = true)
    {
        var binding = Bound ?? throw new InvalidOperationException("Открой окно экипировки своего героя.");
        if (binding.Arena || binding.Fight) throw new InvalidOperationException("Прототип доступен вне боя и режима арены.");
        if (!IsContextVisible(binding)) throw new InvalidOperationException("Открой окно экипировки своего героя.");
        var hero = binding.Hero;
        var start = hero.cjrp.cjww.startInfo;
        if (start is null || start.play != Hex.EPlay.Local)
            throw new InvalidOperationException("Этот прототип доступен только в локальной одиночной игре.");
        if (hero.cjqu.inBattle_) throw new InvalidOperationException("Во время боя переключение недоступно.");
        int side = hero.cjqv.cwim;
        bool owned = false;
        if (start.mySides is not null)
            for (int i = 0; i < start.mySides.Length; i++) owned |= start.mySides[i] == side;
        if (!owned || side != hero.cjqu.sideId || (requireActionPermission && !eft.bded(side)))
            throw new InvalidOperationException("Сейчас игра не разрешает действия этого героя.");
        return binding;
    }

    internal static bool IsContextVisible(Binding binding)
    {
        if (binding.Views == null || !binding.Views.gameObject.activeInHierarchy) return false;
        return binding.Views.clnb is not null && binding.Views.clnb.Pointer == binding.Hero.Pointer;
    }

    private static State Read(Hero hero)
    {
        var gear = hero.cjrb;
        var bag = hero.cjrc;
        if (gear is null || bag is null || gear.cjvx.containerType != EItemsContainerType.Character ||
            bag.cjvx.containerType != EItemsContainerType.Inventory)
            throw new InvalidOperationException("Не удалось однозначно определить экипировку и рюкзак.");
        var state = new State(gear, bag);
        ScanContainer(gear, true, state);
        ScanContainer(bag, false, state);
        return state;
    }

    private static void ScanContainer(ebv container, bool equipped, State state)
    {
        var slots = container.cjvx.itemSlots;
        var liveSlots = container.cwhv;
        if (liveSlots.Count != slots.Length)
            throw new InvalidOperationException("Схема контейнера и его активные слоты не согласованы.");
        for (int s = 0; s < slots.Length; s++)
        {
            var bucket = slots[s];
            // Use the live dictionary, the same source as native ItemCell/Move.
            // itemSlots supplies the schema, never the current list of item IDs.
            var items = liveSlots[bucket.type];
            if (equipped && (bucket.isInfinite || items.Count != bucket.maxCount))
                throw new InvalidOperationException("Неожиданная схема слотов экипировки.");
            for (int i = 0; i < items.Count; i++)
            {
                int id = items[i];
                var slot = new Slot((int)bucket.type, i);
                if (id < -1) throw new InvalidOperationException("Неожиданное значение ID предмета.");
                if (equipped) state.Equipment.Add(slot, id);
                if (id < 0) continue;
                var item = container.bbyy(bucket.type, i);
                if (item is null || item.data.id != id) throw new InvalidOperationException("Предмет и слот не согласованы.");
                state.Items.Add(id, new ItemIdentity(id, item.sid, item.level));
                state.Locations.Add(id, new Location(container, slot, equipped));
            }
        }
    }

    private static void RequireIdle(State state)
    {
        if (state.Gear.cjwc || state.Bag.cjwc)
            throw new InvalidOperationException("Игра ещё выполняет перемещение предметов. Повтори команду после его завершения.");
    }

    private void TickJob()
    {
        var job = _job;
        if (job is null) return;
        if (job.WorldPointer != job.Hero.cjrp.Pointer || job.WorldDataPointer != job.Hero.cjrp.cjww.Pointer)
        {
            job.Presets.Model.Cancel(false);
            _job = null;
            Report("Партия изменилась. Наборы будут созданы из текущей экипировки героя.", "ready");
            return;
        }
        var binding = Bound;
        if (binding is null || binding.Hero.Pointer != job.Hero.Pointer || !IsContextVisible(binding))
        {
            // Do not send commands while another hero/window is being inspected.
            _lastResume = _clock.Elapsed.TotalSeconds;
            return;
        }
        RequireContext(false);
        var state = Read(job.Hero);
        if (!job.Owned.SetEquals(state.Items.Keys))
        {
            job.Presets.Model.Cancel(false);
            _job = null;
            Report("Восстановление остановлено: состав предметов героя изменился. Проверь экипировку.", "error");
            return;
        }
        double now = _clock.Elapsed.TotalSeconds;
        if (job.Pending is not null)
        {
            var pending = job.Pending.Value;
            bool done = pending.Destination is Slot dest
                ? state.Equipment.TryGetValue(dest, out int actual) && actual == pending.ItemId
                : state.Locations.TryGetValue(pending.ItemId, out var at) && !at.Equipped;
            if (done && !state.Gear.cjwc && !state.Bag.cjwc)
            {
                job.Pending = null; job.Next++;
                Report($"Восстановление набора: {job.Next}/{job.Steps.Count}.", job.Rollback ? "rolling-back" : "restoring");
            }
            else if (now - Math.Max(job.SentAt, _lastResume) > 8 && !state.Gear.cjwc && !state.Bag.cjwc)
                StartRollback(job, state, "Игра не выполнила перемещение предмета.");
            return;
        }
        if (state.Gear.cjwc || state.Bag.cjwc) return;
        if (job.Next == job.Steps.Count)
        {
            if (state.Equipment.Any(p => job.Target.Equipment[p.Key] != p.Value))
            { StartRollback(job, state, "Итоговая раскладка отличается от сохранённой."); return; }
            if (job.Rollback) job.Presets.Model.Cancel(true);
            else job.Presets.Model.Commit(state.Equipment);
            _job = null;
            WritePresets(job.Presets);
            Report(job.Rollback ? "Переключение не удалось. Прежний набор восстановлен." : $"Активен набор {job.Presets.Model.Active + 1}. Изменения экипировки сохраняются автоматически.", job.Rollback ? "rolled-back" : "selected");
            return;
        }
        var move = job.Steps[job.Next];
        if (!eft.bded(job.Hero.cjqv.cwim))
        {
            _lastResume = now;
            return;
        }
        if (!state.Locations.TryGetValue(move.ItemId, out var source))
        { StartRollback(job, state, "Предмет не найден."); return; }
        var destContainer = move.Destination is null ? state.Bag : state.Gear;
        int destType = move.Destination?.Type ?? 0; // Native ANY bucket in hero_inventory.
        int destIndex = move.Destination?.Index ?? -1; // Native command chooses a free backpack position.
        if (move.Destination is Slot destination && state.Equipment[destination] >= 0)
        { StartRollback(job, state, "Целевой слот неожиданно занят."); return; }
        job.Pending = move; job.SentAt = now;
        Log.LogInfo($"Command {job.Next + 1}/{job.Steps.Count}: item={move.ItemId} from={source.Container.cjvw}:{source.Slot} to={destContainer.cjvw}:{destType}/{destIndex}");
        // Same command dispatcher and argument order as BhHeroSlotView.OnDrop and
        // BhHeroSlotViews right-click unequip. It performs prediction, validation,
        // item listeners, and the game's own real-state write through its command queue.
        ehe.beeg(source.Container.cjvw, source.Slot.Index, (col.EType)source.Slot.Type,
            destContainer.cjvw, destIndex, (col.EType)destType, job.Hero.cjqv.cwim);
    }

    private void StartRollback(Job job, State state, string reason)
    {
        Log.LogWarning(reason);
        if (job.Rollback)
        {
            job.Presets.Model.Cancel(false);
            _job = null;
            Report(reason + " Автовозврат тоже остановлен. Проверь экипировку вручную.", "error");
            return;
        }
        var steps = LoadoutPlan.Create(state.Equipment, job.Before.Equipment, state.Items.Keys.ToArray());
        _job = new Job(job.Hero, job.Before, job.Before, job.Owned, steps, job.Presets) { Rollback = true };
        Report(reason + " Возвращаю экипировку до попытки.", "rolling-back");
    }

    private void Report(string message, string phase)
    {
        Status = message;
        Phase = phase;
        Log.LogInfo(message);
        Trace("status-" + phase, message);
        try { WriteJson("status.json", new { version = 1, pluginVersion = "0.6.1", updatedAt = DateTimeOffset.Now, phase, message }); }
        catch (Exception ex) { Log.LogWarning("Could not write status.json: " + ex.Message); }
    }

    private void UiError(Exception ex)
    {
        string key = ex.GetType().FullName + ": " + ex.Message;
        _lastFrameError = ex.ToString();
        _retryUiAfter = _clock.Elapsed.TotalSeconds + 2;
        if (_lastUiErrorKey != key)
        {
            _lastUiErrorKey = key;
            Log.LogError(ex);
            Trace("ui-error", ex.ToString());
        }
        string message = "Ошибка интерфейса: " + ex.Message;
        if (Phase != "error" || Status != message) Report(message, "error");
        SaveRuntimeState();
    }

    internal void Trace(string stage, string detail)
    {
        try { File.AppendAllText(Path.Combine(DataDir, "runtime.trace.log"), $"{DateTimeOffset.Now:O} [{stage}] {detail}\n"); }
        catch (Exception ex) { Log.LogWarning("Could not write runtime trace: " + ex.Message); }
    }

    internal void TraceOnce(string stage, string detail)
    {
        if (_traceStages.Add(stage)) Trace(stage, detail);
    }

    private void SaveRuntimeState()
    {
        _lastDiagnostic = _clock.Elapsed.TotalSeconds;
        try
        {
            WriteJson("runtime-state.json", new
            {
                pluginVersion = "0.6.1", updatedAt = DateTimeOffset.Now,
                canvasCallbacks = _canvasFrames, eventSystemCallbacks = _eventFrames,
                lastProcessedFrame = _lastFrame, windowSearch = _windowSearch,
                boundViews = Bound?.Views.Pointer.ToString(),
                viewsActive = Bound is not null && Bound.Views != null && Bound.Views.gameObject.activeInHierarchy,
                ui = _ui.Diagnostics(), phase = Phase, message = Status, lastError = _lastFrameError
            });
        }
        catch (Exception ex) { Trace("diagnostic-error", ex.Message); }
    }

    private void WriteJson(string name, object value)
    {
        string path = Path.Combine(DataDir, name), temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }

    internal sealed record UiDescription(bool CanSwitch, int Active, int? SwitchingTo, string Message, string Phase);
    internal sealed record Binding(BhHeroSlotViews Views, Hero Hero, bool Arena, bool Fight);
    private sealed record Location(ebv Container, Slot Slot, bool Equipped);
    private sealed class State
    {
        public readonly ebv Gear, Bag;
        public readonly Dictionary<Slot, int> Equipment = new();
        public readonly Dictionary<int, ItemIdentity> Items = new();
        public readonly Dictionary<int, Location> Locations = new();
        public State(ebv gear, ebv bag) { Gear = gear; Bag = bag; }
    }
    private sealed record Snapshot(string Key, int HeroId, string HeroSid, IntPtr HeroPointer, IntPtr DataPointer,
        Dictionary<Slot, int> Equipment, Dictionary<int, ItemIdentity> Items)
    {
        public static string KeyFor(Hero hero) => $"{hero.cjrp.Pointer.ToInt64():X}/{hero.cjrp.cjww.Pointer.ToInt64():X}/{hero.cjqu.id}";
        public static Snapshot Capture(Hero hero, State state) => new(KeyFor(hero), hero.cjqu.id, hero.cjqu.configSid,
            hero.Pointer, hero.cjqu.Pointer, new(state.Equipment), new(state.Items));
        public bool MatchesHero(Hero hero) => Key == KeyFor(hero) && HeroPointer == hero.Pointer && DataPointer == hero.cjqu.Pointer && HeroSid == hero.cjqu.configSid;
    }
    private sealed class HeroPresets
    {
        public readonly Snapshot Identity;
        public readonly PresetState Model;
        public readonly Dictionary<int, ItemIdentity>[] Items;
        public HeroPresets(Snapshot initial)
        { Identity = initial; Model = new PresetState(initial.Equipment); Items = new[] { new Dictionary<int, ItemIdentity>(initial.Items), new Dictionary<int, ItemIdentity>(initial.Items) }; }
    }
    private sealed class Job
    {
        public readonly Hero Hero;
        public readonly Snapshot Target, Before;
        public readonly HashSet<int> Owned;
        public readonly IReadOnlyList<PlannedMove> Steps;
        public readonly HeroPresets Presets;
        public readonly IntPtr WorldPointer, WorldDataPointer;
        public int Next;
        public PlannedMove? Pending;
        public double SentAt;
        public bool Rollback;
        public Job(Hero hero, Snapshot target, Snapshot before, HashSet<int> owned, IReadOnlyList<PlannedMove> steps, HeroPresets presets)
        { Hero = hero; Target = target; Before = before; Owned = owned; Steps = steps; Presets = presets; WorldPointer = hero.cjrp.Pointer; WorldDataPointer = hero.cjrp.cjww.Pointer; }
    }
}
