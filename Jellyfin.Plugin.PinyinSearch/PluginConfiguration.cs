using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.PinyinSearch;

public class PluginConfiguration : BasePluginConfiguration
{
    public bool EnableInitials { get; set; } = true;

    public bool EnableFullPinyin { get; set; } = true;

    public bool EnableRomaji { get; set; } = true;

    public bool IncludeSeasons { get; set; } = true;

    public bool IncludeEpisodes { get; set; } = false;

    public int MinimumQueryLength { get; set; } = 2;
}
