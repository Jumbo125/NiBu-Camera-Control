using System.Net;
using System.Text;
using System.Text.Json;

namespace CameraBridgeCli;

/// <summary>Dünner HTTP-Wrapper um den ApiServer. Kein eigener Zustand außer dem HttpClient.</summary>
internal sealed class BridgeClient : IDisposable
{
    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions PrettyPrintOptions = new() { WriteIndented = true };

    private readonly HttpClient _http;

    public BridgeClient(string baseUrl, string? apiKey)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseUrl, UriKind.Absolute) };
        if (!string.IsNullOrWhiteSpace(apiKey))
            _http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
    }

    public async Task<string> GetJsonAsync(string path)
    {
        using var resp = await _http.GetAsync(path);
        await EnsureSuccessAsync(resp);
        return PrettyPrintJson(await resp.Content.ReadAsStringAsync());
    }

    public async Task<string> PostForJsonAsync(string path, object? body)
    {
        using var resp = await _http.PostAsync(path, BuildContent(body));
        await EnsureSuccessAsync(resp);
        return PrettyPrintJson(await resp.Content.ReadAsStringAsync());
    }

    public async Task<string> PostForTextAsync(string path, object? body)
    {
        using var resp = await _http.PostAsync(path, BuildContent(body));
        await EnsureSuccessAsync(resp);
        return await resp.Content.ReadAsStringAsync();
    }

    public async Task<byte[]> PostForBytesAsync(string path, object? body)
    {
        using var resp = await _http.PostAsync(path, BuildContent(body));
        await EnsureSuccessAsync(resp);
        return await resp.Content.ReadAsByteArrayAsync();
    }

    private static HttpContent? BuildContent(object? body)
    {
        if (body == null)
            return null;

        var json = JsonSerializer.Serialize(body, RequestJsonOptions);
        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    // JSON-Antworten unverändert (nur eingerückt) ausgeben: über JsonDocument statt eigener
    // DTOs neu serialisieren, damit Feldreihenfolge/-inhalt 1:1 der ApiServer-Antwort entspricht.
    private static string PrettyPrintJson(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return JsonSerializer.Serialize(doc.RootElement, PrettyPrintOptions);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp)
    {
        if (resp.IsSuccessStatusCode)
            return;

        var body = await resp.Content.ReadAsStringAsync();
        var exitCode = resp.StatusCode == HttpStatusCode.Unauthorized
            ? ExitCodes.Unauthorized
            : ExitCodes.ApiError;

        throw new BridgeHttpException(exitCode, ExtractErrorMessage(body) ?? $"HTTP {(int)resp.StatusCode}");
    }

    // ApiServer-Fehler kommen entweder als RFC7807 Problem Details ({type, detail, ...}, siehe
    // spec.md Abschnitt 5) oder — nur bei 401 — als einfaches {"error": "unauthorized"}.
    private static string? ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            string? detail = root.TryGetProperty("detail", out var d) ? d.GetString() : null;
            string? error = root.TryGetProperty("error", out var e) ? e.GetString() : null;

            if (type != null && detail != null) return $"{type}: {detail}";
            return detail ?? type ?? error ?? body;
        }
        catch (JsonException)
        {
            return body;
        }
    }

    public void Dispose() => _http.Dispose();
}
