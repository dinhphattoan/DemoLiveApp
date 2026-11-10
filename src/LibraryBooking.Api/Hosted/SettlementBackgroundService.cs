using LibraryBooking.Api.Services;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;

namespace LibraryBooking.Api.Hosted;

public sealed class SettlementBackgroundService(
    IServiceScopeFactory scopes,
    IClock clock,
    IOptions<SettlementOptions> options,
    ILogger<SettlementBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.IntervalSeconds));
        do
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Settlement batch selection failed; it will be retried next tick.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessBatchAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settlement = scope.ServiceProvider.GetRequiredService<SettlementService>();
        var now = clock.GetCurrentInstant();
        var batchSize = options.Value.BatchSize;
        var dueBookings = await db.Bookings.AsNoTracking()
            .Where(item => item.Status == BookingStatus.Active && item.NextDueAt <= now)
            .OrderBy(item => item.NextDueAt).ThenBy(item => item.Id)
            .Select(item => item.Id).Take(batchSize).ToArrayAsync(token);
        var dueRefunds = await db.Refunds.AsNoTracking()
            .Where(item => item.Status == RefundStatus.InProgress && item.CompletesAt <= now)
            .OrderBy(item => item.CompletesAt).ThenBy(item => item.BookingId)
            .Select(item => item.BookingId).Distinct().Take(batchSize).ToArrayAsync(token);
        var dueIds = dueBookings.Concat(dueRefunds).Distinct().Order().ToArray();
        await settlement.SettleAsync(dueIds, SettlementRunMode.Background, token);
    }
}
