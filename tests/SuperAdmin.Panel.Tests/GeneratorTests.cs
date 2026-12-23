using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sample.Panel;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Tests;

/// <summary>
/// "superadmin make-resource" and "make-form". The files in Generated/ are what the commands write for the sample shop: the test project
/// compiles them, a test checks that the commands still write the same, and the app below mounts them. Set SA_UPDATE_FIXTURES=1 to write them anew.
/// </summary>
public sealed class GeneratorTests : IClassFixture<GeneratedShopFactory>
{
    private const string Namespace = "SuperAdmin.Panel.Tests.Generated";

    private readonly GeneratedShopFactory _app;

    public GeneratorTests(GeneratedShopFactory app) => _app = app;

    [Theory]
    [InlineData(typeof(Product))]
    [InlineData(typeof(Category))]
    [InlineData(typeof(Variant))]
    [InlineData(typeof(Sample.Panel.Price))]
    [InlineData(typeof(Campaign))]
    public void The_resource_of_an_entity_is_the_one_in_Generated(Type entity)
    {
        using var scope = _app.Services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<ShopDbContext>().Model.FindEntityType(entity)!;
        var (code, _) = ResourceWriter.Write(model, typeof(ShopDbContext), Namespace, entity.Name + "Resource");
        Fixture(entity.Name + "Resource.cs", code);
    }

    [Fact]
    public async Task The_form_page_is_the_one_in_Generated()
    {
        var (output, _) = await RunAsync("make-form", "ImportPrices", "--namespace", Namespace, "--print");
        Fixture("ImportPricesPage.cs", output);
    }

    [Fact]
    public async Task The_generated_resources_work_in_the_panel()
    {
        var browser = await _app.AdminAsync();
        var product = await _app.ShopAsync(db => db.Products.Where(p => p.Name == "Small book 1").Select(p => p.Id).SingleAsync());

        var list = await browser.ListAsync("/admin/gen/products");
        Assert.Contains("Small book 1", list.Html);
        Assert.Contains("data-sa-order", list.Html);
        var detail = await browser.Client.GetStringAsync($"/admin/gen/products/{product}");
        Assert.Contains("SA-1001", detail);
        Assert.Contains("SA-1001-R", detail);
        var form = await browser.FormAsync($"/admin/gen/products/{product}/edit");
        Assert.Equal(HttpStatusCode.OK, form.Status);
        Assert.Equal("Small book 1", form.Value("Name"));

        // The categories are a tree, with a menu of the tree in the form.
        var tree = await browser.Client.GetStringAsync("/admin/gen/categories");
        Assert.Contains("data-sa-tree", tree);
        Assert.Contains("Novels", tree);
        Assert.Contains("None (at the top)", (await browser.FormAsync("/admin/gen/categories/create")).Html);

        foreach (var url in new[] { "/admin/gen/variants", "/admin/gen/prices", "/admin/gen/campaigns", "/admin/gen/variants/create", "/admin/gen/campaigns/create", "/admin/import-prices" })
        {
            var response = await browser.Client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} answered {(int)response.StatusCode}");
        }

        // A new variant with the menu of products.
        var sent = await browser.SendAsync("/admin/gen/variants/create", new[] { ("ProductId", product.ToString()), ("Sku", "GEN-1"), ("Stock", "3") });
        Assert.Equal(HttpStatusCode.SeeOther, sent.Status);
        Assert.True(await _app.ShopAsync(db => db.Variants.AnyAsync(v => v.Sku == "GEN-1" && v.ProductId == product)));
    }

    [Fact]
    public async Task Make_resource_writes_a_file_and_says_how_to_add_it()
    {
        var folder = Directory.CreateTempSubdirectory("sa-make-").FullName;
        try
        {
            var file = Path.Combine(folder, "Admin", "TagResource.cs");
            var (output, _) = await RunAsync("make-resource", "tag", "--output", file, "--namespace", "Shop.Admin");
            Assert.Contains("wrote", output);
            Assert.Contains("panel.Resource<TagResource>(\"tags\", \"Tags\")", output);
            var code = await File.ReadAllTextAsync(file);
            Assert.Contains("namespace Shop.Admin;", code);
            Assert.Contains("public sealed class TagResource : Resource<Tag, ShopDbContext>", code);

            // It doesn't overwrite a file without --force.
            var again = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync("make-resource", "Tag", "--output", file));
            Assert.Contains("--force", again.Message);
            await RunAsync("make-resource", "Tag", "--output", file, "--force", "--namespace", "Other");
            Assert.Contains("namespace Other;", await File.ReadAllTextAsync(file));

            // The sample has a resource for products already.
            var (product, _) = await RunAsync("make-resource", "Product", "--output", Path.Combine(folder, "P.cs"));
            Assert.Contains("already: ProductResource at /products", product);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(new[] { "make-resource" }, "Name the entity")]
    [InlineData(new[] { "make-resource", "Unicorn", "--print" }, "No DbContext of the application has an entity named Unicorn. Its entities: ")]
    [InlineData(new[] { "make-resource", "Item", "--context", "Nothing", "--print" }, "no DbContext named Nothing")]
    [InlineData(new[] { "make-resource", "Product", "--namespace", "1x", "--print" }, "isn't a namespace")]
    [InlineData(new[] { "make-form", "import-prices", "--print" }, "isn't the name of a class")]
    [InlineData(new[] { "make-form" }, "Name the form")]
    public async Task Mistakes_are_explained(string[] args, string message)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(args));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task An_entity_of_another_DbContext_is_found_too()
    {
        var (code, _) = await RunAsync("make-resource", "Item", "--context", "LabDbContext", "--print");
        Assert.Contains("public sealed class ItemResource : Resource<Item, LabDbContext>", code);
    }

    private async Task<(string Output, string Error)> RunAsync(params string[] args)
    {
        var command = _app.Services.GetServices<ISuperAdminCommand>().Single(c => c.Name == args[0]);
        var (output, error) = (new StringWriter(), new StringWriter());
        await command.RunAsync(new SuperAdminCommandContext(_app.Services, args.Skip(1).ToList(), output: output, error: error), CancellationToken.None);
        return (output.ToString(), error.ToString());
    }

    private static void Fixture(string name, string code, [CallerFilePath] string here = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(here)!, "Generated", name);
        if (Environment.GetEnvironmentVariable("SA_UPDATE_FIXTURES") == "1")
        {
            File.WriteAllText(path, code);
        }

        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings(), code.ReplaceLineEndings());
    }
}

/// <summary>The sample shop with the resources and the form page that the commands wrote, beside the shop's own.</summary>
public sealed class GeneratedShopFactory : ShopFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSuperAdminPanel(panel => panel
            .Resource<Generated.ProductResource>("gen/products")
            .Resource<Generated.CategoryResource>("gen/categories")
            .Resource<Generated.VariantResource>("gen/variants")
            .Resource<Generated.PriceResource>("gen/prices")
            .Resource<Generated.CampaignResource>("gen/campaigns")
            .FormPage("import-prices", "Import prices", Generated.ImportPricesPage.Create())));
    }
}
