using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;

namespace OldenEraLoadoutPatcher;

internal static class Compatibility
{
    internal static readonly string[] InteropFiles = {
        "Hex.dll", "Hex.Shared.dll", "Il2Cppmscorlib.dll", "UnityEngine.CoreModule.dll",
        "UnityEngine.UI.dll", "UnityEngine.UIModule.dll", "Unity.TextMeshPro.dll"
    };
    internal static readonly string[] CoreFiles = {
        "BepInEx.Core.dll", "BepInEx.Unity.IL2CPP.dll", "Il2CppInterop.Runtime.dll", "0Harmony.dll"
    };
    internal static string Native(string game) => Path.Combine(game, "GameAssembly.dll");
    internal static string Metadata(string game) => Path.Combine(game, "HeroesOldenEra_Data", "il2cpp_data", "Metadata", "global-metadata.dat");
    internal static string Sha(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    internal static GamePair Pair(string game) => new(Sha(Native(game)), Sha(Metadata(game)));
    internal static string TextSha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    internal static Dictionary<string, string> InteropHashes(string game) => InteropFiles.ToDictionary(
        name => name, name => Sha(Path.Combine(game, "BepInEx", "interop", name)));

    internal static string Config(string game)
    {
        string path = Path.Combine(game, "BepInEx", "config", "BepInEx.cfg");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1]; continue; }
            int equal = line.IndexOf('=');
            if (equal > 0) values[section + "." + line[..equal].Trim()] = line[(equal + 1)..].Trim();
        }
        string Value(string name, string fallback) => values.GetValueOrDefault("IL2CPP." + name, fallback);
        if (!Value("UpdateInteropAssemblies", "true").Equals("true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("В BepInEx.cfg требуется IL2CPP.UpdateInteropAssemblies=true для регенерации интерфейсов.");
        if (Value("IL2CPPInteropAssembliesPath", "{BepInEx}") != "{BepInEx}" ||
            Value("GlobalMetadataPath", "{GameDataPath}/il2cpp_data/Metadata/global-metadata.dat") != "{GameDataPath}/il2cpp_data/Metadata/global-metadata.dat")
            throw new InvalidOperationException("Нестандартный путь интерфейсов/метаданных BepInEx: нужна адаптация профиля патчера.");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BEPINEX_GAME_ASSEMBLY_PATH")))
            throw new InvalidOperationException("Задано переопределение BEPINEX_GAME_ASSEMBLY_PATH; стандартный профиль неприменим.");
        var inputs = values.Where(p => p.Key.StartsWith("IL2CPP.", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value).ToList();
        // Bep's own MD5 omits the engine and uses generator version strings,
        // so also bind the origin receipt to their actual binary contents.
        inputs.Add("UnityPlayer=" + Sha(Path.Combine(game, "UnityPlayer.dll")));
        foreach (string name in CoreFiles.Concat(new[] { "Il2CppInterop.Generator.dll", "Cpp2IL.Core.dll" }))
            inputs.Add(name + "=" + Sha(Path.Combine(game, "BepInEx", "core", name)));
        return TextSha(string.Join("\n", inputs));
    }

    // BE793 / dbc82f05: exact algorithm, including native filesystem enumeration
    // order. Its omission of metadata is handled by the regeneration handshake.
    internal static string BepHash(string game)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        void FileBytes(string path)
        {
            using var stream = File.OpenRead(path);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer)) > 0) hash.AppendData(buffer, 0, read);
        }
        void Text(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text));
        FileBytes(Native(game));
        string unityLibs = Path.Combine(game, "BepInEx", "unity-libs");
        if (Directory.Exists(unityLibs))
            foreach (string file in Directory.EnumerateFiles(unityLibs, "*.dll", SearchOption.TopDirectoryOnly))
            { Text(Path.GetFileName(file)); FileBytes(file); }
        string rename = Path.Combine(game, "BepInEx", "DeobfuscationMap.csv.gz");
        if (File.Exists(rename)) FileBytes(rename);
        foreach (string name in new[] { "Il2CppInterop.Generator.dll", "Cpp2IL.Core.dll" })
        {
            using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(game, "BepInEx", "core", name));
            Text(assembly.Name.Version.ToString());
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal static Profile CreateProfile(string game, string package, string pluginPath)
    {
        var pair = Pair(game);
        if (pair != new GamePair(Program.NativeBaseline, Program.MetadataBaseline))
            throw new InvalidOperationException("Профиль создаётся только по исходной проверенной сборке 26640613.");
        string data = Path.Combine(package, "data");
        using var plugin = AssemblyDefinition.ReadAssembly(pluginPath);
        var types = new Dictionary<string, (string Assembly, string Name, HashSet<string> Methods)>();
        void Add(TypeReference type, string? method = null)
        {
            type = type.GetElementType();
            if (type.Scope is not AssemblyNameReference scope || scope.Name is not ("Hex" or "Hex.Shared")) return;
            string key = scope.Name + ":" + type.FullName;
            if (!types.TryGetValue(key, out var entry)) entry = (scope.Name, type.FullName, new());
            if (method is not null) entry.Methods.Add(method);
            types[key] = entry;
        }
        foreach (var type in plugin.MainModule.GetTypeReferences()) Add(type);
        foreach (var member in plugin.MainModule.GetMemberReferences())
            if (member is MethodReference method) Add(method.DeclaringType, method.FullName);
        // Reflection-only calls do not appear in compiled MemberReferences.
        types["Hex:Hex.Session.UI.HeroProfile.BhHeroSlotViews"].Methods.Add(
            "System.Void Hex.Session.UI.HeroProfile.BhHeroSlotViews::Init(Hex.Session.Logic.Hero,System.Boolean,System.Boolean)");
        types["UnityEngine.UIModule:UnityEngine.Canvas"] = ("UnityEngine.UIModule", "UnityEngine.Canvas", new()
        { "System.Void UnityEngine.Canvas::add_preWillRenderCanvases(UnityEngine.Canvas/WillRenderCanvases)" });
        var contracts = new List<TypeContract>();
        foreach (string assemblyName in types.Values.Select(t => t.Assembly).Distinct().Order(StringComparer.Ordinal))
        {
            using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(game, "BepInEx", "interop", assemblyName + ".dll"));
            var all = AllTypes(assembly.MainModule.Types).ToDictionary(t => t.FullName);
            foreach (var entry in types.Values.Where(t => t.Assembly == assemblyName).OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (!all.TryGetValue(entry.Name, out var type)) throw new InvalidDataException("Не найден исходный тип: " + entry.Name);
                foreach (string method in entry.Methods)
                    if (!type.Methods.Any(m => m.FullName == method)) throw new InvalidDataException("Не найден исходный метод: " + method);
                contracts.Add(new(assemblyName, entry.Name, Shape(type), entry.Methods.Select(signature =>
                    MethodShape(type.Methods.Single(m => m.FullName == signature))).Order(StringComparer.Ordinal).ToArray()));
            }
        }
        if (contracts.Count < 15) throw new InvalidDataException("Неполный профиль игровых API.");
        return new(1, pair, Sha(Path.Combine(game, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll")),
            Directory.GetFiles(Path.Combine(data, "source"), "*.cs").ToDictionary(p => Path.GetFileName(p)!, Sha),
            Directory.GetFiles(Path.Combine(data, "refs"), "*.dll").ToDictionary(p => Path.GetFileName(p)!, Sha), contracts, InteropHashes(game), Config(game));
    }

    internal static List<string> CheckContract(string game, Profile profile)
    {
        var errors = new List<string>();
        foreach (var group in profile.Types.GroupBy(t => t.Assembly))
        {
            using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(game, "BepInEx", "interop", group.Key + ".dll"));
            var all = AllTypes(assembly.MainModule.Types).ToDictionary(t => t.FullName);
            foreach (var contract in group)
            {
                if (!all.TryGetValue(contract.Name, out var type)) { errors.Add("Нет типа " + contract.Name); continue; }
                if (Shape(type) != contract.Shape) errors.Add("Изменена схема полей/свойств/enum " + contract.Name);
                foreach (string signature in contract.RequiredMethods)
                    if (!type.Methods.Any(m => MethodShape(m) == signature)) errors.Add("Изменён метод " + signature);
            }
        }
        return errors;
    }
    private static string MethodShape(MethodDefinition method) => method.FullName + "|static=" + method.IsStatic + "|generic=" + method.GenericParameters.Count;
    private static string Shape(TypeDefinition type) => string.Join("\n", new[]
    {
        type.BaseType?.FullName ?? "", "enum=" + type.IsEnum, "value=" + type.IsValueType,
        string.Join(";", type.Interfaces.Select(i => i.InterfaceType.FullName)),
        string.Join(";", type.Properties.Select(p => p.Name + ":" + p.PropertyType.FullName + ":" +
            (p.GetMethod?.IsStatic == true) + ":get=" + (p.GetMethod != null) + ":set=" + (p.SetMethod != null))),
        string.Join(";", type.Fields.Where(f => f.HasConstant).Select(f => f.Name + "=" + f.Constant))
    });
    private static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> types)
    {
        foreach (var type in types) { yield return type; foreach (var child in AllTypes(type.NestedTypes)) yield return child; }
    }
    internal static GamePair? ExpectedPair(string dll)
    {
        try
        {
            using var assembly = AssemblyDefinition.ReadAssembly(dll);
            var load = assembly.MainModule.GetType("ArtifactLoadoutPrototype.Plugin")?.Methods.FirstOrDefault(m => m.Name == "Load");
            var hashes = load?.Body.Instructions.Where(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldstr)
                .Select(i => i.Operand as string).Where(s => s is { Length: 64 } && s.All(Uri.IsHexDigit)).ToArray();
            return hashes is { Length: 2 } ? new(hashes[0]!, hashes[1]!) : null;
        }
        catch { return null; }
    }
}
