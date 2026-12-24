using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Data;

namespace SuperAdmin.Rbac.Hierarchy;

/// <summary>The place of every user in the hierarchy.</summary>
internal sealed class UserTree
{
    private readonly Dictionary<int, int?> _parents;
    private readonly ILookup<int, int> _children;

    public UserTree(IReadOnlyList<(int Id, int? ParentId)> users)
    {
        Ids = users.Select(u => u.Id).ToList();
        _parents = users.ToDictionary(u => u.Id, u => u.ParentId);
        _children = users.Where(u => u.ParentId is not null).ToLookup(u => u.ParentId!.Value, u => u.Id);
    }

    public IReadOnlyList<int> Ids { get; }

    public static async Task<UserTree> LoadAsync(SuperAdminDbContext db, CancellationToken ct)
    {
        var rows = await db.Users.AsNoTracking().OrderBy(u => u.Id).Select(u => new { u.Id, u.ParentId }).ToListAsync(ct);
        return new UserTree(rows.Select(r => (r.Id, r.ParentId)).ToList());
    }

    public bool Has(int id) => _parents.ContainsKey(id);

    public int? ParentOf(int id) => _parents.GetValueOrDefault(id);

    /// <summary>The configured user when it has no parent, else the first user without one. Null without any user.</summary>
    public int? Root(int configured)
    {
        if (_parents.TryGetValue(configured, out var parent) && parent is null)
        {
            return configured;
        }

        return Ids.Where(id => _parents[id] is null).Select(id => (int?)id).FirstOrDefault();
    }

    /// <summary>The users below, at any depth. A circle in the data ends the search.</summary>
    public IReadOnlyList<int> Below(int id)
    {
        var found = new List<int>();
        var seen = new HashSet<int> { id };
        var queue = new Queue<int>(_children[id]);
        while (queue.TryDequeue(out var user))
        {
            if (seen.Add(user))
            {
                found.Add(user);
                foreach (var child in _children[user])
                {
                    queue.Enqueue(child);
                }
            }
        }

        return found;
    }

    /// <summary>Every user in the order of the tree, with the depth. A user whose parent is missing shows at the top.</summary>
    public IReadOnlyList<(int Id, int Depth)> InOrder()
    {
        var rows = new List<(int, int)>();
        var seen = new HashSet<int>();
        foreach (var top in Ids.Where(id => _parents[id] is not int parent || !Has(parent)).Concat(Ids))
        {
            var stack = new Stack<(int Id, int Depth)>();
            stack.Push((top, 0));
            while (stack.TryPop(out var next))
            {
                if (!seen.Add(next.Id))
                {
                    continue;
                }

                rows.Add(next);
                foreach (var child in _children[next.Id].Reverse())
                {
                    stack.Push((child, next.Depth + 1));
                }
            }
        }

        return rows;
    }
}
