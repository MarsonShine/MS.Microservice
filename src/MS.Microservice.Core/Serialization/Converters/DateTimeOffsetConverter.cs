using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MS.Microservice.Core.Serialization.Converters
{
    public class DateTimeOffsetConverter : JsonConverter<DateTimeOffset>
    {
        private static readonly TimeSpan LegacyOffset = TimeSpan.FromHours(8);
        private const string LegacyFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";

        private static readonly string[] WireFormats = [LegacyFormat, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

        internal static DateTimeOffset Parse(string text)
        {
            var culture = CultureInfo.InvariantCulture;
            if (!DateTime.TryParseExact(text, WireFormats, culture, DateTimeStyles.AdjustToUniversal, out var wallTime))
            {
                culture = CultureInfo.CurrentCulture;
                wallTime = DateTime.Parse(text, culture, DateTimeStyles.AdjustToUniversal);
            }

            return wallTime.Kind == DateTimeKind.Unspecified
                ? new DateTimeOffset(wallTime, LegacyOffset)
                : DateTimeOffset.Parse(text, culture);
        }

        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var time = reader.GetString();
            return string.IsNullOrEmpty(time) ? default : Parse(time);
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
        {
            // The last eight UTC hours of year 9999 have no representable wall time at +08:00.
            if (value.UtcTicks > DateTime.MaxValue.Ticks - LegacyOffset.Ticks)
            {
                writer.WriteStringValue(value.ToUniversalTime());
                return;
            }

            writer.WriteStringValue(value.ToOffset(LegacyOffset).ToString(LegacyFormat, CultureInfo.InvariantCulture));
        }
    }

    public class StringDateTimeOffsetConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.GetString();
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(string.IsNullOrEmpty(value) ? default : DateTimeOffsetConverter.Parse(value));
        }
    }
}
