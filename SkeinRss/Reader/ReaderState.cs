using System.Text.Json;

namespace SkeinRss.Reader;

/// <summary>
/// Read, read-later and recently-read state of one user, as this circuit sees it. The server keeps the real state
/// (see <see cref="IReaderStateStore"/>) so all the user's devices share it. The JSON form is how older versions
/// kept it in the browser's localStorage. It is only read now, to move that state to the server.
/// </summary>
public sealed class ReaderState
{
    public const int MaxRead = 5000;
    public const int MaxRecent = 50;

    private readonly object _gate = new();
    private readonly HashSet<long> _read = [];
    private readonly HashSet<long> _notInterested = [];
    private readonly List<SavedArticle> _readLater = [];
    private readonly List<SavedArticle> _recent = [];

    public IReadOnlyList<SavedArticle> ReadLater { get { lock (_gate) { return [.. _readLater]; } } }

    public IReadOnlyList<SavedArticle> Recent { get { lock (_gate) { return [.. _recent]; } } }

    public bool IsRead(long id) { lock (_gate) { return _read.Contains(id); } }

    public bool IsNotInterested(long id) { lock (_gate) { return _notInterested.Contains(id); } }

    /// <summary>The user is not interested in the article. It counts as read.</summary>
    public void SetNotInterested(long id, bool notInterested)
    {
        lock (_gate)
        {
            if (notInterested)
            {
                _notInterested.Add(id);
                _read.Add(id);
            }
            else
            {
                _notInterested.Remove(id);
            }
        }
    }

    public bool IsReadLater(long id) { lock (_gate) { return _readLater.Any(a => a.Id == id); } }

    public void MarkRead(SavedArticle article) => MarkRead(article, [article.Id]);

    /// <summary>Marks the article and the other items of its story read, and lists it as recently read.</summary>
    public void MarkRead(SavedArticle article, IEnumerable<long> storyItemIds)
    {
        lock (_gate)
        {
            _read.UnionWith(storyItemIds);
            _read.Add(article.Id);
            _recent.RemoveAll(a => a.Id == article.Id);
            _recent.Insert(0, article);
            if (_recent.Count > MaxRecent)
            {
                _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
            }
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
        }
    }

    /// <summary>Makes the items unread again, to match an undo on the server.</summary>
    public void MarkUnread(IEnumerable<long> ids)
    {
        lock (_gate)
        {
            _read.ExceptWith(ids);
        }
    }

    /// <summary>Puts the article in the read later list, or takes it out, to match what the server did.</summary>
    public void SetReadLater(SavedArticle article, bool saved)
    {
        lock (_gate)
        {
            _readLater.RemoveAll(a => a.Id == article.Id);
            if (saved)
            {
                _readLater.Insert(0, article);
            }
        }
    }

    /// <summary>Returns true when the article is now saved, false when it was removed.</summary>
    public bool ToggleReadLater(SavedArticle article)
    {
        lock (_gate)
        {
            var removed = _readLater.RemoveAll(a => a.Id == article.Id) > 0;
            if (!removed)
            {
                _readLater.Insert(0, article);
            }

            return !removed;
        }
    }

    /// <summary>Replaces the state with what the server has.</summary>
    public void Replace(ReaderSnapshot snapshot)
    {
        lock (_gate)
        {
            _read.Clear();
            _readLater.Clear();
            _recent.Clear();
            _notInterested.Clear();
            _notInterested.UnionWith(snapshot.NotInterested ?? new HashSet<long>());
            _read.UnionWith(snapshot.Read);
            _readLater.AddRange(snapshot.ReadLater);
            _recent.AddRange(snapshot.Recent);
        }
    }

    public ReaderSnapshot ToSnapshot()
    {
        lock (_gate)
        {
            return new ReaderSnapshot(_read.ToHashSet(), [.. _readLater], [.. _recent], _notInterested.ToHashSet());
        }
    }

    public string ToJson()
    {
        lock (_gate)
        {
            // Ids are increasing, so the newest 5000 are the ones worth keeping.
            var read = _read.Count > MaxRead ? _read.OrderBy(id => id).Skip(_read.Count - MaxRead).ToList() : _read.ToList();
            return JsonSerializer.Serialize(new Data { Read = read, ReadLater = _readLater, Recent = _recent });
        }
    }

    /// <summary>Replaces the state with the stored JSON. Unreadable input leaves the state empty.</summary>
    public void Load(string? json)
    {
        Data data;
        try
        {
            data = string.IsNullOrWhiteSpace(json) ? new Data() : JsonSerializer.Deserialize<Data>(json) ?? new Data();
        }
        catch (JsonException)
        {
            data = new Data();
        }

        lock (_gate)
        {
            _read.Clear();
            _readLater.Clear();
            _recent.Clear();
            _read.UnionWith(data.Read);
            _readLater.AddRange(data.ReadLater);
            _recent.AddRange(data.Recent);
        }
    }

    private sealed class Data
    {
        public List<long> Read { get; set; } = [];
        public List<SavedArticle> ReadLater { get; set; } = [];
        public List<SavedArticle> Recent { get; set; } = [];
    }
}
