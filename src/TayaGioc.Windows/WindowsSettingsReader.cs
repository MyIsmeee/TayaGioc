using TayaGioc.Core;

namespace TayaGioc.Windows;

public sealed record WindowsSettingsSnapshot(PreferenceSnapshot Preferences, Dictionary<string, RuleState> Catalog,
    PowerCapabilities Power, WindowsSupplement Supplement, CatalogObservations Observations, FieldSnapshot Fields,
    ServiceEvidence[] Services);

public static class WindowsSettingsReader
{
    // Run the entire capture on one worker. In particular, the task scheduler
    // COM objects must be used and released there, including on cancellation.
    public static WindowsSettingsSnapshot Capture(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var session = new SettingsReadSession(token);
        var preferences = WindowsPreferenceReader.Capture(session);
        var observations = new CatalogObservations(Environment.GetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT"));
        var catalog = CatalogReader.Capture(session, observations);
        var fields = FieldReader.Capture(session, preferences);
        var supplement = WindowsSupplement.Read(session);
        var services = ServiceEvidenceReader.Capture(session);
        token.ThrowIfCancellationRequested();
        var power = PowerCapabilities.Read();
        token.ThrowIfCancellationRequested();
        // The timestamp is the end of this read, not an atomic system snapshot.
        var captured = DateTimeOffset.Now;
        return new(preferences with { Captured = captured }, catalog, power, supplement, observations,
            fields with { Captured = captured }, services);
    }
}

// Share successful and failed probes only within this read. An existence
// query (null) and the unnamed value ("") are different registry requests.
internal sealed class SettingsReadSession(CancellationToken token) : IDisposable
{
    private readonly Dictionary<(string, string?, bool), RegistryProbe> _registry = [];
    private readonly ScheduledTaskReader _scheduler = new();
    private readonly Dictionary<string, Lazy<bool?>> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<bool?> _stickyKeys = new(WindowsPreferenceReader.StickyKeys);
    public CancellationToken Token => token;

    public RegistryProbe Registry(string path, string? name, bool view32 = false)
    {
        token.ThrowIfCancellationRequested();
        var key = (path.ToUpperInvariant(), name?.ToUpperInvariant(), view32);
        if (!_registry.TryGetValue(key, out var result))
            _registry.Add(key, result = RegistryProbe.Read(path, name, view32));
        return result;
    }

    public bool? TaskEnabled(string path)
    {
        token.ThrowIfCancellationRequested();
        // Also preserve exceptions for the field and catalog error decoders.
        if (!_tasks.TryGetValue(path, out var result))
            _tasks.Add(path, result = new(() => _scheduler.Enabled(path)));
        return result.Value;
    }

    public bool? StickyKeys()
    {
        token.ThrowIfCancellationRequested();
        return _stickyKeys.Value;
    }

    public void Dispose() => _scheduler.Dispose();
}
