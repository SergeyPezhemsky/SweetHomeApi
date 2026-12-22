using Application.Modules.Products;
using Application.Modules.Widgets.Seeds;

namespace SweetHomeApi.Tests.Products;

public class ProductServiceTests
{
    [Fact]
    public async Task RecipesReuseReferencesWithIndependentAmountsAndOrder()
    {
        var service = new ProductService(new RecordingRepository());
        var oil = await service.CreateAsync("user", new Product { Name = " Масло ", Kind = "product" });
        var sauce = await service.CreateAsync("user", Recipe("Песто", (oil.Id, "50 мл")));
        var first = await service.CreateAsync("user", Recipe("Паста", (sauce.Id, " 2 ст. л. "), (oil.Id, "10 мл")));
        var second = await service.CreateAsync("user", Recipe("Салат", (oil.Id, " "), (sauce.Id, "1 ч. л.")));

        Assert.Equal("Масло", oil.Name);
        Assert.NotEqual(Guid.Empty, oil.Id);
        Assert.Equal([sauce.Id, oil.Id], first.Ingredients.Select(i => i.ItemId));
        Assert.Equal([0, 1], first.Ingredients.Select(i => i.Position));
        Assert.Equal("2 ст. л.", first.Ingredients[0].Amount);
        Assert.Equal("1 ч. л.", second.Ingredients[1].Amount);
        Assert.Null(second.Ingredients[0].Amount);
        Assert.All(first.Ingredients, i =>
        {
            Assert.Equal(first.Id, i.RecipeId);
            Assert.Equal("user", i.UserId);
        });
    }

    [Fact]
    public async Task InvalidInputNeverReachesStorage()
    {
        var repository = new RecordingRepository();
        var service = new ProductService(repository);
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        Product[] invalid =
        [
            new() { Kind = "product", Name = "  " },
            new() { Kind = "product", Name = new string('a', 151) },
            new() { Kind = "product", Name = "Сыр", Notes = new string('a', 4001) },
            new() { Kind = "dish", Name = "Сыр" },
            new() { Kind = "product", Name = "Сыр", Ingredients = [new() { ItemId = other }] },
            Recipe("Без состава"),
            Recipe("Самоссылка", (id, null)),
            Recipe("Пустая ссылка", (Guid.Empty, null)),
            Recipe("Повтор", (other, null), (other, "2")),
            Recipe("Слишком длинное количество", (other, new string('a', 81))),
            Recipe("Недопустимый символ", (other, "1\0г")),
            Recipe("Переполнение", Enumerable.Range(0, 101).Select(_ => (Guid.NewGuid(), (string?)null)).ToArray())
        ];
        foreach (var item in invalid)
            await Assert.ThrowsAsync<ProductValidationException>(() => service.UpdateAsync("user", id, item));
        Assert.Empty(repository.Writes);
    }

    [Fact]
    public void ProductsWidgetIsAvailableToNewAndExistingUsers()
    {
        var defaults = DefaultMainWidgets.GetDefaultWidgets("user");
        var widget = Assert.Single(defaults, x => x.Alias == "products");
        Assert.Contains("products", DefaultMainWidgets.BackfilledAliases);
        var added = DefaultMainWidgets.CreateBackfilledWidget("products", "user", 15);
        Assert.NotNull(added);
        Assert.Equal(15, added.Order);
        Assert.Equal("user", added.UserId);
        Assert.Equal("Продукты", added.Name);
        Assert.Equal(widget.Name, added.Name);
        Assert.False(widget.Hide);
        Assert.False(added.Hide);
    }

    private static Product Recipe(string name, params (Guid Id, string? Amount)[] ingredients) => new()
    {
        Name = name,
        Kind = "recipe",
        Ingredients = ingredients.Select(i => new RecipeIngredient { ItemId = i.Id, Amount = i.Amount }).ToList()
    };

    private sealed class RecordingRepository : IProductRepository
    {
        public List<Product> Writes { get; } = [];

        public Task<Product?> SaveAsync(Product product, bool create)
        {
            Writes.Add(product);
            return Task.FromResult<Product?>(product);
        }

        public Task<List<Product>> GetListAsync(string userId) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string userId, Guid id) => throw new NotSupportedException();
    }
}
