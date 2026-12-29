using System.Net;
using System.Net.Http.Json;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

public class PairingCodeTests
{
    [Theory]
    [InlineData("STARTCODE123", HttpStatusCode.OK)]
    [InlineData("SHORT12", HttpStatusCode.Unauthorized)]
    public async Task A_code_given_at_the_start_works_once_unless_it_is_short(string code, HttpStatusCode expect)
    {
        await using var app = await TestApp.Start(config: new() { ["Vroomserv:PairingCode"] = code });
        using var http = FakeHelper.Client(app.Address);

        using var first = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code));
        Assert.Equal(expect, first.StatusCode);
        using var second = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code));
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    }

    [Fact]
    public async Task A_code_can_be_typed_with_the_gap_the_web_page_shows()
    {
        await using var app = await TestApp.Start(config: new() { ["Vroomserv:PairingCode"] = "K7QM4XPD" });
        using var http = FakeHelper.Client(app.Address);

        using var reply = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest("k7qm 4xpd"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
    }
}
