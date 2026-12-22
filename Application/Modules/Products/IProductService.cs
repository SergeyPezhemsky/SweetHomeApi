namespace Application.Modules.Products;

public interface IProductService
{
    Task<List<Product>> GetListAsync(string userId);
    Task<Product> CreateAsync(string userId, Product product);
    Task<Product?> UpdateAsync(string userId, Guid id, Product product);
    Task<bool> DeleteAsync(string userId, Guid id);
}
