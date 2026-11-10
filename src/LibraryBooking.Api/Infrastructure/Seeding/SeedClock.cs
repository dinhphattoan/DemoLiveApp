using NodaTime;

namespace LibraryBooking.Api.Infrastructure.Seeding;

public sealed class SeedClock(Instant initialInstant) : IClock
{
    private readonly object _sync = new();
    private Instant _now = initialInstant;

    public Instant GetCurrentInstant()
    {
        lock (_sync) return _now;
    }

    public void SetInstant(Instant instant)
    {
        lock (_sync) _now = instant;
    }
}
