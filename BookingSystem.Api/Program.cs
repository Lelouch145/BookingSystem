using BookingSystem.Api.Database;
using BookingSystem.Api.Migrations;
using BookingSystem.Api.Models;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Expressions;
using BookingSystem.Api.Models.ResponseModel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.OpenApi.Models;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using StackExchange.Redis;
using BookingSystem.Api.Services.Caching;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using BookingSystem.Api.Services.interfaces;
using BookingSystem.Api.Helper;
using Stripe;
using Stripe.V2.Core;
using System.Reflection.Metadata;
using BookingSystem.Api.Services.PaymentProviders;
var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    // Configure JWT Bearer authentication for Swagger UI.
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header

    });

    // Apply the Bearer secutiry scheme globally in Swagger documentation
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
    // Map DateOnly to the OpenApi date format (yyy-MM-dd).
    options.MapType<DateOnly>(() => new OpenApiSchema
    {
       Type = "string",
       Format = "date" 
    }); 
    options.MapType<TimeOnly>(() => new OpenApiSchema
    {
       Type = "string",
       Format = "date" 
    }); 
});
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string"
    + "'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
.AddEntityFrameworkStores<AppDbContext>();

builder.Services.Configure<IdentityOptions>(options =>
{
    options.User.RequireUniqueEmail = true;
});

var redisConnectionString = builder.Configuration.GetConnectionString("redis")
    ?? throw new InvalidOperationException("redis connection string not found");

builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = "redisConnectionString";
});

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
   return ConnectionMultiplexer.Connect(redisConnectionString); 
});
builder.Services.AddSingleton<RedisCacheService>();
builder.Services.AddScoped<CourtService>();
builder.Services.AddScoped<RegisterService>();
builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<JWTService>();
builder.Services.AddScoped<SeedService>();
builder.Services.AddScoped<IBookingService ,BookingService>();
builder.Services.AddScoped<BookingCompletionService>();
builder.Services.AddHostedService<BookingCompletionBackgroundService>();
builder.Services.AddScoped<BookingTimeService>();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<IBookingHoldService, BookingHoldService>();
builder.Services.AddScoped<IPaymentProvider, StripePaymentProvider>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddHostedService<ExpirationBackgroundService>();
var jwtKey = builder.Configuration["JWT:KEY"]
    ?? throw new InvalidOperationException("JWT key is missing");

var issuer = builder.Configuration["JWT:Issuer"]
    ?? throw new InvalidOperationException("JWT issuer is missing");

var audience = builder.Configuration["JWT:Audience"]
    ?? throw new InvalidOperationException("JWT audience is missing");

builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,

            ValidIssuer = issuer,
            ValidAudience = audience,

            IssuerSigningKey =
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(RoleNames.Admin, policy =>
        policy.RequireRole(RoleNames.Admin));
});
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var stripeSecretKey = builder.Configuration["Stripe:SecretKey"]
    ?? throw new InvalidOperationException("Stripe API key is missing.");

builder.Services.AddSingleton(new StripeClient(stripeSecretKey));

var app = builder.Build();

await using var scope = app.Services.CreateAsyncScope();
try
{
    var seedService = scope.ServiceProvider
        .GetRequiredService<SeedService>();

    await seedService.SeedDataAsync();
}
catch(Exception ex)
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    logger.LogError(ex, "Ett fel uppstod när databasen skulle seedas");
}


app.UseAuthentication();
app.UseAuthorization();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.MapPost("/api/createHold", async (IBookingHoldService holdService, DateOnly date, TimeOnly time, int duration, int courtId, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if(userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    string userId = userIdClaim.Value;

    var createHold = await holdService.CreateHoldAsync(date, time, duration, courtId, userId, cancellationToken);

    if(createHold.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(createHold.ErrorMessage);
    }
    return Results.Ok(createHold);
}).RequireAuthorization();

app.MapPost("/api/startPayment", async (IPaymentService service, ClaimsPrincipal user, int bookingId) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if(userIdClaim == null)
    {
        return Results.Unauthorized();
    }

    string userId = userIdClaim.Value;
    var startPayment = await service.StartPaymentAsync(userId, bookingId );

    if(startPayment.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(startPayment.ErrorMessage);
    }
    return Results.Ok(startPayment);
}).RequireAuthorization();
app.MapPost("/api/confirmHold", async (IBookingService bookingService, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if(userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    string userId = userIdClaim.Value;

    var confirm = await bookingService.ConfirmBookingHold(userId, cancellationToken);

    if(confirm.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(confirm.ErrorMessage);
    }

    return Results.Ok(confirm);
}).RequireAuthorization();

app.MapPost("/api/releaseHold", async (IBookingHoldService holdService, ClaimsPrincipal user) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if(userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    string userId = userIdClaim.Value;

    var release = await holdService.ReleaseHoldAsync(userId);

    if(release.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(release.ErrorMessage);
    }
    return Results.Ok(release);
    
}).RequireAuthorization();
app.MapPost("/api/refundPayment", async (IPaymentService service, ClaimsPrincipal user, int bookingId, CancellationToken cancellationToken) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if(userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    string userId = userIdClaim.Value;
    var refund = await service.UserRequestedRefundAsync(userId, bookingId, cancellationToken);

    if(refund.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(refund.ErrorMessage);
    }
    return Results.Ok(refund);
}).RequireAuthorization();

app.MapPost("/api/payments/webhook", async (ILogger<Program> logger, HttpContext context, IConfiguration config, IPaymentService paymentService, CancellationToken cancellationToken) =>
{
    var body = context.Request.Body;

    using var streamReader = new StreamReader(body);

    var readContent = await streamReader.ReadToEndAsync();

    var header = context.Request.Headers;

    var stripeSignature = header["Stripe-Signature"];

    var whsec = config["Stripe:WebhookSecret"];
    if (string.IsNullOrWhiteSpace(whsec))
    {
        logger.LogError("WebhookSecret is not available");
        return Results.Problem();
    }
    Stripe.Event verify;
    try
    {
        verify = EventUtility.ConstructEvent(readContent, stripeSignature, whsec);
    }
    catch(StripeException ex)
    {
        logger.LogWarning(ex, "Stripe webhook signature verification failed");
        return Results.BadRequest();
    }

    switch(verify.Type)
    {
        case EventTypes.CheckoutSessionCompleted:
        case EventTypes.CheckoutSessionAsyncPaymentSucceeded:
        case EventTypes.CheckoutSessionAsyncPaymentFailed:
        if(verify.Data.Object is Stripe.Checkout.Session session)
        {
                if(session.Status == "complete" && session.PaymentStatus == "paid"
                    && (verify.Type == EventTypes.CheckoutSessionCompleted
                    || verify.Type == EventTypes.CheckoutSessionAsyncPaymentSucceeded))
                {
                    var handlePaymentSuccceded = await paymentService.HandleWebhookSucceededAsync(session.Id, cancellationToken);
                    if(handlePaymentSuccceded.ErrorMessage != Error.none
                        && handlePaymentSuccceded.ErrorMessage != Error.RefundIsPending
                        && handlePaymentSuccceded.ErrorMessage != Error.PaymentRequiresAction)
                    {
                        return ErrorMessageHandler.MapError(handlePaymentSuccceded.ErrorMessage);
                    }
                    
                    return Results.Ok(handlePaymentSuccceded);
                }

                if(session.PaymentStatus == "unpaid" 
                    && verify.Type == EventTypes.CheckoutSessionAsyncPaymentFailed)
                {
                    var handlePaymentFailed = await paymentService.HandlePaymentFailedAsync(session.Id);

                    if(handlePaymentFailed.ErrorMessage != Error.none)
                    {
                        return ErrorMessageHandler.MapError(handlePaymentFailed.ErrorMessage);
                    }
                    return Results.Ok(handlePaymentFailed);
                }
                if (verify.Type == EventTypes.CheckoutSessionCompleted)
                {
                    logger.LogInformation(
                    "Checkout session {SessionId} completed without confirmed payment. PaymentStatus: {PaymentStatus}",
                    session.Id,
                    session.PaymentStatus
                    );
                    return Results.Ok();
                }
                logger.LogWarning(
                    "Unexpected session state for Stripe event {EventType}. SessionId: {SessionId}, SessionStatus: {SessionStatus}, PaymentStatus: {PaymentStatus}",
                    verify.Type, session.Id, session.Status, session.PaymentStatus);
                return Results.Problem();
            
        }
        else 
        {

            logger.LogError("Stripe event {EventType} with ID {EventId} does not contain a valid checkout session",
                verify.Type, verify.Id);
            return Results.Problem();
        }
        case EventTypes.RefundCreated:
        case EventTypes.RefundUpdated:
        case EventTypes.RefundFailed:
        if (verify.Data.Object is Refund refund)
        {
            var handleRefund = await paymentService.HandleRefundWebhookAsync(
                refund, cancellationToken);

            var validRefundStatus = handleRefund.ErrorMessage == Error.none
                || handleRefund.ErrorMessage == Error.RefundIsPending
                || handleRefund.ErrorMessage == Error.PaymentRequiresAction
                || handleRefund.ErrorMessage == Error.RefundStatusIsFailed
                || handleRefund.ErrorMessage == Error.StripeRefundStatusIsCanceled;

            if (!validRefundStatus)
            {
                return ErrorMessageHandler.MapError(handleRefund.ErrorMessage);
            }

            return Results.Ok(handleRefund);
        }

        logger.LogError(
            "Stripe event {EventType} with ID {EventId} does not contain a valid refund",
            verify.Type, verify.Id);

        return Results.Problem();
        default:
        
        logger.LogInformation("Unhandled stripe event type :{EventType}", verify.Type);
        break;
        

    }


    logger.LogInformation("Received Stripe webhook event {EventType} with ID {EventId}", verify.Type, verify.Id);
    return Results.Ok();
    

});

app.MapPost("Courts/{courtName}/CreateCourt", async (CourtService court, string courtName, string description, CancellationToken cancellationToken) =>
{
    var result = await court.CreateCourt(courtName, description, cancellationToken);

    if(result.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(result.ErrorMessage);
    }

    return Results.Ok(result);
}).RequireAuthorization(RoleNames.Admin);

app.MapGet("Courts/ShowCourts", (CourtService showCourt, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{
    var isAdmin = user.IsInRole(RoleNames.Admin);

    if (isAdmin)
    {
        return showCourt.ShowCourts(cancellationToken);
    }
    return showCourt.ShowActiveCourts(cancellationToken);


}).RequireAuthorization();

app.MapGet("Courts/Schedule", async (AvailabilityService scheduleService, CancellationToken cancellationToken, DateOnly date, int duration, int courtId) =>
{
    var service = await scheduleService.AvailabilitySchedule(date, duration, courtId, cancellationToken);
    if(service.ErrorMessage != Error.none)
    {
        return Results.BadRequest(service.ErrorMessage);
    }
    var result = service.Times;

    return Results.Ok(result);
}).RequireAuthorization();


app.MapPatch("Courts/{courtName}/disable", async (CourtService disableCourt, string courtName, CancellationToken cancellationToken) =>
{
    var result = await disableCourt.DisableCourt(courtName, cancellationToken);

    if(result.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(result.ErrorMessage);
    }

    return Results.Ok(result);
}).RequireAuthorization(RoleNames.Admin);

app.MapPut("Courts/{courtName}/update", async (CourtService courtUpdate, string courtName, string description, bool IsActive, string findCourt, CancellationToken cancellationToken) =>
{


    var result = await courtUpdate.UpdateCourt(findCourt, courtName, description, IsActive, cancellationToken);
    if(result.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(result.ErrorMessage);
    }
    return Results.Ok();
}).RequireAuthorization(RoleNames.Admin);

app.MapPost("Register", async (RegisterService services, RegisterRequest request) =>
{

    var result = await services.Register(request.Email, request.UserName, request.Password);

    if (result.Success)
    {
        return Results.Ok(result);
    }
    else
    {
        return Results.BadRequest(result);
    }
});

app.MapPost("Login", async (LoginService services, LoginRequest request) =>
{
    var result = await services.LoginAuthentication(request.Email, request.Password);

    if (result.Success)
    {
        return Results.Ok(result);
    }
    else
    {
        return Results.BadRequest(result);
    }
});
app.MapPost("Booking{courtId}/createBooking", async (IBookingService booking, int courtId, DateTime startTime, int duration, ClaimsPrincipal user, CancellationToken cancellationToken) =>
{

    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if (userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    string userId = userIdClaim.Value;

    var result = await booking.CreateBooking(courtId, startTime, duration, userId, cancellationToken, null);

    if(result.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(result.ErrorMessage);
    }
    return Results.Ok(result);



}).RequireAuthorization();

app.MapGet("Booking", async (ClaimsPrincipal user, IBookingService booking, CancellationToken cancellationToken) =>
{
    var isAdmin = user.IsInRole(RoleNames.Admin);

    if (isAdmin)
    {
        var result = await booking.GetAllBookings(cancellationToken);
        return Results.Ok(result);
    }
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if (userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    var userId = userIdClaim.Value;

    var resultUser = await booking.GetUserBookings(userId, cancellationToken);
    return Results.Ok(resultUser);
}).RequireAuthorization();

app.MapPatch("Booking/Cancel", async (ClaimsPrincipal user, IBookingService booking, int bookingId, CancellationToken cancellationToken) =>
{

    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);

    if (userIdClaim == null)
    {
        return Results.Unauthorized();
    }
    var userId = userIdClaim.Value;
    var isAdmin = user.IsInRole(RoleNames.Admin);

    var resultUser = await booking.CancelBooking(userId, bookingId, cancellationToken, isAdmin);

    if(resultUser.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(resultUser.ErrorMessage);
    }
    return Results.Ok(resultUser);
});

app.MapPatch("Booking/UpdateTime", async (ClaimsPrincipal user, IBookingService booking, int bookingId, int duration, DateTime newStartTime, CancellationToken cancellationToken) =>
{
    var userIdClaim = user.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier);
    if (userIdClaim == null)
    {
        return Results.Unauthorized();
    }

    var userId = userIdClaim.Value;
    var isAdmin = user.IsInRole(RoleNames.Admin);

    var result = await booking.RescheduleBooking(userId, bookingId, duration, newStartTime, isAdmin, cancellationToken);

    if(result.ErrorMessage != Error.none)
    {
        return ErrorMessageHandler.MapError(result.ErrorMessage);
    }
    return Results.Ok(result);
}).RequireAuthorization();




app.Run();