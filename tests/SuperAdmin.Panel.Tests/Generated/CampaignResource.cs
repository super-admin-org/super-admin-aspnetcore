using Sample.Panel;
using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>
/// The admin pages of campaigns: the list, the detail page and the form.
/// Written by "superadmin make-resource Campaign". Change it as you like: see https://super-admin.org/dotnet/resources.
/// </summary>
public sealed class CampaignResource : Resource<Campaign, ShopDbContext>
{
    protected override void Grid(Grid<Campaign> grid)
    {
        grid.Column(c => c.Id).Sortable();
        grid.Column(c => c.Name).Sortable().Searchable();
        grid.Column(c => c.Channel).Sortable().Label();
        grid.Column(c => c.Subject).Sortable().Searchable();
        grid.Column(c => c.Text).Sortable().Limit(60).Hide();
        grid.Column(c => c.Color).Sortable();
        grid.Column(c => c.Icon).Sortable();
        grid.Column(c => c.Rating).Sortable();
        grid.Column(c => c.Active).Sortable().Switch();
        grid.Column(c => c.StartsOn).Sortable().Hide();
        grid.Column(c => c.EndsOn).Sortable().Hide();
        grid.Column(c => c.SendAt).Sortable().Hide();
        grid.Column(c => c.Month).Sortable().Hide();
        grid.Column(c => c.Regions).Label().Hide();
        grid.Column(c => c.Keywords).Label().Hide();
        grid.Column(c => c.Links).Label().Hide();
        grid.Column(c => c.OwnerId).Sortable().Hide();

        grid.Filter(filter =>
        {
            filter.Like(c => c.Name);
            filter.In(c => c.Channel);
            filter.Equal(c => c.Active);
            filter.Between(c => c.StartsOn);
            filter.Between(c => c.EndsOn);
        });
    }

    protected override void Show(Show<Campaign> show)
    {
        show.Field(c => c.Id);
        show.Field(c => c.Name);
        show.Field(c => c.Channel).Label();
        show.Field(c => c.Subject);
        show.Field(c => c.Text);
        show.Field(c => c.Color);
        show.Field(c => c.Icon);
        show.Field(c => c.Rating);
        show.Field(c => c.Active);
        show.Field(c => c.StartsOn);
        show.Field(c => c.EndsOn);
        show.Field(c => c.SendAt);
        show.Field(c => c.Month);
        show.Field(c => c.Regions).Label();
        show.Field(c => c.Keywords).Label();
        show.Field(c => c.Links).Label();
        show.Field(c => c.OwnerId);
    }

    protected override void Form(Form<Campaign> form)
    {
        form.Text(c => c.Name);
        form.Select(c => c.Channel);
        form.Text(c => c.Subject);
        form.Textarea(c => c.Text);
        form.Color(c => c.Color);
        form.Text(c => c.Icon);
        form.Number(c => c.Rating);
        form.Switch(c => c.Active);
        form.Date(c => c.StartsOn);
        form.Date(c => c.EndsOn);
        form.Time(c => c.SendAt);
        form.Text(c => c.Month);
        form.Tags(c => c.Regions);
        form.Tags(c => c.Keywords);
        form.Tags(c => c.Links);
        form.Number(c => c.OwnerId);
    }
}
