// Imported from an event model by `bobcat import-event-model --strong-typed-ids`.
//
// One identity type per aggregate, wrapping the identity its stream would otherwise have.
// Nothing regenerates this file, so your edits are safe.

#nullable enable

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clinic;

/// <summary>The identity of Clinician, and of everything that addresses its stream.</summary>
[JsonConverter(typeof(ClinicianId.Converter))]
public readonly record struct ClinicianId(Guid Value) : IParsable<ClinicianId>
{
    public override string ToString() => Value.ToString();

    public static ClinicianId Parse(string s, IFormatProvider? provider) => new(Guid.Parse(s));

    public static bool TryParse(string? s, IFormatProvider? provider, out ClinicianId result)
    {
        var parsed = Guid.TryParse(s, out var value);
        result = new ClinicianId(value);
        return parsed;
    }

    /// <summary>So the wire carries the value, not an object wrapping it.</summary>
    public sealed class Converter : JsonConverter<ClinicianId>
    {
        public override ClinicianId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => new(reader.GetGuid());

        public override void Write(Utf8JsonWriter writer, ClinicianId value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.Value);
    }
}
