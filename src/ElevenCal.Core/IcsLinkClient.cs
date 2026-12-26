using System.Net;
using System.Net.Http.Headers;

namespace ElevenCal.Core;

/// <summary>Downloads calendars published as a single .ics address, as Google, Outlook and many websites offer.</summary>
public sealed class IcsLinkClient : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(60),
        MaxResponseContentBufferSize = 64 * 1024 * 1024,
    };

    public IcsLinkClient() => _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("11cal", "0.1"));

    public void Dispose() => _http.Dispose();

    public static Uri ParseAddress(string address)
    {
        address = address.Trim();
        if (address.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            address = "https://" + address["webcal://".Length..];
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? uri
            : throw new CalendarException("Enter a full address that starts with https:// or webcal://.");
    }

    /// <returns>Null when the feed has not changed since <paramref name="changeTag"/>.</returns>
    public async Task<(string Document, string? ChangeTag)?> FetchAsync(Uri url, string? changeTag, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (changeTag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", changeTag);

        using var response = await HttpErrors.ExplainAsync(url, () => _http.SendAsync(request, cancel), cancel);
        if (response.StatusCode == HttpStatusCode.NotModified)
            return null;

        var document = await response.Content.ReadAsStringAsync(cancel);
        if (!document.TrimStart('﻿', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new CalendarException($"{url.Host} answered with something that is not a calendar. Use the link that ends in .ics.");

        return (document, response.Headers.ETag?.ToString());
    }
}
