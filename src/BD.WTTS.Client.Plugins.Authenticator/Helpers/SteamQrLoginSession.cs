using JsonException = System.Text.Json.JsonException;
using BD.SteamClient.Services;
using WinAuth;

namespace BD.WTTS.Helpers;

internal static class SteamQrLoginSession
{
    public static string LoginRequiredMessage => Strings.L10nAuthIdle_Text008;
    public static string SessionExpiredMessage => Strings.L10nAuthIdle_Text009;

    public static bool CanUse(SteamAuthenticator authenticator)
        => TryGetSession(authenticator, out _, out _);

    public static async Task<string?> GetAccessTokenAsync(SteamAuthenticator authenticator,
        ISteamAccountService accountService, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetSession(authenticator, out var session, out var steamId))
            return null;
        if (IsTokenUsable(session!.AccessToken, steamId, refresh: false))
            return session.AccessToken;

        var savedData = authenticator.SessionData;
        var accessToken = await accountService.RefreshAccessToken(steamId, session.RefreshToken!).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // A logout or a replacement session must win over an in-flight refresh.
        if (savedData != authenticator.SessionData || !IsTokenUsable(accessToken, steamId, refresh: false))
            return null;
        session.AccessToken = accessToken;
        authenticator.SessionData = session.ToString();
        return accessToken;
    }

    static bool TryGetSession(SteamAuthenticator authenticator, out WinAuth.SteamClient.SteamSession? session, out ulong steamId)
    {
        session = null;
        steamId = 0;
        try
        {
            if (authenticator.SteamId64 is not > 0 || string.IsNullOrWhiteSpace(authenticator.SessionData))
                return false;
            steamId = (ulong)authenticator.SteamId64.Value;
            session = new WinAuth.SteamClient.SteamSession(authenticator.SessionData);
            return session.SteamID == steamId &&
                (IsTokenUsable(session.AccessToken, steamId, refresh: false) ||
                 IsTokenUsable(session.RefreshToken, steamId, refresh: true));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    static bool IsTokenUsable(string? token, ulong expectedSteamId, bool refresh)
    {
        if (!SteamJwtHelper.TryReadAudiences(token, expectedSteamId, out var mobile, out _, out var derive))
            return false;
        // Suitability check only; Steam verifies token signatures server-side.
        return mobile && derive == refresh;
    }
}
