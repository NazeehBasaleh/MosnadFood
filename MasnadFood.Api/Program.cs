using MasnadFood.Api.Extensions;
using MasnadFood.Api.Features.Auth;
using MasnadFood.Api.Infrastructure.Configuration;

var builder = WebApplication.CreateBuilder(args);

var requestLimits = builder.Configuration
    .GetSection(RequestLimitsOptions.SectionName)
    .Get<RequestLimitsOptions>() ?? new RequestLimitsOptions();

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxRequestBodySize = requestLimits.MaxRequestBodySizeBytes;
    kestrel.Limits.MaxRequestHeadersTotalSize = requestLimits.MaxRequestHeadersTotalSizeBytes;
});

builder.Services.AddApiFoundation(builder.Configuration, builder.Environment.IsDevelopment());

var app = builder.Build();

if (InitialAdminBootstrapRunner.IsBootstrapCommand(args))
{
    var exitCode = await InitialAdminBootstrapRunner.RunAsync(
        args,
        app.Services,
        Console.Out,
        Console.Error);
    Environment.ExitCode = exitCode;
    return;
}

app.UseApiFoundationPipeline();

await app.RunAsync();

public partial class Program;
