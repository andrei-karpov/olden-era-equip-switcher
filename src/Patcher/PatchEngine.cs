namespace OldenEraLoadoutPatcher;

internal sealed class PatchEngine
{
    private readonly string _game, _package, _state, _target, _marker;
    private readonly Options _options;
    private Profile _profile = null!;
    private string PendingPath => Path.Combine(_state, "pending-regeneration.json");
    private string OriginPath => Path.Combine(_state, "interop-origin.json");
    private string ReceiptPath => Path.Combine(_state, "last-install.json");
    private string InstallJournalPath => Path.Combine(_state, "pending-install.json");

    internal PatchEngine(string game, string package, Options options)
    {
        _game = Path.GetFullPath(game).TrimEnd(Path.DirectorySeparatorChar);
        _package = Path.GetFullPath(package);
        _options = options;
        string root = Path.GetFullPath(options.StateRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OldenEraLoadoutPatcher"));
        string plugins = Path.Combine(_game, "BepInEx", "plugins") + Path.DirectorySeparatorChar;
        if ((root + Path.DirectorySeparatorChar).StartsWith(plugins, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Резервные копии должны храниться вне BepInEx/plugins.");
        _state = Path.Combine(root, Compatibility.TextSha(_game.ToLowerInvariant())[..16]);
        _target = Path.Combine(plugins, "ArtifactLoadoutPrototype", "ArtifactLoadoutPrototype.dll");
        _marker = Path.Combine(_game, "BepInEx", "interop", "assembly-hash.txt");
    }

    internal int Run()
    {
        Directory.CreateDirectory(_state);
        using var gate = new Mutex(false, "Local\\OldenEraLoadoutPatcher-" + Compatibility.TextSha(_game.ToLowerInvariant())[..16]);
        bool ownsGate;
        try { ownsGate = gate.WaitOne(0); }
        catch (AbandonedMutexException) { ownsGate = true; }
        if (!ownsGate) return Report("busy", "Для этой папки игры уже работает другой экземпляр патчера.", 1);
        try
        {
            Program.RequireClosed();
            if (_options.Rollback) return Rollback();
            ValidatePackage();
            ValidateGame();
            var pair = Compatibility.Pair(_game);
            string config = Compatibility.Config(_game);
            string bepHash = Compatibility.BepHash(_game);
            Pending? pending = File.Exists(PendingPath) ? Program.Read<Pending>(PendingPath) : null;
            var fresh = Fresh(pair, config, bepHash, pending);
            if (!fresh)
            {
                if (_options.Check)
                    return Report("needs-interop-refresh", "Нужны свежие интерфейсы. Запусти патчер без --check: он подготовит регенерацию.", 10, pair);
                if (pending is not null && pending.Pair == pair && pending.ConfigSha256 == config &&
                    !File.Exists(_marker) && !File.Exists(_target))
                    return Report("awaiting-regeneration", "Регенерация уже подготовлена. Открой игру до главного меню, закрой её и снова запусти патчер. Маркер успешной генерации пока отсутствует.", 10, pair);
                PrepareRegeneration(pair, config, pending);
                return Report("regeneration-prepared", "Мод временно отключён. Открой игру до главного меню, закрой её и снова запусти патчер. Загрузчик пересоздаст интерфейсы автоматически.", 10, pair);
            }
            var errors = Compatibility.CheckContract(_game, _profile);
            if (errors.Count != 0)
                return Report("api-changed", "Нужный API игры изменился. Автоматическая установка остановлена; требуется адаптация исходников. Резервная копия сохранена.", 20, pair, errors);
            if (_options.Check)
                return Report("compatible", "Интерфейсы свежие; контракт API совпадает. Можно пересобрать и установить мод.", 0, pair);
            var interopBefore = Compatibility.InteropHashes(_game);
            string build = NewDirectory("build");
            string compiled = Path.Combine(build, "ArtifactLoadoutPrototype.dll");
            PluginCompiler.Build(_game, _package, _profile, pair, compiled);
            Program.RequireClosed();
            if (Compatibility.Pair(_game) != pair || Compatibility.Config(_game) != config || Compatibility.BepHash(_game) != bepHash)
                throw new InvalidOperationException("Файлы игры или загрузчика изменились во время сборки. Повтори проверку.");
            if (Compatibility.InteropHashes(_game).Any(p => interopBefore.GetValueOrDefault(p.Key) != p.Value))
                throw new InvalidOperationException("Файлы интерфейсов изменились во время сборки. Повтори проверку.");
            var errorsAfter = Compatibility.CheckContract(_game, _profile);
            if (errorsAfter.Count != 0) throw new InvalidOperationException("Интерфейсы изменились во время сборки.");
            string compiledHash = Compatibility.Sha(compiled);
            if (File.Exists(InstallJournalPath) && File.Exists(_target))
            {
                var interrupted = Program.Read<Receipt>(InstallJournalPath);
                if (interrupted.Pair == pair && interrupted.InstalledSha256 == compiledHash && Compatibility.Sha(_target) == compiledHash)
                {
                    Program.Write(ReceiptPath, interrupted);
                    Program.Write(OriginPath, new Origin(pair, config, bepHash, interopBefore));
                    File.Delete(InstallJournalPath);
                    if (File.Exists(PendingPath)) File.Delete(PendingPath);
                    return Report("recovered-install", "Пересборка уже установлена; восстановлена запись для её отката после прерванной операции.", 0, pair);
                }
            }
            if (File.Exists(_target) && Compatibility.Sha(_target) == compiledHash && File.Exists(ReceiptPath) &&
                Program.Read<Receipt>(ReceiptPath).InstalledSha256 == compiledHash)
            {
                Program.Write(OriginPath, new Origin(pair, config, bepHash, Compatibility.InteropHashes(_game)));
                return Report("already-installed", "Эта пересборка мода уже установлена.", 0, pair);
            }
            string backup = NewDirectory("backup");
            bool targetExisted = File.Exists(_target);
            string? previousHash = null;
            GamePair? previousPair = null;
            if (File.Exists(_target))
            {
                previousHash = Compatibility.Sha(_target);
                previousPair = Compatibility.ExpectedPair(_target);
                File.Copy(_target, Path.Combine(backup, "previous-plugin.bin"));
            }
            else if (pending?.PreviousDllSha256 is not null)
            {
                string previous = PendingBackup(pending);
                if (Compatibility.Sha(previous) != pending.PreviousDllSha256) throw new InvalidDataException("Резервная копия мода повреждена.");
                File.Copy(previous, Path.Combine(backup, "previous-plugin.bin"));
                previousHash = pending.PreviousDllSha256;
                previousPair = pending.PreviousExpectedPair;
            }
            var receipt = new Receipt(pair, compiledHash, backup, previousHash, previousPair);
            // Write recovery data before the only plugin replacement.
            Program.Write(Path.Combine(backup, "receipt.json"), receipt);
            Program.Write(InstallJournalPath, receipt);
            byte[]? oldReceipt = File.Exists(ReceiptPath) ? File.ReadAllBytes(ReceiptPath) : null;
            byte[]? oldOrigin = File.Exists(OriginPath) ? File.ReadAllBytes(OriginPath) : null;
            byte[]? oldPending = File.Exists(PendingPath) ? File.ReadAllBytes(PendingPath) : null;
            try
            {
                ReplacePlugin(compiled);
                if (Compatibility.Sha(_target) != compiledHash) throw new IOException("Контрольная сумма после установки не совпала.");
                Program.Write(ReceiptPath, receipt);
                Program.Write(OriginPath, new Origin(pair, config, bepHash, interopBefore));
                if (File.Exists(PendingPath)) File.Delete(PendingPath);
                File.Delete(InstallJournalPath);
            }
            catch (Exception installError)
            {
                try
                {
                    if (File.Exists(_target) && Compatibility.Sha(_target) == compiledHash)
                    {
                        if (targetExisted) ReplacePlugin(Path.Combine(backup, "previous-plugin.bin"));
                        else File.Delete(_target); // Restore quarantine, not an old-pair plugin.
                    }
                    RestoreStateFile(ReceiptPath, oldReceipt);
                    RestoreStateFile(OriginPath, oldOrigin);
                    RestoreStateFile(PendingPath, oldPending);
                    if (File.Exists(InstallJournalPath)) File.Delete(InstallJournalPath);
                }
                catch (Exception recoveryError)
                { throw new IOException("Установка прервана; автоматическое восстановление не завершено. Резервная копия: " + backup + ". " + recoveryError.Message, installError); }
                throw new IOException("Установка отменена, прежнее состояние DLL восстановлено. " + installError.Message, installError);
            }
            return Report("installed", "Мод пересобран и установлен. Запусти игру и проверь значки I/II и переключение экипировки.", 0, pair,
                new[] { "Резервная копия: " + backup, "DLL SHA256: " + compiledHash, "Совпадение API не заменяет проверку поведения в игре." });
        }
        catch (UnauthorizedAccessException ex)
        { return Report("access-denied", "Нет доступа к записи. Запусти патчер от имени администратора. " + ex.Message, 30); }
        catch (Exception ex)
        { return Report("stopped", ex.Message, 1, details: new[] { ex.ToString() }); }
        finally { gate.ReleaseMutex(); }
    }

    private static void RestoreStateFile(string path, byte[]? previous)
    {
        if (previous is null) { if (File.Exists(path)) File.Delete(path); return; }
        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(previous)) return;
        string temp = path + ".recovery";
        File.WriteAllBytes(temp, previous);
        File.Move(temp, path, true);
    }

    private void ValidatePackage()
    {
        _profile = Program.Read<Profile>(Path.Combine(_package, "data", "profile.json"));
        if (_profile.Format != 1 || _profile.Types.Count < 15) throw new InvalidDataException("Неподдерживаемый профиль патчера.");
        foreach (var group in new[] { ("source", _profile.Sources), ("refs", _profile.References) })
            foreach (var file in group.Item2)
            {
                if (Path.GetFileName(file.Key) != file.Key) throw new InvalidDataException("Некорректное имя файла в профиле.");
                string path = Path.Combine(_package, "data", group.Item1, file.Key);
                if (!File.Exists(path) || Compatibility.Sha(path) != file.Value)
                    throw new InvalidDataException("Неполный или изменённый комплект патчера: " + path);
            }
    }
    private void ValidateGame()
    {
        if (!File.Exists(Path.Combine(_game, "HeroesOldenEra.exe"))) throw new FileNotFoundException("В папке нет HeroesOldenEra.exe.");
        if (!File.Exists(Path.Combine(_game, "UnityPlayer.dll"))) throw new FileNotFoundException("Не найден UnityPlayer.dll.");
        if (!File.Exists(Path.Combine(_game, "winhttp.dll")) || !File.Exists(Path.Combine(_game, "doorstop_config.ini")))
            throw new FileNotFoundException("Не найдены файлы запуска BepInEx: winhttp.dll / doorstop_config.ini. Восстанови загрузчик.");
        foreach (string name in Compatibility.CoreFiles.Concat(new[] { "Il2CppInterop.Generator.dll", "Cpp2IL.Core.dll" }))
            if (!File.Exists(Path.Combine(_game, "BepInEx", "core", name)))
                throw new FileNotFoundException("Не найден BepInEx 6 IL2CPP. Восстанови загрузчик перед применением патчера: " + name);
        if (Compatibility.Sha(Path.Combine(_game, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll")) != _profile.LoaderSha256)
            throw new InvalidOperationException("Версия BepInEx отличается от проверенной BE793. Нужен профиль для этого загрузчика.");
    }

    private bool Fresh(GamePair pair, string config, string bepHash, Pending? pending)
    {
        if (!File.Exists(_marker) || File.ReadAllText(_marker) != bepHash ||
            Compatibility.InteropFiles.Any(name => !File.Exists(Path.Combine(_game, "BepInEx", "interop", name)))) return false;
        var hashes = Compatibility.InteropHashes(_game);
        bool Same(Dictionary<string, string> expected) => hashes.Count == expected.Count && hashes.All(p => expected.GetValueOrDefault(p.Key) == p.Value);
        if (File.Exists(OriginPath))
        {
            var origin = Program.Read<Origin>(OriginPath);
            if (origin.Pair == pair && origin.ConfigSha256 == config && origin.BepHash == bepHash && Same(origin.Interop)) return true;
        }
        if (pair == _profile.Baseline && config == _profile.BaselineConfigSha256 && Same(_profile.BaselineInterop)) return true;
        if (pending is null || pending.Pair != pair || pending.ConfigSha256 != config) return false;
        // This marker was absent after our preparation and can only be accepted
        // together with all newly generated dependencies and the unchanged pair.
        if (File.GetLastWriteTimeUtc(_marker) < pending.ArmedAt.UtcDateTime) return false;
        return Compatibility.InteropFiles.All(name =>
            File.GetLastWriteTimeUtc(Path.Combine(_game, "BepInEx", "interop", name)) >= pending.ArmedAt.UtcDateTime);
    }

    private void PrepareRegeneration(GamePair pair, string config, Pending? pending)
    {
        Program.RequireClosed();
        string directory = NewDirectory("regeneration");
        string? previousHash = null;
        GamePair? previousPair = null;
        if (File.Exists(_target))
        {
            previousHash = Compatibility.Sha(_target);
            previousPair = Compatibility.ExpectedPair(_target);
            File.Copy(_target, Path.Combine(directory, "previous-plugin.bin"));
        }
        else if (pending?.PreviousDllSha256 is not null)
        {
            string previous = PendingBackup(pending);
            if (Compatibility.Sha(previous) != pending.PreviousDllSha256) throw new InvalidDataException("Повреждена прежняя резервная копия.");
            File.Copy(previous, Path.Combine(directory, "previous-plugin.bin"));
            previousHash = pending.PreviousDllSha256; previousPair = pending.PreviousExpectedPair;
        }
        bool markerExisted = File.Exists(_marker);
        if (markerExisted) File.Copy(_marker, Path.Combine(directory, "assembly-hash.txt.before"));
        var next = new Pending(pair, config, DateTimeOffset.UtcNow, directory, previousHash, previousPair);
        Program.Write(Path.Combine(directory, "pending.json"), next);
        // Keep recovery state before touching the loader marker or plugin.
        Program.Write(PendingPath, next);
        try
        {
            if (File.Exists(_target)) File.Delete(_target);
            if (markerExisted) File.Delete(_marker);
        }
        catch
        {
            if (!File.Exists(_target) && previousHash is not null) ReplacePlugin(Path.Combine(directory, "previous-plugin.bin"));
            if (markerExisted && !File.Exists(_marker)) File.Copy(Path.Combine(directory, "assembly-hash.txt.before"), _marker);
            if (pending is null) File.Delete(PendingPath); else Program.Write(PendingPath, pending);
            throw;
        }
    }

    private string PendingBackup(Pending pending)
    {
        string directory = Path.GetFullPath(pending.Directory);
        if (!(directory + Path.DirectorySeparatorChar).StartsWith(_state + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Резервная копия находится вне каталога этого патчера.");
        return Path.Combine(directory, "previous-plugin.bin");
    }
    private void ReplacePlugin(string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
        string stage = _target + ".patcher-stage";
        File.Copy(source, stage, true);
        try
        {
            if (File.Exists(_target)) File.Replace(stage, _target, null);
            else File.Move(stage, _target);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    private int Rollback()
    {
        if (!File.Exists(ReceiptPath)) return Report("no-install", "Нет завершённой установки для отката. Отключённая DLL, если она есть, сохранена в папке регенерации.", 1);
        var receipt = Program.Read<Receipt>(ReceiptPath);
        if (!File.Exists(_target) || Compatibility.Sha(_target) != receipt.InstalledSha256)
            throw new InvalidOperationException("Установленная DLL уже изменена или отсутствует. Автоматический откат остановлен.");
        string backup = PendingBackup(new(receipt.Pair, "", default, receipt.Directory, receipt.PreviousDllSha256, receipt.PreviousExpectedPair));
        var currentPair = Compatibility.Pair(_game);
        if (receipt.PreviousDllSha256 is not null && receipt.PreviousExpectedPair == currentPair)
        {
            if (Compatibility.Sha(backup) != receipt.PreviousDllSha256) throw new InvalidDataException("Повреждена резервная копия.");
            ReplacePlugin(backup);
            File.Delete(ReceiptPath);
            return Report("rolled-back", "Предыдущая DLL восстановлена; её контрольные суммы рассчитаны на текущие файлы игры.", 0, currentPair);
        }
        File.Delete(_target);
        File.Delete(ReceiptPath);
        string message = receipt.PreviousDllSha256 is null
            ? "Мод отключён: до этой установки DLL отсутствовала."
            : "Мод отключён. Прежняя DLL сохранена в резервной копии, но не включена: она относится к другой сборке игры или её привязку нельзя подтвердить.";
        return Report("rolled-back-disabled", message, 0, currentPair);
    }
    private string NewDirectory(string prefix)
    {
        string path = Path.Combine(_state, prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }
    private int Report(string status, string message, int code, GamePair? pair = null, IEnumerable<string>? details = null)
    {
        string path = Path.Combine(_state, "last-report.json");
        Program.Write(path, new { version = "1.0.0", at = DateTimeOffset.Now, status, exitCode = code,
            gameRoot = _game, pair, checkOnly = _options.Check, message, details = details?.ToArray() });
        Console.WriteLine(message);
        if (details is not null) foreach (string detail in details.Take(20)) Console.WriteLine("  " + detail);
        Console.WriteLine("Отчёт: " + path);
        return code;
    }
}
