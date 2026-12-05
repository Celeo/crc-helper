using System.IO;
using System.Text.Json;

namespace CrcOverlay;

/// <summary>Persisted to %LOCALAPPDATA%\CrcOverlay\settings.json.</summary>
public sealed class Settings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Opacity { get; set; } = 0.9;
    public double Scale { get; set; } = 1.0;
    public int RetentionSeconds { get; set; } = 30;
    public bool ShowControllers { get; set; }
    public bool ShowFrequency { get; set; } = true;
    /// <summary>Optional override; defaults to %LOCALAPPDATA%\CRC\Logs\AFV.log.</summary>
    public string? LogPath { get; set; }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CrcOverlay", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static string DefaultLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CRC", "Logs", "AFV.log");
}
