using System.Collections;

namespace KeelMatrix.IcapResMod;

/// <summary>A single protocol field, preserving its name and value.</summary>
/// <param name="Name">The field name.</param>
/// <param name="Value">The field value.</param>
public readonly record struct IcapHeader(string Name, string Value);

/// <summary>An immutable ordered set of protocol fields. Repeated fields retain their wire order.</summary>
public sealed class IcapHeaders : IReadOnlyList<IcapHeader>
{
    private readonly IcapHeader[] fields;

    /// <summary>An empty collection of fields.</summary>
    public static IcapHeaders Empty { get; } = new([]);

    /// <summary>Copies the supplied fields in enumeration order.</summary>
    public IcapHeaders(IEnumerable<IcapHeader> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        this.fields = fields.ToArray();
    }

    /// <inheritdoc />
    public int Count => fields.Length;

    /// <inheritdoc />
    public IcapHeader this[int index] => fields[index];

    /// <summary>Returns the values for a name in order, using ordinal case-insensitive matching.</summary>
    public IEnumerable<string> GetValues(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return fields.Where(field => string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase))
                     .Select(field => field.Value);
    }

    /// <inheritdoc />
    public IEnumerator<IcapHeader> GetEnumerator() => ((IEnumerable<IcapHeader>)fields).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => fields.GetEnumerator();
}
