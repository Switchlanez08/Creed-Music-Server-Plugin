using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.CreedMusic;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<AppleApiClient>();
        serviceCollection.AddSingleton<AppleAlbumProvider>();
        serviceCollection.AddSingleton<TopTracksService>();
        serviceCollection.AddSingleton<EssentialAlbumsService>();
        serviceCollection.AddSingleton<ArtistFactsService>();
        serviceCollection.AddSingleton<LastFmClient>();
        serviceCollection.AddSingleton<IPopularityProvider, DeezerPopularityProvider>();
        serviceCollection.AddSingleton<IPopularityProvider, ListenBrainzPopularityProvider>();
        serviceCollection.AddSingleton<IPopularityProvider, LastFmPopularityProvider>();
        serviceCollection.AddSingleton<PopularityFallbackService>();
        serviceCollection.AddSingleton<WrappedSources>();
        serviceCollection.AddSingleton<WrappedService>();
    }
}
