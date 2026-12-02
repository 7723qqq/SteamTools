using JsonException = System.Text.Json.JsonException;

namespace BD.WTTS.Helpers;

internal static class SteamJwtHelper
{
    public static bool TryReadAudiences(
        string? token,
        ulong expectedSteamId,
        out bool hasMobile,
        out bool hasWeb,
        out bool hasDerive)
    {
        hasMobile = false;
        hasWeb = false;
        hasDerive = false;

        if (string.IsNullOrWhiteSpace(token))
            return false;

        try
        {
            var span = token.AsSpan();
            var firstDot = span.IndexOf('.');
            if (firstDot <= 0)
                return false;
            var rest = span[(firstDot + 1)..];
            var secondDot = rest.IndexOf('.');
            if (secondDot <= 0 || secondDot == rest.Length - 1)
                return false;

            var payloadSpan = rest[..secondDot];
            var base64 = payloadSpan.ToString().Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');

            using var document = JsonDocument.Parse(Convert.FromBase64String(base64));
            var root = document.RootElement;
            if (!root.TryGetProperty("sub", out var sub) ||
                sub.GetString() != expectedSteamId.ToString(CultureInfo.InvariantCulture) ||
                !root.TryGetProperty("exp", out var exp) ||
                exp.GetInt64() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                !root.TryGetProperty("aud", out var audiences) ||
                audiences.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var audience in audiences.EnumerateArray())
            {
                var value = audience.GetString();
                if (value == "mobile") hasMobile = true;
                else if (value == "web") hasWeb = true;
                else if (value == "derive") hasDerive = true;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            return false;
        }
    }
}
