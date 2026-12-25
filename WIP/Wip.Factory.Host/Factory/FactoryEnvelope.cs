using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wip.Factory.Host.Factory;

// The detached verifier hashes sorted compact UTF-8 JSON, including literal non-ASCII text.
internal static class FactoryEnvelope
{
    internal static void Require(bool condition, string code = "invalid production evidence")
    {
        if (!condition) throw new InvalidDataException(code);
    }

    internal static JsonObject Read(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })!.AsObject();

    internal static JsonObject Obj(object value) => JsonSerializer.SerializeToNode(value)!.AsObject();
    internal static JsonArray Arr(IEnumerable<JsonNode?> nodes) => new(nodes.Select(x => x?.DeepClone()).ToArray());
    internal static string S(this JsonNode? n, string key) => n![key]!.GetValue<string>();
    internal static JsonObject O(this JsonNode? n, string key) => n![key]!.AsObject();
    internal static JsonArray A(this JsonNode? n, string key) => n![key]!.AsArray();
    internal static string[] Strings(this JsonArray a) => a.Select(x => x!.GetValue<string>()).ToArray();
    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string Digest(JsonNode? value) => Hash(Encode(value));

    internal static string Encode(JsonNode? node)
    {
        var b = new StringBuilder();
        void Quoted(string s)
        {
            b.Append('"');
            foreach (char c in s)
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    default:
                        if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            b.Append('"');
        }
        void Write(JsonNode? n)
        {
            bool first = true;
            switch (n)
            {
                case JsonObject o:
                    b.Append('{');
                    foreach (var (key, value) in o.OrderBy(x => x.Key, StringComparer.Ordinal))
                    {
                        if (!first) b.Append(',');
                        first = false;
                        Quoted(key);
                        b.Append(':');
                        Write(value);
                    }
                    b.Append('}');
                    break;
                case JsonArray a:
                    b.Append('[');
                    foreach (var v in a)
                    {
                        if (!first) b.Append(',');
                        first = false;
                        Write(v);
                    }
                    b.Append(']');
                    break;
                case JsonValue v when v.TryGetValue<string>(out var s): Quoted(s); break;
                default: b.Append(n?.ToJsonString() ?? "null"); break;
            }
        }
        Write(node);
        return b.ToString();
    }
}
