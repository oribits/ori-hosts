using System.Text.Json;
using System.Text.Json.Serialization;
using OriHosts.Config;
using OriHosts.Io;

namespace OriHosts.Catalog;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(CatalogSnapshot))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;

/// <summary>
/// The catalog on disk: the scan is cached (walking the roots takes seconds), while each orihosts.json is read
/// fresh every time, so an edit to one takes effect at once.
/// </summary>
public sealed class CatalogStore
{
    private readonly string _file;
    private readonly string? _currentDirectory;
    private CatalogSnapshot? _scanned;
    private CatalogSnapshot? _effective;

    /// <param name="file">The cache file.</param>
    /// <param name="currentDirectory">Where the command runs: an orihosts.json at or above it counts even before a scan finds it.</param>
    public CatalogStore(string file, string? currentDirectory = null)
    {
        _file = file;
        _currentDirectory = currentDirectory;
    }

    /// <summary>The catalog, scanning first when nothing is cached.</summary>
    public CatalogSnapshot Get(UserConfig config) => _effective ??= Overlay(_scanned ??= Read() ?? ScanAndSave(config), config.Roots);

    /// <summary>The catalog, or null when nothing was scanned yet. Never scans.</summary>
    public CatalogSnapshot? Peek(UserConfig config) =>
        _effective ?? ((_scanned ??= Read()) is { } scanned ? _effective = Overlay(scanned, config.Roots) : null);

    public CatalogSnapshot Refresh(UserConfig config)
    {
        _scanned = ScanAndSave(config);
        return _effective = Overlay(_scanned, config.Roots);
    }

    private CatalogSnapshot Overlay(CatalogSnapshot scanned, IReadOnlyList<string> roots)
    {
        var files = scanned.RepoFiles.ToList();
        if (_currentDirectory is not null &&
            RepoConfigLoader.FindFrom(_currentDirectory) is { } here &&
            !files.Contains(here, PathUtil.Comparer)) {
            files.Add(here);
        }

        (IReadOnlyList<CatalogEntry>? entries, IReadOnlyList<RepoView>? repos) = RepoOverlay.Apply(scanned.Entries, files, roots);
        return scanned with { Entries = entries, Repos = repos };
    }

    private CatalogSnapshot ScanAndSave(UserConfig config)
    {
        CatalogSnapshot snapshot = CatalogScanner.Scan(config);
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(snapshot, CatalogJsonContext.Default.CatalogSnapshot));
        return snapshot;
    }

    private CatalogSnapshot? Read()
    {
        if (!File.Exists(_file)) {
            return null;
        }

        try {
            return JsonSerializer.Deserialize(File.ReadAllText(_file), CatalogJsonContext.Default.CatalogSnapshot);
        }
        catch (JsonException) {
            return null;
        }
        catch (IOException) {
            return null;
        }
    }
}
