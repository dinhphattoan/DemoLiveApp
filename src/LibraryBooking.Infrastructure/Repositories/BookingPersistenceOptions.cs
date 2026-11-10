namespace LibraryBooking.Infrastructure.Repositories;

public sealed class BookingPersistenceOptions
{
    public int LockTimeoutMs { get; set; } = 5000;
    public int LockBatchSize { get; set; } = 1000;
    public int MaxPeriodDays { get; set; } = 366;
}
