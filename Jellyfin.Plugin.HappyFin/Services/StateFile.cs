using System.Text.Json;

namespace Jellyfin.Plugin.HappyFin.Services;

/// <summary>
/// Reading and writing the small JSON state files of the features (never settings, never secrets).
/// Writing goes through a temp file + move, so a crash never leaves a half-written file behind.
/// </summary>
internal static class StateFile
{
    /// <summary>The content of the file, or a fresh object when there is no file or it cannot be read.</summary>
    public static T Load<T>(string? path)
        where T : class, new()
    {
        if (path is null || !File.Exists(path))
        {
            return new T();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new T();
        }
    }

    /// <summary>Writes the file. False when that did not work (the caller keeps its state and tries again later).</summary>
    public static bool TryWrite(string path, string json)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
