using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;

namespace GamingCafe.Api.Middleware;

// The database stores UTC and refuses a time with no zone, so a plain date such as 2026-01-01 in a filter ended in a server
// error, and the same value in a request body was silently read as the server's local time. Every incoming time is now read
// as UTC: one with an offset is converted, one without is taken to be UTC already.

/// <summary>For times in the route and query string.</summary>
public sealed class UtcDateTimeModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
        => context.Metadata.UnderlyingOrModelType != typeof(DateTime) ? null
            : new DateTimeModelBinder(DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                context.Services.GetRequiredService<ILoggerFactory>());
}

/// <summary>For times in JSON request bodies. Responses are written exactly as before.</summary>
public sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetDateTime();
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
