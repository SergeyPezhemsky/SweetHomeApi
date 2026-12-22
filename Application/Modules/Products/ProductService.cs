namespace Application.Modules.Products;

public sealed class ProductValidationException(string message) : ArgumentException(message);

public sealed class ProductInUseException()
    : InvalidOperationException("Сначала уберите этот ингредиент из всех рецептов, в которых он используется.");

public sealed class ProductService(IProductRepository repository) : IProductService
{
    public Task<List<Product>> GetListAsync(string userId) => repository.GetListAsync(userId);

    public async Task<Product> CreateAsync(string userId, Product product)
    {
        Prepare(userId, Guid.NewGuid(), product);
        return (await repository.SaveAsync(product, create: true))!;
    }

    public Task<Product?> UpdateAsync(string userId, Guid id, Product product)
    {
        Prepare(userId, id, product);
        return repository.SaveAsync(product, create: false);
    }

    public Task<bool> DeleteAsync(string userId, Guid id) => repository.DeleteAsync(userId, id);

    private static void Prepare(string userId, Guid id, Product product)
    {
        product.UserId = userId;
        product.Id = id;
        product.Name = Clean(product.Name) ?? "";
        product.Notes = Clean(product.Notes);

        if (product.Name.Length is < 1 or > 150)
            throw new ProductValidationException("Введите название длиной от 1 до 150 символов.");
        if (product.Notes?.Length > 4000)
            throw new ProductValidationException("Сократите заметки до 4000 символов.");
        if (product.Kind is not ("product" or "recipe"))
            throw new ProductValidationException("Выберите тип записи — продукт или рецепт.");
        if (product.Kind == "product" && product.Ingredients.Count != 0)
            throw new ProductValidationException("Ингредиенты можно добавлять только в рецепт.");
        if (product.Kind == "recipe" && product.Ingredients.Count is < 1 or > 100)
            throw new ProductValidationException("Укажите от 1 до 100 ингредиентов для рецепта.");

        var seen = new HashSet<Guid>();
        for (var index = 0; index < product.Ingredients.Count; index++)
        {
            var ingredient = product.Ingredients[index];
            if (ingredient.ItemId == Guid.Empty)
                throw new ProductValidationException("Выберите ингредиент из списка.");
            if (ingredient.ItemId == id)
                throw new ProductValidationException("Рецепт нельзя добавить в собственный состав.");
            if (!seen.Add(ingredient.ItemId))
                throw new ProductValidationException("Укажите каждый ингредиент только один раз.");
            ingredient.Amount = Clean(ingredient.Amount);
            if (ingredient.Amount?.Length > 80)
                throw new ProductValidationException("Сократите количество ингредиента до 80 символов.");
            ingredient.Position = index;
            ingredient.UserId = userId;
            ingredient.RecipeId = id;
        }
    }

    private static string? Clean(string? value)
    {
        if (value?.Contains('\0') == true)
            throw new ProductValidationException("Текст содержит недопустимый символ.");
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
