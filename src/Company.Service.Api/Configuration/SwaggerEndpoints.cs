using Asp.Versioning.ApiExplorer;

namespace Company.Service.Api.Configuration;

internal static class SwaggerEndpoints
{
    internal static void MapServiceSwagger(this IEndpointRouteBuilder endpoints)
    {
        var versions = endpoints.ServiceProvider.GetRequiredService<IApiVersionDescriptionProvider>();
        endpoints.MapSwagger();
        endpoints.MapSwaggerUI("swagger", options =>
        {
            foreach (var version in versions.ApiVersionDescriptions)
            {
                options.SwaggerEndpoint($"{version.GroupName}/swagger.json", $"API documentation ({version.GroupName})");
            }
        });
    }
}
