using MuseumSpaceInstaller.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace MuseumSpaceInstaller.Services
{
    public static class UninstallerHelper
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);

        private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        public static void CreateUninstaller(string installPath, Manifest manifest)
        {
            string uninstallerPath = Path.Combine(installPath, "Uninstall.exe");
            string assemblyPath = Environment.ProcessPath!;
            File.Copy(assemblyPath, uninstallerPath, true);

            string markerPath = Path.Combine(installPath, ".uninstall");
            File.WriteAllText(markerPath, manifest.ProductCode);
        }

        public static void RunUninstall(string installPath, Manifest manifest)
        {
            var result = MessageBox.Show(
                "Вы уверены, что хотите удалить MuseumSpace?",
                "Подтверждение удаления",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            // Файлы запущенной программы удалить нельзя: без этой проверки удаление проходило
            // «успешно», а часть файлов молча оставалась на диске.
            while (SystemChecker.IsApplicationRunning(Path.GetFileNameWithoutExtension(manifest.ExecutableName)))
            {
                var retry = MessageBox.Show(
                    "MuseumSpace сейчас запущен.\nЗакройте программу и нажмите «ОК», чтобы продолжить удаление.",
                    "Программа запущена",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);

                if (retry != MessageBoxResult.OK) return;
            }

            // Настройки (адрес сервера и т.п.) по умолчанию сохраняем: при переустановке они пригодятся
            bool removeSettings = MessageBox.Show(
                "Удалить также файл настроек программы?\n\n«Нет» — настройки сохранятся для следующей установки.",
                "Настройки программы",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;

            try
            {
                // 1. Ярлыки (общий и личный рабочий стол, меню Пуск)
                ShortcutHelper.RemoveShortcuts(manifest.DisplayName);

                // 2. Реестр
                RegistryHelper.UnregisterApplication(manifest.ProductCode);

                // 3. Удаляем всё, кроме самого деинсталлятора и маркера
                if (Directory.Exists(installPath))
                {
                    var keepNames = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "Uninstall.exe",
                        ".uninstall"
                    };

                    if (!removeSettings)
                    {
                        foreach (var configFile in manifest.ConfigFiles)
                            keepNames.Add(configFile);
                    }

                    foreach (var file in Directory.GetFiles(installPath))
                    {
                        string fileName = Path.GetFileName(file);
                        if (keepNames.Contains(fileName)) continue;
                        try { File.Delete(file); } catch { }
                    }

                    foreach (var dir in Directory.GetDirectories(installPath))
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }

                // 4. Запускаем отдельный cleanup-процесс, который удалит остатки
                string uninstallerPath = Path.Combine(installPath, "Uninstall.exe");
                string markerPath = Path.Combine(installPath, ".uninstall");

                string batPath = Path.Combine(Path.GetTempPath(), $"ms_cleanup_{Guid.NewGuid():N}.bat");

                // Скрипт: ждём завершения основного процесса → удаляем остатки → самоуничтожаемся
                string batContent = $@"
@echo off
timeout /t 3 /nobreak >nul
del ""{uninstallerPath}"" >nul 2>&1
del ""{markerPath}"" >nul 2>&1
rmdir ""{installPath}"" >nul 2>&1
del ""{batPath}"" >nul 2>&1
";
                File.WriteAllText(batPath, batContent);

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{batPath}\"",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = true
                };
                Process.Start(psi);

                MessageBox.Show("MuseumSpace успешно удалён.", "Удаление завершено", MessageBoxButton.OK, MessageBoxImage.Information);
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при удалении: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public static bool IsUninstallMode()
        {
            string? assemblyDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrEmpty(assemblyDir)) return false;
            return File.Exists(Path.Combine(assemblyDir, ".uninstall"));
        }
    }
}