using System.Text.Json;

namespace BassCoach.Core.Storage;

/// <summary>A document that can repair values that are valid JSON but make no sense (hand-edited or damaged files).</summary>
public interface INormalizable
{
    void Normalize();
}

/// <summary>
/// Reads and writes one JSON document atomically and keeps the previous version as a .bak file.
/// A file that cannot be read is never overwritten: it is set aside, and the backup is used when there is one.
/// </summary>
public sealed class JsonFileStore<T> where T : class, new()
{
    private const int MoveAttempts = 4;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;
    private bool _unreadable;

    public JsonFileStore(string path) => _path = path;

    public string Path => _path;

    public string BackupPath => _path + ".bak";

    /// <summary>Why the last <see cref="Load"/> could not use the main file, or null when all went well.</summary>
    public Exception? LoadError { get; private set; }

    /// <summary>True when the last <see cref="Load"/> recovered the data from the backup.</summary>
    public bool LoadedFromBackup { get; private set; }

    public T Load()
    {
        LoadError = null;
        LoadedFromBackup = false;
        _unreadable = false;

        T? value = null;
        bool missing = !File.Exists(_path);
        if (!missing)
        {
            try { value = Read(_path); }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                LoadError = ex;
                _unreadable = true;
                try { SetAside(); }
                catch (Exception move) when (move is IOException or UnauthorizedAccessException) { /* Retried by Save. */ }
            }
        }

        if (value is null && File.Exists(BackupPath))
        {
            try
            {
                value = Read(BackupPath);
                LoadedFromBackup = true;
            }
            catch (Exception ex) when (IsReadFailure(ex)) { LoadError ??= ex; }
        }

        value ??= new T();
        (value as INormalizable)?.Normalize();
        return value;
    }

    public void Save(T value)
    {
        string? directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (_unreadable) SetAside();

        string temp = _path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true); // a power cut must not leave an empty file behind
        }

        if (File.Exists(_path)) Retry(() => File.Copy(_path, BackupPath, overwrite: true));
        Retry(() => File.Move(temp, _path, overwrite: true));
    }

    private static T Read(string path)
    {
        string json = "";
        Retry(() => json = File.ReadAllText(path));
        return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The document is empty.");
    }

    private static bool IsReadFailure(Exception ex) => ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException;

    private void SetAside()
    {
        if (File.Exists(_path)) File.Move(_path, $"{_path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        _unreadable = false;
    }

    // Antivirus and sync tools often hold a file for a few milliseconds right after it is written.
    private static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception ex) when (attempt < MoveAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(40 * attempt);
            }
        }
    }
}
