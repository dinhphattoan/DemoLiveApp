using System.Text.Json.Serialization;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Api.Infrastructure.Seeding;
using LibraryBooking.Api.Services;
using LibraryBooking.Api.Hosted;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using LibraryBooking.Infrastructure.Identity;
using LibraryBooking.Infrastructure.Seeding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Serialization.SystemTextJson;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto);

builder.Services.AddOptions<AuthOptions>().BindConfiguration("Auth")
    .Validate(options => options.CookieSameSite is SameSiteMode.Strict or SameSiteMode.Lax or SameSiteMode.None,
        "Auth:CookieSameSite must be Strict, Lax or None.")
    .Validate(options => Enum.IsDefined(options.CookieSecure), "Auth:CookieSecure is invalid.")
    .Validate(options => options.CookieSameSite != SameSiteMode.None || options.CookieSecure == CookieSecurePolicy.Always,
        "SameSite=None requires Auth:CookieSecure=Always.")
    .ValidateOnStart();
builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options => options.User.RequireUniqueEmail = true)
    .AddEntityFrameworkStores<AppDbContext>();
builder.Services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
    .Configure<IOptions<AuthOptions>>((options, auth) =>
{
    options.Cookie.Name = "LibraryBooking.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = auth.Value.CookieSameSite;
    options.Cookie.SecurePolicy = auth.Value.CookieSecure;
    options.Events.OnRedirectToLogin = context => AuthProblems.WriteAsync(context.HttpContext, 401, "unauthenticated");
    options.Events.OnRedirectToAccessDenied = context => AuthProblems.WriteAsync(context.HttpContext, 403, "forbidden_role");
});
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
builder.Services.AddAuthorization(options => options.FallbackPolicy =
    new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddHostedService<RoleSeeder>();
builder.Services.AddSingleton<DemoConfiguration>();
builder.Services.AddScoped<AccountProvisioner>();
builder.Services.AddScoped<ReferenceDataSeeder>();
builder.Services.AddScoped<DemoUserSeeder>();
builder.Services.AddScoped<DemoBookingSeeder>();
builder.Services.AddHostedService<DataSeedHostedService>();
builder.Services.AddAntiforgery();
builder.Services.AddOptions<AntiforgeryOptions>().Configure<IOptions<AuthOptions>>((options, auth) =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "LibraryBooking.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = auth.Value.CookieSameSite;
    options.Cookie.SecurePolicy = auth.Value.CookieSecure;
});
if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddSingleton(new AdjustableClock(SystemClock.Instance.GetCurrentInstant()));
    builder.Services.AddSingleton<IClock>(services => services.GetRequiredService<AdjustableClock>());
    builder.Services.AddSingleton<IAdjustableClock>(services => services.GetRequiredService<AdjustableClock>());
}
else
{
    builder.Services.AddSingleton<IClock>(SystemClock.Instance);
}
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
    .Validate(options => options.MaxPeriodDays > 0, "Booking:MaxPeriodDays must be positive.")
    .ValidateOnStart();
builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IBookLockRepository, BookLockRepository>();
builder.Services.AddScoped<IRuleSetLockRepository, RuleSetLockRepository>();
builder.Services.AddScoped<IReferenceNumberRepository, ReferenceNumberRepository>();
builder.Services.AddScoped<ReferenceNumberService>();
builder.Services.AddScoped<SettlementService>();
builder.Services.AddScoped<SettlementCatchUp>();
builder.Services.AddScoped<BalanceService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddOptions<SettlementOptions>()
    .BindConfiguration("Settlement")
    .Validate(options => options.IntervalSeconds > 0, "Settlement:IntervalSeconds must be positive.")
    .Validate(options => options.BatchSize > 0, "Settlement:BatchSize must be positive.")
    .ValidateOnStart();
builder.Services.AddHostedService<SettlementBackgroundService>();
builder.Services.AddScoped<BookingCommandService>();
builder.Services.AddScoped<RosterService>();
builder.Services.AddScoped<BookingQueryService>();
builder.Services.AddControllers(options => options.Filters.Add<AntiforgeryFilter>())
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = context =>
    {
        var problem = new ValidationProblemDetails(context.ModelState)
        {
            Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
        };
        return new BadRequestObjectResult(problem);
    }).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.ConfigureForNodaTime(DateTimeZoneProviders.Tzdb);
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
});
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    if (context.ProblemDetails.Status == 400 && context.ProblemDetails is ValidationProblemDetails)
        context.ProblemDetails.Extensions.TryAdd("code", "validation");
});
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
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
await app.RunAsync();

public partial class Program;