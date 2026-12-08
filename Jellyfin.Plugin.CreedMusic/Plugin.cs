using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.CreedMusic;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public static PluginConfiguration Config => Instance?.Configuration ?? new PluginConfiguration();

    public override string Name => "Creed Music Server Plugin";

    public override Guid Id => Guid.Parse("91f0201d-ee44-4521-af24-9498f11b2941");

    public override string Description =>
        "Apple Music metadata, iTunes advisory to Parental Rating, Last.fm popular-track tags, mood tags, TTML lyrics and motion covers.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html"
        };
    }
}
