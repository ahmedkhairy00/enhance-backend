using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enhance.Api.Common;

/// <summary>
/// A request body whose value cannot be read must not skip the endpoint's own validation.
///
/// Every endpoint in this API refuses a bad request through <see cref="FieldErrors"/>, which answers a
/// ValidationProblemDetails naming each field and saying what is wrong with it - that is what a screen maps. A value
/// the framework cannot convert is refused before any of that runs, and the caller gets a bare 400 with no errors and
/// no field named, which a screen cannot use at all. Measured on the deployed pair: a new contract submitted empty
/// answered {"title":"Bad Request","status":400,"traceId":…} and nothing else, because the editor sends propertyId:""
/// and issueDate:"" and those members are a Guid and a DateOnly.
///
/// So a scalar that arrives as a string and does not parse becomes that type's default, and the endpoint's own rules
/// decide whether the default is acceptable. Every Guid and DateOnly on a request record is already required by the
/// endpoint that takes it, so the answer becomes "propertyId is required." instead of silence.
///
/// What it deliberately does not do: accept a JSON object where a scalar belongs, or a string where an array belongs.
/// A body whose shape is wrong is a different refusal, and swallowing it would be worse than the bare 400.
/// </summary>
public sealed class LenientScalarConverter : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(Guid) || typeToConvert == typeof(DateOnly) || typeToConvert == typeof(DateTimeOffset)
        || typeToConvert == typeof(decimal) || typeToConvert == typeof(int) || typeToConvert == typeof(long)
        || typeToConvert == typeof(bool);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterType = typeof(ScalarConverter<>).MakeGenericType(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class ScalarConverter<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    return default!;
                case JsonTokenType.String:
                {
                    var text = reader.GetString();
                    if (string.IsNullOrWhiteSpace(text)) return default!;
                    return TryRead(text.Trim(), out var value) ? value : default!;
                }
                // A number or a boolean is how these members normally arrive, and the framework reads them better
                // than this converter can. Only the string case is lenient; everything else is left as it was.
                case JsonTokenType.Number:
                    return ReadNumber(ref reader, typeToConvert);
                case JsonTokenType.True:
                case JsonTokenType.False:
                    if (typeof(T) == typeof(bool)) return (T)(object)reader.GetBoolean();
                    break;
            }
            throw new JsonException($"A {typeToConvert.Name} cannot be read from {reader.TokenType}.");
        }

        private static T ReadNumber(ref Utf8JsonReader reader, Type typeToConvert)
        {
            if (typeof(T) == typeof(decimal)) return (T)(object)reader.GetDecimal();
            if (typeof(T) == typeof(int)) return (T)(object)reader.GetInt32();
            if (typeof(T) == typeof(long)) return (T)(object)reader.GetInt64();
            throw new JsonException($"A {typeToConvert.Name} cannot be read from a number.");
        }

        private static bool TryRead(string text, out T value)
        {
            value = default!;
            if (typeof(T) == typeof(Guid))
            {
                if (!Guid.TryParse(text, out var guid)) return false;
                value = (T)(object)guid;
                return true;
            }
            if (typeof(T) == typeof(DateOnly))
            {
                if (!DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return false;
                value = (T)(object)date;
                return true;
            }
            if (typeof(T) == typeof(DateTimeOffset))
            {
                if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)) return false;
                value = (T)(object)stamp;
                return true;
            }
            if (typeof(T) == typeof(decimal))
            {
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) return false;
                value = (T)(object)number;
                return true;
            }
            if (typeof(T) == typeof(int))
            {
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return false;
                value = (T)(object)number;
                return true;
            }
            if (typeof(T) == typeof(long))
            {
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return false;
                value = (T)(object)number;
                return true;
            }
            if (typeof(T) == typeof(bool))
            {
                if (!bool.TryParse(text, out var flag)) return false;
                value = (T)(object)flag;
                return true;
            }
            return false;
        }

        /// <summary>Reads leniently, writes exactly as the framework does: this is a request-side rule.</summary>
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var underlying = (object?)value;
            switch (underlying)
            {
                case Guid guid: writer.WriteStringValue(guid); break;
                case DateOnly date: writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); break;
                case DateTimeOffset stamp: writer.WriteStringValue(stamp); break;
                case decimal number: writer.WriteNumberValue(number); break;
                case int number: writer.WriteNumberValue(number); break;
                case long number: writer.WriteNumberValue(number); break;
                case bool flag: writer.WriteBooleanValue(flag); break;
                default: writer.WriteNullValue(); break;
            }
        }
    }
}
