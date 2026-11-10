using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LibraryBooking.Infrastructure.Repositories;

public sealed class Repository<T>(AppDbContext context) : IRepository<T> where T : class
{
    public ValueTask<T?> GetByIdAsync(object[] keyValues, CancellationToken cancellationToken = default) =>
        context.Set<T>().FindAsync(keyValues, cancellationToken);

    public IQueryable<T> Query() => context.Set<T>().AsNoTracking();

    public async ValueTask AddAsync(T entity, CancellationToken cancellationToken = default) =>
        await context.Set<T>().AddAsync(entity, cancellationToken);

    public Task AddRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) =>
        context.Set<T>().AddRangeAsync(entities, cancellationToken);

    public void Update(T entity) => context.Set<T>().Update(entity);
    public void Remove(T entity) => context.Set<T>().Remove(entity);
}
