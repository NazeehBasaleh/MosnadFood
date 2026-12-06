namespace MosnadFood.Web.Services.Navigation;

public enum PortalIcon
{
    Dashboard = 0,
    Sessions = 1,
    Approvals = 2,
    Collections = 3,
    Menu = 4,
    Employees = 5,
    Reports = 6,
    Settings = 7,
    AuditLogs = 8,
    Home = 9,
    Orders = 10,
    Account = 11
}

public sealed record PortalNavItem(
    string Key,
    string TitleAr,
    string Href,
    PortalIcon Icon,
    bool IsImplemented,
    string[] MatchPrefixes);

public sealed record PortalNavGroup(
    string TitleAr,
    IReadOnlyList<PortalNavItem> Items);

/// <summary>
/// Centralized single source of truth for Administration and Employee portal navigation,
/// active route resolution, page titles, and breadcrumbs.
/// </summary>
public static class PortalNavigationRegistry
{
    public static IReadOnlyList<PortalNavGroup> AdminGroups { get; } =
    [
        new("التشغيل اليومي",
        [
            new("admin-dashboard", "لوحة التحكم", "/admin/dashboard", PortalIcon.Dashboard, true, ["/admin", "/admin/dashboard"]),
            new("admin-sessions", "الطلبات اليومية والجلسات", "/admin/sessions", PortalIcon.Sessions, true, ["/admin/sessions", "/admin/orders"]),
            new("admin-approvals", "طلبات الاعتماد", "/admin/approvals", PortalIcon.Approvals, true, ["/admin/approvals"]),
            new("admin-collections", "التحصيل النقدي", "/admin/collections", PortalIcon.Collections, true, ["/admin/collections"])
        ]),
        new("إدارة المحتوى والمستخدمين",
        [
            new("admin-menu", "قائمة الطعام", "/admin/menu", PortalIcon.Menu, true, ["/admin/menu"]),
            new("admin-employees", "الموظفون", "/admin/employees", PortalIcon.Employees, true, ["/admin/employees"])
        ]),
        new("التقارير والنظام",
        [
            new("admin-reports", "التقارير المالية", "/admin/reports", PortalIcon.Reports, true, ["/admin/reports"]),
            new("admin-settings", "إعدادات النظام", "/admin/settings", PortalIcon.Settings, true, ["/admin/settings"]),
            new("admin-audit", "سجل التدقيق", "/admin/audit-logs", PortalIcon.AuditLogs, true, ["/admin/audit-logs"])
        ])
    ];

    public static IReadOnlyList<PortalNavItem> EmployeeNavItems { get; } =
    [
        new("emp-home", "الرئيسية", "/employee/today", PortalIcon.Home, true, ["/employee", "/employee/today"]),
        new("emp-menu", "قائمة الطعام", "/employee/menu", PortalIcon.Menu, true, ["/employee/menu", "/employee/cart"]),
        new("emp-orders", "طلباتي", "/employee/orders", PortalIcon.Orders, true, ["/employee/orders"]),
        new("emp-account", "حسابي", "/employee/account", PortalIcon.Account, true, ["/employee/account"])
    ];

    public static string NormalizeRelativePath(string uriOrRelativePath)
    {
        if (string.IsNullOrWhiteSpace(uriOrRelativePath))
        {
            return "/";
        }

        var path = uriOrRelativePath;
        if (Uri.TryCreate(uriOrRelativePath, UriKind.Absolute, out var absolute))
        {
            path = absolute.AbsolutePath;
        }

        path = path.Split('?', '#')[0].Trim();
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    public static bool IsItemActive(PortalNavItem item, string currentPath)
    {
        ArgumentNullException.ThrowIfNull(item);
        var normalized = NormalizeRelativePath(currentPath);

        return item.MatchPrefixes.Any(prefix =>
        {
            var normalizedPrefix = NormalizeRelativePath(prefix);
            if (string.Equals(normalized, normalizedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Avoid matching "/admin" or "/employee" against all nested portal routes.
            var isPortalRoot = string.Equals(normalizedPrefix, "/admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalizedPrefix, "/employee", StringComparison.OrdinalIgnoreCase);

            return !isPortalRoot
                && normalized.StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase);
        });
    }

    public static (string PageTitle, string GroupTitle) ResolveAdminPageMeta(string currentPath)
    {
        var normalized = NormalizeRelativePath(currentPath);
        foreach (var group in AdminGroups)
        {
            foreach (var item in group.Items)
            {
                if (IsItemActive(item, normalized))
                {
                    return (item.TitleAr, group.TitleAr);
                }
            }
        }

        return ("بوابة الإدارة", "التشغيل اليومي");
    }

    public static string ResolveEmployeePageTitle(string currentPath)
    {
        var normalized = NormalizeRelativePath(currentPath);
        foreach (var item in EmployeeNavItems)
        {
            if (IsItemActive(item, normalized))
            {
                return item.TitleAr;
            }
        }

        return "بوابة الموظف";
    }
}
