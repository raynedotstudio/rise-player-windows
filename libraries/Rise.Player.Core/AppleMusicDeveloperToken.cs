using System;
using System.Buffers.Text;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>Reads the developer token of Apple's web player, a signed JWT whose payload says when it expires.</summary>
public static class AppleMusicDeveloperToken
{
    /// <summary>When the token expires, or null when it does not say.</summary>
    public static DateTimeOffset? ExpiresAt(string? token)
    {
        var parts = (token ?? "").Split('.');
        if (parts.Length != 3) return null;
        try
        {
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty("exp", out var exp)
                && exp.ValueKind == JsonValueKind.Number && exp.TryGetInt64(out var seconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                    : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>True when the token is known to expire within <paramref name="margin"/> of <paramref name="now"/>.</summary>
    public static bool ExpiresWithin(string? token, TimeSpan margin, DateTimeOffset now) =>
        ExpiresAt(token) is { } expiry && expiry - now <= margin;
}
