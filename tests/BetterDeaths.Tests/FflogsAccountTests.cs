using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using BetterDeaths.WtfDig;

namespace BetterDeaths.Tests;

public sealed class FflogsAccountTests
{
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task LoopbackLoginChecksStateUsesPkceRefreshesAndForgetsTheSavedLogin()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("bd-fflogs-test-");
        try
        {
            var handler = new TokenEndpoint();
            using var http = new HttpClient(handler);
            using var account = new FflogsAccount(http, dir.FullName, false, "test-id");
            await Assert.ThrowsAsync<InvalidOperationException>(() => account.GetTokenAsync(default));
            account.Configure(true, "test-id");
            string? auth = null;
            var connect = account.ConnectAsync(url => auth = url, port: 0);
            var fields = HttpUtility.ParseQueryString(new Uri(auth!).Query);
            Assert.Equal("S256",fields["code_challenge_method"]);
            handler.Challenge = fields["code_challenge"]!;
            using var browser = new HttpClient();
            var callback = fields["redirect_uri"]!;
            Assert.True(IPAddress.IsLoopback(IPAddress.Parse(new Uri(callback).Host)));
            try { using var wrong = await browser.GetAsync(callback+"?code=example&state=wrong"); }
            catch (HttpRequestException) { /* Untrusted callbacks are closed immediately. */ }
            Assert.False(connect.IsCompleted);
            var response = await browser.GetStringAsync(callback+"?code=example&state="+fields["state"]);
            Assert.Contains("Connected",response);
            await connect;
            Assert.True(account.Connected);
            var cipher = File.ReadAllBytes(Path.Combine(dir.FullName,"fflogs-login.bin"));
            Assert.DoesNotContain("refresh-secret",Encoding.UTF8.GetString(cipher));
            using var reopened = new FflogsAccount(http,dir.FullName,true,"test-id");
            var access = await Task.WhenAll(Enumerable.Range(0,3).Select(_=>reopened.GetTokenAsync(reopened.SessionToken)));
            Assert.All(access,v=>Assert.Equal("renewed",v));
            Assert.Equal(2,handler.Requests);
            var active = reopened.SessionToken;
            reopened.Configure(false,"test-id");
            Assert.True(active.IsCancellationRequested);
            Assert.False(reopened.Connected);
            Assert.Empty(dir.GetFiles());
            await Assert.ThrowsAsync<InvalidOperationException>(()=>reopened.GetTokenAsync(default));
        }
        finally { dir.Delete(true); }
    }

    private sealed class TokenEndpoint : HttpMessageHandler
    {
        internal string Challenge = "";
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Requests++;
            Assert.Equal("https://www.fflogs.com/oauth/token",req.RequestUri!.AbsoluteUri);
            var form = HttpUtility.ParseQueryString(await req.Content!.ReadAsStringAsync(ct));
            Assert.Null(form["client_secret"]);
            Assert.Equal("test-id",form["client_id"]);
            if (form["grant_type"] == "authorization_code")
            {
                var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))).TrimEnd('=').Replace('+','-').Replace('/','_');
                Assert.Equal(Challenge,challenge);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token="short-lived", refresh_token="refresh-secret", expires_in=1 }) };
            }
            Assert.Equal("refresh_token",form["grant_type"]);
            Assert.Equal("refresh-secret",form["refresh_token"]);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token="renewed", expires_in=3600 }) };
        }
    }
}
