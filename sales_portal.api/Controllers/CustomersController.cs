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
public class CustomersController : ControllerBase
{
    private readonly ICustomerService _customerService;
    private readonly IAuditContext _audit;

    public CustomersController(ICustomerService customerService, IAuditContext audit)
    {
        _customerService = customerService;
        _audit = audit;
    }

    [HttpGet]
    public async Task<ActionResult<object>> GetCustomers(
        [FromQuery] string? search,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken = default)
    {
        if (page.HasValue || pageSize.HasValue)
        {
            return Ok(await _customerService.GetPagedAsync(
                search,
                page ?? 1,
                pageSize ?? 20,
                cancellationToken));
        }

        return Ok(await _customerService.GetAllAsync(search, cancellationToken));
    }

    [HttpGet("{id:guid}/offers")]
    public async Task<ActionResult<PaginatedResultDto<OfferListItemDto>>> GetCustomerOffers(
        Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _customerService.GetOffersAsync(id, page, pageSize, cancellationToken));
    }

    [HttpGet("lookup")]
    public async Task<ActionResult<PaginatedResultDto<CustomerLookupItemDto>>> Lookup(
        [FromQuery] LookupQueryDto query,
        CancellationToken cancellationToken)
    {
        return Ok(await _customerService.LookupAsync(query, cancellationToken));
    }

    [HttpGet("next-code")]
    public async Task<ActionResult<NextCodeDto>> GetNextCode(CancellationToken cancellationToken)
    {
        return Ok(await _customerService.GetNextCodeAsync(cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CustomerDetailDto>> GetCustomer(
        Guid id,
        CancellationToken cancellationToken)
    {
        var customer = await _customerService.GetByIdWithHistoryAsync(id, cancellationToken);
        return customer == null ? NotFound() : Ok(customer);
    }

    [Audit(AuditActions.CustomerCreated)]
    [HttpPost]
    [Authorize(Policy = Policies.CatalogCreate)]
    public async Task<ActionResult<CustomerDetailDto>> CreateCustomer(
        [FromBody] UpsertCustomerDto request,
        CancellationToken cancellationToken)
    {
        var customer = await _customerService.CreateAsync(request, cancellationToken);
        _audit.SetEntity("customer", customer.Id, customer.Name);
        return CreatedAtAction(nameof(GetCustomer), new { id = customer.Id }, customer);
    }

    [Audit(AuditActions.CustomerUpdated)]
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.CatalogEdit)]
    public async Task<ActionResult<CustomerDetailDto>> UpdateCustomer(
        Guid id,
        [FromBody] UpsertCustomerDto request,
        CancellationToken cancellationToken)
    {
        var customer = await _customerService.UpdateAsync(id, request, cancellationToken);
        if (customer is not null) _audit.SetEntity("customer", customer.Id, customer.Name);
        return customer == null ? NotFound() : Ok(customer);
    }

    [Audit(AuditActions.CustomerDeleted)]
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CatalogDelete)]
    public async Task<IActionResult> DeleteCustomer(
        Guid id,
        CancellationToken cancellationToken)
    {
        var customer = await _customerService.GetByIdWithHistoryAsync(id, cancellationToken);
        _audit.SetEntity("customer", id, customer?.Name);
        return await _customerService.DeleteAsync(id, cancellationToken)
            ? NoContent()
            : NotFound();
    }
}
