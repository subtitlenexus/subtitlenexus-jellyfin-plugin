using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.SubtitleNexus.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.SubtitleNexus;




public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    
    
    
    
    
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    
    public override string Name => "Subtitle Nexus";

    
    public override Guid Id => Guid.Parse("b3e1a7c4-6f5d-4e2c-9a8b-1d2e3f4a5b6c");

    
    public override string Description =>
        "Generate AI subtitles for your library via subtitlenexus.com.";

    
    
    
    public static Plugin? Instance { get; private set; }

    
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.Configuration.configPage.html",
                    GetType().Namespace),
            },
        };
    }
}
