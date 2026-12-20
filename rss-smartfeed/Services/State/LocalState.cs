using System.Text.Json;
using System.Text.Json.Serialization;
using RssSmartfeed.Services.Server;

namespace RssSmartfeed.Services.State;

public record LocalStateData
{
    public List<long> Read { get; init; } = [];
    public List<SavedArticle> ReadLater { get; init; } = [];
    public List<SavedArticle> Recent { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(LocalStateData))]
internal partial class LocalStateContext : JsonSerializerContext;

public sealed class LocalState : ILocalState
{
    private const int MaxRead = 5000;
    private const int MaxRecent = 50;

    private readonly object _gate = new();
    private readonly string _key;
    private readonly HashSet<long> _read;
    private readonly List<SavedArticle> _readLater;
    private readonly List<SavedArticle> _recent;

    public LocalState()
    {
        // Item ids belong to one server, so each server gets its own state.
        _key = "reader-state-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ServerLocation.Current)))[..12];

        LocalStateData data;
        try
        {
            data = AppStorage.Read(_key) is { Length: > 0 } json
                ? JsonSerializer.Deserialize(json, LocalStateContext.Default.LocalStateData) ?? new()
                : new();
        }
        catch (JsonException)
        {
            data = new();
        }

        _read = [.. data.Read];
        _readLater = [.. data.ReadLater];
        _recent = [.. data.Recent];
    }

    public IReadOnlyList<SavedArticle> ReadLater { get { lock (_gate) { return [.. _readLater]; } } }
    public IReadOnlyList<SavedArticle> Recent { get { lock (_gate) { return [.. _recent]; } } }

    public bool IsRead(long id) { lock (_gate) { return _read.Contains(id); } }
    public bool IsReadLater(long id) { lock (_gate) { return _readLater.Any(a => a.Id == id); } }

    public void MarkRead(SavedArticle article)
    {
        lock (_gate)
        {
            _read.Add(article.Id);
            _recent.RemoveAll(a => a.Id == article.Id);
            _recent.Insert(0, article);
            if (_recent.Count > MaxRecent)
            {
                _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
            }

            Save();
        }
    }

    public void MarkRead(IEnumerable<long> ids)
    {
        lock (_gate)
        {
            foreach (var id in ids)
            {
                _read.Add(id);
            }

            Save();
        }
    }

    public bool ToggleReadLater(SavedArticle article)
    {
        lock (_gate)
        {
            var removed = _readLater.RemoveAll(a => a.Id == article.Id) > 0;
            if (!removed)
            {
                _readLater.Insert(0, article);
            }

            Save();
            return !removed;
        }
    }

    private void Save()
    {
        var read = _read.Count > MaxRead ? _read.Skip(_read.Count - MaxRead).ToList() : _read.ToList();
        var json = JsonSerializer.Serialize(
            new LocalStateData { Read = read, ReadLater = _readLater, Recent = _recent },
            LocalStateContext.Default.LocalStateData);
        AppStorage.Write(_key, json);
    }
}
