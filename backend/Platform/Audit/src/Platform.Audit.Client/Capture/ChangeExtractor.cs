using System.Globalization;
using Audit.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Platform.Audit.Client.Capture;

/// <summary>
/// Reads the change tracker of a context that is about to save and builds one <see cref="ExtractedChange"/> per audited
/// aggregate that changed (docs/plans/AUDIT-PLAN.md §5):
/// <list type="bullet">
/// <item>Created: every audited property with its new value. Deleted: every audited property with its old value.
/// Updated: only the properties whose value really changed (compared as recorded, so setting the same value is no change).</item>
/// <item>Owned types are flattened into the owner (<c>ShippingAddress.City</c>); complex types too (<c>Email</c>).</item>
/// <item>Child entities are folded into the aggregate's entry: <c>Roles</c> old = id (removed) / new = id (added), and
/// <c>Roles[id].Property</c> for their values. A change of only a child still records the aggregate as Updated.</item>
/// <item>Values are the stored (provider) values as invariant strings: a <c>CustomerId</c> is its GUID, an enum its name,
/// a date ISO 8601. Values longer than <see cref="MaxValueLength"/> are cut.</item>
/// </list>
/// An aggregate whose recorded values did not change produces nothing. Stateless; one instance serves every context.
/// </summary>
public sealed class ChangeExtractor
{
    public const int MaxValueLength = 2000;
    public const int MaxLabelLength = 300;
    private const char Ellipsis = '…';
    private const string KeySeparator = "/";

    /// <summary>The changes of <paramref name="context"/>'s tracked audited aggregates. Detects changes first (when enabled).</summary>
    /// <exception cref="InvalidOperationException">The model breaks an audit rule (see <c>AuditModel</c>), or a key is still temporary.</exception>
    public IReadOnlyList<ExtractedChange> Extract(DbContext context)
    {
        var model = AuditModel.For(context.Model);
        if (model.IsEmpty)
        {
            return [];
        }

        // Entries() runs DetectChanges when automatic detection is on.
        var tracked = new List<(AuditNode Node, EntityEntry Entry)>();
        var index = new Dictionary<(AuditNode, string), EntityEntry>();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (model.Find(entry.Metadata) is not { } node)
            {
                continue;
            }

            tracked.Add((node, entry));

            // A replaced owned instance leaves a Deleted and an Added entry with one key: the live one wins as parent.
            var key = (node, KeyOf(entry, node.KeyProperties, node));
            if (!index.TryGetValue(key, out var existing) || existing.State == EntityState.Deleted)
            {
                index[key] = entry;
            }
        }

        var aggregates = new Dictionary<(AuditNode Root, string Id), Aggregate>();
        // Roots first, so an entry lists the aggregate's own properties before those of its parts.
        foreach (var (node, entry) in tracked.OrderBy(t => t.Node.IsRoot ? 0 : 1))
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (Locate(node, entry, index) is not { } location)
            {
                continue;
            }

            if (!aggregates.TryGetValue((node.Root, location.RootId), out var aggregate))
            {
                aggregate = new Aggregate(node.Root, location.RootId);
                aggregates.Add((node.Root, location.RootId), aggregate);
            }

            aggregate.Add(node, entry, location.Prefix, location.Membership);
        }

        var changes = new List<ExtractedChange>();
        foreach (var aggregate in aggregates.Values)
        {
            // The root's own values are part of the comparison even when only a child changed (they then cancel out).
            var root = index.GetValueOrDefault((aggregate.Root, aggregate.Id));
            if (root is not null && root.State is EntityState.Unchanged)
            {
                aggregate.Add(aggregate.Root, root, string.Empty, membership: null);
            }

            var recorded = aggregate.Changes();
            if (recorded.Count == 0)
            {
                continue;
            }

            var operation = root?.State switch
            {
                EntityState.Added => AuditOperations.Created,
                EntityState.Deleted => AuditOperations.Deleted,
                _ => AuditOperations.Updated,
            };

            changes.Add(new ExtractedChange(aggregate.Root.RootName, aggregate.Id, Label(aggregate.Root, root), operation, recorded));
        }

        return changes;
    }

    /// <summary>A stored value as an invariant string (null stays null), cut to <see cref="MaxValueLength"/>.</summary>
    internal static string? Format(IProperty property, object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is Enum)
        {
            return Cut(value.ToString(), MaxValueLength);
        }

        var converter = property.GetTypeMapping().Converter ?? property.GetValueConverter();
        var stored = converter is null ? value : converter.ConvertToProvider(value);
        var text = stored switch
        {
            null => null,
            string s => s,
            DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            Guid g => g.ToString("D"),
            byte[] bytes => Convert.ToBase64String(bytes),
            Enum e => e.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => stored.ToString(),
        };
        return Cut(text, MaxValueLength);
    }

    internal static string? Cut(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), Ellipsis.ToString());

    private static string? Label(AuditNode root, EntityEntry? entry)
    {
        if (root.Label is null || entry is null)
        {
            return null;
        }

        var property = entry.Property(root.Label);
        return Cut(Format(root.Label, entry.State == EntityState.Deleted ? property.OriginalValue : property.CurrentValue), MaxLabelLength);
    }

    // Where an entry sits in its aggregate: the root's id, the path prefix of its values, and (child items) the collection
    // path and item id. Null when its parent is not tracked (it cannot be placed).
    private static Location? Locate(AuditNode node, EntityEntry entry, Dictionary<(AuditNode, string), EntityEntry> index)
    {
        if (node.IsRoot)
        {
            return new Location(KeyOf(entry, node.KeyProperties, node), string.Empty, null);
        }

        var parent = node.Parent!;
        var parentId = KeyOf(entry, node.ParentKey!.Properties, node);
        string rootId;
        string parentPrefix;
        if (parent.IsRoot)
        {
            rootId = parentId;
            parentPrefix = string.Empty;
        }
        else
        {
            if (!index.TryGetValue((parent, parentId), out var parentEntry) || Locate(parent, parentEntry, index) is not { } parentLocation)
            {
                return null;
            }

            rootId = parentLocation.RootId;
            parentPrefix = parentLocation.Prefix;
        }

        var path = parentPrefix + node.Name;
        if (!node.IsCollection)
        {
            return new Location(rootId, path + ".", null);
        }

        var itemId = KeyOf(entry, node.IdentityProperties, node);
        return new Location(rootId, $"{path}[{itemId}].", (path, itemId));
    }

    private static string KeyOf(EntityEntry entry, IReadOnlyList<IProperty> properties, AuditNode node)
    {
        var parts = new string?[properties.Count];
        for (var i = 0; i < properties.Count; i++)
        {
            var property = entry.Property(properties[i]);
            if (property.IsTemporary)
            {
                throw new InvalidOperationException(
                    $"Audit: {node.EntityType.DisplayName()}.{properties[i].Name} still has a temporary value when the change is "
                    + "recorded. Audited entities need keys set in code (GUID ids).");
            }

            parts[i] = Format(properties[i], entry.State == EntityState.Deleted ? property.OriginalValue : property.CurrentValue);
        }

        return string.Join(KeySeparator, parts);
    }

    private static PropertyEntry ValueEntry(EntityEntry entry, AuditValue value)
    {
        if (value.ComplexChain.Count == 0)
        {
            return entry.Property(value.Property);
        }

        var complex = entry.ComplexProperty(value.ComplexChain[0]);
        for (var i = 1; i < value.ComplexChain.Count; i++)
        {
            complex = complex.ComplexProperty(value.ComplexChain[i]);
        }

        return complex.Property(value.Property);
    }

    private sealed record Location(string RootId, string Prefix, (string Path, string ItemId)? Membership);

    // Old and new values of one aggregate, gathered from its root and its changed parts, then compared.
    private sealed class Aggregate(AuditNode root, string id)
    {
        private readonly List<string> _order = [];
        private readonly HashSet<string> _seen = [];
        private readonly Dictionary<string, string?> _old = [];
        private readonly Dictionary<string, string?> _new = [];
        private readonly Dictionary<string, (SortedSet<string> Old, SortedSet<string> New)> _items = [];

        public AuditNode Root { get; } = root;

        public string Id { get; } = id;

        public void Add(AuditNode node, EntityEntry entry, string prefix, (string Path, string ItemId)? membership)
        {
            var hasOld = entry.State != EntityState.Added;
            var hasNew = entry.State != EntityState.Deleted;

            if (membership is { } item)
            {
                // The collection itself comes before its items' values.
                var marker = "\0" + item.Path;
                if (_seen.Add(marker))
                {
                    _order.Add(marker);
                    _items[item.Path] = (new SortedSet<string>(StringComparer.Ordinal), new SortedSet<string>(StringComparer.Ordinal));
                }

                if (hasOld)
                {
                    _items[item.Path].Old.Add(item.ItemId);
                }

                if (hasNew)
                {
                    _items[item.Path].New.Add(item.ItemId);
                }
            }

            foreach (var value in node.Values)
            {
                var path = prefix + value.Path;
                if (_seen.Add(path))
                {
                    _order.Add(path);
                }

                var property = ValueEntry(entry, value);
                if (hasOld)
                {
                    _old[path] = Format(value.Property, property.OriginalValue);
                }

                if (hasNew)
                {
                    _new[path] = Format(value.Property, property.CurrentValue);
                }
            }
        }

        public IReadOnlyList<AuditPropertyChange> Changes()
        {
            var changes = new List<AuditPropertyChange>();
            foreach (var path in _order)
            {
                if (path[0] == '\0')
                {
                    var collection = path[1..];
                    var (oldItems, newItems) = _items[collection];
                    changes.AddRange(oldItems.Where(i => !newItems.Contains(i)).Select(i => new AuditPropertyChange(collection, i, null)));
                    changes.AddRange(newItems.Where(i => !oldItems.Contains(i)).Select(i => new AuditPropertyChange(collection, null, i)));
                    continue;
                }

                var oldValue = _old.GetValueOrDefault(path);
                var newValue = _new.GetValueOrDefault(path);
                if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                {
                    changes.Add(new AuditPropertyChange(path, oldValue, newValue));
                }
            }

            return changes;
        }
    }
}

/// <summary>One audited aggregate that changed in a save: what <see cref="ChangeExtractor"/> found, before the actor and time are added.</summary>
public sealed record ExtractedChange(
    string EntityType, string EntityId, string? EntityLabel, string Operation, IReadOnlyList<AuditPropertyChange> Changes);
