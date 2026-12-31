using System.Globalization;
using System.IO;
using System.Text.Json;

namespace SuckMyDisk.Windows;

internal sealed record AppSettings
{
    public string Language { get; init; } = "";
    public bool ListView { get; init; }
    public bool OpenMap { get; init; } = true;
    public bool SaveHistory { get; init; } = true;

    public CultureInfo ResolveLanguage(CultureInfo system) =>
        Language is "zh-Hans" or "en" ? CultureInfo.GetCultureInfo(Language) : system;

    public bool ShouldRecord(bool wholeDrive, bool cancelled) => SaveHistory && wholeDrive && !cancelled;
}

internal sealed class SettingsStore(string path)
{
    public static SettingsStore ForCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new(local.Length == 0 ? "" : Path.Combine(local, "SuckMyDisk.Windows", "settings.json"));
    }

    public AppSettings Load()
    {
        if (path.Length == 0) return new();
        try
        {
            using var file = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(file) ?? new();
            return settings.Language is "en" or "zh-Hans" or "" ? settings : settings with { Language = "" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public bool TrySave(AppSettings settings)
    {
        if (path.Length == 0) return false;
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            var temp = path + $".{Guid.NewGuid():N}.tmp";
            var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file)
                {
                    JsonSerializer.Serialize(file, settings);
                    file.Flush(true);
                }
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
