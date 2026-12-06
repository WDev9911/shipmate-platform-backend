using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShipMate.Application.Ai;

/// <summary>JSON conventions for everything exchanged with the AI: snake_case names and snake_case enum values.</summary>
public static class AiJson
{
    public static JsonNamingPolicy NamingPolicy { get; } = JsonNamingPolicy.SnakeCaseLower;

    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = NamingPolicy,
        Converters = { new JsonStringEnumConverter(NamingPolicy, allowIntegerValues: false) }
    };

    /// <summary>
    /// For writing a prompt only: letters and symbols go as they are written. The default turns every accented letter,
    /// and characters such as &lt; or +, into a numeric escape code, which a small model reads and writes back with mistakes.
    /// "Unsafe" means unsafe to paste into a web page; this only ever goes to the AI provider.
    /// Complexity scoring does not use it: when it did, the model scored differently and often answered without accents.
    /// </summary>
    public static JsonSerializerOptions PromptOptions { get; } = new(Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
