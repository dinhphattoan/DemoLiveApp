using System.Text.Json.Serialization;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Serialization.SystemTextJson;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IClock>(SystemClock.Instance);
builder.Services.AddDbContext<AppDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException("Set ConnectionStrings:Default using environment variables or API user-secrets.");
    AppDbContext.Configure((DbContextOptionsBuilder<AppDbContext>)options, connectionString);
});
builder.Services.AddOptions<BookingPersistenceOptions>()
    .BindConfiguration("Booking")
    .Validate(options => options.LockTimeoutMs > 0, "Booking:LockTimeoutMs must be positive.")
    .Validate(options => options.LockBatchSize > 0, "Booking:LockBatchSize must be positive.")
    .ValidateOnStart();
builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IBookLockRepository, BookLockRepository>();
builder.Services.AddScoped<IRuleSetLockRepository, RuleSetLockRepository>();
builder.Services.AddScoped<IReferenceNumberRepository, ReferenceNumberRepository>();
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.ConfigureForNodaTime(DateTimeZoneProviders.Tzdb);
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
});
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddCors(options =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                              uri.Scheme is not ("http" or "https") ||
                              uri.Host.Contains('*') ||
                              uri.GetLeftPart(UriPartial.Authority) != origin))
        throw new InvalidOperationException("Cors:AllowedOrigins must contain explicit HTTP(S) origins without paths or wildcards.");
    options.AddDefaultPolicy(policy =>
    {
        if (origins.Length != 0) policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
    });
});

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.MapControllers();
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
await app.RunAsync();

public partial class Program;
