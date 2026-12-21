using Microsoft.AspNetCore.Http;
using ProgressOnderwijsUtils.AspNetCore;

namespace ProgressOnderwijsUtils.Tests.AspNetCore;

public sealed class SecurityHeadersMiddlewareTest
{
    static async Task<IHeaderDictionary> ResponseHeaders(SecurityHeadersMiddlewareOptions options)
    {
        var context = new DefaultHttpContext();
        await new SecurityHeadersMiddleware(_ => Task.CompletedTask, options).InvokeAsync(context);
        return context.Response.Headers;
    }

    [Fact]
    public async Task Default_options_set_all_headers()
    {
        var headers = await ResponseHeaders(new());
        Assert.Equal("same-origin", headers["Referrer-Policy"]);
        Assert.Equal("require-corp", headers["Cross-Origin-Embedder-Policy"]);
        Assert.Equal("same-origin", headers["Cross-Origin-Opener-Policy"]);
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.True(headers.ContainsKey("Content-Security-Policy"));
        Assert.True(headers.ContainsKey("Permissions-Policy"));
    }

    [Fact]
    public async Task Disabling_referrer_policy_keeps_cross_origin_policies()
    {
        var headers = await ResponseHeaders(new() { ReferrerPolicy = null, });
        Assert.False(headers.ContainsKey("Referrer-Policy"));
        Assert.Equal("require-corp", headers["Cross-Origin-Embedder-Policy"]);
        Assert.Equal("same-origin", headers["Cross-Origin-Opener-Policy"]);
    }

    [Fact]
    public async Task Disabled_cross_origin_policies_are_not_set()
    {
        var headers = await ResponseHeaders(new() { CrossOriginEmbedderPolicy = null, CrossOriginOpenerPolicy = null, });
        Assert.False(headers.ContainsKey("Cross-Origin-Embedder-Policy"));
        Assert.False(headers.ContainsKey("Cross-Origin-Opener-Policy"));
        Assert.Equal("same-origin", headers["Referrer-Policy"]);
    }
}
