using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Asp.Versioning;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class FluentValidationTests
{
    [Fact]
    public async Task ValidRequestReachesController()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = WithValidationProbe(root);
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/test/validation", new ValidationProbeRequest("example"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task InvalidRequestReturnsFieldErrorAsValidationProblem()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = WithValidationProbe(root);
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/test/validation", new ValidationProbeRequest("forbidden"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.Equal("Value is not allowed.", Assert.Single(problem.Errors[nameof(ValidationProbeRequest.Value)]));
    }

    private static WebApplicationFactory<Program> WithValidationProbe(WebApplicationFactory<Program> root) =>
        root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var manager = (ApplicationPartManager)services.Single(service =>
                service.ServiceType == typeof(ApplicationPartManager)).ImplementationInstance!;
            manager.ApplicationParts.Add(new ValidationProbePart());
            services.AddScoped<IValidator<ValidationProbeRequest>, ValidationProbeValidator>();
        }));

    private sealed class ValidationProbePart : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(ValidationProbePart);
        public IEnumerable<TypeInfo> Types => [typeof(ValidationProbeController).GetTypeInfo()];
    }
}

public sealed record ValidationProbeRequest(string Value);

public sealed class ValidationProbeValidator : AbstractValidator<ValidationProbeRequest>
{
    public ValidationProbeValidator() =>
        RuleFor(request => request.Value)
            .MustAsync(async (value, cancellationToken) =>
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                return value != "forbidden";
            })
            .WithMessage("Value is not allowed.");
}

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/test/validation")]
public sealed class ValidationProbeController(IValidator<ValidationProbeRequest> validator) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Validate(ValidationProbeRequest request, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(request, cancellationToken);
        if (result.IsValid)
            return NoContent();

        foreach (var error in result.Errors)
            ModelState.AddModelError(error.PropertyName, error.ErrorMessage);

        return ValidationProblem(ModelState);
    }
}
