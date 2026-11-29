using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TaskbarLyrics.Core.Utilities;

namespace LyricsOnBar;

/// <summary>
/// Optional link to the user's own Spotify account, only for the Like (heart) button. Windows' media controls can't like
/// a song, so this uses Spotify's Web API with the user's own developer Client ID (sign-in with PKCE, no secret).
/// Tokens are stored encrypted for this Windows user (DPAPI) in %AppData%\LyricsOnBar\spotify.dat.
/// </summary>
public static class SpotifyAccount
{
    public const int Port = 43821;
    public static readonly string RedirectUri = $"http://127.0.0.1:{Port}/callback";
    private const string Scopes = "user-library-read user-library-modify user-read-currently-playing";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
    private static string TokenPath => Path.Combine(SettingsStore.Folder, "spotify.dat");
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static Tokens? _tokens;
    private static bool _loaded;

    private sealed record Tokens(string ClientId, string Access, string Refresh, DateTimeOffset Expires);

    /// <summary>Raised on the calling thread when the account is connected or disconnected.</summary>
    public static event Action? Changed;

    public static bool IsConnected
    {
        get
        {
            Load();
            return _tokens is not null;
        }
    }

    // ---------- Sign-in ----------

    /// <summary>
    /// Opens Spotify's sign-in page in the browser and waits (up to 3 minutes) for it to come back to
    /// <see cref="RedirectUri"/>. Returns null on success, otherwise a short reason to show.
    /// </summary>
    public static async Task<string?> ConnectAsync(string clientId, CancellationToken cancel = default)
    {
        clientId = clientId.Trim();
        if (clientId.Length < 16 || !clientId.All(char.IsAsciiLetterOrDigit)) return "That doesn't look like a Client ID.";

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        TcpListener listener;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, Port);
            listener.Start();
        }
        catch (SocketException)
        {
            return $"Port {Port} is in use by another app. Close it and try again.";
        }

        try
        {
            var url = "https://accounts.spotify.com/authorize?response_type=code" +
                      $"&client_id={clientId}&scope={Uri.EscapeDataString(Scopes)}" +
                      $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                      $"&code_challenge_method=S256&code_challenge={challenge}&state={state}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                var query = await ReadRequestQueryAsync(client, timeout.Token);
                if (query is null) continue; // favicon or junk

                var args = ParseQuery(query);
                string? error = null;
                if (args.GetValueOrDefault("state") != state) error = "Sign-in reply didn't match. Try again.";
                else if (args.TryGetValue("error", out var e)) error = e == "access_denied" ? "Sign-in was cancelled." : $"Spotify said: {e}";
                else if (!args.TryGetValue("code", out var code)) error = "Spotify didn't send a sign-in code.";
                else
                {
                    error = await ExchangeAsync(new Dictionary<string, string>
                    {
                        ["grant_type"] = "authorization_code",
                        ["code"] = code,
                        ["redirect_uri"] = RedirectUri,
                        ["client_id"] = clientId,
                        ["code_verifier"] = verifier
                    }, clientId, null);
                }

                if (error == "invalid_grant") error = "The sign-in code expired. Try again.";
                await RespondAsync(client, error is null
                    ? "Lyrics on Bar is connected to Spotify. You can close this tab."
                    : $"Couldn't connect: {error}");
                if (error is null) Changed?.Invoke();
                return error;
            }
        }
        catch (OperationCanceledException)
        {
            return "Sign-in timed out.";
        }
        catch (Exception ex)
        {
            Log.Warn($"Spotify sign-in failed: {ex.Message}");
            return "Sign-in failed. Check your internet connection and try again.";
        }
        finally
        {
            listener.Stop();
        }
    }

    public static void Disconnect()
    {
        _tokens = null;
        _loaded = true;
        try { File.Delete(TokenPath); } catch { }
        _uriCache.Clear();
        Changed?.Invoke();
    }

    private static async Task<string?> ReadRequestQueryAsync(TcpClient client, CancellationToken cancel)
    {
        var stream = client.GetStream();
        var buffer = new byte[8192];
        var read = await stream.ReadAsync(buffer, cancel);
        var request = Encoding.ASCII.GetString(buffer, 0, read);
        // "GET /callback?code=…&state=… HTTP/1.1"
        var firstLine = request.Split("\r\n", 2)[0].Split(' ');
        if (firstLine.Length < 2 || !firstLine[1].StartsWith("/callback", StringComparison.Ordinal))
        {
            await RespondAsync(client, null);
            return null;
        }

        var q = firstLine[1].IndexOf('?');
        return q < 0 ? string.Empty : firstLine[1][(q + 1)..];
    }

    private static async Task RespondAsync(TcpClient client, string? message)
    {
        var body = message is null
            ? string.Empty
            : $"<!doctype html><meta charset=utf-8><title>Lyrics on Bar</title><body style=\"font:16px Segoe UI,sans-serif;padding:40px;background:#18181c;color:#f4f4f6\"><p>{WebUtility.HtmlEncode(message)}</p>";
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(message is null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        var stream = client.GetStream();
        await stream.WriteAsync(head);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }

    private static Dictionary<string, string> ParseQuery(string query) =>
        query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .GroupBy(p => Uri.UnescapeDataString(p[0]))
            .ToDictionary(g => g.Key, g => g.First().Length > 1 ? Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')) : string.Empty);

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---------- Tokens ----------

    /// <summary>Posts to the token endpoint and stores the result. Null on success, else a reason.</summary>
    private static async Task<string?> ExchangeAsync(Dictionary<string, string> form, string clientId, string? oldRefresh)
    {
        using var response = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        var json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            Log.Warn($"Spotify token request failed: {(int)response.StatusCode} {json}");
            if (response.StatusCode == HttpStatusCode.BadRequest && json.Contains("invalid_grant")) return "invalid_grant";
            return response.StatusCode == HttpStatusCode.BadRequest && json.Contains("invalid_client")
                ? "Spotify doesn't know that Client ID."
                : $"Spotify refused the sign-in ({(int)response.StatusCode}).";
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var access = root.GetProperty("access_token").GetString()!;
        var refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() : oldRefresh;
        var seconds = root.TryGetProperty("expires_in", out var s) ? s.GetInt32() : 3600;
        if (refresh is null) return "Spotify didn't send a refresh token.";
        _tokens = new Tokens(clientId, access, refresh, DateTimeOffset.UtcNow.AddSeconds(seconds - 60));
        Save();
        return null;
    }

    private static async Task<string?> AccessTokenAsync()
    {
        Load();
        if (_tokens is not { } t) return null;
        if (DateTimeOffset.UtcNow < t.Expires) return t.Access;

        await TokenLock.WaitAsync();
        try
        {
            if (_tokens is not { } current) return null;
            if (DateTimeOffset.UtcNow < current.Expires) return current.Access;
            var error = await ExchangeAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = current.Refresh,
                ["client_id"] = current.ClientId
            }, current.ClientId, current.Refresh);
            if (error == "invalid_grant")
            {
                // Refresh token revoked (user removed access in their Spotify account): forget it.
                Log.Warn("Spotify refresh failed; disconnecting.");
                Disconnect();
            }

            return _tokens?.Access;
        }
        catch (Exception ex)
        {
            Log.Warn($"Spotify token refresh failed: {ex.Message}");
            return null;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(TokenPath)) return;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser);
            _tokens = JsonSerializer.Deserialize<Tokens>(plain);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't read the saved Spotify sign-in: {ex.Message}");
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            var plain = JsonSerializer.SerializeToUtf8Bytes(_tokens);
            File.WriteAllBytes(TokenPath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't save the Spotify sign-in: {ex.Message}");
        }
    }

    // ---------- Library ----------

    private static readonly Dictionary<string, string> _uriCache = new();

    private static async Task<HttpResponseMessage?> SendAsync(HttpMethod method, string path)
    {
        var token = await AccessTokenAsync();
        if (token is null) return null;
        var request = new HttpRequestMessage(method, "https://api.spotify.com/v1" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Http.SendAsync(request);
    }

    /// <summary>
    /// The Spotify URI of the song Spotify is playing, if it is the song Windows reports (<paramref name="title"/>).
    /// Cached per <paramref name="key"/>.
    /// </summary>
    public static async Task<string?> CurrentTrackUriAsync(string key, string title)
    {
        if (_uriCache.TryGetValue(key, out var cached)) return cached;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(1500); // Spotify's API catches up with a skip a moment later
            using var response = await SendAsync(HttpMethod.Get, "/me/player/currently-playing");
            if (response is null || response.StatusCode == HttpStatusCode.NoContent) continue;
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"Spotify currently-playing: {(int)response.StatusCode}");
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) continue;
            var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
            var uri = item.TryGetProperty("uri", out var u) ? u.GetString() : null;
            if (uri is null || !uri.StartsWith("spotify:track:", StringComparison.Ordinal)) return null;
            if (SameTitle(name, title))
            {
                _uriCache[key] = uri;
                return uri;
            }
        }

        return null;
    }

    private static bool SameTitle(string? a, string b)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (a is null) return false;
        var (x, y) = (Norm(a), Norm(b));
        return x == y || x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal);
    }

    /// <summary>True / false whether the song is in Liked Songs; null if it couldn't be checked.</summary>
    public static async Task<bool?> IsLikedAsync(string uri)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/me/library/contains?uris=" + Uri.EscapeDataString(uri));
            if (response is null) return null;
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"Spotify library check: {(int)response.StatusCode}");
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                ? doc.RootElement[0].GetBoolean()
                : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Spotify library check failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Adds the song to Liked Songs or removes it. True if Spotify accepted it.</summary>
    public static async Task<bool> SetLikedAsync(string uri, bool liked)
    {
        try
        {
            using var response = await SendAsync(liked ? HttpMethod.Put : HttpMethod.Delete, "/me/library?uris=" + Uri.EscapeDataString(uri));
            if (response is null) return false;
            if (!response.IsSuccessStatusCode) Log.Warn($"Spotify like/unlike: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Log.Warn($"Spotify like/unlike failed: {ex.Message}");
            return false;
        }
    }
}
