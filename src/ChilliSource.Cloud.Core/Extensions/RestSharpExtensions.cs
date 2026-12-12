using RestSharp;
using RestSharp.Interceptors;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ChilliSource.Cloud.Core;

/// <summary>
/// RestSharp helpers.
/// </summary>
public static class RestSharpExtensions
{
    /// <summary>
    /// Gets the value of the first parameter named <paramref name="key"/> (case insensitive), as a string.
    /// </summary>
    public static bool TryGetValue(this RequestParameters parameters, string key, out string value)
    {
        value = null;
        if (parameters == null) return false;
        var parameter = parameters.FirstOrDefault(x => x.Name != null && x.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (parameter == null) return false;
        value = parameter.Value?.ToString();
        return true;
    }

    /// <summary>
    /// Reads a timestamp stamped by <see cref="TimingInterceptor"/>, as UTC.
    /// </summary>
    public static bool TryGetTimestamp(this RequestParameters parameters, string key, out DateTime value)
    {
        value = default;
        return parameters.TryGetValue(key, out var text)
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
    }
}

/// <summary>
/// Stamps the request and response times on the request as headers, so a logger can record the real call timings.
/// Add it to RestClientOptions.Interceptors and read the times back with <see cref="RestSharpExtensions.TryGetTimestamp"/>.
/// </summary>
public class TimingInterceptor : Interceptor
{
    /// <summary>Header holding the UTC time the request was sent, in round-trip ("o") format.</summary>
    public const string RequestTimestampKey = "x-RequestTimestamp";

    /// <summary>Header holding the UTC time the response arrived, in round-trip ("o") format.</summary>
    public const string ResponseTimestampKey = "x-ResponseTimestamp";

    /// <inheritdoc />
    public override ValueTask BeforeRequest(RestRequest request, CancellationToken cancellationToken)
    {
        request.AddOrUpdateHeader(RequestTimestampKey, DateTime.UtcNow.ToString("o"));
        return base.BeforeRequest(request, cancellationToken);
    }

    /// <inheritdoc />
    public override ValueTask AfterRequest(RestResponse response, CancellationToken cancellationToken)
    {
        response.Request.AddOrUpdateHeader(ResponseTimestampKey, DateTime.UtcNow.ToString("o"));
        return base.AfterRequest(response, cancellationToken);
    }
}
