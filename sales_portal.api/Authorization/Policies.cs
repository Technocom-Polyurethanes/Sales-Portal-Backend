using Microsoft.AspNetCore.Authorization;
using sales_portal.domain.Enums;

namespace sales_portal.api.Authorization;

/// <summary>
/// The role matrix, in one place. Every protected endpoint names one of these policies,
/// so changing what a role may do is a one-line change here.
///
/// Admin       - everything.
/// Sales       - create offers and purchase orders; view catalogs and create/delete catalog items.
/// Accountant  - data import and every catalogue feature; offers and POs are read only.
/// Reviewer    - view documents and review queue; approve, request changes, or revoke reviews.
/// </summary>
public static class Policies
{
    /// <summary>Users screen and user management API.</summary>
    public const string ManageUsers = nameof(ManageUsers);

    /// <summary>Create, edit, revise and change the status of offers.</summary>
    public const string OffersWrite = nameof(OffersWrite);

    /// <summary>Create, edit, revise and change the status of purchase orders.</summary>
    public const string PurchaseOrdersWrite = nameof(PurchaseOrdersWrite);

    /// <summary>Delete a purchase order.</summary>
    public const string PurchaseOrdersDelete = nameof(PurchaseOrdersDelete);

    /// <summary>Approve, request changes, or revoke document reviews.</summary>
    public const string ReviewAct = nameof(ReviewAct);

    /// <summary>View the review queue and summary.</summary>
    public const string ReviewsView = nameof(ReviewsView);

    /// <summary>Bypass workflow locks and release unapproved documents for printing.</summary>
    public const string AdminOverride = nameof(AdminOverride);

    /// <summary>Create a customer, material or bank account.</summary>
    public const string CatalogCreate = nameof(CatalogCreate);

    /// <summary>Edit an existing customer, material or bank account.</summary>
    public const string CatalogEdit = nameof(CatalogEdit);

    /// <summary>Delete a customer, material or bank account.</summary>
    public const string CatalogDelete = nameof(CatalogDelete);

    /// <summary>Delete an offer. Deactivated users are kept, so this is not a user policy.</summary>
    public const string OffersDelete = nameof(OffersDelete);

    /// <summary>Data import: templates, preview, commit and history.</summary>
    public const string Import = nameof(Import);

    /// <summary>Company settings.</summary>
    public const string SettingsWrite = nameof(SettingsWrite);

    public static void Register(AuthorizationOptions options)
    {
        Add(options, ManageUsers, UserRole.Admin);
        Add(options, OffersWrite, UserRole.Admin, UserRole.Sales);
        Add(options, PurchaseOrdersWrite, UserRole.Admin, UserRole.Sales);
        Add(options, PurchaseOrdersDelete, UserRole.Admin, UserRole.Sales);
        Add(options, ReviewAct, UserRole.Admin, UserRole.Reviewer);
        Add(options, ReviewsView, UserRole.Admin, UserRole.Sales, UserRole.Reviewer);
        Add(options, AdminOverride, UserRole.Admin);
        Add(options, CatalogCreate, UserRole.Admin, UserRole.Sales, UserRole.Accountant);
        Add(options, CatalogEdit, UserRole.Admin, UserRole.Accountant);
        Add(options, CatalogDelete, UserRole.Admin, UserRole.Sales, UserRole.Accountant);
        Add(options, OffersDelete, UserRole.Admin, UserRole.Sales);
        Add(options, Import, UserRole.Admin, UserRole.Accountant);
        Add(options, SettingsWrite, UserRole.Admin);
    }

    private static void Add(AuthorizationOptions options, string name, params UserRole[] roles)
    {
        options.AddPolicy(name, policy => policy
            .RequireAuthenticatedUser()
            .RequireRole(roles.Select(role => role.ToString())));
    }
}
