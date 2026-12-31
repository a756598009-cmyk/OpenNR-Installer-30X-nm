using System.Collections.Concurrent;
using System.Net;
using AmdNr.Core;
using static AmdNr.Core.Tests.DownloadFallbackTests;

namespace AmdNr.Core.Tests;

[Collection("AppCache")]
public sealed class DownloadSourceRankingTests
{
    [Fact]
    public async Task Range206RanksAheadOfFasterOrEarlier200AndIsTracedSeparately()
    {
        var blob = Blob(61);
        var requests = new ConcurrentQueue<string>();
        var handler = new Answers(request =>
        {
            var host = request.RequestUri!.Host;
            requests.Enqueue($"{host}:{(request.Headers.Range is null ? "download" : "probe")}");
            if (request.Headers.Range is not null)
            {
                return host == "range.example"
                    ? new HttpResponseMessage(HttpStatusCode.PartialContent)
                    : new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob) };
        });

        var manifest = At(Version("rank"), blob,
            "https://plain.example/file", "https://range.example/file");
        var trace = new DownloadTrace();
        var cache = new PayloadCache(new HttpClient(handler), [], probeDownloadSources: true) { Trace = trace };

        await cache.EnsureAsync(manifest, PayloadManifest.RuntimeComponent);

        Assert.Equal("range.example:download", requests.First(x => x.EndsWith(":download", StringComparison.Ordinal)));
        Assert.Equal(2, trace.Probes.Count);
        Assert.Equal(new[] { "range-206", "ok-200" },
            trace.Probes.OrderBy(p => p.Tier).Select(p => p.Kind));
        Assert.Single(trace.Attempts);
        Assert.Equal("range.example", trace.Attempts[0].Url.Host);
    }

    [Fact]
    public async Task FailedProbeRemainsAsLastResortAndDoesNotBecomeDownloadAttempt()
    {
        var blob = Blob(62);
        var handler = new Answers(request =>
        {
            if (request.RequestUri!.Host == "broken.example")
                throw new HttpRequestException("probe host unavailable");
            if (request.Headers.Range is not null)
                return new HttpResponseMessage(HttpStatusCode.PartialContent);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob) };
        });
        var manifest = At(Version("probe-fallback"), blob,
            "https://broken.example/file", "https://working.example/file");
        var trace = new DownloadTrace();
        var cache = new PayloadCache(new HttpClient(handler), [], probeDownloadSources: true) { Trace = trace };

        await cache.EnsureAsync(manifest, PayloadManifest.RuntimeComponent);

        Assert.Equal(2, trace.Probes.Count);
        Assert.Contains(trace.Probes, p => p.Url.Host == "broken.example" && p.Tier == 5 && p.Error is not null);
        Assert.Single(trace.Attempts);
        Assert.Equal("working.example", trace.Attempts[0].Url.Host);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ThrottledAndServerErrorSourcesRankBehindUsable200(HttpStatusCode unavailable)
    {
        var blob = Blob((int)unavailable);
        var handler = new Answers(request =>
        {
            if (request.Headers.Range is not null)
                return request.RequestUri!.Host == "busy.example"
                    ? new HttpResponseMessage(unavailable)
                    : new HttpResponseMessage(HttpStatusCode.OK);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob) };
        });
        var manifest = At(Version("busy"), blob,
            "https://busy.example/file", "https://usable.example/file");
        var trace = new DownloadTrace();
        var cache = new PayloadCache(new HttpClient(handler), [], probeDownloadSources: true) { Trace = trace };

        await cache.EnsureAsync(manifest, PayloadManifest.RuntimeComponent);

        Assert.Equal("usable.example", trace.Attempts[0].Url.Host);
        Assert.Contains(trace.Probes, p => p.Url.Host == "busy.example" && p.Tier == 3);
    }

    [Fact]
    public async Task UserCancellationDuringProbeCancelsTheWholeOperation()
    {
        var handler = new Answers(_ => throw new InvalidOperationException("unused"));
        using var cancel = new CancellationTokenSource();
        var manifest = OneFile(Version("probe-cancel"), Blob(63),
            "https://one.example/file", "https://two.example/file");
        var blocking = new BlockingHandler();
        var cache = new PayloadCache(new HttpClient(blocking), [], probeDownloadSources: true);

        var task = cache.EnsureAsync(manifest, PayloadManifest.RuntimeComponent, cancel: cancel.Token);
        await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    private static PayloadManifest At(string version, byte[] blob, string url, string mirror) =>
        PayloadManifest.Parse($$"""
            { "schema": 1, "components": { "runtime": { "version": "{{version}}", "files": [
              { "name": "dlssnr_amd_pass1.dll", "size": {{blob.Length}}, "sha256": "{{Engine.Sha(blob)}}",
                "url": "{{url}}", "mirrors": ["{{mirror}}"] } ] } } }
            """);

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancel);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
