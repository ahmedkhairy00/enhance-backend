namespace Enhance.Api.Tests;

/// <summary>Who a route answers to. The suite uses this to check the guard on every route, not a sample of them.</summary>
public enum Auth
{
    /// <summary>Answers with no token at all.</summary>
    Anonymous,

    /// <summary>Any signed in person.</summary>
    SignedIn,

    /// <summary>The Staff policy: Admin, Manager, Sales and Editor inside their own workspace.</summary>
    Staff,

    /// <summary>The Manager policy.</summary>
    Manager,

    /// <summary>The Admin policy.</summary>
    Admin,

    /// <summary>A platform console component: signed in, then the component decides.</summary>
    Platform
}

/// <summary>
/// One row per endpoint the API exposes. <see cref="RouteCoverageTests.Every_endpoint_is_in_the_manifest"/> fails
/// when a route exists that this table does not list, so a new endpoint cannot ship untested by accident.
/// </summary>
public sealed record Route(string Method, string Template, Auth Auth, string Sample);

public static class RouteManifest
{
    public static readonly Route[] All =
    {
        new("GET", "/api/admin/appointments/", Auth.Staff, "/api/admin/appointments"),
        new("GET", "/api/admin/audiences", Auth.Manager, "/api/admin/audiences"),
        new("PUT", "/api/platform/workspaces/{id:guid}/subscription", Auth.Platform,
            "/api/platform/workspaces/11111111-2222-3333-4444-555555555555/subscription"),
        new("GET", "/api/admin/campaigns/", Auth.Manager, "/api/admin/campaigns"),
        new("POST", "/api/admin/campaigns/", Auth.Manager, "/api/admin/campaigns"),
        new("DELETE", "/api/admin/campaigns/{id:guid}", Auth.Manager, "/api/admin/campaigns/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/campaigns/{id:guid}", Auth.Manager, "/api/admin/campaigns/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/admin/campaigns/{id:guid}/send", Auth.Manager, "/api/admin/campaigns/11111111-2222-3333-4444-555555555555/send"),
        new("GET", "/api/admin/campaigns/starter", Auth.Manager, "/api/admin/campaigns/starter"),
        new("POST", "/api/admin/campaigns/preview", Auth.Manager, "/api/admin/campaigns/preview"),
        new("PUT", "/api/admin/campaigns/{id:guid}", Auth.Manager, "/api/admin/campaigns/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/admin/campaigns/{id:guid}/test", Auth.Manager, "/api/admin/campaigns/11111111-2222-3333-4444-555555555555/test"),
        new("GET", "/api/admin/deleted", Auth.Admin, "/api/admin/deleted"),
        new("GET", "/api/admin/contracts/", Auth.Staff, "/api/admin/contracts"),
        new("POST", "/api/admin/contracts/", Auth.Staff, "/api/admin/contracts"),
        new("GET", "/api/admin/contracts/placeholders", Auth.Staff, "/api/admin/contracts/placeholders"),
        new("GET", "/api/admin/contracts/template", Auth.Staff, "/api/admin/contracts/template"),
        new("PUT", "/api/admin/contracts/template", Auth.Staff, "/api/admin/contracts/template"),
        new("GET", "/api/admin/contracts/{id:guid}", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/contracts/{id:guid}", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555"),
        new("DELETE", "/api/admin/contracts/{id:guid}", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555"),
        new("PATCH", "/api/admin/contracts/{id:guid}/status", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555/status"),
        new("PUT", "/api/admin/contracts/{id:guid}/owner", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555/owner"),
        new("GET", "/api/admin/contracts/{id:guid}/documents", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555/documents"),
        new("POST", "/api/admin/contracts/{id:guid}/documents", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555/documents"),
        new("GET", "/api/admin/contracts/{id:guid}/pdf", Auth.Staff, "/api/admin/contracts/11111111-2222-3333-4444-555555555555/pdf"),
        new("GET", "/api/admin/contracts/documents/{documentId:guid}", Auth.Staff, "/api/admin/contracts/documents/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/contracts/documents/{documentId:guid}/pdf", Auth.Staff, "/api/admin/contracts/documents/11111111-2222-3333-4444-555555555555/pdf"),

        new("POST", "/api/admin/deleted/{kind}/{id:guid}/restore", Auth.Admin, "/api/admin/deleted/project/11111111-2222-3333-4444-555555555555/restore"),
        new("GET", "/api/admin/overview", Auth.Admin, "/api/admin/overview"),
        new("GET", "/api/admin/permissions/", Auth.Admin, "/api/admin/permissions"),
        new("PUT", "/api/admin/permissions/", Auth.Admin, "/api/admin/permissions"),
        new("GET", "/api/admin/permissions/catalogue", Auth.Admin, "/api/admin/permissions/catalogue"),
        new("GET", "/api/admin/permissions/role/{role}", Auth.Admin, "/api/admin/permissions/role/Manager"),
        new("PUT", "/api/admin/permissions/role/{role}/module/{moduleKey}", Auth.Admin, "/api/admin/permissions/role/Manager/module/admin"),
        new("DELETE", "/api/admin/permissions/role/{role}/{componentKey}", Auth.Admin, "/api/admin/permissions/role/Manager/admin.users"),
        new("PUT", "/api/admin/permissions/role/{role}/{componentKey}", Auth.Admin, "/api/admin/permissions/role/Manager/admin.users"),
        new("GET", "/api/admin/permissions/user/{userId:guid}", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/permissions/user/{userId:guid}/module/{moduleKey}", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555/module/admin"),
        new("DELETE", "/api/admin/permissions/user/{userId:guid}/overrides", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555/overrides"),
        new("DELETE", "/api/admin/permissions/user/{userId:guid}/overrides/{moduleKey}", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555/overrides/admin"),
        new("DELETE", "/api/admin/permissions/user/{userId:guid}/{componentKey}", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555/admin.users"),
        new("PUT", "/api/admin/permissions/user/{userId:guid}/{componentKey}", Auth.Admin, "/api/admin/permissions/user/11111111-2222-3333-4444-555555555555/admin.users"),
        new("DELETE", "/api/admin/permissions/{id:guid}", Auth.Admin, "/api/admin/permissions/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/projects/", Auth.Admin, "/api/admin/projects"),
        new("POST", "/api/admin/projects/", Auth.Admin, "/api/admin/projects"),
        new("DELETE", "/api/admin/projects/{id:guid}", Auth.Admin, "/api/admin/projects/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/projects/{id:guid}", Auth.Admin, "/api/admin/projects/11111111-2222-3333-4444-555555555555"),
        new("PATCH", "/api/admin/projects/{id:guid}/vip", Auth.Admin, "/api/admin/projects/11111111-2222-3333-4444-555555555555/vip"),
        new("GET", "/api/admin/properties/", Auth.Admin, "/api/admin/properties"),
        new("POST", "/api/admin/properties/", Auth.Admin, "/api/admin/properties"),
        new("DELETE", "/api/admin/properties/{id:guid}", Auth.Admin, "/api/admin/properties/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/properties/{id:guid}", Auth.Admin, "/api/admin/properties/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/properties/{id:guid}", Auth.Admin, "/api/admin/properties/11111111-2222-3333-4444-555555555555"),
        new("PATCH", "/api/admin/properties/{id:guid}/vip", Auth.Admin, "/api/admin/properties/11111111-2222-3333-4444-555555555555/vip"),
        new("GET", "/api/admin/tenants", Auth.Admin, "/api/admin/tenants"),
        new("POST", "/api/admin/tenants/bulk", Auth.Admin, "/api/admin/tenants/bulk"),
        new("POST", "/api/admin/tenants/bulk/csv", Auth.Admin, "/api/admin/tenants/bulk/csv"),
        new("GET", "/api/admin/users", Auth.Admin, "/api/admin/users"),
        new("POST", "/api/admin/users", Auth.Admin, "/api/admin/users"),
        new("PATCH", "/api/admin/users/{id:guid}/active", Auth.Admin, "/api/admin/users/11111111-2222-3333-4444-555555555555/active"),
        new("POST", "/api/admin/users/{id:guid}/avatar", Auth.Admin, "/api/admin/users/11111111-2222-3333-4444-555555555555/avatar"),
        new("POST", "/api/viewings/", Auth.Anonymous, "/api/viewings"),
        new("POST", "/api/auth/login", Auth.Anonymous, "/api/auth/login"),
        new("POST", "/api/auth/signup", Auth.Anonymous, "/api/auth/signup"),
        new("GET", "/api/billing/plans", Auth.Anonymous, "/api/billing/plans"),
        new("GET", "/api/content/hero", Auth.Anonymous, "/api/content/hero"),
        new("GET", "/api/content/languages", Auth.Anonymous, "/api/content/languages"),
        new("GET", "/api/content/pages/{slug}", Auth.Anonymous, "/api/content/pages/home"),
        new("GET", "/api/content/site", Auth.Anonymous, "/api/content/site"),
        new("GET", "/api/content/team", Auth.Anonymous, "/api/content/team"),
        new("GET", "/api/health", Auth.Anonymous, "/api/health"),
        new("POST", "/api/leads", Auth.Anonymous, "/api/leads"),
        new("GET", "/api/match", Auth.Anonymous, "/api/match"),
        new("GET", "/api/meta/validation", Auth.Anonymous, "/api/meta/validation"),
        new("GET", "/api/permissions/me", Auth.Anonymous, "/api/permissions/me"),
        new("GET", "/api/projects/", Auth.Anonymous, "/api/projects"),
        new("GET", "/api/projects/{slug}", Auth.Anonymous, "/api/projects/home"),
        new("GET", "/api/properties/", Auth.Anonymous, "/api/properties"),
        new("GET", "/api/properties/{slug}", Auth.Anonymous, "/api/properties/home"),
        new("GET", "/api/public/trial", Auth.Anonymous, "/api/public/trial"),
        new("GET", "/api/public/unsubscribe", Auth.Anonymous, "/api/public/unsubscribe"),
        new("GET", "/api/viewings/availability", Auth.Anonymous, "/api/viewings/availability"),
        new("GET", "/api/admin/reports/", Auth.Manager, "/api/admin/reports"),
        new("GET", "/api/admin/reports/schedule", Auth.Admin, "/api/admin/reports/schedule"),
        new("PUT", "/api/admin/reports/schedule", Auth.Admin, "/api/admin/reports/schedule"),
        new("GET", "/api/admin/reports/schedule/preview", Auth.Admin, "/api/admin/reports/schedule/preview"),
        new("GET", "/api/platform/summary", Auth.Platform, "/api/platform/summary"),
        new("PUT", "/api/platform/workspaces/{id:guid}/admin", Auth.Platform, "/api/platform/workspaces/11111111-2222-3333-4444-555555555555/admin"),
        new("GET", "/api/platform/workspaces", Auth.Platform, "/api/platform/workspaces"),
        new("POST", "/api/platform/workspaces", Auth.Platform, "/api/platform/workspaces"),
        new("PATCH", "/api/platform/workspaces/{id:guid}/active", Auth.Platform, "/api/platform/workspaces/11111111-2222-3333-4444-555555555555/active"),
        new("DELETE", "/api/platform/workspaces/{id:guid}", Auth.Platform, "/api/platform/workspaces/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/platform/workspaces/{id:guid}/restore", Auth.Platform, "/api/platform/workspaces/11111111-2222-3333-4444-555555555555/restore"),
        new("POST", "/api/auth/change-password", Auth.SignedIn, "/api/auth/change-password"),
        new("GET", "/api/auth/me", Auth.SignedIn, "/api/auth/me"),
        new("GET", "/api/admin/content/hero", Auth.Staff, "/api/admin/content/hero"),
        new("PUT", "/api/admin/content/hero", Auth.Staff, "/api/admin/content/hero"),
        new("GET", "/api/admin/content/missing", Auth.Staff, "/api/admin/content/missing"),
        new("GET", "/api/admin/content/nav", Auth.Staff, "/api/admin/content/nav"),
        new("POST", "/api/admin/content/nav", Auth.Staff, "/api/admin/content/nav"),
        new("DELETE", "/api/admin/content/nav/{id:guid}", Auth.Staff, "/api/admin/content/nav/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/content/nav/{id:guid}", Auth.Staff, "/api/admin/content/nav/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/content/pages", Auth.Staff, "/api/admin/content/pages"),
        new("GET", "/api/admin/content/pages/{slug}", Auth.Staff, "/api/admin/content/pages/home"),
        new("PUT", "/api/admin/content/sections/{id:guid}", Auth.Staff, "/api/admin/content/sections/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/admin/content/sections/{id:guid}/items", Auth.Staff, "/api/admin/content/sections/11111111-2222-3333-4444-555555555555/items"),
        new("DELETE", "/api/admin/content/sections/{id:guid}/items/{itemId:guid}", Auth.Staff, "/api/admin/content/sections/11111111-2222-3333-4444-555555555555/items/11111111-2222-3333-4444-555555555555"),
        new("PUT", "/api/admin/content/sections/{id:guid}/items/{itemId:guid}", Auth.Staff, "/api/admin/content/sections/11111111-2222-3333-4444-555555555555/items/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/content/settings", Auth.Staff, "/api/admin/content/settings"),
        new("PUT", "/api/admin/content/settings", Auth.Staff, "/api/admin/content/settings"),
        new("GET", "/api/admin/content/translations", Auth.Staff, "/api/admin/content/translations"),
        new("POST", "/api/admin/content/translations", Auth.Staff, "/api/admin/content/translations"),
        new("GET", "/api/admin/leads/", Auth.Staff, "/api/admin/leads"),
        new("GET", "/api/admin/leads/routing", Auth.Staff, "/api/admin/leads/routing"),
        new("PUT", "/api/admin/leads/{id:guid}/next-step", Auth.Staff, "/api/admin/leads/11111111-2222-3333-4444-555555555555/next-step"),
        new("PUT", "/api/admin/leads/{id:guid}/owner", Auth.Staff, "/api/admin/leads/11111111-2222-3333-4444-555555555555/owner"),
        new("PATCH", "/api/admin/leads/{id:guid}/status", Auth.Staff, "/api/admin/leads/11111111-2222-3333-4444-555555555555/status"),
        new("PATCH", "/api/admin/leads/{id:guid}/vip", Auth.Staff, "/api/admin/leads/11111111-2222-3333-4444-555555555555/vip"),
        new("GET", "/api/admin/media/", Auth.Staff, "/api/admin/media"),
        new("POST", "/api/admin/media/", Auth.Staff, "/api/admin/media"),
        new("DELETE", "/api/admin/media/{id:guid}", Auth.Staff, "/api/admin/media/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/admin/media/{id:guid}/cover", Auth.Staff, "/api/admin/media/11111111-2222-3333-4444-555555555555/cover"),
        new("POST", "/api/admin/uploads/", Auth.Staff, "/api/admin/uploads"),
        new("DELETE", "/api/admin/uploads/{id:guid}", Auth.Staff, "/api/admin/uploads/11111111-2222-3333-4444-555555555555"),
        new("GET", "/api/admin/uploads/{id:guid}", Auth.Staff, "/api/admin/uploads/11111111-2222-3333-4444-555555555555"),
        new("POST", "/api/admin/uploads/{id:guid}/complete", Auth.Staff, "/api/admin/uploads/11111111-2222-3333-4444-555555555555/complete"),
        new("PUT", "/api/admin/uploads/{id:guid}/parts/{index:int}", Auth.Staff, "/api/admin/uploads/11111111-2222-3333-4444-555555555555/parts/1"),
        new("GET", "/api/admin/viewings/", Auth.Staff, "/api/admin/viewings"),
        new("PUT", "/api/admin/viewings/{id:guid}/owner", Auth.Staff, "/api/admin/viewings/11111111-2222-3333-4444-555555555555/owner"),
        new("PATCH", "/api/admin/viewings/{id:guid}/status", Auth.Staff, "/api/admin/viewings/11111111-2222-3333-4444-555555555555/status"),
        new("GET", "/api/billing/subscription", Auth.Staff, "/api/billing/subscription"),
        new("POST", "/api/me/avatar", Auth.Staff, "/api/me/avatar"),
        new("GET", "/api/sales/workspace", Auth.Staff, "/api/sales/workspace"),
    };

    public static Route[] With(Auth auth) => All.Where(r => r.Auth == auth).ToArray();
}
