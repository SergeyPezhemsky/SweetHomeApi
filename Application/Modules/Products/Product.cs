namespace Application.Modules.Products;

public sealed class Product
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Notes { get; set; }
    public List<RecipeIngredient> Ingredients { get; set; } = [];
}

public sealed class RecipeIngredient
{
    public string UserId { get; set; } = "";
    public Guid RecipeId { get; set; }
    public Guid ItemId { get; set; }
    public int Position { get; set; }
    public string? Amount { get; set; }
}
