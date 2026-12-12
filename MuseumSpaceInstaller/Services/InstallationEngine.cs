using MuseumSpaceInstaller.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace MuseumSpaceInstaller.Services
{
    public class InstallationProgress
    {
        public string Stage { get; set; } = string.Empty;
        public int ProgressPercent { get; set; }
        public string Detail { get; set; } = string.Empty;
        public bool IsIndeterminate { get; set; }
    }

    /// <summary>Результат установки: чем она закончилась и что показать пользователю.</summary>
    public class InstallationResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public string? Error { get; set; }
    }

    public class InstallationEngine
    {
        // Остатки старого видеоплеера (LibVLC): клиент давно на WebView2, они только занимают ~100 МБ
        private static readonly string[] LegacyDirectories = { "libvlc" };
        private static readonly string[] LegacyFiles = { "LibVLCSharp.dll", "LibVLCSharp.WPF.dll" };

        private readonly Manifest _manifest;
        private readonly string _installPath;
        private readonly bool _createDesktopShortcut;
        private readonly bool _createStartMenuShortcut;
        private readonly Action<InstallationProgress>? _onProgress;
        private readonly Action<string>? _onLog;

        // Что успели сделать — нужно, чтобы отменённая или упавшая НОВАЯ установка ничего не оставила
        private readonly List<string> _copiedFiles = new();
        private bool _rootCreatedByUs;
        private bool _registered;
        private bool _shortcutsCreated;

        // Папка, куда распаковали Payload из ресурсов (нужно удалить после установки)
        private string? _extractedPayloadRoot;

        public InstallationEngine(Manifest manifest, string installPath, bool createDesktopShortcut, bool createStartMenuShortcut, Action<InstallationProgress>? onProgress = null, Action<string>? onLog = null)
        {
            _manifest = manifest;
            _installPath = installPath;
            _createDesktopShortcut = createDesktopShortcut;
            _createStartMenuShortcut = createStartMenuShortcut;
            _onProgress = onProgress;
            _onLog = onLog;
        }

        public async Task<InstallationResult> InstallAsync(CancellationToken cancellationToken = default)
        {
            bool wasInstalled = false;
            string backupDir = Path.Combine(Path.GetTempPath(), $"MuseumSpace_Backup_{Guid.NewGuid()}");

            try
            {
                Log("=== Начало установки MuseumSpace ===");
                Log($"Целевая папка: {_installPath}");

                // Тяжёлые и блокирующие шаги выносим из потока интерфейса, иначе окно «Не отвечает»
                Report("Проверка системы", 2, "Определение архитектуры ОС...", true);
                string arch = SystemChecker.GetOsArchitecture();
                Log($"Архитектура ОС: {arch}");

                cancellationToken.ThrowIfCancellationRequested();

                Report("Проверка .NET Runtime", 5, "Проверка установленного .NET Desktop Runtime 8...", true);
                bool hasRuntime = await Task.Run(SystemChecker.IsDotNet8DesktopRuntimeInstalled, cancellationToken);
                Log(hasRuntime ? ".NET 8 Desktop Runtime уже установлен" : ".NET 8 Desktop Runtime не найден");

                if (!hasRuntime)
                {
                    Report("Установка .NET Runtime", 8, "Установка .NET Desktop Runtime 8...", true);
                    Log("Запуск установки .NET Desktop Runtime 8...");
                    bool runtimeInstalled = await InstallDotNetRuntimeAsync(arch, cancellationToken);
                    if (!runtimeInstalled)
                    {
                        return Fail("Не удалось установить .NET Desktop Runtime 8.");
                    }
                    Log(".NET Desktop Runtime 8 установлен успешно");
                }

                Report("Подготовка установки", 12, "Подготовка каталога приложения...", true);

                // Признак обновления определяем ДО создания папки
                wasInstalled = File.Exists(Path.Combine(_installPath, _manifest.ExecutableName));
                _rootCreatedByUs = !Directory.Exists(_installPath);
                Directory.CreateDirectory(_installPath);
                Log($"Каталог: {_installPath}");

                // Сохранение конфиг-файлов при обновлении
                if (wasInstalled)
                {
                    Report("Подготовка установки", 14, "Сохранение пользовательских настроек...", true);
                    Log("Обнаружена предыдущая установка. Резервное копирование настроек...");
                    Directory.CreateDirectory(backupDir);
                    foreach (var configFile in _manifest.ConfigFiles)
                    {
                        string source = Path.Combine(_installPath, configFile);
                        if (File.Exists(source))
                        {
                            string dest = Path.Combine(backupDir, configFile);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                            File.Copy(source, dest, true);
                            Log($"  → backup: {configFile}");
                        }
                    }
                }

                // Извлечение Payload из ресурсов (это сотни мегабайт — не в потоке интерфейса)
                Report("Распаковка", 16, "Распаковка файлов установки...", true);
                Log("Извлечение Payload...");
                string sourcePath = await Task.Run(ExtractPayload, cancellationToken);
                if (string.IsNullOrEmpty(sourcePath))
                {
                    return Fail("Не удалось извлечь файлы для установки.");
                }
                Log("Payload распакован во временную папку");

                // Копирование файлов приложения (18% → 70%)
                Log("Начинаю копирование файлов приложения...");
                await CopyDirectoryWithProgressAsync(sourcePath, _installPath, 18, 70, cancellationToken);

                // Восстановление конфиг-файлов
                if (wasInstalled && Directory.Exists(backupDir))
                {
                    Report("Восстановление настроек", 72, "Восстановление пользовательских настроек...", true);
                    Log("Восстановление пользовательских настроек...");
                    foreach (var configFile in _manifest.ConfigFiles)
                    {
                        string backupFile = Path.Combine(backupDir, configFile);
                        string destFile = Path.Combine(_installPath, configFile);
                        if (File.Exists(backupFile))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
                            File.Copy(backupFile, destFile, true);
                            Log($"  → restore: {configFile}");
                        }
                    }
                }

                // Удаление остатков прошлых версий (при обновлении)
                if (wasInstalled)
                {
                    Report("Очистка", 76, "Удаление устаревших файлов...", true);
                    RemoveLegacy();
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Ярлыки
                Report("Создание ярлыков", 80, "Создание ярлыков...", true);
                Log("Создание ярлыков...");
                string exePath = Path.Combine(_installPath, _manifest.ExecutableName);
                string iconPath = Path.Combine(_installPath, "logo.ico");
                string? icon = File.Exists(iconPath) ? iconPath : null;

                if (_createStartMenuShortcut && _manifest.Shortcuts.StartMenu)
                {
                    ShortcutHelper.CreateStartMenuShortcut(_manifest.DisplayName, exePath, icon);
                    _shortcutsCreated = true;
                    Log("  → Ярлык в меню Пуск создан");
                }
                if (_createDesktopShortcut && _manifest.Shortcuts.Desktop)
                {
                    ShortcutHelper.CreateDesktopShortcut(_manifest.DisplayName, exePath, icon);
                    _shortcutsCreated = true;
                    Log("  → Ярлык на рабочем столе создан");
                }

                // Реестр (внутри считается размер папки — тоже не в потоке интерфейса)
                Report("Регистрация приложения", 88, "Регистрация в системе...", true);
                Log("Регистрация приложения в реестре...");
                await Task.Run(() => RegistryHelper.RegisterApplication(_manifest, _installPath), cancellationToken);
                _registered = true;

                // Деинсталлятор — это копия самого установщика, файл большой
                Report("Создание деинсталлятора", 94, "Создание программы удаления...", true);
                Log("Создание Uninstall.exe...");
                await Task.Run(() => UninstallerHelper.CreateUninstaller(_installPath, _manifest), cancellationToken);

                Report("Завершение установки", 100, "Установка завершена успешно!");
                Log("=== Установка завершена успешно ===");

                if (Directory.Exists(backupDir))
                {
                    try { Directory.Delete(backupDir, true); } catch { }
                }

                return new InstallationResult { Success = true };
            }
            catch (OperationCanceledException)
            {
                Log("!!! Установка отменена пользователем");
                RollbackIfFresh(wasInstalled);
                return new InstallationResult
                {
                    Cancelled = true,
                    Error = wasInstalled
                        ? "Установка отменена. Файлы программы могли быть обновлены частично — запустите установку ещё раз."
                        : "Установка отменена. Скопированные файлы удалены."
                };
            }
            catch (Exception ex)
            {
                Log($"!!! ОШИБКА: {ex.Message}");
                RollbackIfFresh(wasInstalled);
                return new InstallationResult
                {
                    Error = wasInstalled
                        ? $"Ошибка установки: {ex.Message}\nФайлы программы могли быть обновлены частично — запустите установку ещё раз."
                        : $"Ошибка установки: {ex.Message}\nСкопированные файлы удалены."
                };
            }
            finally
            {
                CleanupPayload();

                // Настройки пользователя из временной копии не должны потеряться при сбое:
                // если папка резервной копии осталась, значит, восстановление не дошло до конца.
                if (Directory.Exists(backupDir) && !wasInstalled)
                {
                    try { Directory.Delete(backupDir, true); } catch { }
                }
            }
        }

        private InstallationResult Fail(string message)
        {
            Log("!!! " + message);
            RollbackIfFresh(false);
            return new InstallationResult { Error = message };
        }

        private void Log(string message)
        {
            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            _onLog?.Invoke($"[{timestamp}] {message}");
        }

        /// <summary>
        /// Убирает следы НОВОЙ установки после сбоя или отмены.
        /// При обновлении ничего не откатываем: старые файлы уже перезаписаны.
        /// </summary>
        private void RollbackIfFresh(bool wasInstalled)
        {
            if (wasInstalled)
                return;

            try
            {
                Log("Откат: удаление скопированных файлов...");

                foreach (var file in _copiedFiles)
                {
                    try { if (File.Exists(file)) File.Delete(file); } catch { }
                }

                if (_shortcutsCreated)
                    ShortcutHelper.RemoveShortcuts(_manifest.DisplayName);

                if (_registered)
                    RegistryHelper.UnregisterApplication(_manifest.ProductCode);

                if (_rootCreatedByUs && Directory.Exists(_installPath))
                {
                    // Удаляем только пустые папки: чужие файлы пользователя не трогаем
                    DeleteEmptyDirectories(_installPath);
                }
            }
            catch (Exception ex)
            {
                Log("Откат выполнен не полностью: " + ex.Message);
            }
        }

        private static void DeleteEmptyDirectories(string root)
        {
            foreach (var dir in Directory.GetDirectories(root))
                DeleteEmptyDirectories(dir);

            if (!Directory.EnumerateFileSystemEntries(root).Any())
            {
                try { Directory.Delete(root); } catch { }
            }
        }

        private void RemoveLegacy()
        {
            try
            {
                foreach (var name in LegacyDirectories)
                {
                    string dir = Path.Combine(_installPath, name);
                    if (Directory.Exists(dir))
                    {
                        Directory.Delete(dir, true);
                        Log($"  → удалена устаревшая папка: {name}");
                    }
                }

                foreach (var name in LegacyFiles)
                {
                    string file = Path.Combine(_installPath, name);
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                        Log($"  → удалён устаревший файл: {name}");
                    }
                }
            }
            catch (Exception ex)
            {
                // Остатки старой версии не должны ломать установку новой
                Log("Не удалось удалить часть устаревших файлов: " + ex.Message);
            }
        }

        private string ExtractPayload()
        {
            string appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            string devPayload = Path.Combine(appDir, "Payload");
            if (Directory.Exists(devPayload))
                return devPayload;

            // Уже распаковано (например, перед установкой .NET Runtime)
            if (_extractedPayloadRoot != null && Directory.Exists(_extractedPayloadRoot))
                return ResolvePayloadRoot(_extractedPayloadRoot);

            string tempPayload = Path.Combine(Path.GetTempPath(), "MuseumSpace_Payload");
            if (Directory.Exists(tempPayload))
            {
                try { Directory.Delete(tempPayload, true); } catch { }
            }

            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                using var stream = assembly.GetManifestResourceStream("MuseumSpaceInstaller.Resources.Payload.zip");
                if (stream == null) return string.Empty;

                string zipPath = Path.Combine(Path.GetTempPath(), "MuseumSpace_Payload.zip");
                using (var fs = new FileStream(zipPath, FileMode.Create))
                {
                    stream.CopyTo(fs);
                }

                ZipFile.ExtractToDirectory(zipPath, tempPayload);
                try { File.Delete(zipPath); } catch { }

                _extractedPayloadRoot = tempPayload;
                return ResolvePayloadRoot(tempPayload);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ResolvePayloadRoot(string tempPayload)
        {
            string nestedPayload = Path.Combine(tempPayload, "Payload");
            return Directory.Exists(nestedPayload) ? nestedPayload : tempPayload;
        }

        // Распакованный Payload — сотни мегабайт во временной папке; после установки он не нужен
        private void CleanupPayload()
        {
            if (_extractedPayloadRoot == null)
                return;

            try { Directory.Delete(_extractedPayloadRoot, true); }
            catch { }

            _extractedPayloadRoot = null;
        }

        private async Task<bool> InstallDotNetRuntimeAsync(string arch, CancellationToken cancellationToken)
        {
            try
            {
                var archInfo = arch == "x64" ? _manifest.Architecture.X64 : _manifest.Architecture.X86;
                string installerName = Path.GetFileName(archInfo.DotnetRuntimeInstaller);
                string tempPath = Path.Combine(Path.GetTempPath(), installerName);

                string payloadPath = await Task.Run(ExtractPayload, cancellationToken);
                string payloadRuntime = Path.Combine(payloadPath, "dotnet-runtime", installerName);

                if (File.Exists(payloadRuntime))
                {
                    File.Copy(payloadRuntime, tempPath, true);
                }
                else
                {
                    string appDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
                    string fallbackPath = Path.Combine(appDir, "Payload", "dotnet-runtime", installerName);
                    if (File.Exists(fallbackPath))
                    {
                        File.Copy(fallbackPath, tempPath, true);
                    }
                    else
                    {
                        return false;
                    }
                }

                // Установщик и так запущен от администратора, повторный запрос прав (runas) не нужен
                var psi = new ProcessStartInfo
                {
                    FileName = tempPath,
                    Arguments = "/install /quiet /norestart",
                    UseShellExecute = true,
                    CreateNoWindow = true
                };

                using var process = Process.Start(psi);
                if (process == null) return false;
                await process.WaitForExitAsync(cancellationToken);

                try { File.Delete(tempPath); } catch { }

                // 0 — успех, 3010 — успех, нужна перезагрузка
                return process.ExitCode == 0 || process.ExitCode == 3010;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        private static void CollectFiles(string dir, List<string> files)
        {
            files.AddRange(Directory.GetFiles(dir));
            foreach (var subDir in Directory.GetDirectories(dir))
                CollectFiles(subDir, files);
        }

        private async Task CopyDirectoryWithProgressAsync(string sourceDir, string destDir, int progressStart, int progressEnd, CancellationToken cancellationToken)
        {
            var allFiles = new List<string>();
            CollectFiles(sourceDir, allFiles);

            // dotnet-runtime\*.exe нужен только для установки .NET, в папку программы он не копируется
            string runtimeDir = Path.Combine(sourceDir, "dotnet-runtime") + Path.DirectorySeparatorChar;
            allFiles.RemoveAll(f => f.StartsWith(runtimeDir, StringComparison.OrdinalIgnoreCase));

            int totalFiles = allFiles.Count;
            if (totalFiles == 0) return;

            Directory.CreateDirectory(destDir);
            int copied = 0;

            // Обновлять интерфейс на каждый файл не нужно: сотни обновлений в секунду только тормозят окно
            var lastUiUpdate = Stopwatch.StartNew();

            foreach (var file in allFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string relativePath = Path.GetRelativePath(sourceDir, file);
                string destFile = Path.Combine(destDir, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);

                bool existed = File.Exists(destFile);

                await Task.Run(() => File.Copy(file, destFile, true), cancellationToken);

                // Откат нужен только для файлов, которых раньше не было
                if (!existed)
                    _copiedFiles.Add(destFile);

                copied++;

                if (lastUiUpdate.ElapsedMilliseconds >= 50 || copied == totalFiles)
                {
                    int currentProgress = progressStart + (progressEnd - progressStart) * copied / totalFiles;
                    Report("Копирование файлов", currentProgress, $"→ {relativePath}");
                    lastUiUpdate.Restart();
                }

                Log($"  → {relativePath}");
            }
        }

        private void Report(string stage, int percent, string detail, bool indeterminate = false)
        {
            _onProgress?.Invoke(new InstallationProgress
            {
                Stage = stage,
                ProgressPercent = percent,
                Detail = detail,
                IsIndeterminate = indeterminate
            });
        }
    }
}
