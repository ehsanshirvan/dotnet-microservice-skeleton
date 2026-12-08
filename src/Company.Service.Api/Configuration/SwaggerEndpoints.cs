namespace Company.Service.Api.Configuration;

internal static class SwaggerEndpoints
{
    internal static void MapServiceSwagger(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapSwagger();
        endpoints.MapSwaggerUI("swagger", options =>
            options.SwaggerEndpoint("v1/swagger.json", "API documentation"));
    }
}
