using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Sample.Panel;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Panel.Tests;

/// <summary>
/// Runs the sample shop in memory, with the resources of <see cref="LabResource"/> beside its own. The shop and the lab are fresh SQLite
/// files, or new databases on the server of a subclass. The users of the panel always live in SQLite.
/// </summary>
public class ShopFactory : WebApplicationFactory<Program>
{
    public const string AdminPassword = "Admin#12345";

    private readonly string _folder = Directory.CreateTempSubdirectory("sa-panel-").FullName;
    private readonly string _name = "sa_panel_" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The database server of the shop and the lab, such as "postgres", or null for SQLite files.</summary>
    protected virtual string? DatabaseServer => null;

    /// <summary>The environment variable that holds the connection string of <see cref="DatabaseServer"/>.</summary>
    protected virtual string Variable => "";

    private DbContextOptions<TContext> Options<TContext>(string server, string part)
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        Servers.Use(options, server, ServerDatabase(part));
        return options.Options;
    }

    /// <summary>The folder that the extensions see as the project.</summary>
    public string Project => _folder;

    /// <summary>Where the file inputs save their files.</summary>
    public string Uploads => Path.Combine(_folder, "uploads");

    /// <summary>Where files wait that a change removed.</summary>
    public string Trash => Path.Combine(_folder, "trash");

    private string ServerDatabase(string part) => Servers.WithDatabase(Servers.ConnectionString(Variable)!, $"{_name}_{part}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:SuperAdmin", $"Data Source={_folder}/sa.db");
        builder.UseSetting("ConnectionStrings:Shop", $"Data Source={_folder}/shop.db");
        builder.UseSetting("SuperAdmin:Seed:AdminPassword", AdminPassword);
        builder.UseSetting("SuperAdmin:Seed:ForcePasswordChange", "false");
        builder.UseSetting("SuperAdmin:Auth:LoginPermitLimit", "1000");
        builder.UseSetting("SuperAdmin:Cache:VersionCheckSeconds", "0");
        builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IStartupFilter, BelowShop>();

            // The log files and the scaffold go to the test's folder, not to the sample.
            services.AddSingleton<IHostEnvironment>(new TestEnvironment(_folder));
            if (DatabaseServer is { } server)
            {
                services.RemoveAll<DbContextOptions<ShopDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ShopDbContext>>();
                services.AddDbContext<ShopDbContext>(db => Servers.Use(db, server, ServerDatabase("shop")));
                services.AddDbContext<LabDbContext>(db => Servers.Use(db, server, ServerDatabase("lab")));
            }
            else
            {
                services.AddDbContext<LabDbContext>(db => db.UseSqlite($"Data Source={_folder}/lab.db"));
            }
            services.AddSuperAdminPanel(panel => panel
                .Resource<LabResource>("lab/items", "Lab items")
                .Resource<PlainResource>("plain")
                .Resource<ArrowResource>("arrows")
                .Resource<CardResource>("lab/cards", "Cards")
                .Resource<TicketResource>("lab/tickets", "Tickets")
                .Resource<TicketTreeResource>("lab/ticket-tree", "Ticket tree"));
            services.Configure<SuperAdminPanelOptions>(panel => (panel.FilesFolder, panel.TrashFolder) = (Uploads, Trash));
        });
    }

    private Task<Browser>? _admin;

    /// <summary>The super administrator. One sign-in serves the whole class, since hashing a password is slow on purpose.</summary>
    public Task<Browser> AdminAsync() => _admin ??= BrowserAsync("admin", AdminPassword);

    public async Task<Browser> BrowserAsync(string user, string password)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/admin/auth/login");
        var response = await client.PostAsync("/admin/auth/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user,
            ["Password"] = password,
            ["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value,
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return new Browser(client);
    }

    /// <summary>Signs in a new user who may use only these routes, such as <c>GET /admin/products</c>.</summary>
    public async Task<Browser> LimitedAsync(params string[] routes)
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        using (var scope = Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            var permission = await services.GetRequiredService<PermissionAdminService>().CreateAsync(AccessSnapshot.System, new PermissionInput
            {
                Name = name,
                Slug = name,
                Routes = routes.Select(r => r.Split(' ')).Select(r => new RouteInput { Methods = r[0], Pattern = r[1] }).ToList(),
            });
            var role = await services.GetRequiredService<RoleAdminService>().CreateAsync(AccessSnapshot.System, new RoleInput { Name = name, Slug = name, PermissionIds = { permission.Id } });
            await services.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
            {
                UserName = name, DisplayName = name, Password = "Limited#12345", RoleIds = { role.Id },
            });
        }

        return await BrowserAsync(name, "Limited#12345");
    }

    public async Task<TResult> ShopAsync<TResult>(Func<ShopDbContext, Task<TResult>> run)
    {
        using var scope = Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<ShopDbContext>());
    }

    /// <summary>Empties the lab and adds these rows.</summary>
    public async Task<List<Item>> LabAsync(params Item[] items)
    {
        using var scope = Services.CreateScope();
        var lab = scope.ServiceProvider.GetRequiredService<LabDbContext>();
        await lab.Database.EnsureDeletedAsync();
        await lab.Database.EnsureCreatedAsync();
        foreach (var item in items)
        {
            lab.Items.Add(item);
            await lab.SaveChangesAsync(); // one by one, so the ids follow the order
        }

        return items.ToList();
    }

    public async Task<TResult> InLabAsync<TResult>(Func<LabDbContext, Task<TResult>> run)
    {
        using var scope = Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<LabDbContext>());
    }

    public async Task<List<Item>> ItemsAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LabDbContext>().Items.AsNoTracking().OrderBy(i => i.Id).ToListAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        // Skipped tests still make their factory, without a server to clean.
        if (DatabaseServer is { } server && Servers.ConnectionString(Variable) is not null)
        {
            // Without the services of the application, which are missing when it failed to start.
            await using (var shop = new ShopDbContext(Options<ShopDbContext>(server, "shop")))
            {
                await shop.Database.EnsureDeletedAsync();
            }

            await using var lab = new LabDbContext(Options<LabDbContext>(server, "lab"));
            await lab.Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>The shop and the lab on PostgreSQL.</summary>
public sealed class PostgresShopFactory : ShopFactory
{
    protected override string? DatabaseServer => "postgres";

    protected override string Variable => "SA_TEST_POSTGRES";
}

#if !NO_MYSQL_ORACLE
/// <summary>The shop and the lab on MySQL.</summary>
public sealed class MySqlShopFactory : ShopFactory
{
    protected override string? DatabaseServer => "mysql";

    protected override string Variable => "SA_TEST_MYSQL";
}
#endif

internal sealed class TestEnvironment(string folder) : IHostEnvironment
{
    public string ApplicationName { get; set; } = "Sample.Panel";

    public string EnvironmentName { get; set; } = "Development";

    public string ContentRootPath { get; set; } = folder;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>The application also answers below /shop, as behind a proxy that adds a path.</summary>
internal sealed class BelowShop : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UsePathBase("/shop");
        next(app);
    };
}

/// <summary>A signed-in admin, who opens lists and changes them as the script of the page does.</summary>
public sealed class Browser(HttpClient client)
{
    public HttpClient Client => client;

    public async Task<ListPage> ListAsync(string url)
    {
        var response = await client.GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} answered {(int)response.StatusCode}: {html[..Math.Min(html.Length, 600)]}");
        return new ListPage(html);
    }

    /// <summary>Opens the list for its token, then posts.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string list, string path, params (string Key, string Value)[] values)
    {
        var token = (await ListAsync(list)).Token;
        return await PostWithTokenAsync(list.Split('?')[0] + path, token, values);
    }

    public async Task<FormView> FormAsync(string url)
    {
        var response = await client.GetAsync(url);
        return new FormView(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Opens the form for its token, then sends it as the browser does, with files.</summary>
    public async Task<(HttpStatusCode Status, string? Location, FormView Page)> SendAsync(
        string url, IEnumerable<(string Key, string Value)> values, params (string Name, string File, byte[] Content)[] files)
    {
        var token = (await FormAsync(url)).Token;
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        foreach (var (key, value) in values)
        {
            content.Add(new StringContent(value), key);
        }

        foreach (var (name, file, bytes) in files)
        {
            content.Add(new ByteArrayContent(bytes), name, file);
        }

        var response = await client.PostAsync(url, content);
        return (response.StatusCode, response.Headers.Location?.OriginalString, new FormView(response.StatusCode, await response.Content.ReadAsStringAsync()));
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> PostWithTokenAsync(string url, string token, params (string Key, string Value)[] values)
    {
        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(values.Append(("__RequestVerificationToken", token)).Select(v => KeyValuePair.Create(v.Item1, v.Item2))),
            Headers = { { "Accept", "application/json" }, { "X-Requested-With", "XMLHttpRequest" } },
        });
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }
}

/// <summary>A form page, and what a test sends from it.</summary>
public sealed partial class FormView(HttpStatusCode status, string html)
{
    public HttpStatusCode Status => status;

    public string Html => html;

    public string Token => WebUtility.HtmlDecode(TokenPattern().Match(html).Groups[1].Value);

    /// <summary>The problems below the inputs.</summary>
    public List<string> Problems => ProblemPattern().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();

    /// <summary>The value of the input with this name, or null.</summary>
    public string? Value(string name)
    {
        var input = Regex.Match(html, $"<input [^>]*name=\"{Regex.Escape(WebUtility.HtmlEncode(name))}\"[^>]*>");
        return input.Success ? WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value) : null;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<div class=\"invalid-feedback d-block\">(.*?)</div>")]
    private static partial Regex ProblemPattern();
}

/// <summary>The markup of a list, and what a test looks for in it.</summary>
public sealed partial class ListPage(string html)
{
    public string Html => html;

    public string Token => WebUtility.HtmlDecode(TokenPattern().Match(html).Groups[1].Value);

    public List<string> Keys => RowPattern().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();

    /// <summary>The cells of a column as text, one for each row.</summary>
    public List<string> Column(string key) => Cells(key).Select(c => WebUtility.HtmlDecode(TagPattern().Replace(TemplatePattern().Replace(c, ""), "")).Trim()).ToList();

    public List<string> Cells(string key) => Regex.Matches(html, $"<td data-column=\"{Regex.Escape(key)}\"[^>]*>(.*?)</td>\\s*(?=<td|</tr>)", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();

    public List<string> Headings => HeadingPattern().Matches(html[..html.IndexOf("</thead>", StringComparison.Ordinal)])
        .Select(m => WebUtility.HtmlDecode(TagPattern().Replace(m.Groups[1].Value, "")).Split('\n')[0].Trim()).ToList();

    [GeneratedRegex("data-token=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("<tr data-id=\"([^\"]+)\"")]
    private static partial Regex RowPattern();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex("<template>.*?</template>", RegexOptions.Singleline)]
    private static partial Regex TemplatePattern();

    [GeneratedRegex("<th[^>]*>\\s*(.*?)\\s*</th>", RegexOptions.Singleline)]
    private static partial Regex HeadingPattern();
}
