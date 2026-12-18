using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ormyn
{
    public enum IslandVisualStyle
    {
        Opaque,
        Blur,
        LiquidGlass
    }

    public enum IslandShape
    {
        Pill,
        BlendIntoScreen
    }

    public sealed class DockApp
    {
        public string Path { get; set; } = "";
        public string DisplayName { get; set; } = "";
    }

    public sealed class IslandSettings
    {
        public int RevealDurationSeconds { get; set; } = 6;
        public IslandVisualStyle VisualStyle { get; set; } = IslandVisualStyle.Opaque;
        public IslandShape Shape { get; set; } = IslandShape.BlendIntoScreen;
        public bool Use24HourClock { get; set; } = true;
        public bool ShowBatteryIndicator { get; set; } = true;
        public List<DockApp> DockApps { get; set; } = new List<DockApp>();
    }

    public static class IslandSettingsStore
    {
        static readonly string Folder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ormyn");
        static readonly string FilePath = System.IO.Path.Combine(Folder, "settings.json");
        static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static IslandSettings Load()
        {
            try
            {
                // Migrate settings from previous app names (DynamicIsland, Buddy, Natalya)
                if (!File.Exists(FilePath))
                {
                    var oldFolders = new[]
                    {
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland"),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy"),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Natalya")
                    };
                    foreach (var oldFolder in oldFolders)
                    {
                        var oldFile = System.IO.Path.Combine(oldFolder, "settings.json");
                        if (File.Exists(oldFile))
                        {
                            try
                            {
                                Directory.CreateDirectory(Folder);
                                File.Copy(oldFile, FilePath, overwrite: true);
                                break;
                            }
                            catch { }
                        }
                    }
                }

                if (!File.Exists(FilePath)) return new IslandSettings();
                var settings = JsonSerializer.Deserialize<IslandSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (settings == null) return new IslandSettings();
                if (settings.RevealDurationSeconds < 1 || settings.RevealDurationSeconds > 30)
                    settings.RevealDurationSeconds = 6;
                if (!Enum.IsDefined(typeof(IslandVisualStyle), settings.VisualStyle))
                    settings.VisualStyle = IslandVisualStyle.Opaque;
                if (!Enum.IsDefined(typeof(IslandShape), settings.Shape))
                    settings.Shape = IslandShape.BlendIntoScreen;
                settings.DockApps ??= new List<DockApp>();
                settings.DockApps.RemoveAll(app => app == null || string.IsNullOrWhiteSpace(app.Path) ||
                    string.IsNullOrWhiteSpace(app.DisplayName));
                if (settings.DockApps.Count > 5) settings.DockApps.RemoveRange(5, settings.DockApps.Count - 5);
                return settings;
            }
            catch
            {
                return new IslandSettings();
            }
        }

        public static void Save(IslandSettings settings)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                LogCrash("IslandSettingsStore.Save", ex);
            }
        }

        static void LogCrash(string source, Exception ex)
        {
            try
            {
                var crashFolder = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ormyn");
                Directory.CreateDirectory(crashFolder);
                File.AppendAllText(System.IO.Path.Combine(crashFolder, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + source + "]\n" + ex + "\n\n");
            }
            catch { }
        }
    }
}
