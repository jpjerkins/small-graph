using System.Net;
using SmallFactory.Capacity;

namespace SmallFactory.Tests.Capacity;

public class OpenRouterReaderTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body) };

    private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReadsBalanceAsCreditsMinusUsage()
    {
        var stub = new Stub(_ => Json("""{"data":{"total_credits":50.5,"total_usage":26.25}}"""));
        var r = await OpenRouterReader.ReadAsync(new HttpClient(stub), "sk-secret", Now);
        Assert.Equal(new Balance(24.25, Now), r);
        var req = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https://openrouter.ai/api/v1/credits", req.RequestUri!.ToString());
        Assert.Equal("Bearer sk-secret", req.Headers.Authorization!.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingKeyIsUnreadableAndSendsNothing(string? key)
    {
        var stub = new Stub(_ => Json("{}"));
        var e = await Assert.ThrowsAsync<UnreadableException>(() => OpenRouterReader.ReadAsync(new HttpClient(stub), key, Now));
        Assert.Equal("OPENROUTER_API_KEY is not set", e.Message);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task ErrorStatusIsUnreadableAndNeverShowsTheKey()
    {
        var stub = new Stub(_ => Json("bad key sk-secret", HttpStatusCode.Unauthorized));
        var e = await Assert.ThrowsAsync<UnreadableException>(() => OpenRouterReader.ReadAsync(new HttpClient(stub), "sk-secret", Now));
        Assert.DoesNotContain("sk-secret", e.Message);
    }

    [Theory]
    [InlineData("""{"foo":1}""")]
    [InlineData("""{"data":{"total_credits":5}}""")]
    [InlineData("""{"data":{"total_credits":"a","total_usage":1}}""")]
    [InlineData("not json")]
    public async Task UnexpectedShapeIsUnreadable(string body)
    {
        var stub = new Stub(_ => Json(body));
        var e = await Assert.ThrowsAsync<UnreadableException>(() => OpenRouterReader.ReadAsync(new HttpClient(stub), "sk-secret", Now));
        Assert.DoesNotContain("sk-secret", e.Message);
    }
}
