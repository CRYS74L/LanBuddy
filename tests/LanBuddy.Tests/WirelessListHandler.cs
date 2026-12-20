using System.Net.Http;

internal sealed class WirelessListHandler : HttpMessageHandler
{
    internal string Body = """{"code":0,"list":[{"mac":"00-00-00-00-20-04","signal":22}]}""";
    internal int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Method != HttpMethod.Get ||
            !request.RequestUri!.AbsolutePath.EndsWith("/api/xqnetwork/wifi_connect_devices"))
            throw new Exception("Unexpected wireless query");
        Calls++;
        return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Body) });
    }
}
