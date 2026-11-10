using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class ReferenceTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    [Fact]
    public async Task Allocation_starts_at_one_continues_per_date_and_formats_unique_references()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var repository = new ReferenceNumberRepository(context);
        var date = TestData.Date;
        var first = await repository.AllocateAsync([(date, 3)]);
        Assert.Equal(["BK2026111000001", "BK2026111000002", "BK2026111000003"], first[date]);
        var counter = await context.BookingReferenceSequences.SingleAsync();
        var more = await repository.AllocateAsync([(date, 2), (date.PlusDays(1), 1)]);
        Assert.Equal(["BK2026111000004", "BK2026111000005"], more[date]);
        Assert.Equal(["BK2026111100001"], more[date.PlusDays(1)]);
        Assert.Equal(5, counter.LastValue);
        await work.CommitAsync();
    }

    [Fact]
    public async Task Rollback_restores_counter_book_inserts_and_other_side_effects()
    {
        await using var context = Fixture.CreateContext();
        await TestData.SeedAsync(context);
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var repository = new ReferenceNumberRepository(context);
        var reference = (await repository.AllocateAsync([(TestData.Date, 1)]))[TestData.Date][0];
        context.Bookings.Add(TestData.Booking(reference));
        context.Branches.Add(new Branch { Name = "Side effect" });
        await work.SaveChangesAsync();
        await work.RollbackAsync();
        Assert.False(await context.Bookings.AnyAsync());
        Assert.False(await context.Branches.AnyAsync());
        Assert.False(await context.BookingReferenceSequences.AnyAsync());
        await work.BeginTransactionAsync();
        Assert.Equal(reference, (await repository.AllocateAsync([(TestData.Date, 1)]))[TestData.Date][0]);
        await work.CommitAsync();
        await work.BeginTransactionAsync();
        await repository.AllocateAsync([(TestData.Date, 2)]);
        await work.RollbackAsync();
        Assert.Equal(1, (await context.BookingReferenceSequences.SingleAsync()).LastValue);
    }

    [Fact]
    public async Task Duplicate_dates_coalesce_and_output_is_in_sorted_date_order()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var date = TestData.Date;
        var result = await new ReferenceNumberRepository(context).AllocateAsync(
            [(date.PlusDays(1), 1), (date, 1), (date, 2)]);
        Assert.Equal([date, date.PlusDays(1)], result.Keys);
        Assert.Equal(3, result[date].Count);
        Assert.Equal("BK2026111000003", result[date][2]);
        await work.CommitAsync();
    }

    [Fact]
    public async Task Concurrent_opposite_date_orders_allocate_distinct_contiguous_blocks_without_deadlock()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<IReadOnlyDictionary<LocalDate, IReadOnlyList<string>>> Allocate(bool reverse)
        {
            await using var context = Fixture.CreateContext();
            await using var work = TestData.Work(context, 10000);
            await work.BeginTransactionAsync(timeout.Token);
            await gate.Task.WaitAsync(timeout.Token);
            var dates = reverse ? new[] { TestData.Date.PlusDays(1), TestData.Date }
                : new[] { TestData.Date, TestData.Date.PlusDays(1) };
            var result = await new ReferenceNumberRepository(context)
                .AllocateAsync(dates.Select(date => (date, 3)).ToArray(), timeout.Token);
            await work.CommitAsync(timeout.Token);
            return result;
        }
        var first = Allocate(true);
        var second = Allocate(false);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        foreach (var date in new[] { TestData.Date, TestData.Date.PlusDays(1) })
        {
            var references = results.SelectMany(result => result[date]).Order().ToArray();
            Assert.Equal(6, references.Distinct().Count());
            Assert.Equal(Enumerable.Range(1, 6).Select(counter =>
                LibraryBooking.Domain.References.ReferenceNumberFormat.Format(date, counter).Value), references);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_counts_fail_without_writing_counters(int count)
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new ReferenceNumberRepository(context).AllocateAsync([(TestData.Date, count)]));
        Assert.False(await context.BookingReferenceSequences.AnyAsync());
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Invalid_dates_are_rejected_and_empty_request_does_not_allocate()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var repository = new ReferenceNumberRepository(context);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.AllocateAsync([(new LocalDate(0, 1, 1), 1)]));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.AllocateAsync([(new LocalDate(2026, 1, 1, CalendarSystem.Julian), 1)]));
        Assert.Empty(await repository.AllocateAsync([]));
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Overflow_rolls_back_whole_transaction_including_earlier_date_blocks()
    {
        await using var context = Fixture.CreateContext();
        context.BookingReferenceSequences.Add(new BookingReferenceSequence { SeqDate = TestData.Date, LastValue = 99999 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        context.Branches.Add(new Branch { Name = "Must roll back" });
        await work.SaveChangesAsync();
        await Assert.ThrowsAsync<SequenceExhaustedException>(() => new ReferenceNumberRepository(context)
            .AllocateAsync([(TestData.Date, 1), (TestData.Date.PlusDays(-1), 1)]));
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.False(await context.Branches.AnyAsync());
        Assert.Equal(99999, (await context.BookingReferenceSequences.SingleAsync()).LastValue);
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Large_block_is_guarded_without_integer_overflow_or_counter_consumption()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        await Assert.ThrowsAsync<SequenceExhaustedException>(() => new ReferenceNumberRepository(context)
            .AllocateAsync([(TestData.Date, int.MaxValue), (TestData.Date, int.MaxValue)]));
        Assert.False(await context.BookingReferenceSequences.AnyAsync());
        await work.RollbackAsync();
    }
}
