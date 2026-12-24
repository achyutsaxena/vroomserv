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
        using var http = new HttpClient { BaseAddress = app.Address };

        using var first = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code));
        Assert.Equal(expect, first.StatusCode);
        using var second = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code));
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    }
}
