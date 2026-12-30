using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.PinyinSearch;

public class Plugin : BasePlugin<PluginConfiguration>
{
    public static Plugin? Instance { get; private set; }

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public override string Name => "Pinyin Search";

    public override Guid Id => Guid.Parse("e8a4f210-7c3b-4d91-9e5a-2b8d4c6f1a03");

    public override string Description =>
        "Native Chinese Pinyin (initials & full Pinyin) and Japanese Kana/Kanji Romaji search provider for Jellyfin 12.4+ using IInternalSearchProvider.";
}
