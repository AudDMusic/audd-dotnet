using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace AudD.Internal;

/// <summary>
/// Lenient response parsing for wire-boundary records. A successful response must
/// never fail to surface because one field arrived with the wrong JSON type: the
/// parser coerces a wrong-typed scalar to its target shape when the value is
/// convertible (e.g. <c>"85"</c> → <c>85</c>, <c>123</c> → <c>"123"</c>), and only
/// drops the field, as if it were missing, when it is genuinely not convertible —
/// rather than throwing the whole object away.
///
/// <para>Strategy: try the strict source-generated deserialize first (the common
/// path, zero overhead). Only when that throws do we sanitize — rebuild the object,
/// coercing any known property whose JSON kind can't map to its target (dropping it
/// when coercion is not possible) — and retry. Unknown properties are preserved
/// (they flow to <c>Extras</c>). If even the sanitized parse fails, fall back to a
/// caller-supplied default.</para>
/// </summary>
internal static class TolerantParser
{
    /// <summary>
    /// The target shape a known property is coerced toward during sanitization.
    /// When the actual JSON kind already matches, the value passes through
    /// untouched; otherwise it is coerced per the family coercion policy (or
    /// dropped when not convertible).
    /// </summary>
    internal enum Expect
    {
        /// <summary>String value (or null).</summary>
        String,
        /// <summary>Integer value (or null). Numeric target backed by a CLR <c>long</c>.</summary>
        Number,
        /// <summary>Integer value (or null). Numeric target backed by a CLR <c>int</c>.</summary>
        Int32,
        /// <summary>Floating-point value (or null). Numeric target backed by a CLR double/float.</summary>
        Float,
        /// <summary>Boolean value (or null).</summary>
        Bool,
        /// <summary>Object value (or null).</summary>
        Object,
        /// <summary>Array value (or null).</summary>
        Array,
    }

    /// <summary>
    /// The known fields inside the provider blocks, which have the same names in
    /// every kind of result. A field that isn't listed is kept as it is.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, Expect>> ProviderBlockProps = new(StringComparer.Ordinal)
    {
        ["apple_music"] = new(StringComparer.Ordinal)
        {
            ["artistName"] = Expect.String,
            ["url"] = Expect.String,
            ["durationInMillis"] = Expect.Number,
            ["name"] = Expect.String,
            ["isrc"] = Expect.String,
            ["albumName"] = Expect.String,
            ["trackNumber"] = Expect.Int32,
            ["composerName"] = Expect.String,
            ["discNumber"] = Expect.Int32,
            ["releaseDate"] = Expect.String,
        },
        ["spotify"] = new(StringComparer.Ordinal)
        {
            ["id"] = Expect.String,
            ["name"] = Expect.String,
            ["duration_ms"] = Expect.Number,
            ["explicit"] = Expect.Bool,
            ["popularity"] = Expect.Int32,
            ["track_number"] = Expect.Int32,
            ["type"] = Expect.String,
            ["uri"] = Expect.String,
        },
        ["deezer"] = new(StringComparer.Ordinal)
        {
            ["id"] = Expect.Number,
            ["title"] = Expect.String,
            ["duration"] = Expect.Number,
            ["link"] = Expect.String,
        },
        ["napster"] = new(StringComparer.Ordinal)
        {
            ["id"] = Expect.String,
            ["name"] = Expect.String,
            ["isrc"] = Expect.String,
            ["artistName"] = Expect.String,
            ["albumName"] = Expect.String,
        },
        ["musicbrainz"] = new(StringComparer.Ordinal)
        {
            ["id"] = Expect.String,
            ["title"] = Expect.String,
            ["length"] = Expect.Number,
        },
    };

    public static T ParseObject<T>(
        JsonElement element,
        JsonTypeInfo<T> typeInfo,
        IReadOnlyDictionary<string, Expect> knownProps,
        Func<T> fallback)
        where T : class
    {
        // Fast path: strict deserialize. Most responses parse here untouched.
        try
        {
            return element.Deserialize(typeInfo) ?? fallback();
        }
        catch (JsonException)
        {
            // Fall through to sanitize + retry.
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return fallback();
        }

        try
        {
            var sanitized = Sanitize(element, knownProps);
            return sanitized.Deserialize(typeInfo) ?? fallback();
        }
        catch (JsonException)
        {
            return fallback();
        }
    }

    private static JsonElement Sanitize(JsonElement element, IReadOnlyDictionary<string, Expect> knownProps)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            WriteSanitized(w, element, knownProps);
        }
        ms.Position = 0;
        using var doc = JsonDocument.Parse(ms);
        return doc.RootElement.Clone();
    }

    private static void WriteSanitized(Utf8JsonWriter w, JsonElement element, IReadOnlyDictionary<string, Expect> knownProps)
    {
        w.WriteStartObject();
        foreach (var prop in element.EnumerateObject())
        {
            if (!knownProps.TryGetValue(prop.Name, out var expect) || prop.Value.ValueKind == JsonValueKind.Null)
            {
                // Unknown property — keep it verbatim (flows to Extras).
                prop.WriteTo(w);
            }
            else if (Matches(expect, prop.Value))
            {
                if (ProviderBlockProps.TryGetValue(prop.Name, out var blockProps))
                {
                    w.WritePropertyName(prop.Name);
                    WriteSanitizedBlock(w, prop.Value, blockProps);
                }
                else
                {
                    prop.WriteTo(w);
                }
            }
            else if (TryCoerce(prop.Value, expect, out var coerced))
            {
                // Coerce a convertible wrong-typed scalar to its target shape.
                w.WritePropertyName(prop.Name);
                coerced(w);
            }
            // else: drop the un-coercible known field (reads as absent).
        }
        w.WriteEndObject();
    }

    /// <summary>One provider block: an object, or a list whose entries are objects (an entry of another kind is dropped).</summary>
    private static void WriteSanitizedBlock(Utf8JsonWriter w, JsonElement block, IReadOnlyDictionary<string, Expect> knownProps)
    {
        if (block.ValueKind == JsonValueKind.Object)
        {
            WriteSanitized(w, block, knownProps);
            return;
        }
        w.WriteStartArray();
        foreach (var entry in block.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object) WriteSanitized(w, entry, knownProps);
        }
        w.WriteEndArray();
    }

    private static bool Matches(Expect expect, JsonElement value)
    {
        var kind = value.ValueKind;
        return expect switch
        {
            Expect.String => kind == JsonValueKind.String,
            // An integer target only "matches" a number the strict pass will
            // accept (an integer that fits its CLR type). A fractional/oversized
            // number falls through to coercion rather than failing the retry.
            Expect.Number => kind == JsonValueKind.Number && value.TryGetInt64(out _),
            Expect.Int32 => kind == JsonValueKind.Number && value.TryGetInt32(out _),
            Expect.Float => kind == JsonValueKind.Number,
            Expect.Bool => kind == JsonValueKind.True || kind == JsonValueKind.False,
            Expect.Object => kind == JsonValueKind.Object,
            Expect.Array => kind == JsonValueKind.Array,
            _ => true,
        };
    }

    /// <summary>
    /// Attempt to coerce a wrong-typed scalar toward <paramref name="expect"/>. On
    /// success, <paramref name="write"/> emits the coerced JSON value into a writer.
    /// Returns false (and the field is dropped) when the value is not convertible.
    /// </summary>
    private static bool TryCoerce(JsonElement value, Expect expect, out Action<Utf8JsonWriter> write)
    {
        write = null!;
        switch (expect)
        {
            case Expect.String:
            {
                var s = CoerceToString(value);
                if (s is null) return false;
                write = w => w.WriteStringValue(s);
                return true;
            }
            case Expect.Number:
            case Expect.Int32:
            {
                var n = CoerceToInt64(value);
                if (n is null) return false;
                if (expect == Expect.Int32 && (n < int.MinValue || n > int.MaxValue)) return false;
                write = w => w.WriteNumberValue(n.Value);
                return true;
            }
            case Expect.Float:
            {
                var d = CoerceToDouble(value);
                if (d is null) return false;
                write = w => w.WriteNumberValue(d.Value);
                return true;
            }
            case Expect.Bool:
            {
                var b = CoerceToBool(value);
                if (b is null) return false;
                write = w => w.WriteBooleanValue(b.Value);
                return true;
            }
            default:
                // Object/Array targets keep their existing degrade behavior.
                return false;
        }
    }

    // ---- Coercion primitives (family policy; invariant culture) ----

    /// <summary>
    /// number → its raw JSON token text (85 → "85", 8.5 → "8.5"); bool →
    /// "true"/"false"; object/array/null → null.
    /// </summary>
    internal static string? CoerceToString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    /// <summary>
    /// float → truncate toward zero; numeric string → parse (full-string,
    /// invariant, "7.9" → 7); bool → 0/1; anything else, and a number no
    /// <c>long</c> can hold → null.
    /// </summary>
    internal static long? CoerceToInt64(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                if (value.TryGetInt64(out var i)) return i;
                return value.TryGetDouble(out var dn) ? Truncate(dn) : null;
            case JsonValueKind.String:
                var s = value.GetString();
                if (long.TryParse(s?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return l;
                return ParseNumericString(s) is { } d ? Truncate(d) : null;
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            default: return null;
        }
    }

    /// <summary>
    /// int → convert; numeric string → parse (full-string, invariant); anything
    /// else (bool/object/array/non-numeric string) → null.
    /// </summary>
    internal static double? CoerceToDouble(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.TryGetDouble(out var d) && IsFinite(d) ? d : (double?)null;
            case JsonValueKind.String:
                return ParseNumericString(value.GetString());
            default:
                return null;
        }
    }

    /// <summary>
    /// number → (v != 0); string → case-insensitive/trimmed whitelist:
    /// true/1/yes/on → true, false/0/no/off/"" → false, any other string → null;
    /// object/array → null.
    /// </summary>
    internal static bool? CoerceToBool(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number:
                if (value.TryGetDouble(out var d)) return d != 0;
                return null;
            case JsonValueKind.String:
                var s = value.GetString();
                if (s is null) return null;
                s = s.Trim().ToLowerInvariant();
                return s switch
                {
                    "true" or "1" or "yes" or "on" => true,
                    "false" or "0" or "no" or "off" or "" => false,
                    _ => (bool?)null,
                };
            default:
                return null;
        }
    }

    /// <summary>
    /// Full-string invariant-culture numeric parse. Rejects partial matches,
    /// empty/whitespace, and NaN/Infinity — degrading to null.
    /// </summary>
    private static double? ParseNumericString(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (!double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return null;
        return IsFinite(d) ? d : (double?)null;
    }

    private static bool IsFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);

    /// <summary>The whole part of <paramref name="d"/>, or null when no <c>long</c> can hold it.</summary>
    private static long? Truncate(double d)
        => d >= -9223372036854775808d && d < 9223372036854775808d ? (long)d : (long?)null;

    /// <summary>The fields of an object by name. None if it isn't an object.</summary>
    public static Dictionary<string, JsonElement> FieldsOf(JsonElement element)
    {
        var fields = new Dictionary<string, JsonElement>();
        if (element.ValueKind != JsonValueKind.Object) return fields;
        foreach (var field in element.EnumerateObject()) fields[field.Name] = field.Value;
        return fields;
    }

    /// <summary>Takes one field out, so that the unknown fields are left in the end.</summary>
    public static JsonElement Take(Dictionary<string, JsonElement> fields, string name)
    {
        fields.Remove(name, out var value);
        return value;
    }

    /// <summary>The objects in a list. None if it isn't a list.</summary>
    public static IEnumerable<JsonElement> ObjectsIn(JsonElement list)
        => list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object)
            : Enumerable.Empty<JsonElement>();
}
