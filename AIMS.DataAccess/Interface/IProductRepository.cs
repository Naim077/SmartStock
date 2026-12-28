using AIMS.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AIMS.DataAccess.Interface
{
    public interface IProductRepository
    {
        Task<List<Product>> GetAllAsync();
        Task<Product?> GetByIdAsync(long productId);
        Task AddAsync(Product product);
        Task AddRangeAsync(IReadOnlyCollection<Product> products);
        Task UpdateAsync(Product product);
        Task DeleteAsync(long productId);
    }
}
