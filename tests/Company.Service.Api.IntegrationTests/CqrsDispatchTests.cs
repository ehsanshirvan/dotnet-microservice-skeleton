using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class CqrsDispatchTests
{
    [Fact]
    public async Task OptInHostDispatchesARequestToItsRegisteredHandler()
    {
        using var root = new WebApplicationFactory<Program>();
        using var app = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddTransient<IRequestHandler<DispatchProbe, string>, DispatchProbeHandler>()));
        using var scope = app.Services.CreateScope();

        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var response = await sender.Send(new DispatchProbe("ok"));

        Assert.Equal("handled:ok", response);
    }

    private sealed record DispatchProbe(string Input) : IRequest<string>;

    private sealed class DispatchProbeHandler : IRequestHandler<DispatchProbe, string>
    {
        public Task<string> Handle(DispatchProbe request, CancellationToken cancellationToken) =>
            Task.FromResult($"handled:{request.Input}");
    }
}
