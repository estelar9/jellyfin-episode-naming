using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.EpisodeNaming;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Modèle du nom de fichier, sans extension.</summary>
    public string FileTemplate { get; set; } = "{series} - S{season:00}E{episode:00} - {title}";

    /// <summary>Modèle des dossiers dans les ZIP, séparés par « / ».</summary>
    public string FolderTemplate { get; set; } = "{series}/Saison {season:00}";

    /// <summary>Renommer les fichiers téléchargés un par un.</summary>
    public bool RenameDownloads { get; set; } = true;

    /// <summary>Adapter les réponses envoyées à l'application Android officielle.</summary>
    public bool RenameForAndroid { get; set; } = true;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Episode Naming";

    public override string Description => "Ajoute saison et épisode au nom des épisodes téléchargés, et propose des ZIP rangés par saison.";

    public override Guid Id => new("6f0d3c52-2f5e-4b0c-9a43-9e1f7f5b8c21");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = GetType().Namespace + ".Web.config.html" }
    ];
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        => serviceCollection.Configure<MvcOptions>(o => o.Filters.Add<DownloadNameFilter>());
}
