namespace CodeBac.Infrastructure.ContentManagement;

/// <summary>
/// Resolves registered content types (canonical names and aliases) to their <see cref="IContentTypeDescriptor"/>.
/// </summary>
public interface IContentTypeRegistry
{
    IReadOnlyCollection<string> RegisteredCanonicalTypes { get; }

    IContentTypeDescriptor Resolve(string? type);

    bool TryResolve(string? type, out IContentTypeDescriptor? descriptor);
}

public sealed class ContentTypeRegistry : IContentTypeRegistry
{
    private readonly Dictionary<string, IContentTypeDescriptor> _byKey;
    private readonly IReadOnlyList<string> _canonicalTypes;

    public ContentTypeRegistry(IEnumerable<IContentTypeDescriptor> descriptors)
    {
        var byKey = new Dictionary<string, IContentTypeDescriptor>(StringComparer.OrdinalIgnoreCase);
        var canonical = new List<string>();

        foreach (var descriptor in descriptors)
        {
            ArgumentNullException.ThrowIfNull(descriptor);
            var key = descriptor.CanonicalType.Trim();
            if (string.IsNullOrEmpty(key))
            {
                throw new InvalidOperationException("Descriptor CanonicalType must not be empty.");
            }

            if (!byKey.TryAdd(key, descriptor))
            {
                throw new InvalidOperationException($"Duplicate content type key '{key}'.");
            }

            canonical.Add(key);

            foreach (var alias in descriptor.Aliases)
            {
                var normalizedAlias = alias?.Trim();
                if (string.IsNullOrEmpty(normalizedAlias))
                {
                    continue;
                }

                if (!byKey.TryAdd(normalizedAlias, descriptor))
                {
                    throw new InvalidOperationException($"Duplicate content type alias '{normalizedAlias}'.");
                }
            }
        }

        _byKey = byKey;
        _canonicalTypes = canonical;
    }

    public IReadOnlyCollection<string> RegisteredCanonicalTypes => _canonicalTypes;

    public IContentTypeDescriptor Resolve(string? type)
    {
        if (TryResolve(type, out var descriptor) && descriptor is not null)
        {
            return descriptor;
        }

        var supported = string.Join(", ", _canonicalTypes);
        throw SnapshotValidator.Fail(
            "type",
            $"Unsupported content type '{type}'. Supported types: {supported}.");
    }

    public bool TryResolve(string? type, out IContentTypeDescriptor? descriptor)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            descriptor = null;
            return false;
        }

        return _byKey.TryGetValue(type.Trim(), out descriptor);
    }
}

