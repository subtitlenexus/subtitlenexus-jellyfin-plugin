using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubtitleNexus.Configuration;




public class PluginConfiguration : BasePluginConfiguration
{
    
    
    
    public PluginConfiguration()
    {
        ApiKey = string.Empty;
        Domain = "api.subtitlenexus.com";
        Model = "lulu-2605";
        SubtitleLanguage = "en";
        AudioLanguage = "ja";
        Visibility = "PUBLIC";
        IgnoreCommunitySubs = false;
        DisableSubtitleSearch = false;
        AutoPurchasePastDailyLimit = false;
        FfmpegPath = string.Empty;
        MaxParallelJobs = 1;
    }

    
    
    
    public string ApiKey { get; set; }

    
    
    
    public string Domain { get; set; }

    
    
    
    public string Model { get; set; }

    
    
    
    public string SubtitleLanguage { get; set; }

    
    
    
    public string AudioLanguage { get; set; }

    
    
    
    
    public string Visibility { get; set; }

    
    
    
    
    public bool IgnoreCommunitySubs { get; set; }

    
    
    
    
    public bool DisableSubtitleSearch { get; set; }

    
    
    
    
    public bool AutoPurchasePastDailyLimit { get; set; }

    
    
    
    
    public string FfmpegPath { get; set; }

    
    
    
    
    public int MaxParallelJobs { get; set; }
}
