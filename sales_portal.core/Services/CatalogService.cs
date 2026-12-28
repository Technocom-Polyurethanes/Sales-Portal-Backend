using Microsoft.EntityFrameworkCore;
using sales_portal.core.Caching;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

public class CatalogService : ICatalogService
{
    private static readonly string[] BootstrapRegions = [CacheRegions.Catalog];

    // The offer catalog also holds every material, so material writes drop it as well.
    private static readonly string[] OfferSnapshotRegions = [CacheRegions.Catalog, CacheRegions.Materials];

    private readonly IReferenceDataCache _cache;
    private readonly IRepository<PaymentTerm> _paymentTerms;
    private readonly IRepository<PackageType> _packageTypes;
    private readonly IRepository<BankAccount> _bankAccounts;
    private readonly IRepository<CompanySettings> _companySettings;
    private readonly IRepository<WorkspaceSettings> _workspaceSettings;
    private readonly IRepository<Customer> _customers;
    private readonly IRepository<User> _users;
    private readonly IRepository<Material> _materials;

    public CatalogService(
        IRepository<PaymentTerm> paymentTerms,
        IRepository<PackageType> packageTypes,
        IRepository<BankAccount> bankAccounts,
        IRepository<CompanySettings> companySettings,
        IRepository<WorkspaceSettings> workspaceSettings,
        IRepository<Customer> customers,
        IRepository<User> users,
        IRepository<Material> materials,
        IReferenceDataCache? cache = null)
    {
        _cache = cache ?? NoReferenceDataCache.Instance;
        _paymentTerms = paymentTerms;
        _packageTypes = packageTypes;
        _bankAccounts = bankAccounts;
        _companySettings = companySettings;
        _workspaceSettings = workspaceSettings;
        _customers = customers;
        _users = users;
        _materials = materials;
    }

    public Task<CatalogBootstrapDto> GetBootstrapAsync(CancellationToken cancellationToken)
    {
        return _cache.GetOrCreateAsync(
            "catalog:bootstrap",
            BootstrapRegions,
            () => LoadBootstrapAsync(CancellationToken.None));
    }

    public async Task<PaymentTermDto> CreatePaymentTermAsync(
        UpsertPaymentTermDto dto,
        CancellationToken cancellationToken)
    {
        ValidatePaymentTerm(dto);

        var term = new PaymentTerm { Code = $"custom-{Guid.NewGuid():N}"[..15] };
        ApplyPaymentTerm(term, dto);

        await _paymentTerms.AddAsync(term);
        await _paymentTerms.SaveChangesAsync(cancellationToken);
        _cache.Invalidate(CacheRegions.Catalog);

        return MapPaymentTerm(term);
    }

    public async Task<PaymentTermDto> UpdatePaymentTermAsync(
        Guid id,
        UpsertPaymentTermDto dto,
        CancellationToken cancellationToken)
    {
        ValidatePaymentTerm(dto);

        var term = await _paymentTerms.GetByIdAsync(id)
            ?? throw new NotFoundException("Payment term was not found.");

        ApplyPaymentTerm(term, dto);
        _paymentTerms.Update(term);
        await _paymentTerms.SaveChangesAsync(cancellationToken);
        _cache.Invalidate(CacheRegions.Catalog);

        return MapPaymentTerm(term);
    }

    private static void ValidatePaymentTerm(UpsertPaymentTermDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Label))
        {
            throw new ValidationException("Payment term name in English is required.");
        }

        if (string.IsNullOrWhiteSpace(dto.LabelAr))
        {
            throw new ValidationException("Payment term name in Arabic is required.");
        }

        if (dto.Days is < 0 or > 365)
        {
            throw new ValidationException("Payment term days must be between 0 and 365.");
        }

        if ((dto.Conditions?.Length ?? 0) > 800 || (dto.ConditionsAr?.Length ?? 0) > 800)
        {
            throw new ValidationException("Payment conditions must be 800 characters or fewer.");
        }
    }

    private static void ApplyPaymentTerm(PaymentTerm term, UpsertPaymentTermDto dto)
    {
        term.Label = dto.Label.Trim();
        term.LabelAr = dto.LabelAr.Trim();
        term.Days = dto.Days;
        term.IsActive = dto.IsActive;
        term.Conditions = string.IsNullOrWhiteSpace(dto.Conditions) ? null : dto.Conditions.Trim();
        term.ConditionsAr = string.IsNullOrWhiteSpace(dto.ConditionsAr) ? null : dto.ConditionsAr.Trim();
    }

    private static PaymentTermDto MapPaymentTerm(PaymentTerm term) => new()
    {
        Id = term.Id,
        Code = term.Code,
        Label = term.Label,
        LabelAr = term.LabelAr,
        Days = term.Days,
        IsActive = term.IsActive,
        Conditions = term.Conditions,
        ConditionsAr = term.ConditionsAr
    };

    private async Task<CatalogBootstrapDto> LoadBootstrapAsync(CancellationToken cancellationToken)
    {
        var paymentTerms = await _paymentTerms.GetAll()
            .AsNoTracking()
            .Where(pt => pt.IsActive)
            .OrderBy(pt => pt.Days)
            .ThenBy(pt => pt.Label)
            .Select(pt => new PaymentTermDto
            {
                Id = pt.Id,
                Code = pt.Code,
                Label = pt.Label,
                LabelAr = pt.LabelAr,
                Days = pt.Days,
                IsActive = pt.IsActive,
                Conditions = pt.Conditions,
                ConditionsAr = pt.ConditionsAr
            })
            .ToListAsync(cancellationToken);

        var packageTypes = await _packageTypes.GetAll()
            .AsNoTracking()
            .Where(pt => pt.IsActive)
            .OrderBy(pt => pt.Name)
            .Select(pt => new PackageTypeDto
            {
                Id = pt.Id,
                Name = pt.Name,
                NameAr = pt.NameAr,
                IsActive = pt.IsActive
            })
            .ToListAsync(cancellationToken);

        var bankAccounts = await _bankAccounts.GetAll()
            .AsNoTracking()
            .Where(account => account.IsActive)
            .OrderBy(account => account.SortOrder)
            .Select(account => new BankAccountDto
            {
                Id = account.Id,
                Bank = account.Bank,
                BankAr = account.BankAr,
                Branch = account.Branch,
                BranchAr = account.BranchAr,
                AccountHolderName = account.AccountHolderName,
                AccountHolderNameAr = account.AccountHolderNameAr,
                AccountNumber = account.AccountNumber,
                Swift = account.Swift,
                Iban = account.Iban,
                Currency = account.Currency,
                SortOrder = account.SortOrder,
                IsActive = account.IsActive
            })
            .ToListAsync(cancellationToken);

        var company = await _companySettings.GetAll()
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        var workspace = await _workspaceSettings.GetAll()
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        return new CatalogBootstrapDto
        {
            PaymentTerms = paymentTerms,
            PackageTypes = packageTypes,
            BankAccounts = bankAccounts,
            CompanySettings = company == null ? null : MapCompany(company),
            WorkspaceSettings = workspace == null ? null : MapWorkspace(workspace)
        };
    }

    public async Task<OfferCatalog> GetOfferCatalogAsync(
        Guid? customerId,
        Guid? createdByUserId,
        CancellationToken cancellationToken)
    {
        var customer = customerId.HasValue
            ? await _customers.GetAll()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == customerId.Value, cancellationToken)
            : null;

        var createdBy = createdByUserId.HasValue
            ? await _users.GetAll()
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == createdByUserId.Value, cancellationToken)
            : null;

        // Everything below changes rarely and is read on every calculation, so it is loaded once
        // and shared. The entities are read-only here: nothing attaches them to a DbContext.
        var snapshot = await _cache.GetOrCreateAsync(
            "catalog:offer-snapshot",
            OfferSnapshotRegions,
            () => LoadOfferSnapshotAsync(CancellationToken.None));

        return new OfferCatalog
        {
            Customer = customer,
            CreatedBy = createdBy,
            Materials = snapshot.Materials,
            PackageTypes = snapshot.PackageTypes,
            PaymentTerms = snapshot.PaymentTerms,
            BankAccounts = snapshot.BankAccounts.Where(account => account.IsActive).ToList(),
            InactiveBankAccounts = snapshot.BankAccounts.Where(account => !account.IsActive).ToList(),
            CompanySettings = snapshot.CompanySettings,
            WorkspaceSettings = snapshot.WorkspaceSettings
        };
    }

    private async Task<OfferCatalogSnapshot> LoadOfferSnapshotAsync(CancellationToken cancellationToken)
    {
        var materials = await _materials.GetAll()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var packageTypes = await _packageTypes.GetAll()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var paymentTerms = await _paymentTerms.GetAll()
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var bankAccounts = await _bankAccounts.GetAll()
            .AsNoTracking()
            .OrderBy(account => account.SortOrder)
            .ToListAsync(cancellationToken);

        var companySettings = await _companySettings.GetAll()
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        var workspaceSettings = await _workspaceSettings.GetAll()
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);

        return new OfferCatalogSnapshot(
            materials,
            packageTypes,
            paymentTerms,
            bankAccounts,
            companySettings,
            workspaceSettings);
    }

    private sealed record OfferCatalogSnapshot(
        IReadOnlyList<Material> Materials,
        IReadOnlyList<PackageType> PackageTypes,
        IReadOnlyList<PaymentTerm> PaymentTerms,
        IReadOnlyList<BankAccount> BankAccounts,
        CompanySettings? CompanySettings,
        WorkspaceSettings? WorkspaceSettings);

    private static CompanySettingsDto MapCompany(CompanySettings company)
    {
        return new CompanySettingsDto
        {
            Id = company.Id,
            Name = company.Name,
            NameAr = company.NameAr,
            Tagline = company.Tagline,
            TaglineAr = company.TaglineAr,
            FormCode = company.FormCode,
            ReferencePrefix = company.ReferencePrefix,
            Address = company.Address,
            Phone = company.Phone,
            Email = company.Email,
            LogoUrl = company.LogoUrl,
            LogoWidthMm = company.LogoWidthMm,
            LogoHeightMm = company.LogoHeightMm
        };
    }

    private static WorkspaceSettingsDto MapWorkspace(WorkspaceSettings workspace)
    {
        return new WorkspaceSettingsDto
        {
            Id = workspace.Id,
            RemindBeforeExpiry = workspace.RemindBeforeExpiry,
            DaysBeforeExpiry = workspace.DaysBeforeExpiry,
            DefaultCurrency = workspace.DefaultCurrency,
            DefaultTaxPercent = workspace.DefaultTaxPercent,
            DefaultPaymentTermId = workspace.DefaultPaymentTermId,
            DefaultDocumentLanguage = workspace.DefaultDocumentLanguage,
            ErpNextUrl = workspace.ErpNextUrl
        };
    }
}
