using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MuseumSpaceInstaller.Services
{
    public static class ShortcutHelper
    {
        // Так ярлык назывался раньше (и так называлась папка в меню Пуск)
        private const string LegacyName = "MuseumSpace";

        // Ярлыки и папка со старым названием «MuseumSpace». При переименовании в «Museum Space»
        // они остались бы рядом с новыми — два одинаковых значка на рабочем столе.
        private static void RemoveLegacyDesktopShortcuts(string name)
        {
            if (string.Equals(name, LegacyName, StringComparison.Ordinal))
                return;

            foreach (var folder in new[] { Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory })
            {
                try
                {
                    string path = Path.Combine(Environment.GetFolderPath(folder), $"{LegacyName}.lnk");
                    if (File.Exists(path)) File.Delete(path);
                }
                catch { }
            }
        }

        private static void RemoveLegacyStartMenuFolder(string name)
        {
            if (string.Equals(name, LegacyName, StringComparison.Ordinal))
                return;

            try
            {
                string startMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
                string legacy = Path.Combine(startMenu, "Programs", LegacyName);
                if (Directory.Exists(legacy))
                    Directory.Delete(legacy, true);
            }
            catch { }
        }

        // Установщик работает от администратора, поэтому «свой» рабочий стол (DesktopDirectory) может
        // оказаться рабочим столом другого пользователя. Общий рабочий стол виден всем, как и меню Пуск.
        public static void CreateDesktopShortcut(string name, string targetPath, string? iconPath = null)
        {
            RemoveLegacyDesktopShortcuts(name);

            string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            CreateShortcut(Path.Combine(desktopPath, $"{name}.lnk"), targetPath, iconPath);
        }

        /// <summary>Удаляет ярлыки программы: общий и личный рабочий стол (старые версии ставили на личный) и меню Пуск.
        /// Убираются и текущее название, и прежнее («MuseumSpace»).</summary>
        public static void RemoveShortcuts(string name)
        {
            var names = new[] { name, LegacyName };

            foreach (var folder in new[] { Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory })
            {
                foreach (var n in names)
                {
                    try
                    {
                        string path = Path.Combine(Environment.GetFolderPath(folder), $"{n}.lnk");
                        if (File.Exists(path)) File.Delete(path);
                    }
                    catch { }
                }
            }

            foreach (var n in names)
            {
                try
                {
                    string startMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
                    string appFolder = Path.Combine(startMenu, "Programs", n);
                    if (Directory.Exists(appFolder))
                        Directory.Delete(appFolder, true);
                }
                catch { }
            }
        }

        public static void CreateStartMenuShortcut(string name, string targetPath, string? iconPath = null)
        {
            RemoveLegacyStartMenuFolder(name);

            // Папка в меню Пуск называется так же, как ярлык: «Museum Space»
            string startMenuPath = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
            string appFolder = Path.Combine(startMenuPath, "Programs", name);
            Directory.CreateDirectory(appFolder);
            CreateShortcut(Path.Combine(appFolder, $"{name}.lnk"), targetPath, iconPath);
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string? iconPath = null)
        {
            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;

                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic shortcut = shell.CreateShortcut(shortcutPath);

                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty;
                shortcut.IconLocation = iconPath ?? (targetPath + ",0");
                shortcut.Save();

                Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);
            }
            catch { }
        }
    }
}