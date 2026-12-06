using MasnadFood.Core.Contracts.Auth;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Auth;

public sealed record AuthActionOutcome(
    bool Succeeded,
    string? RedirectUrl,
    Errors.ApiError? Error);

/// <summary>
/// Orchestrates Blazor authentication workflows cleanly across circuit memory,
/// server-side ticket storage, and backend Auth API endpoints.
/// </summary>
public interface IAuthWorkflowService
{
    Task<AuthActionOutcome> LoginAsync(
        LoginRequestDto request,
        string? returnUrl,
        CancellationToken cancellationToken = default);

    Task<AuthActionOutcome> ChangePasswordAsync(
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken = default);

    Task<string> LogoutAsync(
        CancellationToken cancellationToken = default);

    Task<bool> EnsureCircuitInitializedAsync(
        CancellationToken cancellationToken = default);
}
