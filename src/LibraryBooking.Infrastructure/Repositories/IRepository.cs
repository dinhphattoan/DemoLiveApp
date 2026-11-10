namespace LibraryBooking.Infrastructure.Repositories;

public interface IRepository<T> where T : class
{
    // Find returns tracked entities (including pending local changes); Query is read-only.
    ValueTask<T?> GetByIdAsync(object[] keyValues, CancellationToken cancellationToken = default);
    IQueryable<T> Query();
    ValueTask AddAsync(T entity, CancellationToken cancellationToken = default);
    Task AddRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default);
    void Update(T entity);
    void Remove(T entity);
}
