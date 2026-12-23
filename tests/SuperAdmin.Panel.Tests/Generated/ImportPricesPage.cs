using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>The values of the form page "Import prices". Add a property for each input.</summary>
public sealed class ImportPrices
{
    public string Subject { get; set; } = "";

    public string? Message { get; set; }
}

/// <summary>
/// A form page that saves no row: it hands the values to your code, for example to send a message or start a job.
/// Written by "superadmin make-form ImportPrices". See https://super-admin.org/dotnet/pages-and-widgets.
/// </summary>
public static class ImportPricesPage
{
    public static FormPage<ImportPrices> Create() => new()
    {
        Description = "Fill in the form and press Submit.",
        Form = form =>
        {
            form.Text(i => i.Subject).Required();
            form.Textarea(i => i.Message);
        },
        Handle = (context, values) =>
        {
            // Do the work here. Get services with context.Get<T>(). Throw PanelRefusedException to show the admin a problem.
            return Task.FromResult<string?>($"Received \"{values.Subject}\".");
        },
    };
}
