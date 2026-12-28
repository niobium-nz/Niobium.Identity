using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;

namespace Niobium.Identity.API.Core.Tests;

/// <summary>Exact current named discovery-client registration, local DI and fictional HTTP transport only.</summary>
[TestClass]
public sealed class DiscoveryHttpClientRegistrationTests
{
    private static readonly string[] FictionalNames = ["Development", "Production", "test", "prod", "fictional-unfamiliar"];
    private static readonly HttpMethod[] UnsafeMethods = [HttpMethod.Post, HttpMethod.Patch, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Connect];
    private static readonly Uri Origin = new("https://login.microsoftonline.com/");

    private static HostApplicationBuilder LocalBuilder(string name)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        { DisableDefaults = true, EnvironmentName = name });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        { ["AZURE_FUNCTIONS_ENVIRONMENT"] = name, ["ASPNETCORE_ENVIRONMENT"] = name });
        builder.Logging.ClearProviders();
        return builder;
    }

    [TestMethod]
    public void ActualNamedRegistrationHasSameStandardHandlerOriginAndDisabledRedirectsForEveryFictionalName()
    {
        foreach (string name in FictionalNames)
        {
            HostApplicationBuilder builder = LocalBuilder(name);
            DependencyModule.AddIdentityDiscoveryClient(builder.Services);
            using IHost host = builder.Build();
            Assert.AreEqual(name, host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
            using HttpClient client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(Constants.DefaultHttpClientName);
            Assert.AreEqual(Origin, client.BaseAddress); Assert.IsNull(client.DefaultRequestHeaders.Authorization);
            HttpMessageHandler root = host.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(Constants.DefaultHttpClientName);
            HttpMessageHandler terminal = Terminal(root, out int resilienceCount);
            Assert.AreEqual(1, resilienceCount);
            AssertRedirectDisabled(terminal);
        }
    }

    [TestMethod]
    public async Task ActualNamedStandardPolicyRetriesOnlyTheInventedReadAndNeverUnsafeMethods()
    {
        // Preserve the actual redirect-disabled primary. The standard
        // redirect filter correctly rejects arbitrary replacement primaries.
        // A local fictional delegating handler inside resilience terminates
        // every invented request without forwarding to that actual primary.
        HostApplicationBuilder builder = LocalBuilder("fictional-unfamiliar");
        DependencyModule.AddIdentityDiscoveryClient(builder.Services);
        FictionalTerminal terminal = new();
        builder.Services.AddHttpClient(Constants.DefaultHttpClientName).AddHttpMessageHandler(() => terminal);
        using IHost host = builder.Build();
        HttpMessageHandler root = host.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(Constants.DefaultHttpClientName);
        AssertRedirectDisabled(Terminal(root, out int resilienceCount, terminal)); Assert.AreEqual(1, resilienceCount);
        using HttpClient client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(Constants.DefaultHttpClientName);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using HttpResponseMessage get = await client.GetAsync("fictional-metadata", deadline.Token);
        Assert.AreEqual(HttpStatusCode.OK, get.StatusCode); Assert.AreEqual(2, terminal.Count(HttpMethod.Get));
        foreach (HttpMethod method in UnsafeMethods)
        {
            using HttpRequestMessage request = new(method, "fictional-metadata");
            using HttpResponseMessage response = await client.SendAsync(request, deadline.Token);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.AreEqual(1, terminal.Count(method));
        }
        Assert.AreEqual(7, terminal.Total);
    }

    private static HttpMessageHandler Terminal(HttpMessageHandler root, out int resilienceCount, FictionalTerminal? expected = null)
    {
        resilienceCount = 0;
        bool fictionalSeen = false;
        HttpMessageHandler current = root;
        HashSet<HttpMessageHandler> observed = [];
        while (current is DelegatingHandler delegating)
        {
            Assert.IsTrue(observed.Add(current));
            if (current is ResilienceHandler) resilienceCount++;
            if (ReferenceEquals(current, expected))
            {
                Assert.AreEqual(1, resilienceCount); // fictional short circuit is inside the standard resilience handler
                Assert.IsFalse(fictionalSeen); fictionalSeen = true;
            }
            Assert.IsNotNull(delegating.InnerHandler);
            current = delegating.InnerHandler;
        }
        if (expected is not null) Assert.IsTrue(fictionalSeen);
        return current;
    }

    private static void AssertRedirectDisabled(HttpMessageHandler terminal)
    {
        switch (terminal)
        {
            case HttpClientHandler http:
                Assert.IsFalse(http.AllowAutoRedirect); break;
            case SocketsHttpHandler sockets:
                Assert.IsFalse(sockets.AllowAutoRedirect); break;
            default:
                Assert.Fail("Unexpected actual discovery primary handler type."); break;
        }
    }

    private sealed class FictionalTerminal : DelegatingHandler
    {
        private readonly Dictionary<HttpMethod, int> calls = [];
        internal int Count(HttpMethod method) => calls.GetValueOrDefault(method);
        internal int Total => calls.Values.Sum();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.IsNotNull(request.RequestUri); Assert.AreEqual(Origin.Scheme, request.RequestUri.Scheme);
            Assert.AreEqual(Origin.Host, request.RequestUri.Host); Assert.AreEqual("/fictional-metadata", request.RequestUri.AbsolutePath);
            Assert.IsNull(request.Headers.Authorization); Assert.IsNull(request.Content);
            calls[request.Method] = Count(request.Method) + 1;
            HttpStatusCode status = request.Method == HttpMethod.Get && Count(request.Method) == 2
                ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
