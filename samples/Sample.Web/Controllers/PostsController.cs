using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;

namespace Sample.Web.Controllers;

/// <summary>
/// A normal MVC controller under /admin. No access code is needed here:
/// the URL guard checks every action against the permission URL rules managed in the admin panel.
/// [HasPermission] adds a slug check on top of the URL rule.
/// </summary>
[Route("admin/posts")]
public sealed class PostsController : Controller
{
    private static readonly List<Post> Posts = new()
    {
        new(1, "Hello world", false),
        new(2, "Role-based menus in ASP.NET Core", true),
    };

    [HttpGet("")]
    public IActionResult Index() => View(Posts);

    [HttpGet("{id:int}/edit")]
    public IActionResult Edit(int id) => Posts.FirstOrDefault(p => p.Id == id) is { } post ? View(post) : NotFound();

    [HttpPost("{id:int}/edit")]
    [ValidateAntiForgeryToken]
    public IActionResult Edit(int id, string title)
    {
        var index = Posts.FindIndex(p => p.Id == id);
        if (index < 0)
        {
            return NotFound();
        }

        Posts[index] = Posts[index] with { Title = title };
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:int}/publish")]
    [ValidateAntiForgeryToken]
    [HasPermission("posts.publish")]
    public IActionResult Publish(int id)
    {
        var index = Posts.FindIndex(p => p.Id == id);
        if (index >= 0)
        {
            Posts[index] = Posts[index] with { Published = true };
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:int}/delete")]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(int id)
    {
        Posts.RemoveAll(p => p.Id == id);
        return RedirectToAction(nameof(Index));
    }
}

public sealed record Post(int Id, string Title, bool Published);
