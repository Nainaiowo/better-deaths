using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace BetterDeaths.WtfDig;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class FflogsAccount : IDisposable
{
    internal const string Callback = "http://127.0.0.1:58783/callback";
    private readonly HttpClient http;
    private readonly string path;
    private readonly object sync = new();
    private readonly SemaphoreSlim refresh = new(1);
    private CancellationTokenSource session = new();
    private bool enabled;
    private string id;
    private Login? login;
    private sealed record Login(string ClientId, string Access, string? Refresh, DateTime Expires);
    private sealed record Grant([property: JsonPropertyName("access_token")] string? Access,
        [property: JsonPropertyName("refresh_token")] string? Refresh, [property: JsonPropertyName("expires_in")] int Lifetime);

    internal FflogsAccount(HttpClient http, string directory, bool enabled, string id)
    {
        this.http = http;
        path = Path.Combine(directory, "fflogs-login.bin");
        this.enabled = enabled;
        this.id = id;
        if (!enabled || !File.Exists(path)) return;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try
            {
                var saved = JsonSerializer.Deserialize<Login>(bytes);
                if (saved?.ClientId == id) login = saved;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or IOException or JsonException) { /* Sign in again. */ }
    }

    internal bool Connected { get { lock (sync) return enabled && login is { } l && (l.Refresh != null || l.Expires > DateTime.UtcNow); } }
    internal CancellationToken SessionToken { get { lock (sync) return session.Token; } }

    internal void Configure(bool allow, string clientId)
    {
        lock (sync)
        {
            if (enabled == allow && id == clientId) return;
            Disconnect();
            enabled = allow;
            id = clientId;
        }
    }

    internal void Disconnect()
    {
        lock (sync)
        {
            session.Cancel();
            session.Dispose();
            session = new();
            login = null;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    internal async Task ConnectAsync(Action<string>? openBrowser = null, int port = 58783)
    {
        string clientId;
        CancellationToken generation;
        lock (sync)
        {
            if (!enabled || string.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("Enable FFLogs imports and enter your public Client ID first.");
            clientId = id;
            generation = session.Token;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(generation);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        var callback = new UriBuilder(Callback) { Port = ((IPEndPoint)listener.LocalEndpoint).Port }.Uri.AbsoluteUri;
        var url = $"https://www.fflogs.com/oauth/authorize?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(callback)}&response_type=code&state={state}&code_challenge={challenge}&code_challenge_method=S256";
        if (openBrowser == null) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else openBrowser(url);
        while (true)
        {
            using var peer = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            using var stream = peer.GetStream();
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            var buffer = new byte[8192];
            int count = 0, end = -1;
            try
            {
                while (end < 0 && count < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(count), readTimeout.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    count += n;
                    end = Array.IndexOf(buffer, (byte)'\n', 0, count);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            if (end < 0) continue;
            var parts = Encoding.ASCII.GetString(buffer, 0, end).TrimEnd().Split(' ');
            if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/callback?", StringComparison.Ordinal) ||
                !Uri.TryCreate(new Uri(Callback), parts[1], out var redirect)) continue;
            var args = System.Web.HttpUtility.ParseQueryString(redirect.Query);
            if (args["state"] != state) continue;
            try
            {
                if (args["code"] is not { Length: > 0 } code || args["error"] is not null)
                    throw new InvalidOperationException("FFLogs sign-in was canceled.");
                await Exchange(clientId, new()
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["code_verifier"] = verifier,
                    ["redirect_uri"] = callback
                }, null, token).ConfigureAwait(false);
            }
            catch
            {
                await Reply("Sign-in did not finish. Return to Better Deaths.", stream);
                throw;
            }
            await Reply("Connected to Better Deaths. You can close this tab.", stream);
            return;
        }
    }

    private static async Task Reply(string message, NetworkStream stream)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: {message.Length}\r\n\r\n{message}");
        try { await stream.WriteAsync(bytes).ConfigureAwait(false); } catch (IOException) { }
    }

    internal async Task<string> GetTokenAsync(CancellationToken token)
    {
        await refresh.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Login current;
            lock (sync)
            {
                if (!enabled || login == null) throw new InvalidOperationException("Connect your FFLogs account in Options → Allow FFLogs imports.");
                current = login;
            }
            if (current.Expires > DateTime.UtcNow.AddSeconds(45)) return current.Access;
            if (string.IsNullOrEmpty(current.Refresh)) throw new InvalidOperationException("Your FFLogs sign-in expired. Reconnect in Options.");
            return await Exchange(current.ClientId, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = current.Refresh },
                current.Refresh, token).ConfigureAwait(false);
        }
        finally { refresh.Release(); }
    }

    private async Task<string> Exchange(string clientId, Dictionary<string, string> values, string? previousRefresh, CancellationToken token)
    {
        values["client_id"] = clientId;
        using var form = new FormUrlEncodedContent(values);
        using var response = await http.PostAsync("https://www.fflogs.com/oauth/token", form, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"FFLogs declined the sign-in ({(int)response.StatusCode}). Reconnect in Options.");
        var grant = await response.Content.ReadFromJsonAsync<Grant>(token).ConfigureAwait(false);
        if (string.IsNullOrEmpty(grant?.Access) || grant.Lifetime <= 0) throw new InvalidOperationException("FFLogs returned an incomplete sign-in.");
        var value = new Login(clientId, grant.Access, grant.Refresh ?? previousRefresh, DateTime.UtcNow.AddSeconds(grant.Lifetime));
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            if (!enabled || clientId != id) throw new OperationCanceledException();
            var clear = JsonSerializer.SerializeToUtf8Bytes(value);
            try
            {
                var cipher = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".tmp", cipher);
                File.Move(path + ".tmp", path, true);
                login = value;
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        return value.Access;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose()
    {
        lock (sync) { session.Cancel(); session.Dispose(); }
    }
}
