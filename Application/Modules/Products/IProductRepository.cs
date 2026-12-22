namespace Application.Modules.Products;

public interface IProductRepository
{
    Task<List<Product>> GetListAsync(string userId);
    Task<Product?> SaveAsync(Product product, bool create);
    Task<bool> DeleteAsync(string userId, Guid id);
}
