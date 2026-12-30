using System.Net.Mime;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.EpisodeNaming;

[ApiController]
[Route("EpisodeNaming")]
public class EpisodeNamingController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;

    public EpisodeNamingController(ILibraryManager library, IUserManager users)
    {
        _library = library;
        _users = users;
    }

    /// <summary>Page de téléchargement ; elle ne contient aucune donnée tant que l'utilisateur n'est pas connecté.</summary>
    [HttpGet]
    [AllowAnonymous]
    public ActionResult GetPage()
        => File(GetType().Assembly.GetManifestResourceStream("Jellyfin.Plugin.EpisodeNaming.Web.download.html")!, "text/html; charset=utf-8");

    /// <summary>ZIP d'une série, d'une saison ou d'un épisode, rangé en dossiers.</summary>
    [HttpGet("Zip/{itemId}")]
    [Authorize(Policy = Policies.Download)]
    public async Task<ActionResult> GetZip([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        // Une clé d'API n'est liée à aucun utilisateur : ses droits ne peuvent pas être vérifiés ici.
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var userId)
            || userId == Guid.Empty
            || _users.GetUserById(userId) is not { } user)
        {
            return Forbid();
        }

        var item = _library.GetItemById<BaseItem>(itemId, user);
        var series = item switch
        {
            Series s => s,
            Season s => s.Series,
            Episode e => e.Series,
            _ => null
        };
        if (item is null || series is null)
        {
            return NotFound();
        }

        IEnumerable<Episode> episodes = item is Episode single
            ? [single]
            : _library.GetItemList(new InternalItemsQuery(user)
            {
                SeriesPresentationUniqueKey = series.GetPresentationUniqueKey(),
                IncludeItemTypes = [BaseItemKind.Episode],
                IsVirtualItem = false
            }).OfType<Episode>();

        if (item is Season season)
        {
            episodes = episodes.Where(e => season.IndexNumber is null
                ? e.SeasonId == season.Id
                : e.ParentIndexNumber == season.IndexNumber);
        }

        var config = Plugin.Instance!.Configuration;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ZipStream.Entry>();
        foreach (var e in episodes.OrderBy(e => e.ParentIndexNumber).ThenBy(e => e.IndexNumber))
        {
            if (!e.IsFileProtocol || !e.CanDownload(user) || !System.IO.File.Exists(e.Path))
            {
                continue;
            }

            // Suit les liens symboliques pour obtenir la vraie taille.
            var file = new FileInfo(e.Path);
            file = file.ResolveLinkTarget(true) as FileInfo ?? file;

            var info = DownloadNameFilter.Describe(e);
            var name = NameBuilder.FileName(config.FileTemplate, info) ?? Path.GetFileName(e.Path);
            var folder = NameBuilder.Folder(config.FolderTemplate, info);
            var path = folder.Length > 0 ? folder + "/" + name : name;
            for (var n = 2; !used.Add(path); n++)
            {
                path = $"{(folder.Length > 0 ? folder + "/" : string.Empty)}{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            }

            entries.Add(new ZipStream.Entry(path, file.FullName, file.Length, file.LastWriteTime));
        }

        if (entries.Count == 0)
        {
            return NotFound();
        }

        var title = item switch
        {
            Season { IndexNumber: { } n } => $"{series.Name} - S{n:00}",
            Series => series.Name,
            _ => Path.GetFileNameWithoutExtension(entries[0].Name)
        };
        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(NameBuilder.Clean(title ?? "episodes") + ".zip");
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.ContentType = MediaTypeNames.Application.Zip;
        Response.ContentLength = ZipStream.TotalSize(entries);
        await ZipStream.WriteAsync(Response.Body, entries, cancellationToken).ConfigureAwait(false);
        return new EmptyResult();
    }
}
