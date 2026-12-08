using AutoMapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class AutoMapperTests
{
    [Fact]
    public void ApiHostMapsAProfileRegisteredByTheTest()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<MapperConfigurationExpression>(options => options.AddProfile<ProbeProfile>())));

        var mapper = host.Services.GetRequiredService<IMapper>();
        mapper.ConfigurationProvider.AssertConfigurationIsValid();

        var response = mapper.Map<ProbeResponse>(new ProbeInput("example"));
        Assert.Equal("example", response.DisplayName);
    }

    private sealed class ProbeProfile : Profile
    {
        public ProbeProfile() => CreateMap<ProbeInput, ProbeResponse>()
            .ForMember(response => response.DisplayName, options => options.MapFrom(input => input.Name));
    }

    private sealed record ProbeInput(string Name);

    private sealed class ProbeResponse
    {
        public string DisplayName { get; set; } = string.Empty;
    }
}
