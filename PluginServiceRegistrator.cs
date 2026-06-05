using Jellyfin.Plugin.SubtitleNexus.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.SubtitleNexus;




public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        
        serviceCollection.AddHttpClient<NexusApiClient>();

        
        serviceCollection.AddSingleton<NexusHasher>();
        serviceCollection.AddSingleton<AudioExtractor>();

        
        
        serviceCollection.AddTransient<SubtitleGenerator>();
    }
}
