using System.Net;
using System.Text;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace verpixeld.Orchestrator;

/// <summary>
///     The web pages: the list of walls at <c>/walls</c> and the same page for every wall at <c>/wall/{id}/</c>.
///     Scripts and styles lie in wwwroot and are shared.
/// </summary>
public static class Pages
{
    private static readonly string WebRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");

    public static void UsePageFiles(this WebApplication app)
    {
        if (!Directory.Exists(WebRoot))
        {
            Console.WriteLine($"[SERVER] Warning: wwwroot not found at {WebRoot}");
            return;
        }

        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".js"] = "application/javascript; charset=utf-8";
        types.Mappings[".css"] = "text/css; charset=utf-8";
        types.Mappings[".html"] = "text/html; charset=utf-8";
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(WebRoot),
            ContentTypeProvider = types,
            OnPrepareResponse = ctx =>
            {
                // A URL with ?v=<content hash> never changes its content: let the browser keep it.
                if (AssetVersioning.IsVersioned(ctx.Context))
                    ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                // Scripts and styles without ?v= are the ES modules main.js imports (import URLs carry no
                // hash): revalidate every time (a cheap 304 on the LAN), never run a stale module.
                else if (Path.GetExtension(ctx.File.Name).ToLowerInvariant() is ".js" or ".css" or ".html")
                    ctx.Context.Response.Headers.CacheControl = "no-cache";
            }
        });
    }

    public static void MapPages(this WebApplication app, WallStore store, WallProcesses processes)
    {
        // With a single wall there is nothing to choose.
        app.MapGet("/", (HttpContext context) =>
        {
            NoteAddress(context);
            return Results.Redirect(store.All is [var only] ? $"/wall/{only.Id}/" : "/walls");
        });

        app.MapGet("/walls", (HttpContext context) =>
        {
            NoteAddress(context);
            return Page(context, "walls.html", html => html);
        });

        app.MapGet("/wall/{id}", (HttpContext context, string id) =>
        {
            if (store.Find(id) is not { } wall) return Results.Redirect("/walls");
            // Relative addresses on the page need the slash, and routing does not tell the two apart.
            if (!context.Request.Path.Value!.EndsWith('/')) return Results.Redirect($"/wall/{wall.Id}/");
            NoteAddress(context);
            return Page(context, "index.html", html => html.Replace("<html lang=\"en\">",
                $"<html lang=\"en\" data-wall-name=\"{WebUtility.HtmlEncode(wall.Name)}\"" +
                (store.Default?.Id == wall.Id ? " data-default-wall" : "") + ">"));
        });

        void NoteAddress(HttpContext context)
        {
            var address = PublicAddress.FromRequest(context.Request.Scheme, context.Request.Host.Value);
            if (address == null || address == store.Address) return;
            store.SetAddress(address);
            _ = processes.ShareAsync();
        }
    }

    private static IResult Page(HttpContext context, string file, Func<string, string> change)
    {
        // The page itself is always revalidated; the scripts and styles it names carry content versions.
        context.Response.Headers.CacheControl = "no-cache";
        var html = File.ReadAllText(Path.Combine(WebRoot, file), Encoding.UTF8);
        return Results.Content(change(AssetVersioning.Apply(html, WebRoot)), "text/html; charset=utf-8");
    }
}
