using NodaTime;

namespace LibraryBooking.Api.Infrastructure;

public interface IAdjustableClock : IClock
{
    void SetInstant(Instant instant);
    void Advance(Duration duration);
}

public sealed class AdjustableClock(Instant initialInstant) : IAdjustableClock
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

    public void Reset(Instant instant) => SetInstant(instant);

    public void Advance(Duration duration)
    {
        lock (_sync) _now += duration;
    }
}
