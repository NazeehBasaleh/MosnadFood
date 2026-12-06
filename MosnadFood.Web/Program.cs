using MosnadFood.Web.Components;
using MosnadFood.Web.Extensions;
using MosnadFood.Web.Services.Api;

var verifyApi = args.Contains("--verify-api", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--verify-api").ToArray());

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddFrontendApiIntegration(builder.Configuration, builder.Environment);
builder.Services.AddFrontendPortals(builder.Configuration, builder.Environment);

var app = builder.Build();

if (verifyApi)
{
    Environment.ExitCode = await ApiConnectivityVerifier.RunAsync(app.Services, Console.Out, CancellationToken.None);
    return;
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapFrontendAuthEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program;
