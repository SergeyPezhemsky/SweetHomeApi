using Application.Modules.Products;

namespace SweetHomeApi.Controllers.Products.Dto;

public sealed class IngredientDto
{
    public Guid ItemId { get; set; }
    public string? Amount { get; set; }
}

public class UpsertProductDto
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Notes { get; set; }
    public List<IngredientDto> Ingredients { get; set; } = [];

    public Product ToProduct() => new()
    {
        Name = Name,
        Kind = Kind,
        Notes = Notes,
        Ingredients = Ingredients.Select(row => new RecipeIngredient
        {
            ItemId = row?.ItemId ?? Guid.Empty,
            Amount = row?.Amount
        }).ToList()
    };
}

public sealed class ProductDto : UpsertProductDto
{
    public Guid Id { get; set; }

    public static ProductDto FromProduct(Product item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        Kind = item.Kind,
        Notes = item.Notes,
        Ingredients = item.Ingredients.OrderBy(row => row.Position)
            .Select(row => new IngredientDto { ItemId = row.ItemId, Amount = row.Amount }).ToList()
    };
}
