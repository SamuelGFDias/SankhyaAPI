using System.Globalization;
using System.Text.Json;

namespace SankhyaAPI.Client.Utils;

/// <summary>
/// Leitura do JSON do Sankhya, que devolve objeto quando há um item e lista quando há vários, e números como texto.
/// </summary>
internal static class SankhyaJson
{
    public static bool TryGetPath(JsonElement element, out JsonElement value, params string[] path)
    {
        value = element;
        foreach (string name in path)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value))
            {
                value = default;
                return false;
            }
        }

        return value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    }

    /// <summary>Itens de um nó que pode ser objeto (um só) ou lista.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement node) =>
        node.ValueKind switch
        {
            JsonValueKind.Array => node.EnumerateArray(),
            JsonValueKind.Object => new[] { node },
            _ => Array.Empty<JsonElement>()
        };

    /// <summary>Valor como texto (string, número ou booleano), ou <c>null</c>.</summary>
    public static string? Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Object when value.TryGetProperty("$", out JsonElement inner) => inner.ToString(),
            _ => null
        };
    }

    public static long? Long(JsonElement element, string name) =>
        long.TryParse(Text(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;

    public static JsonDocument Build(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return JsonDocument.Parse(buffer.ToArray());
    }
}

/// <summary>
/// Valores no formato das telas do Sankhya (datas <c>dd/MM/yyyy</c>, número com ponto, booleano <c>S</c>/<c>N</c>).
/// </summary>
internal static class SankhyaValues
{
    public static string Format(object? value) =>
        value switch
        {
            null => "",
            string s => s,
            bool b => b ? "S" : "N",
            DateOnly d => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            DateTime dt => dt.TimeOfDay == TimeSpan.Zero
                               ? dt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                               : dt.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture),
            DateTimeOffset dto => Format(dto.DateTime),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
}
