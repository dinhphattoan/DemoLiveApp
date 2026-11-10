using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Policies;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public enum SettlementRunMode
{
    ReadCatchUp,
    Background
}

public sealed class SettlementService(
    AppDbContext db,
    IUnitOfWork unitOfWork,
    IBookLockRepository bookLocks,
    IClock clock,
    ILogger<SettlementService> logger)
{
    public async Task<SettlementPlan> SettleLockedAsync(
        Booking booking, Instant now, CancellationToken cancellationToken)
    {
        var refunds = await db.Refunds.AsNoTracking()
            .Where(item => item.BookingId == booking.Id)
            .OrderBy(item => item.OccurrenceDate)
            .ToArrayAsync(cancellationToken);
        var ownerName = await db.Users.AsNoTracking()
            .Where(item => item.Id == booking.CreatedByUserId)
            .Select(item => item.Name)
            .SingleAsync(cancellationToken);
        var state = BookingMapping.ToState(booking, ownerName);
        var plan = SettlementPlanner.Plan(state, refunds.Select(item => new RefundDue(
            new RefundRequestKey(item.BookingId, item.OccurrenceDate), item.Amount,
            item.CompletesAt, item.Status)).ToArray(), now);
        if (plan.IsFailure) throw new BookingValidationException(plan.Errors);

        var existingEntries = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.BookingId == booking.Id &&
                item.OccurrenceDate != null &&
                (item.Kind == LedgerKind.Charge || item.Kind == LedgerKind.RefundCompleted))
            .ToDictionaryAsync(item => (item.BookingId!.Value, item.OccurrenceDate!.Value, item.Kind),
                item => item.Id, cancellationToken);
        var newlyAdded = new Dictionary<(long BookingId, LocalDate Date, LedgerKind Kind), LedgerEntry>();

        foreach (var charge in plan.Value.Charges)
        {
            var key = (charge.Key.BookingId, charge.Date, LedgerKind.Charge);
            if (existingEntries.ContainsKey(key)) continue;
            var entry = new LedgerEntry
            {
                UserId = booking.CreatedByUserId,
                Kind = LedgerKind.Charge,
                Amount = -charge.Amount,
                Currency = booking.Currency,
                BookingId = booking.Id,
                OccurrenceDate = charge.Date,
                CreatedAt = charge.ChargedAt,
                Description = $"Booking charge {booking.ReferenceNumber} {charge.Date:yyyy-MM-dd}"
            };
            db.LedgerEntries.Add(entry);
            newlyAdded.Add(key, entry);
        }

        foreach (var completion in plan.Value.RefundCompletions)
        {
            var key = (completion.Key.BookingId, completion.Key.Date, LedgerKind.RefundCompleted);
            if (existingEntries.ContainsKey(key)) continue;
            var entry = new LedgerEntry
            {
                UserId = booking.CreatedByUserId,
                Kind = LedgerKind.RefundCompleted,
                Amount = completion.Amount,
                Currency = booking.Currency,
                BookingId = booking.Id,
                OccurrenceDate = completion.Key.Date,
                CreatedAt = completion.CompletedAt,
                Description = $"Booking refund {booking.ReferenceNumber} {completion.Key.Date:yyyy-MM-dd}"
            };
            db.LedgerEntries.Add(entry);
            newlyAdded.Add(key, entry);
        }

        if (newlyAdded.Count != 0) await db.SaveChangesAsync(cancellationToken);
        foreach (var (key, entry) in newlyAdded) existingEntries[key] = entry.Id;

        var outcomes = plan.Value.UpdatedBooking.Outcomes.ToDictionary(item => item.Date);
        foreach (var charge in plan.Value.Charges)
        {
            if (outcomes.TryGetValue(charge.Date, out var outcome) &&
                existingEntries.TryGetValue((booking.Id, charge.Date, LedgerKind.Charge), out var ledgerId))
                outcomes[charge.Date] = outcome with { ChargeLedgerEntryId = ledgerId };
        }
        ApplyState(booking, plan.Value.UpdatedBooking with
        {
            Outcomes = Array.AsReadOnly(outcomes.Values.OrderBy(item => item.Date).ToArray())
        }, plan.Value.NextDueAt, now);

        foreach (var completion in plan.Value.RefundCompletions)
        {
            var refund = await db.Refunds.SingleAsync(item =>
                item.BookingId == completion.Key.BookingId &&
                item.OccurrenceDate == completion.Key.Date, cancellationToken);
            if (refund.Status == RefundStatus.Completed) continue;
            refund.Status = RefundStatus.Completed;
            refund.CompletedAt = completion.CompletedAt;
            refund.CompletionLedgerEntryId = existingEntries[
                (completion.Key.BookingId, completion.Key.Date, LedgerKind.RefundCompleted)];
        }

        await db.SaveChangesAsync(cancellationToken);
        return plan.Value;
    }

    public async Task<int> SettleAsync(
        IEnumerable<long> bookingIds, SettlementRunMode mode,
        CancellationToken cancellationToken = default)
    {
        var completed = 0;
        foreach (var id in bookingIds.Where(id => id > 0).Distinct().Order())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await unitOfWork.BeginTransactionAsync(cancellationToken);
                var bookId = await db.Bookings.AsNoTracking()
                    .Where(item => item.Id == id)
                    .Select(item => (int?)item.BookId)
                    .SingleOrDefaultAsync(cancellationToken);
                if (bookId is null)
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    continue;
                }

                var lockedBooks = await bookLocks.LockBooksAsync([bookId.Value],
                    skipLocked: mode == SettlementRunMode.Background,
                    cancellationToken);
                if (lockedBooks.Count == 0)
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    continue;
                }

                var booking = await db.Bookings.FromSqlInterpolated(
                        $"SELECT b.*, b.xmin FROM bookings b WHERE b.id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(cancellationToken);
                if (booking is null)
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    continue;
                }

                await SettleLockedAsync(booking, clock.GetCurrentInstant(), cancellationToken);
                await unitOfWork.CommitAsync(cancellationToken);
                completed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                throw;
            }
            catch (Exception exception)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                if (mode == SettlementRunMode.ReadCatchUp)
                {
                    logger.LogError(exception,
                        "Read-time settlement failed for booking {BookingId}; the read will not return stale success.", id);
                    throw;
                }
                logger.LogWarning(exception, "Background settlement failed for booking {BookingId}; it will be retried.", id);
            }
        }

        return completed;
    }

    internal static void ApplyState(Booking booking,
        LibraryBooking.Domain.Scheduling.BookingState state, Instant? nextDueAt, Instant updatedAt)
    {
        booking.StartTime = state.Time.Start!.Value;
        booking.EndTime = state.Time.End!.Value;
        booking.ScheduleType = state.Schedule.Type;
        booking.PeriodStart = state.Schedule.PeriodStart;
        booking.PeriodEnd = state.Schedule.PeriodEnd;
        booking.RecurrenceInterval = state.Schedule.Interval;
        booking.RecurrenceEvery = state.Schedule.Every;
        booking.RecurrenceWeekdays = state.Schedule.Weekdays?.Select(day => (int)day).Order().ToArray();
        booking.RecurrenceDayOfMonth = state.Schedule.DayOfMonth;
        booking.RemovedDates = state.RemovedDates.Order().ToList();
        booking.OccurrenceOutcomes = state.Outcomes.ToList();
        booking.EffectiveFrom = state.EffectiveFrom;
        booking.CancelledAt = state.CancelledAt;
        booking.Status = state.Status;
        booking.NextDueAt = nextDueAt;
        booking.UpdatedAt = updatedAt;
    }
}
