using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PinyinSearch;

public sealed record IndexedEntry(
    Guid Id,
    BaseItemKind Kind,
    MediaType MediaType,
    string Name,
    string FullPinyin,
    string Initials,
    IReadOnlyList<string> AltFullPinyin,
    IReadOnlyList<string> AltInitials,
    IReadOnlyList<string> RomajiTokens,
    IReadOnlyList<string> OriginalRomajiTokens,
    IReadOnlyList<string> OriginalTokens,
    HashSet<Guid> AncestorIds);

public sealed class PinyinIndexService : IHostedService, IDisposable
{
    private const int DefaultSearchLimit = 100;

    // Aligned with Jellyfin SqlSearchProvider scoring scale (Exact=100, Prefix=80, WordPrefix=75, Contains=50)
    private const float ExactInitialsScore = 95f;
    private const float ExactFullPinyinScore = 95f;
    private const float ExactRomajiScore = 94f;
    private const float ExactAltInitialsScore = 90f;
    private const float ExactAltFullPinyinScore = 90f;
    private const float ExactOriginalRomajiScore = 88f;
    private const float PrefixInitialsScore = 82f;
    private const float PrefixRomajiScore = 80f;
    private const float PrefixFullPinyinScore = 78f;
    private const float PrefixAltInitialsScore = 78f;
    private const float PrefixAltFullPinyinScore = 76f;
    private const float PrefixOriginalRomajiScore = 76f;
    private const float OriginalExactScore = 72f;
    private const float OriginalPrefixScore = 64f;
    private const float ContainsInitialsScore = 65f;
    private const float ContainsRomajiScore = 62f;
    private const float ContainsFullPinyinScore = 58f;
    private const float ContainsAltInitialsScore = 60f;
    private const float ContainsAltFullPinyinScore = 56f;
    private const float ContainsOriginalRomajiScore = 56f;
    private const float OriginalContainsScore = 52f;
    private const float PrimaryKindBoost = 3f;

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly ILogger<PinyinIndexService> _logger;
    private readonly object _initLock = new();
    private readonly ConcurrentQueue<(Guid Id, bool IsRemoved)> _pendingEvents = new();
    private ConcurrentDictionary<Guid, IndexedEntry> _entries = new();
    private CancellationTokenSource? _warmupCts;
    private Plugin? _subscribedPlugin;
    private int _rebuildInProgress;
    private volatile bool _initialized;
    private long _lastEmptyCheckTicks;

    public PinyinIndexService(
        ILibraryManager libraryManager,
        IUserManager userManager,
        ILogger<PinyinIndexService> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Guard against duplicate subscriptions if StartAsync is called more than once.
        Unsubscribe();

        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        _libraryManager.ItemRemoved += OnItemRemoved;

        _subscribedPlugin = Plugin.Instance;
        if (_subscribedPlugin is not null)
        {
            _subscribedPlugin.ConfigurationChanged += OnConfigurationChanged;
        }

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _warmupCts, cts);
        prev?.Cancel();
        prev?.Dispose();

        var ct = cts.Token;

        // Delay warmup briefly so Jellyfin finishes startup & DB initialization before querying items.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                EnsureInitialized();
            }
            catch (OperationCanceledException)
            {
                // Server shutting down
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PinyinSearch] Background index warmup failed; will retry on first search.");
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Unsubscribe();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        Unsubscribe();
        JapaneseKanjiConverter.Shutdown();
    }

    private void Unsubscribe()
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        _libraryManager.ItemRemoved -= OnItemRemoved;

        var plugin = Interlocked.Exchange(ref _subscribedPlugin, null);
        if (plugin is not null)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        var cts = Interlocked.Exchange(ref _warmupCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch
            {
                // Ignore disposal races
            }
        }
    }

    public static bool HasSupportedIncludeKind(BaseItemKind[]? includeItemTypes, PluginConfiguration cfg)
    {
        if (includeItemTypes is not { Length: > 0 })
        {
            return true;
        }

        foreach (var kind in includeItemTypes)
        {
            if (IsSupportedKind(kind, cfg))
            {
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<SearchResult> Search(SearchProviderQuery query, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Array.Empty<SearchResult>();
        }

        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!cfg.EnableInitials && !cfg.EnableFullPinyin && !cfg.EnableRomaji)
        {
            return Array.Empty<SearchResult>();
        }

        if (!HasSupportedIncludeKind(query.IncludeItemTypes, cfg))
        {
            return Array.Empty<SearchResult>();
        }

        var term = PinyinConverter.NormalizeQuery(query.SearchTerm ?? string.Empty, rejectCjk: true, out bool hasAsciiLetter);
        if (!hasAsciiLetter || term.Length < Math.Max(1, cfg.MinimumQueryLength))
        {
            return Array.Empty<SearchResult>();
        }

        // Resolve user BEFORE scanning so an invalid/deleted UserId fails closed immediately.
        User? user = null;
        bool hasUserFilter = query.UserId.HasValue && query.UserId.Value != Guid.Empty;
        if (hasUserFilter)
        {
            user = _userManager.GetUserById(query.UserId!.Value);
            if (user is null)
            {
                return Array.Empty<SearchResult>();
            }
        }

        EnsureInitialized();

        var snapshot = Volatile.Read(ref _entries);
        if (snapshot.IsEmpty)
        {
            return Array.Empty<SearchResult>();
        }

        var includeTypes = query.IncludeItemTypes is { Length: > 0 }
            ? new HashSet<BaseItemKind>(query.IncludeItemTypes)
            : null;
        var excludeTypes = query.ExcludeItemTypes is { Length: > 0 }
            ? new HashSet<BaseItemKind>(query.ExcludeItemTypes)
            : null;
        var mediaTypes = query.MediaTypes is { Length: > 0 }
            ? new HashSet<MediaType>(query.MediaTypes)
            : null;
        var parentId = query.ParentId;

        var candidates = new List<(Guid Id, float Score, int MatchLength)>();

        foreach (var entry in snapshot.Values)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Array.Empty<SearchResult>();
            }

            if (includeTypes is not null && !includeTypes.Contains(entry.Kind))
            {
                continue;
            }

            if (excludeTypes is not null && excludeTypes.Contains(entry.Kind))
            {
                continue;
            }

            if (mediaTypes is not null && !mediaTypes.Contains(entry.MediaType))
            {
                continue;
            }

            if (parentId.HasValue && parentId.Value != Guid.Empty && !entry.AncestorIds.Contains(parentId.Value))
            {
                continue;
            }

            var (score, matchLen) = ScoreEntryDetailed(entry, term, cfg);
            if (score > 0f)
            {
                candidates.Add((entry.Id, score, matchLen));
            }
        }

        if (candidates.Count == 0)
        {
            return Array.Empty<SearchResult>();
        }

        // Deterministic ranking: highest score -> tighter (shorter) matched token -> ItemId tie-break.
        candidates.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.MatchLength.CompareTo(b.MatchLength);
            if (cmp != 0)
            {
                return cmp;
            }

            return a.Id.CompareTo(b.Id);
        });

        int limit = query.Limit is > 0 ? query.Limit.Value : DefaultSearchLimit;

        if (!hasUserFilter)
        {
            int count = Math.Min(limit, candidates.Count);
            var results = new List<SearchResult>(count);
            for (int i = 0; i < count; i++)
            {
                results.Add(new SearchResult(candidates[i].Id, candidates[i].Score));
            }

            return results;
        }

        var visibleResults = new List<SearchResult>(Math.Min(limit, candidates.Count));
        foreach (var candidate in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Array.Empty<SearchResult>();
            }

            if (IsVisibleToUser(candidate.Id, user!))
            {
                visibleResults.Add(new SearchResult(candidate.Id, candidate.Score));
                if (visibleResults.Count >= limit)
                {
                    break;
                }
            }
        }

        return visibleResults;
    }

    private bool IsVisibleToUser(Guid itemId, User user)
    {
        try
        {
            var item = _libraryManager.GetItemById(itemId);
            if (item is null || item.IsVirtualItem)
            {
                return false;
            }

            // Skip alternate merged versions (primary version represents the item).
            if (item is Video video && video.PrimaryVersionId.HasValue && video.PrimaryVersionId.Value != Guid.Empty)
            {
                return false;
            }

            // IsVisibleStandalone checks own BlockedTags/AllowedTags/ParentalRating, parent visibility
            // (with skipAllowedTagsCheck: true), AND library folder permissions (BlockedMediaFolders/EnabledFolders).
            return item.IsVisibleStandalone(user);
        }
        catch
        {
            return false;
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        // Cooldown if library genuinely had 0 items recently so we don't thrash on every keystroke.
        long lastEmpty = Interlocked.Read(ref _lastEmptyCheckTicks);
        if (lastEmpty != 0 && (DateTime.UtcNow.Ticks - lastEmpty) < TimeSpan.FromSeconds(15).Ticks)
        {
            return;
        }

        lock (_initLock)
        {
            if (_initialized)
            {
                return;
            }

            int totalFetched = RebuildIndex();
            if (totalFetched > 0)
            {
                _initialized = true;
            }
            else
            {
                Interlocked.Exchange(ref _lastEmptyCheckTicks, DateTime.UtcNow.Ticks);
            }
        }
    }

    private int RebuildIndex()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var kinds = new List<BaseItemKind>
        {
            BaseItemKind.Movie,
            BaseItemKind.Series,
            BaseItemKind.BoxSet,
            BaseItemKind.MusicAlbum,
            BaseItemKind.MusicArtist,
        };

        if (cfg.IncludeSeasons)
        {
            kinds.Add(BaseItemKind.Season);
        }

        if (cfg.IncludeEpisodes)
        {
            kinds.Add(BaseItemKind.Episode);
        }

        bool swapped = false;
        ConcurrentDictionary<Guid, IndexedEntry>? next = null;
        Interlocked.Increment(ref _rebuildInProgress);
        try
        {
            var items = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = kinds.ToArray(),
                Recursive = true,
                IsVirtualItem = false,
            });

            // Build into a fresh dictionary and atomically swap so concurrent Search() never observes an empty/torn index.
            next = new ConcurrentDictionary<Guid, IndexedEntry>();
            int indexed = 0;
            foreach (var item in items)
            {
                try
                {
                    if (IndexItemInto(item, next, cfg))
                    {
                        indexed++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[PinyinSearch] Skipped item {Id} during index rebuild.", item.Id);
                }
            }

            Volatile.Write(ref _entries, next);
            swapped = true;

            _logger.LogInformation(
                "[PinyinSearch] Indexed {Indexed} CJK/Kana items out of {Total} library items.",
                indexed,
                items.Count);

            return items.Count;
        }
        finally
        {
            Interlocked.Decrement(ref _rebuildInProgress);

            // Drain all events queued while _rebuildInProgress > 0. Because _rebuildInProgress
            // was decremented first (after swapping _entries), any newer events write directly to 'next'.
            while (_pendingEvents.TryDequeue(out var ev))
            {
                if (!swapped || next is null)
                {
                    continue;
                }

                try
                {
                    if (ev.IsRemoved)
                    {
                        next.TryRemove(ev.Id, out _);
                    }
                    else
                    {
                        var latest = _libraryManager.GetItemById(ev.Id);
                        if (latest is null)
                        {
                            next.TryRemove(ev.Id, out _);
                        }
                        else
                        {
                            IndexItemInto(latest, next, cfg);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[PinyinSearch] Failed replaying pending event for item {Id}.", ev.Id);
                }
            }
        }
    }

    private static bool IndexItemInto(
        BaseItem? item,
        ConcurrentDictionary<Guid, IndexedEntry> target,
        PluginConfiguration cfg)
    {
        if (item is null || item.Id == Guid.Empty)
        {
            return false;
        }

        if (item.IsVirtualItem || string.IsNullOrWhiteSpace(item.Name))
        {
            target.TryRemove(item.Id, out _);
            return false;
        }

        // Exclude secondary merged video versions so merged movies/episodes don't produce duplicates.
        if (item is Video video && video.PrimaryVersionId.HasValue && video.PrimaryVersionId.Value != Guid.Empty)
        {
            target.TryRemove(item.Id, out _);
            return false;
        }

        var kind = item.GetBaseItemKind();
        if (!IsSupportedKind(kind, cfg))
        {
            target.TryRemove(item.Id, out _);
            return false;
        }

        bool hasCjkName = PinyinConverter.ContainsCjk(item.Name);
        bool hasKanaName = KanaConverter.ContainsKana(item.Name);
        bool hasJpKanjiName = hasCjkName && (hasKanaName || JapaneseKanjiConverter.ContainsJapaneseSpecificKanji(item.Name));
        bool hasKanaOrig = !string.IsNullOrEmpty(item.OriginalTitle) && KanaConverter.ContainsKana(item.OriginalTitle);
        bool hasCjkOrig = !string.IsNullOrEmpty(item.OriginalTitle) && PinyinConverter.ContainsCjk(item.OriginalTitle);
        bool hasJpOrig = hasKanaOrig
            || (hasCjkOrig && (!string.Equals(item.OriginalTitle, item.Name, StringComparison.Ordinal)
                || JapaneseKanjiConverter.ContainsJapaneseSpecificKanji(item.OriginalTitle)));

        // Pure English/ASCII items with no Japanese OriginalTitle are already handled natively by SqlSearchProvider.
        if (!hasCjkName && !hasKanaName && !hasJpOrig)
        {
            target.TryRemove(item.Id, out _);
            return false;
        }

        var tokens = hasCjkName
            ? PinyinConverter.Convert(item.Name, item.OriginalTitle)
            : new PinyinTokens(
                string.Empty,
                string.Empty,
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>());

        IReadOnlyList<string> romajiTokens;
        if (hasJpKanjiName)
        {
            romajiTokens = JapaneseKanjiConverter.ExtractTokens(item.Name);
        }
        else if (hasKanaName)
        {
            romajiTokens = KanaConverter.ExtractTokens(item.Name);
        }
        else
        {
            romajiTokens = Array.Empty<string>();
        }

        IReadOnlyList<string> origRomajiTokens;
        if (hasJpOrig && hasCjkOrig)
        {
            origRomajiTokens = JapaneseKanjiConverter.ExtractTokens(item.OriginalTitle);
        }
        else if (hasKanaOrig)
        {
            origRomajiTokens = KanaConverter.ExtractTokens(item.OriginalTitle);
        }
        else
        {
            origRomajiTokens = Array.Empty<string>();
        }

        if (string.IsNullOrEmpty(tokens.FullPinyin)
            && string.IsNullOrEmpty(tokens.Initials)
            && romajiTokens.Count == 0
            && origRomajiTokens.Count == 0)
        {
            target.TryRemove(item.Id, out _);
            return false;
        }

        var ancestors = CollectAncestors(item);
        var entry = new IndexedEntry(
            item.Id,
            kind,
            item.MediaType,
            item.Name,
            tokens.FullPinyin,
            tokens.Initials,
            tokens.AltFullPinyin,
            tokens.AltInitials,
            romajiTokens,
            origRomajiTokens,
            tokens.OriginalTokens,
            ancestors);

        target[item.Id] = entry;
        return true;
    }

    private static bool IsSupportedKind(BaseItemKind kind, PluginConfiguration cfg)
    {
        return kind switch
        {
            BaseItemKind.Movie => true,
            BaseItemKind.Series => true,
            BaseItemKind.BoxSet => true,
            BaseItemKind.MusicAlbum => true,
            BaseItemKind.MusicArtist => true,
            BaseItemKind.Season => cfg.IncludeSeasons,
            BaseItemKind.Episode => cfg.IncludeEpisodes,
            _ => false,
        };
    }

    private static HashSet<Guid> CollectAncestors(BaseItem item)
    {
        var set = new HashSet<Guid>();
        try
        {
            if (item.ParentId != Guid.Empty)
            {
                set.Add(item.ParentId);
            }

            // GetAncestorIds() returns GetParents() (including TopParent) concatenated with GetCollectionFolders().
            foreach (var aid in item.GetAncestorIds())
            {
                if (aid != Guid.Empty)
                {
                    set.Add(aid);
                }
            }
        }
        catch
        {
            // Ignore transient parent resolution errors
        }

        return set;
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        _ = Task.Run(() =>
        {
            try
            {
                lock (_initLock)
                {
                    int total = RebuildIndex();
                    if (total > 0)
                    {
                        _initialized = true;
                    }
                    else
                    {
                        _initialized = false;
                        Interlocked.Exchange(ref _lastEmptyCheckTicks, 0);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PinyinSearch] Index rebuild after configuration change failed.");
            }
        });
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is null)
        {
            return;
        }

        if (!_initialized)
        {
            // Clear empty-library cooldown so the next search immediately indexes newly added items.
            Interlocked.Exchange(ref _lastEmptyCheckTicks, 0);
            if (Volatile.Read(ref _rebuildInProgress) > 0 && e.Item.Id != Guid.Empty)
            {
                _pendingEvents.Enqueue((e.Item.Id, IsRemoved: false));
            }

            return;
        }

        try
        {
            var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
            IndexItemInto(e.Item, Volatile.Read(ref _entries), cfg);
            if (Volatile.Read(ref _rebuildInProgress) > 0 && e.Item.Id != Guid.Empty)
            {
                _pendingEvents.Enqueue((e.Item.Id, IsRemoved: false));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[PinyinSearch] Failed to update index for item {Id}", e.Item.Id);
        }
    }

    private void OnItemRemoved(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is null || e.Item.Id == Guid.Empty)
        {
            return;
        }

        Volatile.Read(ref _entries).TryRemove(e.Item.Id, out _);
        if (Volatile.Read(ref _rebuildInProgress) > 0)
        {
            _pendingEvents.Enqueue((e.Item.Id, IsRemoved: true));
        }
    }

    public static float ScoreEntry(IndexedEntry entry, string term, PluginConfiguration cfg)
    {
        return ScoreEntryDetailed(entry, term, cfg).Score;
    }

    public static (float Score, int MatchLength) ScoreEntryDetailed(IndexedEntry entry, string term, PluginConfiguration cfg)
    {
        float best = 0f;
        int bestLen = int.MaxValue;

        static void Consider(string token, string term, float exact, float prefix, float contains, ref float bestScore, ref int bestTokenLen)
        {
            float s = ScoreToken(token, term, exact, prefix, contains);
            if (s > bestScore || (s > 0f && s == bestScore && token.Length < bestTokenLen))
            {
                bestScore = s;
                bestTokenLen = token.Length;
            }
        }

        if (cfg.EnableInitials)
        {
            if (!string.IsNullOrEmpty(entry.Initials))
            {
                Consider(entry.Initials, term, ExactInitialsScore, PrefixInitialsScore, ContainsInitialsScore, ref best, ref bestLen);
            }

            foreach (var alt in entry.AltInitials)
            {
                Consider(alt, term, ExactAltInitialsScore, PrefixAltInitialsScore, ContainsAltInitialsScore, ref best, ref bestLen);
            }
        }

        if (cfg.EnableFullPinyin)
        {
            if (!string.IsNullOrEmpty(entry.FullPinyin))
            {
                Consider(entry.FullPinyin, term, ExactFullPinyinScore, PrefixFullPinyinScore, ContainsFullPinyinScore, ref best, ref bestLen);
            }

            foreach (var alt in entry.AltFullPinyin)
            {
                Consider(alt, term, ExactAltFullPinyinScore, PrefixAltFullPinyinScore, ContainsAltFullPinyinScore, ref best, ref bestLen);
            }
        }

        if (cfg.EnableRomaji)
        {
            foreach (var rom in entry.RomajiTokens)
            {
                Consider(rom, term, ExactRomajiScore, PrefixRomajiScore, ContainsRomajiScore, ref best, ref bestLen);
            }

            foreach (var origRom in entry.OriginalRomajiTokens)
            {
                Consider(origRom, term, ExactOriginalRomajiScore, PrefixOriginalRomajiScore, ContainsOriginalRomajiScore, ref best, ref bestLen);
            }
        }

        foreach (var orig in entry.OriginalTokens)
        {
            Consider(orig, term, OriginalExactScore, OriginalPrefixScore, OriginalContainsScore, ref best, ref bestLen);
        }

        // Slight boost for primary library items (Movie/Series/BoxSet) over Season/Episode.
        if (best > 0f && entry.Kind is BaseItemKind.Movie or BaseItemKind.Series or BaseItemKind.BoxSet)
        {
            best += PrimaryKindBoost;
        }

        return (best, bestLen);
    }

    private static float ScoreToken(string token, string term, float exact, float prefix, float contains)
    {
        if (token.Equals(term, StringComparison.Ordinal))
        {
            return exact;
        }

        if (token.StartsWith(term, StringComparison.Ordinal))
        {
            return prefix;
        }

        if (term.Length >= 3 && token.Contains(term, StringComparison.Ordinal))
        {
            return contains;
        }

        return 0f;
    }
}
