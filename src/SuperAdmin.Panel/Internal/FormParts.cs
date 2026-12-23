using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

internal static class RelatedRows
{
    /// <summary>A menu shows at most this many rows of another entity.</summary>
    public const int Most = 1000;
}

/// <summary>The menu of a BelongsTo item: the rows of the other entity, by the key that the foreign key refers to.</summary>
internal sealed class RelatedPart<T, TRelated> : IRelatedPart<T>
    where T : class
    where TRelated : class
{
    private readonly IProperty _key;
    private readonly IProperty _principal;
    private readonly Expression<Func<TRelated, string?>> _label;

    public RelatedPart(INavigation navigation, Expression<Func<TRelated, string?>> label, IProperty key)
    {
        _key = key;
        _principal = navigation.ForeignKey.PrincipalKey.Properties[0];
        _label = label ?? throw new ArgumentNullException(nameof(label));
        if (_principal.PropertyInfo is null)
        {
            throw new InvalidOperationException($"BelongsTo(\"{navigation.Name}\") needs a key of {typeof(TRelated).Name} with a property.");
        }
    }

    public bool IsRequired => !_key.IsNullable;

    public Task<IReadOnlyList<PanelOption>> OptionsAsync(FormRequest request) => request.OptionsAsync(this, async () =>
    {
        var row = Expression.Parameter(typeof(TRelated), "row");
        var pair = Expression.Lambda<Func<TRelated, KeyValuePair<object?, string?>>>(
            Expression.New(
                typeof(KeyValuePair<object?, string?>).GetConstructor(new[] { typeof(object), typeof(string) })!,
                Expression.Convert(Expression.Property(row, _principal.PropertyInfo!), typeof(object)),
                Rebind.Body(_label, row)),
            row);
        var pairs = await request.Database.Set<TRelated>().AsNoTracking().OrderBy(_label).Take(RelatedRows.Most).Select(pair).ToListAsync(request.Context.Cancelled);
        return (IReadOnlyList<PanelOption>)pairs.Select(p => new PanelOption(ValueText.Write(p.Key), p.Value ?? ValueText.Write(p.Key))).ToList();
    });

    public IReadOnlyList<string> Chosen(T row) => _key.PropertyInfo!.GetValue(row) is { } value ? new[] { ValueText.Write(value) } : Array.Empty<string>();

    public async Task<bool> SetAsync(T row, IReadOnlyList<string> keys, FormRequest request)
    {
        if (keys.Count == 0)
        {
            if (!_key.IsNullable)
            {
                return false;
            }

            _key.PropertyInfo!.SetValue(row, null);
            return true;
        }

        if (!ValueText.TryParse(_principal.ClrType, keys[0], out var value, out _) || value is null)
        {
            return false;
        }

        var parameter = Expression.Parameter(typeof(TRelated), "row");
        var match = Expression.Lambda<Func<TRelated, bool>>(
            Expression.Equal(Expression.Property(parameter, _principal.PropertyInfo!), Conditions.Value(value, _principal.ClrType)), parameter);
        if (!await request.Database.Set<TRelated>().AnyAsync(match, request.Context.Cancelled))
        {
            return false;
        }

        _key.PropertyInfo!.SetValue(row, value);
        return true;
    }
}

/// <summary>The checkboxes of a BelongsToMany item: the rows of the other entity, by their primary keys.</summary>
internal sealed class ManyPart<T, TRelated> : IRelatedPart<T>
    where T : class
    where TRelated : class
{
    private readonly ISkipNavigation _navigation;
    private readonly PropertyInfo _member;
    private readonly Expression<Func<TRelated, string?>> _label;
    private readonly Func<TRelated, string?> _text;
    private readonly RowKeys<TRelated> _keys;

    public ManyPart(ISkipNavigation navigation, PropertyInfo member, Expression<Func<TRelated, string?>> label)
    {
        _navigation = navigation;
        _member = member;
        _label = label ?? throw new ArgumentNullException(nameof(label));
        _text = label.Compile();
        _keys = new RowKeys<TRelated>(navigation.TargetEntityType);
        if (!_keys.Exist)
        {
            throw new InvalidOperationException($"BelongsToMany(\"{member.Name}\") needs a primary key of {typeof(TRelated).Name} with properties.");
        }
    }

    public bool IsRequired => false;

    public Task<IReadOnlyList<PanelOption>> OptionsAsync(FormRequest request) => request.OptionsAsync(this, async () =>
    {
        var rows = await request.Database.Set<TRelated>().AsNoTracking().OrderBy(_label).Take(RelatedRows.Most).ToListAsync(request.Context.Cancelled);
        return (IReadOnlyList<PanelOption>)rows.Select(r => new PanelOption(_keys.Of(r), _text(r) ?? _keys.Of(r))).ToList();
    });

    public IReadOnlyList<string> Chosen(T row) =>
        (_member.GetValue(row) as IEnumerable<TRelated>)?.Select(_keys.Of).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    public async Task<bool> SetAsync(T row, IReadOnlyList<string> keys, FormRequest request)
    {
        var found = new List<TRelated>();
        if (keys.Count > 0)
        {
            if (_keys.Match(keys) is not { } match)
            {
                return false;
            }

            found = await request.Database.Set<TRelated>().Where(match).ToListAsync(request.Context.Cancelled);
            if (found.Count != keys.Count)
            {
                return false;
            }
        }

        var collection = (ICollection<TRelated>)_navigation.GetCollectionAccessor()!.GetOrCreate(row, forMaterialization: false);
        var wanted = found.ToDictionary(_keys.Of);
        foreach (var gone in collection.Where(r => !wanted.ContainsKey(_keys.Of(r))).ToList())
        {
            collection.Remove(gone);
        }

        var have = collection.Select(_keys.Of).ToHashSet();
        foreach (var (key, related) in wanted)
        {
            if (!have.Contains(key))
            {
                collection.Add(related);
            }
        }

        return true;
    }
}

internal enum NestedKind
{
    HasMany,
    Rows,
    Embeds,
}

/// <summary>The rows of a HasMany or Rows item, as a table with buttons to add and remove rows, or the inputs of an Embeds item.</summary>
internal sealed partial class NestedPart<T, TChild> : INestedPart<T>
    where T : class
    where TChild : class
{
    private const int MostRows = 200;
    private const string NewToken = "__row__";

    private readonly NestedKind _kind;
    private readonly PropertyInfo _member;
    private readonly IEntityType? _entity;
    private readonly INavigation? _navigation;
    private readonly FormEngine<TChild> _engine;
    private readonly RowKeys<TChild>? _keys;

    public NestedPart(NestedKind kind, PropertyInfo member, IEntityType? entity, INavigation? navigation, Form<TChild> form)
    {
        _kind = kind;
        _member = member;
        _entity = entity;
        _navigation = navigation;
        _engine = new FormEngine<TChild>(form);
        _keys = kind == NestedKind.HasMany ? new RowKeys<TChild>(entity!) : null;
    }

    public void Check()
    {
        _engine.Form.Check();
        if (_engine.Form.Items.Count == 0)
        {
            throw new InvalidOperationException($"\"{_member.Name}\" needs at least one input for its rows.");
        }

        if (typeof(TChild).GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException($"{typeof(TChild).Name} needs a constructor without parameters, so the form can add rows.");
        }

        if (_keys is { Exist: false })
        {
            throw new InvalidOperationException($"HasMany(\"{_member.Name}\") needs a primary key of {typeof(TChild).Name} with properties.");
        }
    }

    public async Task<string> HtmlAsync(T row, FormRequest request, string name)
    {
        var html = new StringBuilder();
        if (_kind == NestedKind.Embeds)
        {
            var child = _member.GetValue(row) as TChild ?? Activator.CreateInstance<TChild>();
            html.Append("<div class=\"sa-embeds\">").Append(await _engine.HtmlAsync(child, request, name + ".")).Append("</div>");
            return html.ToString();
        }

        var rows = new List<(string Token, TChild Child, string? Key)>();
        if (request.Posted is not null)
        {
            foreach (var token in Tokens(request, name) ?? new List<string>())
            {
                rows.Add((token, Activator.CreateInstance<TChild>(), request.Value(name + "[" + token + "]._key")));
            }
        }
        else if (_member.GetValue(row) is IEnumerable<TChild> children)
        {
            var i = 0;
            foreach (var child in children)
            {
                rows.Add(("r" + i++, child, _keys?.Of(child)));
            }
        }

        var columns = _engine.Columns.ToList();
        html.Append("<div class=\"sa-rows\" data-sa-list><div class=\"table-responsive\"><table class=\"table table-sm align-middle mb-2\"><thead><tr>");
        foreach (var column in columns)
        {
            html.Append("<th scope=\"col\">").Append(ValueText.Encode(column.Label))
                .Append(column.IsRequired ? " <span class=\"text-danger\" aria-hidden=\"true\">*</span>" : "").Append("</th>");
        }

        html.Append("<th scope=\"col\" class=\"sa-rows-remove\"><span class=\"visually-hidden\">Remove</span></th></tr></thead><tbody data-sa-items>");
        foreach (var (token, child, key) in rows)
        {
            await RowAsync(html, child, request, name, token, key);
        }

        html.Append("</tbody></table></div><template>");
        var blank = new FormRequest(request.Context, request.Database, null, true, request.FilesUrl);
        var fresh = Activator.CreateInstance<TChild>();
        _engine.ApplyDefaults(fresh);
        await RowAsync(html, fresh, blank, name, NewToken, null);
        html.Append("</template><button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-item-add><i class=\"icon-plus\"></i> Add a row</button></div>");
        return html.ToString();
    }

    private async Task RowAsync(StringBuilder html, TChild child, FormRequest request, string name, string token, string? key)
    {
        var prefix = name + "[" + token + "].";
        html.Append("<tr data-sa-item>");
        var hidden = await _engine.CellsAsync(html, child, request, prefix);
        html.Append("<td class=\"sa-rows-remove\">").Append(hidden)
            .Append("<input type=\"hidden\" name=\"").Append(ValueText.Encode(name)).Append(".index\" value=\"").Append(token).Append("\" />");
        if (key is not null)
        {
            html.Append("<input type=\"hidden\" name=\"").Append(ValueText.Encode(prefix)).Append("_key\" value=\"").Append(ValueText.Encode(key)).Append("\" />");
        }

        html.Append("<button type=\"button\" class=\"btn btn-sm btn-outline-danger\" data-sa-item-remove aria-label=\"Remove the row\"><i class=\"icon-trash\"></i></button></td></tr>");
    }

    public async Task BindAsync(T row, FormRequest request, string name)
    {
        if (_kind == NestedKind.Embeds)
        {
            var child = _member.GetValue(row) as TChild ?? Activator.CreateInstance<TChild>();
            await _engine.ReadAsync(child, request, name + ".");
            _member.SetValue(row, child);
            MarkChanged(row, request);
            return;
        }

        if (Tokens(request, name) is not { } tokens)
        {
            request.Problem(name, $"A form takes at most {MostRows} rows here.");
            return;
        }

        if (_kind == NestedKind.Rows)
        {
            var list = new List<TChild>(tokens.Count);
            foreach (var token in tokens)
            {
                var child = Activator.CreateInstance<TChild>();
                await _engine.ReadAsync(child, request, name + "[" + token + "].");
                list.Add(child);
            }

            _member.SetValue(row, list);
            MarkChanged(row, request);
            return;
        }

        var collection = (ICollection<TChild>)_navigation!.GetCollectionAccessor()!.GetOrCreate(row, forMaterialization: false);
        var existing = collection.ToList();
        var kept = new HashSet<TChild>(ReferenceEqualityComparer.Instance);
        foreach (var token in tokens)
        {
            TChild? child = null;
            if (request.Value(name + "[" + token + "]._key") is { } key)
            {
                child = existing.FirstOrDefault(c => _keys!.Of(c) == key);
                if (child is null)
                {
                    request.Problem(name, "A row of this table was deleted meanwhile. Load the page again.");
                    continue;
                }
            }

            var isNew = child is null;
            child ??= Activator.CreateInstance<TChild>();
            await _engine.ReadAsync(child, request, name + "[" + token + "].");
            if (isNew)
            {
                collection.Add(child);
            }

            kept.Add(child);
        }

        foreach (var gone in existing.Where(c => !kept.Contains(c)))
        {
            collection.Remove(gone);
            request.Database.Remove(gone);
        }
    }

    /// <summary>A value that EF Core keeps as JSON or with a converter is compared by reference, so the change must be named.</summary>
    private void MarkChanged(T row, FormRequest request)
    {
        var entry = request.Database.Entry(row);
        if (entry.State != EntityState.Detached && entry.Metadata.FindProperty(_member.Name) is not null)
        {
            entry.Property(_member.Name).IsModified = true;
        }
    }

    /// <summary>The rows that the request sent, in their order, or null for too many.</summary>
    private static List<string>? Tokens(FormRequest request, string name)
    {
        var tokens = request.Values(name + ".index").Where(t => TokenPattern().IsMatch(t)).Distinct().ToList();
        return tokens.Count > MostRows ? null : tokens;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex TokenPattern();
}
