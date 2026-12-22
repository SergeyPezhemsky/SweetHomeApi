using Application.Modules.Products;
using Microsoft.EntityFrameworkCore;

namespace Persistance.Repositories;

public sealed class ProductRepository(SweetHomeDbContext db) : IProductRepository
{
    public Task<List<Product>> GetListAsync(string userId) =>
        db.Products.AsNoTracking().Where(item => item.UserId == userId)
            .Include(item => item.Ingredients)
            .OrderBy(item => item.Name).ThenBy(item => item.Id)
            .ToListAsync();

    public async Task<Product?> SaveAsync(Product product, bool create)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await LockCatalogAsync(product.UserId);

        Product? existing = null;
        if (!create)
        {
            existing = await db.Products.Include(item => item.Ingredients)
                .SingleOrDefaultAsync(item => item.UserId == product.UserId && item.Id == product.Id);
            if (existing is null) return null;
            if (existing.Kind != product.Kind)
                throw new ProductValidationException("Тип уже созданной записи изменить нельзя.");
        }

        var ids = product.Ingredients.Select(row => row.ItemId).ToArray();
        if (ids.Length > 0)
        {
            var count = await db.Products.CountAsync(item => item.UserId == product.UserId && ids.Contains(item.Id));
            if (count != ids.Length)
                throw new ProductValidationException("Один из ингредиентов недоступен. Выберите его заново.");
            if (!create && await WouldCreateCycleAsync(product.UserId, product.Id, ids))
                throw new ProductValidationException("Один из выбранных рецептов уже содержит этот рецепт в своём составе.");
        }

        if (existing is null)
            db.Products.Add(product);
        else
        {
            existing.Name = product.Name;
            existing.Notes = product.Notes;
            existing.Ingredients.RemoveAll(row => !ids.Contains(row.ItemId));
            var retained = existing.Ingredients.ToDictionary(row => row.ItemId);
            foreach (var row in product.Ingredients)
            {
                if (retained.TryGetValue(row.ItemId, out var current))
                {
                    current.Amount = row.Amount;
                    current.Position = row.Position;
                }
                else existing.Ingredients.Add(row);
            }
        }

        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return product;
    }

    public async Task<bool> DeleteAsync(string userId, Guid id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await LockCatalogAsync(userId);
        if (await db.RecipeIngredients.AnyAsync(row => row.UserId == userId && row.ItemId == id))
            throw new ProductInUseException();

        var deleted = await db.Products.Where(item => item.UserId == userId && item.Id == id).ExecuteDeleteAsync();
        await transaction.CommitAsync();
        return deleted == 1;
    }

    // Проверка состава и запись должны видеть все предыдущие изменения этого пользователя.
    private Task LockCatalogAsync(string userId) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"products:" + userId}))");

    // Поднимаемся от изменяемого рецепта к блюдам, в состав которых он уже входит.
    private Task<bool> WouldCreateCycleAsync(string userId, Guid recipeId, Guid[] ingredientIds) =>
        db.Database.SqlQuery<bool>($"""
            WITH RECURSIVE parents(id) AS (
                SELECT "RecipeId" FROM "RecipeIngredients"
                WHERE "UserId" = {userId} AND "ItemId" = {recipeId}
                UNION
                SELECT r."RecipeId" FROM "RecipeIngredients" r
                JOIN parents p ON p.id = r."ItemId"
                WHERE r."UserId" = {userId}
            )
            SELECT EXISTS (SELECT 1 FROM parents WHERE id = ANY({ingredientIds})) AS "Value"
            """).SingleAsync();
}
