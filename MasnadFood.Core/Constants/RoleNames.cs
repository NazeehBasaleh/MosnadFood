namespace MasnadFood.Core.Constants;

/// <summary>
/// Defines the built-in ASP.NET Core Identity role names for Mosnad Food.
/// </summary>
public static class RoleNames
{
    /// <summary>
    /// Administrator role with management, approval, and personal meal ordering capabilities.
    /// </summary>
    public const string Admin = "Admin";

    /// <summary>
    /// Standard employee role for personal daily lunch ordering.
    /// </summary>
    public const string Employee = "Employee";
}
