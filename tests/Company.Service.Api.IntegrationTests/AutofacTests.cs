using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class AutofacTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public void ApiUsesAutofacAsItsServiceProvider()
    {
        Assert.IsType<AutofacServiceProvider>(factory.Services);
    }
}
