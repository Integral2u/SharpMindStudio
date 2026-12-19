using System.Text.Json;

namespace SharpMind.Studio.Core.Serialization;

/// <summary>Small file helpers that keep writes atomic and reads fail loudly.</summary>
public static class JsonFile
{
    private static readonly Lock Gate = new();

    public static T Read<T>(string path)
    {
        lock (Gate)
        {
            string json = ReadWithRetry(path);
            return JsonSerializer.Deserialize<T>(json, StudioJson.File)
                ?? throw new InvalidDataException($"'{path}' contains no JSON value.");
        }
    }

    public static T Parse<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, StudioJson.File)
        ?? throw new InvalidDataException("The JSON document contains no value.");

    public static void Write<T>(string path, T value)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string payload = JsonSerializer.Serialize(value, StudioJson.File);
        lock (Gate)
        {
            string temp = fullPath + "." + Guid.NewGuid().ToString("n")[..8] + ".tmp";
            File.WriteAllText(temp, payload);
            try
            {
                MoveWithRetry(temp, fullPath);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }
    }

    private static string ReadWithRetry(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
            {
                Thread.Sleep(15 * (attempt + 1));
            }
        }
    }

    private static void MoveWithRetry(string source, string destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
            {
                Thread.Sleep(15 * (attempt + 1));
            }
        }
    }
}
