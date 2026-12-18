using System.Text.Json;

namespace Hil.Core;

/// <summary>
/// One guard for every native JSON import (project, sequences, scenario, topology, bus capture).
/// A file that is not JSON, is truncated or has a wrong field type must be reported as an
/// InvalidDataException without an inner exception: the desktop error boundary shows that as a
/// Message Viewer line, whereas a raw JsonException used to escape it and close the workbench.
/// </summary>
public static class JsonImport
{
    public static T? Deserialize<T>(string json, JsonSerializerOptions? options, string what)
    {
        ArgumentNullException.ThrowIfNull(json);
        try { return JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException ex) { throw NotValid(what, ex); }
    }

    public static T? Deserialize<T>(JsonElement element, JsonSerializerOptions? options, string what)
    {
        try { return element.Deserialize<T>(options); }
        catch (JsonException ex) { throw NotValid(what, ex); }
    }

    public static JsonDocument Parse(string json, string what)
    {
        ArgumentNullException.ThrowIfNull(json);
        try { return JsonDocument.Parse(json); }
        catch (JsonException ex) { throw NotValid(what, ex); }
    }

    static InvalidDataException NotValid(string what, JsonException ex)
    {
        string where = ex.Path is { Length: > 0 } path ? $" at {path}" : "";
        string line = ex.LineNumber is long n ? $" (line {n + 1})" : "";
        string kind = json(ex) ? "is not valid JSON or is truncated" : "has a missing or wrongly typed field";
        return new InvalidDataException($"{what} {kind}{where}{line}. The file was not loaded.");
        static bool json(JsonException e) => e.InnerException is JsonException || e.GetType() != typeof(JsonException);
    }
}
