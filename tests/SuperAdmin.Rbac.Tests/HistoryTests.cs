using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.History;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Tests;

/// <summary>A small DbContext of a host, with what a rollback has to handle: a join table, a composite key, a TPH table and a cascade.</summary>
public sealed class LibraryDb(DbContextOptions<LibraryDb> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Loan> Loans => Set<Loan>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Book>().HasMany(b => b.Tags).WithMany(t => t.Books);
        model.Entity<Book>().HasQueryFilter(b => !b.IsHidden);
        model.Entity<Novel>();
        model.Entity<Loan>().HasKey(l => new { l.Member, l.Day });
    }
}

public class Book
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public decimal Price { get; set; }
    public DateTime Published { get; set; }
    public Shelf Shelf { get; set; }
    public bool IsHidden { get; set; }
    public string? ApiToken { get; set; }
    public byte[]? Cover { get; set; }
    public List<Tag> Tags { get; set; } = new();
    public List<Review> Reviews { get; set; } = new();
}

public sealed class Novel : Book
{
    public string? Hero { get; set; }
}

public enum Shelf
{
    Front,
    Back,
}

public sealed class Tag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Book> Books { get; set; } = new();
}

public sealed class Review
{
    public int Id { get; set; }
    public int BookId { get; set; }
    public string Text { get; set; } = "";
}

public sealed class Loan
{
    public string Member { get; set; } = "";
    public DateOnly Day { get; set; }
    public string? Note { get; set; }
}

public sealed class HistoryTests
{
    private sealed class Desk : IAsyncDisposable
    {
        private readonly string _library = Path.Combine(Path.GetTempPath(), $"sa-library-{Guid.NewGuid():N}.db");

        private Desk(Action<SuperAdminOptions>? configure, ISuperAdminEvents? events)
        {
            T = new TestServices(configure, s =>
            {
                s.AddDbContext<LibraryDb>(o => o.UseSqlite($"Data Source={_library}"));
                if (events is not null)
                {
                    s.AddSingleton(events);
                }
            });
        }

        public TestServices T { get; }
        public AccessSnapshot Admin { get; private set; } = null!;
        public IChangeHistory Recorder => T.Provider.GetRequiredService<IChangeHistory>();
        public ChangeHistoryService History => T.Provider.CreateScope().ServiceProvider.GetRequiredService<ChangeHistoryService>();
        public UserAdminService Users => T.Provider.CreateScope().ServiceProvider.GetRequiredService<UserAdminService>();
        public RoleAdminService Roles => T.Provider.CreateScope().ServiceProvider.GetRequiredService<RoleAdminService>();

        public static async Task<Desk> OpenAsync(Action<SuperAdminOptions>? configure = null, ISuperAdminEvents? events = null)
        {
            var d = new Desk(configure, events);
            await d.T.InitializeAsync();
            await d.T.SeedEditorAsync();
            d.Admin = (await d.T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(1))!;
            await using var db = d.Library();
            await db.Database.EnsureCreatedAsync();
            return d;
        }

        public LibraryDb Library() => T.Provider.CreateScope().ServiceProvider.GetRequiredService<LibraryDb>();

        public Task<SuperAdminDbContext> OwnAsync() => T.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();

        /// <summary>Runs like one request of the administrator, and returns its changes in order.</summary>
        public async Task<IReadOnlyList<SaChange>> RequestAsync(Func<Task> work)
        {
            var last = (await History.ListAsync(new ChangeFilter())).Items.FirstOrDefault()?.Id ?? 0;
            await using (Recorder.Begin(Admin, "/admin/test"))
            {
                await work();
            }

            await using var db = await OwnAsync();
            return await db.Changes.AsNoTracking().Where(c => c.Id > last).OrderBy(c => c.Id).ToListAsync();
        }

        public Task<IReadOnlyList<SaChange>> SaveAsync(Func<LibraryDb, Task> change) => RequestAsync(async () =>
        {
            await using var db = Library();
            Recorder.Track(db);
            await change(db);
            await Recorder.IncludeDependentsAsync(db);
            await db.SaveChangesAsync();
        });

        public async ValueTask DisposeAsync()
        {
            await T.DisposeAsync();
            try
            {
                File.Delete(_library);
            }
            catch (IOException)
            {
            }
        }
    }

    private static JsonObject Json(string? values) => JsonNode.Parse(values!)!.AsObject();

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<SuperAdminValidationException>(action)).Message;

    private static async Task<UserInput> InputAsync(Desk d, int id)
    {
        var user = (await d.Users.GetAsync(id))!;
        return new UserInput
        {
            UserName = user.UserName, DisplayName = user.DisplayName, Email = user.Email, IsActive = user.IsActive,
            RoleIds = user.Roles.Select(r => r.RoleId).ToList(), PermissionIds = user.Permissions.Select(p => p.PermissionId).ToList(),
        };
    }

    private static async Task<int> EditorAsync(Desk d)
    {
        await using var db = await d.OwnAsync();
        return (await db.Users.SingleAsync(u => u.UserName == "ed")).Id;
    }

    [Fact]
    public async Task A_request_is_one_batch_with_the_values_before_and_after_and_no_secret()
    {
        await using var d = await Desk.OpenAsync();
        await using (var db = await d.OwnAsync())
        {
            Assert.False(await db.Changes.AnyAsync()); // the seed and code outside of a request leave nothing
        }

        var id = await EditorAsync(d);
        var changes = await d.RequestAsync(async () =>
        {
            var input = await InputAsync(d, id);
            (input.DisplayName, input.Password) = ("Edward", "Another#12345");
            input.RoleIds.Clear();
            await d.Users.UpdateAsync(d.Admin, id, input);
        });

        Assert.Equal(new[] { "updated", "relation" }, changes.Select(c => c.Action));
        Assert.Single(changes.Select(c => c.Batch).Distinct());
        Assert.All(changes, c => Assert.Equal(("admin", "/admin/test", id.ToString()), (c.UserName, c.Path, c.SubjectId)));
        var (before, after) = (Json(changes[0].OldValues), Json(changes[0].NewValues));
        Assert.Equal(new[] { "DisplayName", "PasswordHash" }, after.Select(v => v.Key).Order());
        Assert.Equal(("Ed", "Edward"), ((string)before["DisplayName"]!, (string)after["DisplayName"]!));
        Assert.Equal(Secrets.Mask, (string)before["PasswordHash"]!);
        Assert.Equal(Secrets.Mask, (string)after["PasswordHash"]!);
        Assert.NotNull(changes[1].OldValues);
        Assert.Null(changes[1].NewValues);

        // Saving the same again changes nothing.
        Assert.Empty(await d.RequestAsync(async () => await d.Users.UpdateAsync(d.Admin, id, await InputAsync(d, id))));
    }

    [Fact]
    public async Task One_change_or_the_whole_request_comes_back()
    {
        var events = new RecordingEvents();
        await using var d = await Desk.OpenAsync(events: events);
        var id = await EditorAsync(d);
        var changes = await d.RequestAsync(async () =>
        {
            var input = await InputAsync(d, id);
            input.DisplayName = "Edward";
            input.RoleIds.Clear();
            await d.Users.UpdateAsync(d.Admin, id, input);
        });
        var access = d.T.Provider.GetRequiredService<IAccessService>();
        Assert.Empty((await access.GetSnapshotAsync(id))!.PermissionSlugs);

        var result = await d.History.RollBackAsync(d.Admin, changes[0].Id);
        Assert.True(result.Done);
        var user = (await d.Users.GetAsync(id))!;
        Assert.Equal("Ed", user.DisplayName);
        Assert.Empty(user.Roles);

        result = await d.History.RollBackAsync(d.Admin, changes[0].Id, wholeRequest: true);
        Assert.True(result.Done);
        Assert.Single((await d.Users.GetAsync(id))!.Roles);
        Assert.Contains("posts.edit", (await access.GetSnapshotAsync(id))!.PermissionSlugs.ToList()); // at once, without a stale cache
        Assert.Contains("already rolled back", await RefusedAsync(() => d.History.RollBackAsync(d.Admin, changes[0].Id)));
        Assert.Contains(events.Events.OfType<UserChangedEvent>(), e => e.Actor.UserId == 1 && e.UserId == id);

        // The rollback is a change too, and can be rolled back.
        var newest = (await d.History.ListAsync(new ChangeFilter { Action = "updated" })).Items[0];
        Assert.Equal(changes[0].Id, newest.RollbackOf);
        await d.History.RollBackAsync(d.Admin, newest.Id);
        Assert.Equal("Edward", (await d.Users.GetAsync(id))!.DisplayName);
    }

    [Fact]
    public async Task Newer_values_are_overwritten_only_after_a_confirmation()
    {
        await using var d = await Desk.OpenAsync();
        var id = await EditorAsync(d);
        async Task<SaChange> NameAsync(string name) => (await d.RequestAsync(async () =>
        {
            var input = await InputAsync(d, id);
            input.DisplayName = name;
            await d.Users.UpdateAsync(d.Admin, id, input);
        })).Single();

        var first = await NameAsync("One");
        await NameAsync("Two");
        var result = await d.History.RollBackAsync(d.Admin, first.Id);
        Assert.False(result.Done);
        Assert.Equal(("DisplayName", "Two"), (Assert.Single(result.Conflicts).Field, result.Conflicts[0].Current));
        Assert.Equal("Two", (await d.Users.GetAsync(id))!.DisplayName);
        Assert.Null((await d.History.GetAsync(first.Id))!.RolledBackAt);

        Assert.True((await d.History.RollBackAsync(d.Admin, first.Id, confirmed: true)).Done);
        Assert.Equal("Ed", (await d.Users.GetAsync(id))!.DisplayName);
    }

    [Fact]
    public async Task A_deleted_user_comes_back_with_the_links_and_a_random_password()
    {
        await using var d = await Desk.OpenAsync();
        var id = await EditorAsync(d);
        var changes = await d.RequestAsync(() => d.Users.DeleteAsync(d.Admin, id));
        Assert.Equal("deleted", changes[^1].Action);

        var result = await d.History.RollBackAsync(d.Admin, changes[^1].Id, wholeRequest: true);
        Assert.Contains(result.Notes, n => n.Contains("random password"));
        var user = (await d.Users.GetAsync(id))!;
        Assert.Equal("ed", user.UserName);
        Assert.Equal("editor", Assert.Single(user.Roles).Role!.Slug);
        Assert.Equal(PasswordVerificationResult.Failed, d.T.Provider.GetRequiredService<IPasswordHasher<SaUser>>().VerifyHashedPassword(user, user.PasswordHash, "Editor#12345"));
        Assert.NotEqual("", user.SecurityStamp);
    }

    [Fact]
    public async Task A_deleted_role_comes_back_with_its_users_and_permissions()
    {
        await using var d = await Desk.OpenAsync();
        var id = await EditorAsync(d);
        var role = (await d.Users.GetAsync(id))!.Roles[0].RoleId;
        var changes = await d.RequestAsync(async () =>
        {
            var input = await InputAsync(d, id);
            input.RoleIds.Clear();
            await d.Users.UpdateAsync(d.Admin, id, input);
            await d.Roles.DeleteAsync(d.Admin, role);
        });
        await d.History.RollBackAsync(d.Admin, changes[0].Id, wholeRequest: true);
        Assert.Contains("posts.list", (await d.T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(id))!.PermissionSlugs.ToList());
    }

    [Fact]
    public async Task What_the_users_page_refuses_a_rollback_refuses_too()
    {
        await using var d = await Desk.OpenAsync();
        int super;
        await using (var db = await d.OwnAsync())
        {
            super = await db.Roles.Where(r => r.IsSuperAdmin).Select(r => r.Id).FirstAsync();
        }

        // The second administrator was created, and is the one who rolls back now.
        var created = await d.RequestAsync(() => d.Users.CreateAsync(d.Admin, new UserInput { UserName = "two", DisplayName = "Two", Password = "Second#12345", RoleIds = { super } }));
        var two = int.Parse(created[0].SubjectId);
        var second = (await d.T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(two))!;
        Assert.Contains("your own account", await RefusedAsync(() => d.History.RollBackAsync(second, created[0].Id)));
        Assert.Contains("your own super administrator role", await RefusedAsync(() => d.History.RollBackAsync(second, created.Single(c => c.Action == "relation").Id)));
        Assert.True((await d.T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(two))!.IsSuperAdmin);
        Assert.Null((await d.History.GetAsync(created[0].Id))!.RolledBackAt);

        var editor = (await d.T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(await EditorAsync(d)))!;
        Assert.Equal("Only administrators open this page.", await RefusedAsync(() => d.History.RollBackAsync(editor, created[0].Id)));

        Assert.True((await d.History.RollBackAsync(d.Admin, created[0].Id, wholeRequest: true)).Done);
        Assert.Null(await d.Users.GetAsync(two));
        Assert.Contains("no longer exists", await RefusedAsync(async () =>
            await d.History.RollBackAsync(d.Admin, (await d.History.ListAsync(new ChangeFilter { Action = "relation" })).Items[0].Id)));
    }

    [Fact]
    public async Task The_panels_settings_come_back_too()
    {
        await using var d = await Desk.OpenAsync();
        var settings = d.T.Provider.GetRequiredService<IPanelSettings>();
        var before = (await settings.GetAsync()).Title;
        var changes = await d.RequestAsync(() => settings.SaveAsync(d.Admin, new PanelSettingsInput { Title = "Acme" }));
        Assert.Equal("Acme", (await settings.GetAsync()).Title);
        await d.History.RollBackAsync(d.Admin, Assert.Single(changes).Id);
        Assert.Equal(before, (await settings.GetAsync()).Title);
    }

    [Fact]
    public async Task Rows_of_the_applications_own_context_come_back()
    {
        await using var d = await Desk.OpenAsync();
        var published = new DateTime(2024, 2, 29, 13, 14, 15, 678).AddTicks(1234);
        var created = await d.SaveAsync(db =>
        {
            db.Add(new Novel
            {
                Title = "বই", Price = 12.50m, Published = published, Shelf = Shelf.Back, ApiToken = "s3cret", Hero = "Ada",
                Tags = { new Tag { Name = "new" }, new Tag { Name = "good" } }, Reviews = { new Review { Text = "Nice" } },
            });
            return Task.CompletedTask;
        });
        Assert.Equal(new[] { "created", "created", "created", "created", "relation" }, created.Select(c => c.Action));
        Assert.DoesNotContain("s3cret", string.Concat(created.Select(c => c.NewValues)));
        var book = created.Single(c => c.SubjectType == "Books" && c.Action == "created");
        Assert.Equal(created[^1].SubjectId, book.SubjectId);

        // A hidden row, a changed enum, and a deleted parent with its cascade.
        await d.SaveAsync(async db => (await db.Books.SingleAsync()).IsHidden = true);
        var deleted = await d.SaveAsync(async db => db.Remove(await db.Books.IgnoreQueryFilters().SingleAsync()));
        Assert.Contains(deleted, c => c.SubjectType == "Reviews" && c.Action == "deleted");
        await using (var db = d.Library())
        {
            Assert.False(await db.Reviews.AnyAsync());
        }

        var result = await d.History.RollBackAsync(d.Admin, deleted[0].Id, wholeRequest: true);
        Assert.Contains(result.Notes, n => n.Contains("ApiToken"));
        await using (var db = d.Library())
        {
            var back = Assert.IsType<Novel>(await db.Books.IgnoreQueryFilters().Include(b => b.Tags).Include(b => b.Reviews).SingleAsync());
            Assert.Equal((int.Parse(book.SubjectId), "বই", 12.50m, published, Shelf.Back, true, "Ada"), (back.Id, back.Title, back.Price, back.Published, back.Shelf, back.IsHidden, back.Hero));
            Assert.Null(back.ApiToken);
            Assert.Equal(new[] { "good", "new" }, back.Tags.Select(t => t.Name).Order());
            Assert.Equal("Nice", Assert.Single(back.Reviews).Text);
        }

        // Undoing the creation removes what was created with it.
        await d.History.RollBackAsync(d.Admin, created[0].Id, wholeRequest: true, confirmed: true);
        await using (var db = d.Library())
        {
            Assert.False(await db.Books.IgnoreQueryFilters().AnyAsync() || await db.Tags.AnyAsync() || await db.Reviews.AnyAsync());
        }
    }

    [Fact]
    public async Task Links_and_composite_keys_come_back()
    {
        await using var d = await Desk.OpenAsync();
        await d.SaveAsync(db =>
        {
            db.Add(new Book { Title = "A", Tags = { new Tag { Name = "x" }, new Tag { Name = "y" } } });
            db.Add(new Loan { Member = "a,b\"", Day = new DateOnly(2026, 1, 2), Note = "first" });
            return Task.CompletedTask;
        });
        var links = Assert.Single(await d.SaveAsync(async db =>
        {
            var book = await db.Books.Include(b => b.Tags).SingleAsync();
            book.Tags.RemoveAll(t => t.Name == "x");
            book.Tags.Add(new Tag { Name = "z" });
        }), c => c.Action == "relation");
        Assert.Equal("Books", links.SubjectType);
        Assert.Contains("x", (await d.History.GetLinkNamesAsync(links)).Values);
        await d.History.RollBackAsync(d.Admin, links.Id);
        await using (var db = d.Library())
        {
            Assert.Equal(new[] { "x", "y" }, (await db.Books.Include(b => b.Tags).SingleAsync()).Tags.Select(t => t.Name).Order());
        }

        var loan = Assert.Single(await d.SaveAsync(async db => db.Remove(await db.Loans.SingleAsync())));
        await d.History.RollBackAsync(d.Admin, loan.Id);
        await using (var db = d.Library())
        {
            var back = await db.Loans.SingleAsync();
            Assert.Equal(("a,b\"", new DateOnly(2026, 1, 2), "first"), (back.Member, back.Day, back.Note));
        }
    }

    [Fact]
    public async Task A_rollback_that_the_database_refuses_changes_nothing()
    {
        await using var d = await Desk.OpenAsync();
        await d.SaveAsync(db =>
        {
            db.Add(new Book { Title = "A", Reviews = { new Review { Text = "1" } } });
            return Task.CompletedTask;
        });
        var review = Assert.Single(await d.SaveAsync(async db => db.Remove(await db.Reviews.SingleAsync())));
        await d.SaveAsync(async db => db.Remove(await db.Books.SingleAsync()));
        Assert.StartsWith("Nothing was rolled back. The database refused", await RefusedAsync(() => d.History.RollBackAsync(d.Admin, review.Id)));
        Assert.Null((await d.History.GetAsync(review.Id))!.RolledBackAt);
    }

    [Fact]
    public async Task Only_what_is_asked_for_is_recorded()
    {
        await using var d = await Desk.OpenAsync(o => o.History.Except.Add("Tag"));
        Assert.Empty(await d.SaveAsync(db =>
        {
            db.Add(new Tag { Name = "x" });
            return Task.CompletedTask;
        }));

        // Outside of a request, and a save that fails.
        await using (var db = d.Library())
        {
            d.Recorder.Track(db);
            db.Add(new Book { Title = "A" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, (await d.History.GetStatsAsync()).Entries);
        Assert.Empty(await d.RequestAsync(async () =>
        {
            await using var db = d.Library();
            d.Recorder.Track(db);
            db.Add(new Review { BookId = 99, Text = "no book" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }));

        await using var off = await Desk.OpenAsync(o => o.History.Enabled = false);
        Assert.Empty(await off.SaveAsync(db =>
        {
            db.Add(new Book { Title = "A" });
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task Requests_at_the_same_time_keep_their_changes_apart()
    {
        await using var d = await Desk.OpenAsync();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using (d.Recorder.Begin(d.Admin, "/r" + i))
            {
                await using var db = d.Library();
                d.Recorder.Track(db);
                db.AddRange(new Book { Title = "a" + i }, new Book { Title = "b" + i });
                await db.SaveChangesAsync();
            }
        }));
        await using var own = await d.OwnAsync();
        var all = await own.Changes.AsNoTracking().ToListAsync();
        Assert.Equal(12, all.Count);
        Assert.All(all.GroupBy(c => c.Batch), g => Assert.Equal(2, g.Count()));
        Assert.All(all, c => Assert.EndsWith(c.Path![2..], (string)Json(c.NewValues)["Title"]!));
        Assert.False(d.Recorder.IsRecording);
    }

    [Fact]
    public async Task Old_entries_are_deleted_only_on_request()
    {
        await using var d = await Desk.OpenAsync();
        await d.SaveAsync(db =>
        {
            db.AddRange(new Tag { Name = "x" }, new Tag { Name = "y" });
            return Task.CompletedTask;
        });
        await using (var db = await d.OwnAsync())
        {
            var first = await db.Changes.OrderBy(c => c.Id).FirstAsync();
            first.CreatedAt = DateTime.UtcNow.AddDays(-40);
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, await d.History.PruneAsync(60));
        Assert.Equal(1, await d.History.PruneAsync(30));
        Assert.Equal(1, (await d.History.GetStatsAsync()).Entries);
    }

    [Fact]
    public async Task The_pages_list_and_roll_back_for_administrators_only()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        await client.PostAsync("/admin/auth/setting", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = "<b>Boss</b>",
            ["__RequestVerificationToken"] = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/setting")),
        }));

        var list = await client.GetStringAsync("/admin/auth/history?User=ADM&Action=updated");
        Assert.Contains("Users #1", list);
        var id = System.Text.RegularExpressions.Regex.Match(list, "/admin/auth/history/details/(\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
        var url = "/admin/auth/history/details/" + id;
        var detail = await client.GetStringAsync(url);
        Assert.Contains("&lt;b&gt;Boss&lt;/b&gt;", detail);
        Assert.DoesNotContain("<b>Boss", detail);
        Assert.Contains("href=\"/admin/auth/users/details/1\"", detail);
        Assert.Contains("data-manual-page=\"auth/history/details/{id}\"", detail);
        Assert.Contains("There are no changes here.", await client.GetStringAsync("/admin/auth/history?Action=file"));
        Assert.Equal("Roles", SuperAdmin.Rbac.UI.Pages.Auth.History.ChangeText.LinksOf(new SaChange { SubjectType = "sa_users", Relation = "sa_user_roles:UserId" }));
        Assert.Equal("Users", SuperAdmin.Rbac.UI.Pages.Auth.History.ChangeText.LinksOf(new SaChange { SubjectType = "sa_roles", Relation = "sa_user_roles:RoleId" }));
        Assert.Equal("BookTag", SuperAdmin.Rbac.UI.Pages.Auth.History.ChangeText.LinksOf(new SaChange { SubjectType = "Books", Relation = "BookTag" }));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/auth/history/details/999")).StatusCode);

        var editor = await app.LoginAsync("editor", "Editor#12345");
        Assert.Equal(HttpStatusCode.Redirect, (await editor.GetAsync(url)).StatusCode);

        async Task<string> RollBackAsync(params (string, string)[] fields)
        {
            var response = await client.PostAsync(url, new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", SampleAppFactory.Token(detail))).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
            return response.StatusCode == HttpStatusCode.Redirect ? await client.GetStringAsync(url) : await response.Content.ReadAsStringAsync();
        }

        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            (await db.Users.SingleAsync(u => u.Id == 1)).DisplayName = "Newer";
            await db.SaveChangesAsync();
        }

        Assert.Contains("data-history-conflicts", await RollBackAsync(("scope", "entry")));
        Assert.Contains("Rolled back.", await RollBackAsync(("scope", "entry"), ("confirmed", "true")));
        Assert.Contains("already rolled back", await RollBackAsync(("scope", "entry")));
        Assert.Contains("Rollback of #" + id, await client.GetStringAsync("/admin/auth/history"));
    }
}

[Collection("Console")]
public sealed class TrackingCommandTests
{
    private static async Task<(string Output, int Code)> RunAsync(IServiceProvider services, params string[] args)
    {
        var output = new StringWriter();
        var (originalOut, originalError, code) = (Console.Out, Console.Error, Environment.ExitCode);
        Console.SetOut(output);
        Console.SetError(output);
        Environment.ExitCode = 0;
        try
        {
            Assert.True(await SuperAdminCommands.RunAsync(services, args.Prepend("superadmin").ToArray(), CancellationToken.None, null));
            return (output.ToString(), Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = code;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Switches_are_shown_and_changed()
    {
        await using var t = new TestServices();
        var (output, code) = await RunAsync(t.Provider, "hierarchy");
        Assert.True(code == 0, output);
        Assert.Matches("User hierarchy +on", output);
        Assert.Matches("Top user +admin", output);
        Assert.Matches("Inherit list rows +off", (await RunAsync(t.Provider, "hierarchy", "--rows", "off")).Output);
        Assert.Matches("User hierarchy +off", (await RunAsync(t.Provider, "hierarchy", "--disable")).Output);
        Assert.Equal(1, (await RunAsync(t.Provider, "hierarchy", "--rows", "maybe")).Code);
        Assert.Equal(1, (await RunAsync(t.Provider, "hierarchy", "--enable", "--disable")).Code);

        Assert.Matches("Application's pages +hide", (await RunAsync(t.Provider, "manual")).Output);
        output = (await RunAsync(t.Provider, "manual", "--project", "show", "--language", "both")).Output;
        Assert.Matches("Application's pages +show", output);
        Assert.Matches("Language +both", output);
        Assert.Matches("All manuals +hide", (await RunAsync(t.Provider, "manual", "hide")).Output);
        Assert.Equal(1, (await RunAsync(t.Provider, "manual", "maybe")).Code);

        Assert.Matches("Recording +on", (await RunAsync(t.Provider, "history")).Output);
        Assert.Contains("0 history entries deleted", (await RunAsync(t.Provider, "history", "--prune", "30", "--force")).Output);
        Assert.Equal(1, (await RunAsync(t.Provider, "history", "--prune")).Code);
    }

    [Fact]
    public async Task Secrets_in_old_log_entries_are_masked_once()
    {
        await using var t = new TestServices();
        await t.InitializeAsync();
        var factory = t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            void Add(string path, string? input, string? query = null) =>
                db.OperationLogs.Add(new SaOperationLog { Method = "POST", Path = path, Input = input, QueryString = query, CreatedAt = DateTime.UtcNow });
            Add("/a", """{"name":"Ann","password":"hunter2"}""");
            Add("/b", """{"password":"cut-off""");
            Add("/c", """{"name":"Bob"}""", "?page=2&api_token=abc");
            Add("/admin/auth/two-factor", """{"code":"123456"}""");
            Add("/d", """{"code":"BD","password":"***"}""");
            await db.SaveChangesAsync();
        }

        Assert.Contains("4 operation log entries hold a secret", (await RunAsync(t.Provider, "redact-log", "--dry-run")).Output);
        Assert.Contains("4 operation log entries masked", (await RunAsync(t.Provider, "redact-log")).Output);
        Assert.Contains("0 operation log entries masked", (await RunAsync(t.Provider, "redact-log")).Output);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var all = await db.OperationLogs.OrderBy(l => l.Id).ToListAsync();
            Assert.DoesNotContain(all, l => (l.Input + l.QueryString) is var s && (s.Contains("hunter2") || s.Contains("cut-off") || s.Contains("abc") || s.Contains("123456")));
            Assert.Contains("Ann", all[0].Input);
            Assert.Equal("?page=2&api_token=" + Secrets.Mask, all[2].QueryString);
            Assert.Contains("BD", all[4].Input);
        }
    }
}
