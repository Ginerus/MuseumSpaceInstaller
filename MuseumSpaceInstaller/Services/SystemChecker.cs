using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace MuseumSpaceInstaller.Services
{
    public static class SystemChecker
    {
        public static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static string GetOsArchitecture()
        {
            return Environment.Is64BitOperatingSystem ? "x64" : "x86";
        }

        public static bool IsDotNet8DesktopRuntimeInstalled()
        {
            try
            {
                // Установщик 32-разрядный, а на 64-разрядной Windows x64-рантайм записан в 64-битное
                // представление реестра. Раньше проверялся только «свой» путь, и x64-рантайм не находился —
                // оставалось надеяться на «dotnet» в PATH. Смотрим оба представления и обе разрядности.
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);

                    foreach (var arch in new[] { "x64", "x86" })
                    {
                        using var key = hklm.OpenSubKey(
                            $@"SOFTWARE\dotnet\Setup\InstalledVersions\{arch}\sharedfx\Microsoft.WindowsDesktop.App");

                        if (key != null && key.GetValueNames().Any(v => v.StartsWith("8.")))
                            return true;
                    }
                }

                // Запасной вариант: спросить сам dotnet (с таймаутом, чтобы установщик не завис)
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = "--list-runtimes",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var process = Process.Start(psi);
                if (process != null)
                {
                    var outputTask = process.StandardOutput.ReadToEndAsync();

                    if (!process.WaitForExit(5000))
                    {
                        try { process.Kill(); } catch { }
                        return false;
                    }

                    if (outputTask.Wait(1000) && outputTask.Result.Contains("Microsoft.WindowsDesktop.App 8."))
                        return true;
                }
            }
            catch { }
            return false;
        }

        public static long GetFreeSpaceBytes(string path)
        {
            try
            {
                string root = Path.GetPathRoot(path) ?? path;
                var drive = new DriveInfo(root);
                return drive.AvailableFreeSpace;
            }
            catch { return 0; }
        }

        public static bool IsInstalled(string productCode, string appName, out string? version, out string? installLocation)
        {
            version = null;
            installLocation = null;

            string[] registryPaths = new[]
            {
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{productCode}",
                $@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{productCode}"
            };

            foreach (var regPath in registryPaths)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(regPath);
                    if (key != null)
                    {
                        var name = key.GetValue("DisplayName") as string;
                        var loc = key.GetValue("InstallLocation") as string;
                        var ver = key.GetValue("DisplayVersion") as string;

                        if (!string.IsNullOrEmpty(name) && name == appName)
                        {
                            installLocation = loc;
                            version = ver;

                            if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                            {
                                string exePath = Path.Combine(loc, "MuseumSpace.exe");
                                if (File.Exists(exePath))
                                    return true;
                            }
                        }
                    }
                }
                catch { }
            }

            string[] fallbackPaths = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (var basePath in fallbackPaths)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(basePath);
                    if (key == null) continue;

                    foreach (var subKeyName in key.GetSubKeyNames())
                    {
                        try
                        {
                            using var subKey = key.OpenSubKey(subKeyName);
                            if (subKey == null) continue;

                            var name = subKey.GetValue("DisplayName") as string;
                            if (name == appName)
                            {
                                var loc = subKey.GetValue("InstallLocation") as string;
                                var ver = subKey.GetValue("DisplayVersion") as string;

                                if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                                {
                                    string exePath = Path.Combine(loc, "MuseumSpace.exe");
                                    if (File.Exists(exePath))
                                    {
                                        installLocation = loc;
                                        version = ver;
                                        return true;
                                    }
                                }
                            }
                        }
                        catch { continue; }
                    }
                }
                catch { }
            }

            return false;
        }

        public static bool IsApplicationRunning(string processName)
        {
            var processes = Process.GetProcessesByName(processName);
            return processes.Length > 0;
        }

        public static bool IsSystemDirectory(string path)
        {
            string full;
            try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
            catch { return true; } // некорректный путь = нельзя

            string[] exact =
            {
                Path.GetPathRoot(full)?.TrimEnd('\\', '/') ?? "",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'),
                Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "" // C:\Users
            };

            if (exact.Any(p => !string.IsNullOrEmpty(p) && full.Equals(p, StringComparison.OrdinalIgnoreCase)))
                return true;

            // Всё внутри папки Windows (в том числе System32) — тоже нельзя
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            return full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static long GetDirectorySizeBytes(string path)
        {
            long size = 0;
            try
            {
                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { size += new FileInfo(file).Length; } catch { }
                }
            }
            catch { }
            return size;
        }
    }
}