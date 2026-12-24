namespace SuperAdmin.Rbac;

/// <summary>The language of the user manuals.</summary>
public enum ManualLanguage
{
    English,
    Bangla,

    /// <summary>English, then Bangla.</summary>
    Both,
}

/// <summary>Defaults for the user manual under each page. The Panel settings page can replace them.</summary>
public sealed class ManualOptions
{
    /// <summary>False hides the manual on every page.</summary>
    public bool Show { get; set; } = true;

    /// <summary>False hides the manuals of the panel's own pages.</summary>
    public bool ShowPanel { get; set; } = true;

    /// <summary>
    /// True shows the manuals of the application's pages: the pages of its resources, and those of <see cref="SuperAdminOptions.Manuals"/>.
    /// </summary>
    public bool ShowProject { get; set; }

    public ManualLanguage Language { get; set; } = ManualLanguage.English;
}

/// <summary>
/// The help that a page shows under its content: what the page is for, the pages to fill in before it, and its steps.
/// The panel has one for each of its own pages. Add yours with <see cref="SuperAdminOptions.Manuals"/>:
/// <code>
/// o.Manuals["posts/{id}/edit"] = new PageManual
/// {
///     Title = "Edit a post",
///     English = "Write a post. It shows on the website once it is published.",
///     Steps =
///     {
///         new ManualStep("#title", "Type the title.", "শিরোনাম লিখুন।"),
///         new ManualStep("#status", "Choose Published to show the post."),
///     },
///     Needs = { new ManualNeed("categories", "A post belongs to a category.") },
/// };
/// </code>
/// A Bangla text left empty shows the English one.
/// </summary>
public sealed class PageManual
{
    /// <summary>Names the page in the Panel settings, where its manual can be hidden. The page's path when empty.</summary>
    public string Title { get; set; } = "";

    /// <summary>What the page is for.</summary>
    public string English { get; set; } = "";

    public string Bangla { get; set; } = "";

    public List<ManualStep> Steps { get; set; } = new();

    /// <summary>The pages to fill in before this one, such as the permissions before the roles.</summary>
    public List<ManualNeed> Needs { get; set; } = new();

    /// <summary>Optional link to a longer guide of your own.</summary>
    public string? DocsUrl { get; set; }

    /// <summary>
    /// Page of the full manual of the pages of Super Admin's own packages, under <c>https://super-admin.org/dotnet/manual/</c>, with a
    /// link in English and one in Bangla. For pages of your own use <see cref="DocsUrl"/>.
    /// </summary>
    public string? Docs { get; init; }

    /// <summary>Further paths of the page, besides its key.</summary>
    internal string[] MorePaths { get; init; } = Array.Empty<string>();
}

/// <summary>One step of a page.</summary>
public sealed class ManualStep
{
    public ManualStep()
    {
    }

    public ManualStep(string? target, string english, string bangla = "")
    {
        Target = target;
        English = english;
        Bangla = bangla;
    }

    /// <summary>
    /// CSS selector of the part of the page that the step is about, such as <c>#title</c>. The button "Show the steps on
    /// the page" puts the step's number there. A step whose target is not on the page is left out. A step without a target always shows.
    /// </summary>
    public string? Target { get; set; }

    public string English { get; set; } = "";

    public string Bangla { get; set; } = "";
}

/// <summary>A page to fill in before the page of the manual.</summary>
public sealed class ManualNeed
{
    public ManualNeed()
    {
    }

    public ManualNeed(string page, string english, string bangla = "")
    {
        Page = page;
        English = english;
        Bangla = bangla;
    }

    /// <summary>The page's path, in the form of the keys of <see cref="SuperAdminOptions.Manuals"/>. The link shows only to users who may open it.</summary>
    public string Page { get; set; } = "";

    /// <summary>Why the page comes first.</summary>
    public string English { get; set; } = "";

    public string Bangla { get; set; } = "";
}
