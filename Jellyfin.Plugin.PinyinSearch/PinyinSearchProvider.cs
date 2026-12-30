using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Plugin.PinyinSearch;

/// <summary>
/// Native Jellyfin 12.4+ search provider implementing IInternalSearchProvider
/// so Pinyin initials &amp; full-Pinyin matches merge cleanly with built-in SQL search.
/// </summary>
public sealed class PinyinSearchProvider : IInternalSearchProvider
{
    private readonly PinyinIndexService _indexService;

    public PinyinSearchProvider(PinyinIndexService indexService)
    {
        _indexService = indexService;
    }

    public string Name => "Pinyin Search";

    public MetadataPluginType Type => MetadataPluginType.SearchProvider;

    public int Priority => 50;

    public bool CanSearch(SearchProviderQuery query)
    {
        if (query is null || string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            return false;
        }

        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!cfg.EnableInitials && !cfg.EnableFullPinyin && !cfg.EnableRomaji)
        {
            return false;
        }

        if (!PinyinIndexService.HasSupportedIncludeKind(query.IncludeItemTypes, cfg))
        {
            return false;
        }

        // Only participate when normalized query has at least one ASCII letter and NO CJK characters
        // (pure CJK & pure numeric queries are handled directly by Jellyfin's SqlSearchProvider).
        var normalized = PinyinConverter.NormalizeQuery(query.SearchTerm, rejectCjk: true, out bool hasAsciiLetter);
        return hasAsciiLetter && normalized.Length >= Math.Max(1, cfg.MinimumQueryLength);
    }

    public Task<IReadOnlyList<SearchResult>> SearchAsync(
        SearchProviderQuery query,
        CancellationToken cancellationToken)
    {
        if (query is null || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult<IReadOnlyList<SearchResult>>(Array.Empty<SearchResult>());
        }

        return Task.FromResult(_indexService.Search(query, cancellationToken));
    }
}
