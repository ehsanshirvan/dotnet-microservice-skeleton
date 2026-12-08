using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Company.Service.Api.Configuration;

internal sealed class VersionedSwaggerOptions(IApiVersionDescriptionProvider versions)
    : IConfigureOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions options)
    {
        foreach (var version in versions.ApiVersionDescriptions)
        {
            options.SwaggerDoc(version.GroupName, new OpenApiInfo
            {
                Title = "API documentation",
                Version = version.ApiVersion.ToString()
            });
        }
    }
}
