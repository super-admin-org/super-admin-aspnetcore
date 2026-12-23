using System.Reflection;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// The user manual under each list. The application replaces one with <c>SuperAdminOptions.Manuals["posts"]</c>.
/// A step whose part is not on the page is left out, so one text fits every list.
/// </summary>
internal sealed class ResourceManuals(IOptions<SuperAdminPanelOptions> panel) : IPostConfigureOptions<SuperAdminOptions>
{
    public void PostConfigure(string? name, SuperAdminOptions options)
    {
        foreach (var (type, slug, title) in panel.Value.Resources)
        {
            options.Manuals.TryAdd(slug, Overrides(type, "Tree") ? Tree(title) : List(title));
            options.Manuals.TryAdd(slug + "/{id}", Show(title));
            if (Overrides(type, "Form"))
            {
                options.Manuals.TryAdd(slug + "/create", Form(title, isNew: true));
                options.Manuals.TryAdd(slug + "/{id}/edit", Form(title, isNew: false));
            }
        }

        foreach (var extension in panel.Value.Extensions)
        {
            foreach (var (path, manual) in extension.Manuals)
            {
                options.Manuals.TryAdd(path, manual);
            }

            foreach (var href in extension.Stylesheets.Where(h => !options.UI.Stylesheets.Contains(h)))
            {
                options.UI.Stylesheets.Add(href);
            }

            foreach (var src in extension.Scripts.Where(s => !options.UI.Scripts.Contains(s)))
            {
                options.UI.Scripts.Add(src);
            }
        }

        if (panel.Value.Extensions.Count > 0)
        {
            options.Manuals.TryAdd("extensions", new PageManual
            {
                Title = "Extensions",
                English = "The extensions that the application installed, and what they add to the panel.",
                Bangla = "অ্যাপ্লিকেশন যে এক্সটেনশনগুলো ইনস্টল করেছে, এবং সেগুলো প্যানেলে কী যোগ করে।",
                Steps =
                {
                    new ManualStep("[data-manual='extensions']", "Each card is an extension: its name, what it does, and how many menu items and permissions it has.", "প্রতিটি কার্ড একটি এক্সটেনশন: এর নাম, এটি কী করে, এবং এর কয়টি মেনু আইটেম ও পারমিশন আছে।"),
                    new ManualStep("[data-manual='extension-missing']", "Missing counts the menu items and permissions that the database doesn't have yet.", "Missing দেখায় কয়টি মেনু আইটেম ও পারমিশন ডাটাবেসে এখনো নেই।"),
                    new ManualStep("[data-manual='extension-import']", "Press Import to add them. Then give the new permissions to roles on the page Roles.", "সেগুলো যোগ করতে Import চাপুন। তারপর Roles পেজে নতুন পারমিশনগুলো রোলে দিন।"),
                },
                Docs = "extensions",
            });
        }

        foreach (var page in panel.Value.Pages)
        {
            options.Manuals.TryAdd(page.Slug, page.Kind switch
            {
                PanelPageKind.Form => FormPage(page.Title),
                PanelPageKind.Steps => Steps(page.Title),
                _ => new PageManual
                {
                    Title = page.Title,
                    English = $"The page {page.Title}. What it shows comes from the application.",
                    Bangla = $"{page.Title} পেজ। এখানে যা দেখা যায় তা অ্যাপ্লিকেশন থেকে আসে।",
                },
            });
        }
    }

    private static PageManual Show(string title) => new()
    {
        Title = title + ": details",
        English = $"One row of {title}, with the rows that belong to it. You see only the buttons that your role allows.",
        Bangla = $"{title} এর একটি সারি, সাথে তার সাথে যুক্ত সারিগুলো। আপনার রোলে যে বোতামের অনুমতি আছে শুধু সেগুলোই দেখা যায়।",
        Steps =
        {
            new ManualStep("[data-manual='show-fields']", "The fields of the row. A dash means that a field is empty.", "সারির ঘরগুলো। ড্যাশ (—) মানে ঘরটি খালি।"),
            new ManualStep("[data-manual='show-one']", "A row that this row refers to. View opens its own page.", "এই সারি যে সারিকে নির্দেশ করে। View চাপলে তার নিজের পেজ খোলে।"),
            new ManualStep("[data-manual='show-many']", "The rows that belong to this row. Press a heading to sort them; the pages are below the table.", "এই সারির সাথে যুক্ত সারিগুলো। সাজাতে কলামের শিরোনাম চাপুন; পেজগুলো টেবিলের নিচে।"),
            new ManualStep("[data-manual='show-buttons']", "Edit changes the row. Delete removes it after you confirm. Back to the list leaves the page.", "Edit চাপলে সারি বদলানো যায়। Delete চাপলে নিশ্চিত করার পর সারি মুছে যায়। Back to the list চাপলে তালিকায় ফিরে যায়।"),
        },
    };

    private static PageManual Tree(string title) => new()
    {
        Title = title,
        English = $"The rows of {title} as a tree. Drag a row to move it below another row or to a new place, then save the order.",
        Bangla = $"{title} এর সারিগুলো গাছের মতো সাজানো। একটি সারি টেনে অন্য সারির নিচে বা নতুন জায়গায় নিন, তারপর ক্রম সেভ করুন।",
        Steps =
        {
            new ManualStep("[data-manual='tree-tools']", "Expand opens every branch, Collapse closes them. Refresh loads the tree again.", "Expand চাপলে সব শাখা খোলে, Collapse চাপলে বন্ধ হয়। Refresh চাপলে গাছটি আবার লোড হয়।"),
            new ManualStep("[data-manual='tree']", "Drag a row by its handle, or focus the handle and use the arrow keys: up and down move it, right puts it below the row above, left moves it out.", "সারির হাতল ধরে টানুন, অথবা হাতলে ফোকাস করে তীর চিহ্নের বোতাম ব্যবহার করুন: উপর-নিচ সরায়, ডান দিক উপরের সারির নিচে রাখে, বাম দিক বাইরে আনে।"),
            new ManualStep("[data-manual='tree-save']", "Save order keeps the new order. Nothing changes until you press it.", "Save order চাপলে নতুন ক্রম সেভ হয়। না চাপা পর্যন্ত কিছুই বদলায় না।"),
            new ManualStep("[data-manual='new']", "Press New to add a row. Pick its parent in the form.", "নতুন সারি যোগ করতে New চাপুন। ফর্মে তার প্যারেন্ট বেছে নিন।"),
        },
    };

    private static PageManual FormPage(string title) => new()
    {
        Title = title,
        English = $"Fill in the form of {title}, then send it. Nothing is sent while an input has a problem.",
        Bangla = $"{title} এর ফর্ম পূরণ করে পাঠান। কোনো ঘরে সমস্যা থাকলে কিছুই পাঠানো হয় না।",
        Steps =
        {
            new ManualStep("[data-manual='form-fields']", "Fill in the inputs. A red star marks the ones that you must fill in.", "ঘরগুলো পূরণ করুন। লাল তারকা চিহ্নের ঘর পূরণ করা বাধ্যতামূলক।"),
            new ManualStep("[data-manual='form-save']", "Send the form. The page may ask you to confirm first.", "ফর্মটি পাঠান। পাঠানোর আগে পেজ নিশ্চিত করতে বলতে পারে।"),
        },
    };

    private static PageManual Steps(string title) => new()
    {
        Title = title,
        English = $"{title} has a few steps. Fill in each step and press Next; the last step finishes.",
        Bangla = $"{title} কয়েকটি ধাপে ভাগ করা। প্রতিটি ধাপ পূরণ করে Next চাপুন; শেষ ধাপে কাজটি শেষ হয়।",
        Steps =
        {
            new ManualStep("[data-manual='steps']", "The steps. A step that is done can be opened again with a click.", "ধাপগুলো। শেষ হওয়া ধাপে ক্লিক করলে তা আবার খোলে।"),
            new ManualStep("[data-manual='form-fields']", "Fill in the inputs of this step.", "এই ধাপের ঘরগুলো পূরণ করুন।"),
            new ManualStep("[data-manual='form-save']", "Back keeps what you typed and goes one step back. Next checks the step and goes on.", "Back চাপলে লেখা রেখে এক ধাপ পেছনে যায়। Next চাপলে ধাপটি যাচাই করে সামনে যায়।"),
        },
    };

    /// <summary>Whether the class of the resource overrides a method that describes a page, such as <c>Form</c>.</summary>
    private static bool Overrides(Type type, string name)
    {
        for (var at = type; at is not null && at != typeof(object); at = at.BaseType)
        {
            if (at.IsGenericType && at.GetGenericTypeDefinition() == typeof(Resource<,>))
            {
                return false;
            }

            if (at.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } method && method.GetBaseDefinition() != method)
            {
                return true;
            }
        }

        return false;
    }

    private static PageManual Form(string title, bool isNew) => new()
    {
        Title = title + (isNew ? ": new" : ": edit"),
        English = isNew
            ? $"Add a row to {title}. Fill in the inputs, then save. Nothing is saved while an input has a problem."
            : $"Change a row of {title}. Change the inputs, then save. Nothing is saved while an input has a problem.",
        Bangla = isNew
            ? $"{title} এ একটি নতুন সারি যোগ করুন। ঘরগুলো পূরণ করে সেভ করুন। কোনো ঘরে সমস্যা থাকলে কিছুই সেভ হয় না।"
            : $"{title} এর একটি সারি বদলান। ঘরগুলো বদলে সেভ করুন। কোনো ঘরে সমস্যা থাকলে কিছুই সেভ হয় না।",
        Steps =
        {
            new ManualStep("[data-manual='form-tabs']", "The inputs are in tabs. A tab with a problem has a red dot.", "ঘরগুলো কয়েকটি ট্যাবে ভাগ করা। যে ট্যাবে সমস্যা আছে তাতে লাল বিন্দু থাকে।"),
            new ManualStep("[data-manual='form-fields']", "Fill in the inputs. A red star marks the ones that you must fill in. A problem shows in red below its input.", "ঘরগুলো পূরণ করুন। লাল তারকা চিহ্নের ঘর পূরণ করা বাধ্যতামূলক। কোনো সমস্যা হলে ঘরের নিচে লাল লেখায় দেখা যায়।"),
            new ManualStep("[data-manual='form-save']", "Save goes back to the list. Save and keep editing stays on this page. Save and add another opens an empty form.", "Save চাপলে তালিকায় ফিরে যায়। Save and keep editing চাপলে এই পেজেই থাকে। Save and add another চাপলে নতুন খালি ফর্ম খোলে।"),
            new ManualStep("[data-manual='form-back']", "Back to the list leaves the page without saving.", "Back to the list চাপলে কিছু সেভ না করেই তালিকায় ফিরে যায়।"),
        },
    };

    private static PageManual List(string title) => new()
    {
        Title = title,
        English = $"The list of {title}. Find, sort, change and export the rows here. You see only the buttons that your role allows.",
        Bangla = $"{title} এর তালিকা। এখানে সারি খুঁজুন, সাজান, বদলান ও এক্সপোর্ট করুন। আপনার রোলে যে বোতামের অনুমতি আছে শুধু সেগুলোই দেখা যায়।",
        Steps =
        {
            new ManualStep("[data-manual='tabs']", "Pick a tab to see one group of rows.", "এক ধরনের সারি দেখতে একটি ট্যাব বেছে নিন।"),
            new ManualStep("[data-manual='search']", "Type a word and press Enter to find rows.", "সারি খুঁজতে একটি শব্দ লিখে Enter চাপুন।"),
            new ManualStep("[data-manual='filter']", "Press Filter to narrow the list. Clear shows all rows again.", "তালিকা ছোট করতে Filter চাপুন। Clear চাপলে আবার সব সারি দেখা যায়।"),
            new ManualStep("[data-manual='sort']", "Press a heading to sort by it. Press it again to turn the order around.", "কলামের শিরোনাম চাপলে সেই অনুযায়ী সাজে। আবার চাপলে উল্টো ক্রমে সাজে।"),
            new ManualStep("[data-manual='drag']", "Drag a row by its handle to move it, or focus the handle and use the arrow keys. Then press Save order.", "সারি সরাতে তার হাতল ধরে টানুন, অথবা হাতলে ফোকাস করে তীর চিহ্নের বোতাম ব্যবহার করুন। তারপর Save order চাপুন।"),
            new ManualStep("[data-sa-edit], [data-sa-switch], [data-sa-select]", "Change a value in its cell. A click on a value with a pencil opens it: Enter saves, Escape cancels.", "ঘরের ভেতরেই মান বদলান। পেন্সিল চিহ্নের মানে ক্লিক করলে তা খোলে: Enter চাপলে সেভ হয়, Escape চাপলে বাতিল হয়।"),
            new ManualStep("[data-manual='select']", "Check rows to delete them, export them or run an action on all of them.", "একসাথে মুছতে, এক্সপোর্ট করতে বা কোনো কাজ চালাতে সারিগুলোতে টিক দিন।"),
            new ManualStep("[data-manual='row-buttons']", "These buttons are for one row: open it, change it or delete it.", "এই বোতামগুলো একটি সারির জন্য: খোলা, বদলানো বা মোছা।"),
            new ManualStep("[data-manual='columns']", "Choose the columns to show.", "কোন কোন কলাম দেখাবে তা বেছে নিন।"),
            new ManualStep("[data-manual='export']", "Download the list as CSV or Excel. The file follows the search, the filters and the columns.", "তালিকাটি CSV বা Excel হিসেবে ডাউনলোড করুন। ফাইলে সার্চ, ফিল্টার ও বাছাই করা কলাম অনুযায়ী সারি থাকে।"),
            new ManualStep("[data-manual='new']", "Press New to add a row.", "নতুন সারি যোগ করতে New চাপুন।"),
        },
    };
}
