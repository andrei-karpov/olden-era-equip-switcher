using Mono.Cecil;
using OldenEraLoadoutPatcher;
using PatcherProgram = OldenEraLoadoutPatcher.Program;

string package = Path.GetFullPath(args[0]);
string actualGame = Path.GetFullPath(args[1]);
string testRoot = Path.GetFullPath(args[2]);
Directory.CreateDirectory(testRoot);
int passed = 0;
void Require(bool value, string message) { if (!value) throw new Exception(message); }
void Test(string name, Action check) { check(); passed++; Console.WriteLine("PASS " + name); }
Fixture New() => new(package, actualGame, Path.Combine(testRoot, Guid.NewGuid().ToString("N")));
Dictionary<string, string> Snapshot(string path) => Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
    .ToDictionary(p => Path.GetRelativePath(path, p), Compatibility.Sha);
void Same(Dictionary<string, string> before, Dictionary<string, string> after)
{
    Require(before.Count == after.Count && before.All(p => after.GetValueOrDefault(p.Key) == p.Value), "Game files changed unexpectedly");
}

Test("Check validates a fresh compatible game without modifying it", () =>
{
    var fixture = New();
    var before = Snapshot(fixture.Game);
    Require(fixture.Run(check: true) == 0, "Fresh baseline rejected");
    Same(before, Snapshot(fixture.Game));
});
Test("Compile, install, idempotence, disable rollback and exact restore", () =>
{
    var fixture = New();
    Require(fixture.Run() == 0 && File.Exists(fixture.Target), "Apply failed");
    Require(Compatibility.ExpectedPair(fixture.Target) == Compatibility.Pair(fixture.Game), "Runtime hash guard was not rebound");
    string installed = Compatibility.Sha(fixture.Target);
    Require(fixture.Run() == 0 && Compatibility.Sha(fixture.Target) == installed, "Apply is not idempotent");
    Require(fixture.Run(rollback: true) == 0 && !File.Exists(fixture.Target), "First-install rollback did not disable mod");
    Require(fixture.Run() == 0, "Reinstall failed");
    using (var stream = File.Open(fixture.Target, FileMode.Append)) stream.Write(new byte[] { 1, 2, 3, 4 });
    string previous = Compatibility.Sha(fixture.Target);
    Require(fixture.Run() == 0 && Compatibility.Sha(fixture.Target) != previous, "DLL was not replaced");
    Require(fixture.Run(rollback: true) == 0 && Compatibility.Sha(fixture.Target) == previous, "Rollback did not restore exact previous bytes");
});
Test("Metadata-only update forces regeneration and quarantines old plugin", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    string old = Compatibility.Sha(fixture.Target);
    string marker = File.ReadAllText(fixture.Marker);
    File.AppendAllText(Compatibility.Metadata(fixture.Game), "metadata update");
    Require(Compatibility.BepHash(fixture.Game) == marker, "Fixture does not reproduce Bep metadata blind spot");
    var before = Snapshot(fixture.Game);
    Require(fixture.Run(check: true) == 10, "Metadata-only change was accepted without regeneration");
    Same(before, Snapshot(fixture.Game));
    Require(fixture.Run() == 10 && !File.Exists(fixture.Marker) && !File.Exists(fixture.Target), "Preparation did not isolate marker and old plugin");
    var pending = fixture.Pending();
    Require(pending.PreviousDllSha256 == old && Compatibility.Sha(Path.Combine(pending.Directory, "previous-plugin.bin")) == old, "Plugin backup missing");
    fixture.SimulateGeneration();
    Require(fixture.Run(check: true) == 0, "Fresh generation not recognized");
    Require(fixture.Run() == 0, "Compatible updated game could not be rebuilt");
    Require(Compatibility.ExpectedPair(fixture.Target) == Compatibility.Pair(fixture.Game), "Updated metadata guard wrong");
    Require(fixture.Run(rollback: true) == 0 && !File.Exists(fixture.Target), "Rollback reactivated a DLL for the old game pair");
});
Test("Changed API after generation leaves the old mod quarantined", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Compatibility.Native(fixture.Game), "native update");
    Require(fixture.Run() == 10, "Native change did not request regeneration");
    string hex = Path.Combine(fixture.Game, "BepInEx", "interop", "Hex.dll");
    using (var assembly = AssemblyDefinition.ReadAssembly(hex, new ReaderParameters { InMemory = true }))
    {
        var hero = assembly.MainModule.GetType("Hex.Session.Logic.Hero");
        hero.Properties.Single(p => p.Name == "cjrc").Name = "changed_backpack_property";
        assembly.Write(hex + ".new");
    }
    File.Move(hex + ".new", hex, true);
    fixture.SimulateGeneration();
    Require(fixture.Run() == 20, "Changed property contract was accepted");
    Require(!File.Exists(fixture.Target), "Old plugin was re-enabled before compatibility proof");
    Require(File.Exists(Path.Combine(fixture.Pending().Directory, "previous-plugin.bin")), "Backup lost after rejection");
});
Test("Matching Bep marker cannot hide a missing generated assembly", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.Delete(Path.Combine(fixture.Game, "BepInEx", "interop", "Hex.dll"));
    var before = Snapshot(fixture.Game);
    Require(fixture.Run(check: true) == 10, "Missing interop dependency accepted");
    Same(before, Snapshot(fixture.Game));
    Require(fixture.Run() == 10 && !File.Exists(fixture.Target) && !File.Exists(fixture.Marker), "Missing dependency did not prepare regeneration");
});
Test("Tampered source package is rejected before touching game", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Path.Combine(fixture.Package, "data", "source", "Plugin.cs"), "\n// changed\n");
    var before = Snapshot(fixture.Game);
    Require(fixture.Run() == 1, "Changed source hash was accepted");
    Same(before, Snapshot(fixture.Game));
});
Test("Engine-only update cannot reuse baseline interop origin", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Path.Combine(fixture.Game, "UnityPlayer.dll"), "engine update");
    var before = Snapshot(fixture.Game);
    Require(fixture.Run(check: true) == 10, "Engine-only update bypassed regeneration");
    Same(before, Snapshot(fixture.Game));
    Require(fixture.Run() == 10 && !File.Exists(fixture.Target), "Old mod not quarantined after engine update");
});
Test("Repeating preparation preserves the same pending backup", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Compatibility.Metadata(fixture.Game), "update");
    Require(fixture.Run() == 10, "Preparation failed");
    var before = fixture.Pending();
    Require(fixture.Run() == 10 && fixture.Pending() == before, "Waiting run replaced pending recovery state");
});
Test("An externally replaced installed mod is not overwritten by rollback", () =>
{
    var fixture = New(); Require(fixture.Run() == 0, "Install failed");
    File.AppendAllText(fixture.Target, "external modification");
    string modified = Compatibility.Sha(fixture.Target);
    Require(fixture.Run(rollback: true) == 1 && Compatibility.Sha(fixture.Target) == modified, "Rollback overwrote an external change");
});
Test("Reflected hero Init must be present even when direct calls compile", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Compatibility.Metadata(fixture.Game), "update");
    Require(fixture.Run() == 10, "Preparation failed");
    fixture.RenameMethod("Hex.dll", "Hex.Session.UI.HeroProfile.BhHeroSlotViews", "Init");
    fixture.SimulateGeneration();
    Require(fixture.Run() == 20 && !File.Exists(fixture.Target), "Missing reflected Init was installed");
});
Test("Required reflected Canvas callback must be present", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    File.AppendAllText(Compatibility.Metadata(fixture.Game), "update");
    Require(fixture.Run() == 10, "Preparation failed");
    fixture.RenameMethod("UnityEngine.UIModule.dll", "UnityEngine.Canvas", "add_preWillRenderCanvases");
    fixture.SimulateGeneration();
    Require(fixture.Run() == 20 && !File.Exists(fixture.Target), "Missing reflected Canvas callback was installed");
});
Test("Missing Unity base library cache reaches regeneration path", () =>
{
    var fixture = New(); fixture.SeedPlugin();
    string cache = Path.Combine(fixture.Game, "BepInEx", "unity-libs");
    File.Delete(Path.Combine(cache, "UnityEngine.CoreModule.dll"));
    Directory.Delete(cache);
    Require(fixture.Run(check: true) == 10, "Missing cache threw before preparation");
    Require(fixture.Run() == 10 && !File.Exists(fixture.Target), "Missing cache did not quarantine old plugin");
});
Test("Receipt commit failure restores exact pre-install DLL", () =>
{
    var fixture = New(); Require(fixture.Run() == 0, "Initial apply failed");
    using (var stream = File.Open(fixture.Target, FileMode.Append)) stream.WriteByte(42);
    string previous = Compatibility.Sha(fixture.Target);
    string receipt = fixture.StateFile("last-install.json");
    File.SetAttributes(receipt, File.GetAttributes(receipt) | FileAttributes.ReadOnly);
    try
    {
        Require(fixture.Run() == 1 && Compatibility.Sha(fixture.Target) == previous, "Receipt failure left new DLL active");
    }
    finally { File.SetAttributes(receipt, File.GetAttributes(receipt) & ~FileAttributes.ReadOnly); }
    Require(fixture.Run() == 0 && fixture.Run(rollback: true) == 0 && Compatibility.Sha(fixture.Target) == previous,
        "Retry did not retain a working rollback");
});
Test("Interrupted completed replacement repairs its rollback receipt", () =>
{
    var fixture = New(); Require(fixture.Run() == 0, "Initial apply failed");
    string hash = Compatibility.Sha(fixture.Target);
    string receipt = fixture.StateFile("last-install.json");
    File.Copy(receipt, Path.Combine(Path.GetDirectoryName(receipt)!, "pending-install.json"));
    File.Delete(receipt);
    Require(fixture.Run() == 0 && File.Exists(receipt) && Compatibility.Sha(fixture.Target) == hash,
        "Receipt recovery changed or lost installed plugin");
    Require(fixture.Run(rollback: true) == 0 && !File.Exists(fixture.Target), "Recovered install cannot be rolled back");
});
Console.WriteLine($"{passed}/14 patcher integration scenarios passed. No game was launched.");

sealed class Fixture
{
    public readonly string Game, Package, State, Target, Marker;
    private readonly string _seedPlugin;
    public Fixture(string sourcePackage, string actualGame, string root)
    {
        Game = Path.Combine(root, "game"); Package = Path.Combine(root, "package"); State = Path.Combine(root, "state");
        _seedPlugin = Path.Combine(actualGame, "BepInEx", "plugins", "ArtifactLoadoutPrototype", "ArtifactLoadoutPrototype.dll");
        Target = Path.Combine(Game, "BepInEx", "plugins", "ArtifactLoadoutPrototype", "ArtifactLoadoutPrototype.dll");
        Marker = Path.Combine(Game, "BepInEx", "interop", "assembly-hash.txt");
        void Copy(string source, string destination) { Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(source, destination); }
        foreach (string folder in new[] { "source", "refs" })
            foreach (string source in Directory.EnumerateFiles(Path.Combine(sourcePackage, "data", folder)))
                Copy(source, Path.Combine(Package, "data", folder, Path.GetFileName(source)));
        foreach (string name in Compatibility.CoreFiles.Concat(new[] { "Il2CppInterop.Generator.dll", "Cpp2IL.Core.dll" }))
            Copy(Path.Combine(actualGame, "BepInEx", "core", name), Path.Combine(Game, "BepInEx", "core", name));
        foreach (string name in Compatibility.InteropFiles)
            Copy(Path.Combine(actualGame, "BepInEx", "interop", name), Path.Combine(Game, "BepInEx", "interop", name));
        Copy(Path.Combine(actualGame, "BepInEx", "unity-libs", "UnityEngine.CoreModule.dll"), Path.Combine(Game, "BepInEx", "unity-libs", "UnityEngine.CoreModule.dll"));
        Copy(Path.Combine(actualGame, "BepInEx", "config", "BepInEx.cfg"), Path.Combine(Game, "BepInEx", "config", "BepInEx.cfg"));
        File.WriteAllText(Path.Combine(Game, "HeroesOldenEra.exe"), "fixture only; never executed");
        File.WriteAllText(Path.Combine(Game, "UnityPlayer.dll"), "fixture engine file");
        File.WriteAllText(Path.Combine(Game, "winhttp.dll"), "fixture bootstrap existence marker");
        File.WriteAllText(Path.Combine(Game, "doorstop_config.ini"), "enabled=true");
        File.WriteAllText(Compatibility.Native(Game), "fixture native file");
        Directory.CreateDirectory(Path.GetDirectoryName(Compatibility.Metadata(Game))!);
        File.WriteAllText(Compatibility.Metadata(Game), "fixture metadata file");
        File.WriteAllText(Marker, Compatibility.BepHash(Game));
        var profile = PatcherProgram.Read<Profile>(Path.Combine(sourcePackage, "data", "profile.json")) with
        { Baseline = Compatibility.Pair(Game), BaselineInterop = Compatibility.InteropHashes(Game), BaselineConfigSha256 = Compatibility.Config(Game) };
        PatcherProgram.Write(Path.Combine(Package, "data", "profile.json"), profile);
    }
    public int Run(bool check = false, bool rollback = false) => new PatchEngine(Game, Package,
        new Options { Check = check, Rollback = rollback, StateRoot = State }).Run();
    public void SeedPlugin()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        File.Copy(_seedPlugin, Target);
    }
    public Pending Pending() => PatcherProgram.Read<Pending>(Directory.GetFiles(State, "pending-regeneration.json", SearchOption.AllDirectories).Single());
    public string StateFile(string name) => Directory.GetFiles(State, name, SearchOption.AllDirectories).Single();
    public void RenameMethod(string file, string type, string method)
    {
        string path = Path.Combine(Game, "BepInEx", "interop", file);
        using (var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { InMemory = true }))
        {
            assembly.MainModule.GetType(type).Methods.Single(m => m.Name == method).Name += "_changed";
            assembly.Write(path + ".new");
        }
        File.Move(path + ".new", path, true);
    }
    public void SimulateGeneration()
    {
        DateTime timestamp = DateTime.UtcNow.AddSeconds(1);
        foreach (string name in Compatibility.InteropFiles) File.SetLastWriteTimeUtc(Path.Combine(Game, "BepInEx", "interop", name), timestamp);
        File.WriteAllText(Marker, Compatibility.BepHash(Game));
        File.SetLastWriteTimeUtc(Marker, timestamp);
    }
}
