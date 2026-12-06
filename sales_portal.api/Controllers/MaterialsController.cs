using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.IService;

namespace sales_portal.api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class MaterialsController : ControllerBase
{
    private readonly IMaterialService _materialService;
    private readonly IAuditContext _audit;

    public MaterialsController(IMaterialService materialService, IAuditContext audit)
    {
        _materialService = materialService;
        _audit = audit;
    }

    [HttpGet]
    public async Task<ActionResult<object>> GetMaterials(
        [FromQuery] string? search,
        [FromQuery] string? category,
        [FromQuery] bool? isActive,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken = default)
    {
        if (page.HasValue || pageSize.HasValue)
        {
            return Ok(await _materialService.GetPagedAsync(
                search,
                category,
                isActive,
                page ?? 1,
                pageSize ?? 20,
                cancellationToken));
        }

        return Ok(await _materialService.GetAllAsync(
            search,
            category,
            isActive,
            cancellationToken));
    }

    [HttpGet("lookup")]
    public async Task<ActionResult<PaginatedResultDto<MaterialLookupItemDto>>> Lookup(
        [FromQuery] LookupQueryDto query,
        CancellationToken cancellationToken)
    {
        return Ok(await _materialService.LookupAsync(query, cancellationToken));
    }

    [HttpGet("next-code")]
    public async Task<ActionResult<NextCodeDto>> GetNextCode(CancellationToken cancellationToken)
    {
        return Ok(await _materialService.GetNextCodeAsync(cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<MaterialDto>> GetMaterial(
        Guid id,
        CancellationToken cancellationToken)
    {
        var material = await _materialService.GetByIdAsync(id, cancellationToken);
        return material == null ? NotFound() : Ok(material);
    }

    [Audit(AuditActions.MaterialCreated)]
    [HttpPost]
    [Authorize(Policy = Policies.CatalogCreate)]
    public async Task<ActionResult<MaterialDto>> CreateMaterial(
        [FromBody] UpsertMaterialDto request,
        CancellationToken cancellationToken)
    {
        var material = await _materialService.CreateAsync(request, cancellationToken);
        _audit.SetEntity("material", material.Id, $"{material.ItemCode} {material.Name}");
        return CreatedAtAction(nameof(GetMaterial), new { id = material.Id }, material);
    }

    [Audit(AuditActions.MaterialUpdated)]
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.CatalogEdit)]
    public async Task<ActionResult<MaterialDto>> UpdateMaterial(
        Guid id,
        [FromBody] UpsertMaterialDto request,
        CancellationToken cancellationToken)
    {
        var material = await _materialService.UpdateAsync(id, request, cancellationToken);
        if (material is not null) _audit.SetEntity("material", material.Id, $"{material.ItemCode} {material.Name}");
        return material == null ? NotFound() : Ok(material);
    }

    [Audit(AuditActions.MaterialDeleted)]
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CatalogDelete)]
    public async Task<IActionResult> DeleteMaterial(
        Guid id,
        CancellationToken cancellationToken)
    {
        var material = await _materialService.GetByIdAsync(id, cancellationToken);
        _audit.SetEntity("material", id, material is null ? null : $"{material.ItemCode} {material.Name}");
        return await _materialService.DeleteAsync(id, cancellationToken)
            ? NoContent()
            : NotFound();
    }
}
