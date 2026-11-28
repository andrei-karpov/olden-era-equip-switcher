using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OldenEraLoadoutPatcher.Tests")]

namespace OldenEraLoadoutPatcher;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    internal const string NativeBaseline = "caadfd5a5b07afdde2c60b17082cbb3d29a11d84a2137932043335807c733ab6";
    internal const string MetadataBaseline = "5f7bf8b11b69e4185b3ff392b67aa5ef7a781d2189b164463d50c7c4b2635f81";
    internal const string PluginId = "local.oldenera.artifact-loadout-prototype";

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var options = Options.Parse(args);
            if (options.Help)
            {
                Console.WriteLine("Olden Era — патчер двух наборов артефактов\n" +
                    "Без параметров: проверить, пересобрать и установить мод.\n" +
                    "--check               Проверить без изменения файлов игры.\n" +
                    "--rollback            Отменить последнюю установку.\n" +
                    "--game-root PATH      Папка с HeroesOldenEra.exe.\n" +
                    "--state-root PATH     Папка отчётов и резервных копий.\n" +
                    "--package-root PATH   Папка data с исходниками и профилем.");
                return 0;
            }
            string game = options.GameRoot ?? LocateGame();
            string package = options.PackageRoot ?? AppContext.BaseDirectory;
            if (options.MakeProfile is not null)
            {
                var profile = Compatibility.CreateProfile(game, package, options.MakeProfile);
                Write(Path.Combine(package, "data", "profile.json"), profile);
                Console.WriteLine($"Recorded {profile.Types.Count} game type contracts.");
                return 0;
            }
            return new PatchEngine(game, package, options).Run();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Патчер остановлен: " + ex.Message);
            return 1;
        }
    }

    internal static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("Пустой JSON: " + path);
    internal static void Write(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json), new UTF8Encoding(false));
        File.Move(temp, path, true);
    }
    internal static void RequireClosed()
    {
        var processes = Process.GetProcessesByName("HeroesOldenEra");
        bool running = processes.Length != 0;
        foreach (var process in processes) process.Dispose();
        if (running) throw new InvalidOperationException("Сохрани партию и закрой игру. Патчер не завершает её процессы.");
    }
    private static string LocateGame()
    {
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steamapps", "common", "Heroes of Might and Magic Olden Era")
        };
        if (OperatingSystem.IsWindows())
        {
            string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam is not null)
            {
                var libraries = new List<string> { steam };
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                        File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
                foreach (string library in libraries)
                {
                    string manifest = Path.Combine(library, "steamapps", "appmanifest_3105440.acf");
                    if (!File.Exists(manifest)) continue;
                    var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
                    if (match.Success) candidates.Add(Path.Combine(library, "steamapps", "common", match.Groups[1].Value));
                }
            }
        }
        var existing = candidates.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => File.Exists(Path.Combine(path, "HeroesOldenEra.exe"))).ToArray();
        if (existing.Length != 1) throw new InvalidOperationException("Укажи папку игры: --game-root \"D:\\SteamLibrary\\steamapps\\common\\Heroes of Might and Magic Olden Era\"");
        return existing[0];
    }
}

internal sealed class Options
{
    public string? GameRoot, StateRoot, PackageRoot, MakeProfile;
    public bool Check, Rollback, Help;
    public static Options Parse(string[] args)
    {
        var result = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException("Для параметра нужен путь.");
            switch (args[i])
            {
                case "--game-root": result.GameRoot = Value(); break;
                case "--state-root": result.StateRoot = Value(); break;
                case "--package-root": result.PackageRoot = Value(); break;
                case "--make-profile": result.MakeProfile = Value(); break;
                case "--check": result.Check = true; break;
                case "--rollback": result.Rollback = true; break;
                case "--apply": break;
                case "--help": case "-h": result.Help = true; break;
                default: throw new ArgumentException("Неизвестный параметр: " + args[i]);
            }
        }
        if (result.Check && result.Rollback) throw new ArgumentException("--check и --rollback несовместимы.");
        return result;
    }
}

internal sealed record GamePair(string NativeSha256, string MetadataSha256);
internal sealed record TypeContract(string Assembly, string Name, string Shape, string[] RequiredMethods);
internal sealed record Profile(int Format, GamePair Baseline, string LoaderSha256, Dictionary<string, string> Sources,
    Dictionary<string, string> References, List<TypeContract> Types, Dictionary<string, string> BaselineInterop, string BaselineConfigSha256);
internal sealed record Origin(GamePair Pair, string ConfigSha256, string BepHash, Dictionary<string, string> Interop);
internal sealed record Pending(GamePair Pair, string ConfigSha256, DateTimeOffset ArmedAt, string Directory,
    string? PreviousDllSha256, GamePair? PreviousExpectedPair);
internal sealed record Receipt(GamePair Pair, string InstalledSha256, string Directory, string? PreviousDllSha256,
    GamePair? PreviousExpectedPair);
