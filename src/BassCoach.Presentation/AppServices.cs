using BassCoach.Core.Audio;
using BassCoach.Core.Storage;

namespace BassCoach.Presentation;

/// <summary>Everything the view models share. Built once at startup (composition root).</summary>
public sealed class AppServices
{
    private readonly JsonFileStore<AppSettings> _settingsStore;
    private readonly JsonFileStore<PracticeStats> _statsStore;
    private readonly Action<Exception>? _log;

    public AppServices(IAudioService audio, JsonFileStore<AppSettings> settingsStore, JsonFileStore<PracticeStats> statsStore,
        Func<DateTime>? clock = null, Random? random = null, Action<Exception>? log = null)
    {
        Audio = audio;
        _settingsStore = settingsStore;
        _statsStore = statsStore;
        _log = log;
        Settings = settingsStore.Load();
        if (settingsStore.LoadError is { } settingsError) Log(settingsError);
        Stats = new StatsService(statsStore.Load());
        if (statsStore.LoadError is { } statsError)
        {
            Log(statsError);
            StartupNotice = statsStore.LoadedFromBackup
                ? "Your progress file was damaged, so Bass Coach restored the last backup. Your latest session may be missing."
                : $"Your progress file could not be read, so Bass Coach started a new one. The old file was kept in {Path.GetDirectoryName(statsStore.Path)}.";
        }
        Clock = clock ?? (() => DateTime.UtcNow);
        Random = random ?? new Random();
    }

    public IAudioService Audio { get; }
    public AppSettings Settings { get; }
    public StatsService Stats { get; }
    public Func<DateTime> Clock { get; }
    public Random Random { get; }

    /// <summary>Something the player should know about how the saved data was loaded; empty when all is well.</summary>
    public string StartupNotice { get; } = "";

    public void Log(Exception error) => _log?.Invoke(error);

    /// <summary>Releases a device without letting a failing driver interrupt the caller.</summary>
    public void Release(IDisposable? device)
    {
        try { device?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log(ex); }
    }

    /// <summary>Saves and returns null, or returns the problem to show. A full disk must never stop the app.</summary>
    public string? TrySave(Action save)
    {
        try { save(); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log(ex);
            return ex.Message;
        }
    }

    public void SaveSettings() => _settingsStore.Save(Settings);

    public void SaveStats() => _statsStore.Save(Stats.Stats);
}
