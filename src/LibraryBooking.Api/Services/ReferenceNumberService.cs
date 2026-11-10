using LibraryBooking.Domain.Time;
using LibraryBooking.Infrastructure.Repositories;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class ReferenceNumberService(IReferenceNumberRepository repository)
{
    public async Task<IReadOnlyList<string>> AllocateAsync(
        IReadOnlyList<DateTimeZone> ownerZones, Instant createdAt, CancellationToken cancellationToken)
    {
        var dates = ownerZones.Select(zone => OwnerCalendar.Today(createdAt, zone)).ToArray();
        var requests = dates.GroupBy(date => date).OrderBy(group => group.Key)
            .Select(group => (group.Key, group.Count())).ToArray();
        var allocated = await repository.AllocateAsync(requests, cancellationToken);
        var next = requests.ToDictionary(request => request.Key, _ => 0);
        return dates.Select(date => allocated[date][next[date]++]).ToArray();
    }
}
