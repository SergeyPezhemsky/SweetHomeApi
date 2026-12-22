using Application.Modules.Auth;
using Application.Modules.Products;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using SweetHomeApi.Controllers.Products.Dto;

namespace SweetHomeApi.Controllers.Products;

[ApiController]
[Authorize]
[Route("api/v1/products")]
public sealed class ProductsController(IProductService service, UserManager<ApplicationUser> users) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetList()
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        var items = await service.GetListAsync(userId);
        return Ok(items.Select(ProductDto.FromProduct).ToArray());
    }

    [HttpPost]
    [Consumes("application/json")]
    public async Task<IActionResult> Create(UpsertProductDto dto)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        try
        {
            var item = await service.CreateAsync(userId, dto.ToProduct());
            return Created($"/api/v1/products/{item.Id}", ProductDto.FromProduct(item));
        }
        catch (ProductValidationException ex) { return InvalidProduct(ex); }
    }

    [HttpPut("{id:guid}")]
    [Consumes("application/json")]
    public async Task<IActionResult> Update(Guid id, UpsertProductDto dto)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        try
        {
            var item = await service.UpdateAsync(userId, id, dto.ToProduct());
            return item is null ? NotFound() : Ok(ProductDto.FromProduct(item));
        }
        catch (ProductValidationException ex) { return InvalidProduct(ex); }
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        try
        {
            return await service.DeleteAsync(userId, id) ? NoContent() : NotFound();
        }
        catch (ProductInUseException ex)
        {
            return Conflict(new ProblemDetails { Status = 409, Detail = ex.Message });
        }
    }

    private BadRequestObjectResult InvalidProduct(ProductValidationException ex) =>
        BadRequest(new ProblemDetails { Status = 400, Detail = ex.Message });
}
