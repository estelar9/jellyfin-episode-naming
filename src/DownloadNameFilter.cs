using System.Security.Claims;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.EpisodeNaming;

/// <summary>
/// Modifie uniquement les réponses HTTP : ni les fichiers du serveur ni les métadonnées ne sont touchés.
/// </summary>
public class DownloadNameFilter : IResultFilter
{
    private readonly ILibraryManager _library;
    private readonly ILogger<DownloadNameFilter> _logger;

    public DownloadNameFilter(ILibraryManager library, ILogger<DownloadNameFilter> logger)
    {
        _library = library;
        _logger = logger;
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (Plugin.Instance?.Configuration is not { } config)
        {
            return;
        }

        try
        {
            if (config.RenameDownloads && context.Result is FileResult file)
            {
                RenameFile(context, file, config);
            }
            else if (config.RenameForAndroid && context.Result is ObjectResult obj && IsAndroidApp(context.HttpContext.User))
            {
                RenameDtos(context, obj, config);
            }
        }
        catch (Exception ex)
        {
            // Un problème de nommage ne doit jamais empêcher la réponse.
            _logger.LogError(ex, "Renommage impossible, nom d'origine conservé");
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    internal static EpisodeInfo Describe(Episode e)
        => new(e.SeriesName ?? e.Series?.Name, e.ParentIndexNumber, e.IndexNumber, e.IndexNumberEnd, e.Name, e.ProductionYear, e.Path);

    private static bool IsAndroidApp(ClaimsPrincipal user)
        => user.FindFirst("Jellyfin-Client")?.Value.StartsWith("Jellyfin Android", StringComparison.OrdinalIgnoreCase) == true
            && user.FindFirst("Jellyfin-Client")?.Value.Contains("TV", StringComparison.OrdinalIgnoreCase) != true;

    private void RenameFile(ResultExecutingContext context, FileResult file, PluginConfiguration config)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Library", ActionName: "GetDownload" }
            && Guid.TryParse(context.RouteData.Values["itemId"]?.ToString(), out var id)
            && _library.GetItemById(id) is Episode episode
            && NameBuilder.FileName(config.FileTemplate, Describe(episode)) is { } name)
        {
            file.FileDownloadName = name;
        }
    }

    private static void RenameDtos(ResultExecutingContext context, ObjectResult result, PluginConfiguration config)
    {
        // L'application demande les éléments par « ids » avec le champ Path juste avant de télécharger :
        // Path donne le nom du fichier, Name celui de son dossier.
        var query = context.HttpContext.Request.Query;
        var isDownload = query.ContainsKey("ids") && query["fields"].ToString().Contains("Path", StringComparison.OrdinalIgnoreCase);

        IEnumerable<BaseItemDto> items = result.Value switch
        {
            BaseItemDto dto => [dto],
            QueryResult<BaseItemDto> page => page.Items,
            _ => []
        };

        foreach (var dto in items)
        {
            if (dto.Type != BaseItemKind.Episode || string.IsNullOrEmpty(dto.Path))
            {
                continue;
            }

            var info = new EpisodeInfo(dto.SeriesName, dto.ParentIndexNumber, dto.IndexNumber, dto.IndexNumberEnd, dto.Name, dto.ProductionYear, dto.Path);
            if (NameBuilder.FileName(config.FileTemplate, info) is not { } name)
            {
                continue;
            }

            dto.Path = dto.Path[..(dto.Path.LastIndexOfAny(['/', '\\']) + 1)] + name;
            if (isDownload)
            {
                dto.Name = Path.GetFileNameWithoutExtension(name);
            }
        }
    }
}
