using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Molo.Store;

// Reads JSON the way Qt's QJsonValue does on Linux: a value of the wrong kind
// is the default, never an error.
static class Json {
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Text(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    public static int Int(JsonNode? node, int fallback = 0) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double d) ? (int)Math.Round(d) : fallback;

    public static bool Bool(JsonNode? node, bool fallback = false) =>
        node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : fallback;

    public static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray a ? a.Select(e => e as JsonObject ?? new JsonObject()) : [];
}
