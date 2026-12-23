using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace SuperAdmin.Panel.Internal;

/// <summary>Choices that are fixed, or loaded for each request.</summary>
internal sealed class OptionList
{
    private readonly IReadOnlyList<PanelOption>? _fixed;
    private readonly Func<PanelContext, IQueryable<PanelOption>>? _query;

    private OptionList(IReadOnlyList<PanelOption>? options, Func<PanelContext, IQueryable<PanelOption>>? query)
    {
        _fixed = options;
        _query = query;
    }

    public static OptionList Of(Func<PanelContext, IQueryable<PanelOption>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new OptionList(null, query);
    }

    public static OptionList Of<TValue>((TValue Value, string Label)[] options) =>
        new(options.Select(o => new PanelOption(o.Value, o.Label)).ToList(), null);

    /// <summary>The values of an enum, or Yes and No for a bool. Null for a type without a short list of values.</summary>
    public static OptionList? Of(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(bool) ? new OptionList(new PanelOption[] { new(true, "Yes"), new(false, "No") }, null)
            : type.IsEnum ? new OptionList(Enum.GetValues(type).Cast<Enum>().Distinct().Select(e => new PanelOption(e, ValueText.LabelOf(e))).ToList(), null)
            : null;
    }

    public async Task<IReadOnlyList<PanelOption>> LoadAsync(PanelContext context)
    {
        if (_fixed is not null)
        {
            return _fixed;
        }

        // Loaded once for a request, however many inputs and cells use it.
        if (context.Http.Items.TryGetValue(this, out var known))
        {
            return (IReadOnlyList<PanelOption>)known!;
        }

        var query = _query!(context);
        IReadOnlyList<PanelOption> options = query.Provider is IAsyncQueryProvider ? await query.ToListAsync(context.Cancelled) : query.ToList();
        context.Http.Items[this] = options;
        return options;
    }
}
