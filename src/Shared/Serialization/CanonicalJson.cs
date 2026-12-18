using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ims.Shared.Serialization;

/// <summary>
/// Minimal canonical JSON value model. Canonical form is:
///  - object keys sorted by ordinal (UTF-16 code unit) order
///  - compact separators, no whitespace
///  - decimal numbers emitted with an explicit fixed scale using invariant culture
///  - strings minimally escaped, non-ASCII emitted as UTF-8, control chars escaped with lowercase \u00xx
///  - UTF-8 without BOM
/// </summary>
public abstract record CanonicalNode
{
    public static CanonicalNode Object(params (string Key, CanonicalNode Value)[] properties) =>
        new CanonicalObject(properties);

    public static CanonicalNode Array(IEnumerable<CanonicalNode> items) => new CanonicalArray(items.ToList());
    public static CanonicalNode String(string? value) => value is null ? CanonicalNull.Instance : new CanonicalString(value);
    public static CanonicalNode Number(decimal value, int scale) => new CanonicalNumber(value.ToString("F" + scale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
    public static CanonicalNode Integer(long value) => new CanonicalInt(value.ToString(CultureInfo.InvariantCulture));
    public static CanonicalNode Bool(bool value) => new CanonicalBool(value);
    public static CanonicalNode Null => CanonicalNull.Instance;

    public byte[] ToUtf8Bytes() => Encoding.UTF8.GetBytes(CanonicalJson.Write(this));

    public string ToJson() => CanonicalJson.Write(this);
}

public sealed record CanonicalObject : CanonicalNode
{
    private readonly SortedDictionary<string, CanonicalNode> _properties;

    public CanonicalObject(IEnumerable<(string Key, CanonicalNode Value)> properties)
    {
        _properties = new SortedDictionary<string, CanonicalNode>(StringComparer.Ordinal);
        foreach (var (key, value) in properties)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("Canonical JSON object keys must be non-empty.", nameof(properties));
            _properties[key] = value;
        }
    }

    public IReadOnlyDictionary<string, CanonicalNode> Properties => _properties;
}

public sealed record CanonicalArray : CanonicalNode
{
    public CanonicalArray(IReadOnlyList<CanonicalNode> items) => Items = items;
    public IReadOnlyList<CanonicalNode> Items { get; }
}

public sealed record CanonicalString : CanonicalNode
{
    public CanonicalString(string value) => Value = value;
    public string Value { get; }
}

public sealed record CanonicalNumber : CanonicalNode
{
    public CanonicalNumber(string literal) => Literal = literal;
    public string Literal { get; }
}

public sealed record CanonicalInt : CanonicalNode
{
    public CanonicalInt(string literal) => Literal = literal;
    public string Literal { get; }
}

public sealed record CanonicalBool : CanonicalNode
{
    public CanonicalBool(bool value) => Value = value;
    public bool Value { get; }
}

public sealed record CanonicalNull : CanonicalNode
{
    public static CanonicalNull Instance { get; } = new();
}

public static class CanonicalJson
{
    public static string Write(CanonicalNode node)
    {
        var sb = new StringBuilder(256);
        WriteNode(sb, node);
        return sb.ToString();
    }

    public static byte[] WriteUtf8(CanonicalNode node) => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(Write(node));

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    private static void WriteNode(StringBuilder sb, CanonicalNode node)
    {
        switch (node)
        {
            case CanonicalObject obj:
                sb.Append('{');
                var first = true;
                foreach (var kv in obj.Properties)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(':');
                    WriteNode(sb, kv.Value);
                }
                sb.Append('}');
                break;
            case CanonicalArray arr:
                sb.Append('[');
                for (var i = 0; i < arr.Items.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteNode(sb, arr.Items[i]);
                }
                sb.Append(']');
                break;
            case CanonicalString s:
                WriteString(sb, s.Value);
                break;
            case CanonicalNumber n:
                sb.Append(n.Literal);
                break;
            case CanonicalInt i:
                sb.Append(i.Literal);
                break;
            case CanonicalBool b:
                sb.Append(b.Value ? "true" : "false");
                break;
            case CanonicalNull:
                sb.Append("null");
                break;
            default:
                throw new InvalidOperationException($"Unsupported canonical node {node.GetType().Name}.");
        }
    }

    private static void WriteString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                    break;
            }
        }
        sb.Append('"');
    }
}
