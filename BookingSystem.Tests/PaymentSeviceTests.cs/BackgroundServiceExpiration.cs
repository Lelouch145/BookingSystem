using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;
using BookingSystem.Api.Models.Enums;

namespace BookingSystem.Tests;

public class BackgroundServiceTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public BackgroundServiceTests(DatabaseFixture databaseFixture)
    {
        _databaseFixture = databaseFixture;
    }

    public async Task InitializeAsync()
    {
        await _databaseFixture.ResetDatabaseAsync();
    }
    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task BackgroundService_ProcessesExpiredBookings()
    {
        var (helper, stripeClient, dbContext, paymentLogger, _, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetupCheckout();
        var logger = NullLogger<ExpirationBackgroundService>.Instance;
        var services = new ServiceCollection();
        
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await dbContext.SaveChangesAsync();
        services.AddScoped<AppDbContext>(_ => dbContextFactory.CreateDbContext());
        var mock = new Mock<IPaymentService>();
        services.AddScoped<IPaymentService>(_ => mock.Object);

        var completed = new TaskCompletionSource<bool>
        (TaskCreationOptions.RunContinuationsAsynchronously);

        mock.Setup(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, It.IsAny<CancellationToken>()))
        .Callback(() => completed.TrySetResult(true))
        .ReturnsAsync(new ExpirationModel
        {
            Success = true,
            Expiration = ExpirationOutcome.Expired
        });

        await using var provider = services.BuildServiceProvider();

        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();


        var backgroundService = new ExpirationBackgroundService(scopeFactory, logger);

        await backgroundService.StartAsync(CancellationToken.None);

        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await backgroundService.StopAsync(CancellationToken.None);
        }

        mock.Verify(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, 
            It.IsAny<CancellationToken>()), Times.Once());
        
    }
    [Fact]
    public async Task BackgroundService_IgnoresActiveBookings()
    {
        var (helper, stripeClient, dbContext, paymentLogger, _, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetupCheckout();
        var logger = NullLogger<ExpirationBackgroundService>.Instance;
        var services = new ServiceCollection();
        
        var expiredBooking = new Booking
        {
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1),
            UserId = newUser.Id,
            CourtId = createBooking.ClientBooking.CourtId,
            Status = BookingStatus.PendingPayment
        };
        dbContext.Bookings.Add(expiredBooking);
        await dbContext.SaveChangesAsync();
        services.AddScoped<AppDbContext>(_ => dbContextFactory.CreateDbContext());
        var mock = new Mock<IPaymentService>();
        var completed = new TaskCompletionSource<bool>
        (TaskCreationOptions.RunContinuationsAsynchronously);

        mock.Setup(x => x.HandlePaymentExpirationAsync(expiredBooking.Id, It.IsAny<CancellationToken>()))
        .Callback(() => completed.TrySetResult(true))
        .ReturnsAsync(new ExpirationModel
        {
            Success = true,
            Expiration = ExpirationOutcome.Expired
        });
        services.AddScoped<IPaymentService>(_ => mock.Object);

        await using var provider = services.BuildServiceProvider();

        var scopedFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var backgroundService = new ExpirationBackgroundService(scopedFactory, logger);

        await backgroundService.StartAsync(CancellationToken.None);

        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await backgroundService.StopAsync(CancellationToken.None);
        }
        mock.Verify(x => x.HandlePaymentExpirationAsync(expiredBooking.Id, It.IsAny<CancellationToken>())
        ,Times.Once());

        mock.Verify(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, It.IsAny<CancellationToken>()),
        Times.Never());
    }
    [Theory]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Completed)]
    [InlineData(BookingStatus.Confirmed)]
    public async Task BackgroundService_IgnoresHandleBookings(BookingStatus status)
    {
        var (helper, stripeClient, dbContext, paymentLogger, _, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetupCheckout();
        var logger = NullLogger<ExpirationBackgroundService>.Instance;
        var services = new ServiceCollection();
        
        var expiredBooking = new Booking
        {
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1),
            UserId = newUser.Id,
            CourtId = createBooking.ClientBooking.CourtId,
            Status = status
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.PendingPayment;
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        dbContext.Bookings.Add(expiredBooking);
        await dbContext.SaveChangesAsync();

        services.AddScoped<AppDbContext>(_ => dbContextFactory.CreateDbContext());
        var mock = new Mock<IPaymentService>();
        var completed = new TaskCompletionSource<bool>
        (TaskCreationOptions.RunContinuationsAsynchronously);

        mock.Setup(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, It.IsAny<CancellationToken>()))
        .Callback(() => completed.TrySetResult(true))
        .ReturnsAsync(new ExpirationModel
        {
            Success = true,
            Expiration = ExpirationOutcome.Expired
        });
        services.AddScoped<IPaymentService>(_ => mock.Object);

        await using var provider = services.BuildServiceProvider();

        var scopedFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var backgroundService = new ExpirationBackgroundService(scopedFactory, logger);

        await backgroundService.StartAsync(CancellationToken.None);

        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await backgroundService.StopAsync(CancellationToken.None);
        }

        mock.Verify(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, It.IsAny<CancellationToken>()),
        Times.Once());

        mock.Verify(x => x.HandlePaymentExpirationAsync(expiredBooking.Id, It.IsAny<CancellationToken>()),
        Times.Never());
    }
    [Fact]
    public async Task BackgroundService_ContinuesAfterException()
    {
        var (helper, stripeClient, dbContext, paymentLogger, _, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetupCheckout();
        var logger = NullLogger<ExpirationBackgroundService>.Instance;
        var services = new ServiceCollection();
        
        var expiredBooking = new Booking
        {
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1),
            UserId = newUser.Id,
            CourtId = createBooking.ClientBooking.CourtId,
            Status = BookingStatus.PendingPayment
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.PendingPayment;
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        dbContext.Bookings.Add(expiredBooking);
        await dbContext.SaveChangesAsync();

        services.AddScoped<AppDbContext>(_ => dbContextFactory.CreateDbContext());
        var mock = new Mock<IPaymentService>();
        var completed = new TaskCompletionSource<bool>
        (TaskCreationOptions.RunContinuationsAsynchronously);

        mock.SetupSequence(x => x.HandlePaymentExpirationAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
        .ThrowsAsync(new DbUpdateException())
        .ReturnsAsync(() =>
        {
            completed.TrySetResult(true);

            return new ExpirationModel
            {
                Success = true,
                Expiration = ExpirationOutcome.Expired
            };
        });
        
        services.AddScoped<IPaymentService>(_ => mock.Object);

        await using var provider = services.BuildServiceProvider();

        var scopedFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var backgroundService = new ExpirationBackgroundService(scopedFactory, logger);

        await backgroundService.StartAsync(CancellationToken.None);

        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await backgroundService.StopAsync(CancellationToken.None);
        }

        mock.Verify(x => x.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, It.IsAny<CancellationToken>()),
        Times.Once());

        mock.Verify(x => x.HandlePaymentExpirationAsync(expiredBooking.Id, It.IsAny<CancellationToken>()),
        Times.Once());
    
    }
    private async Task<(HelperUnit helper, StripeClient stripeClient, AppDbContext dbContext, ILogger<PaymentService> paymentLogger, Mock<IPaymentProvider> mock, BookingTimeService bookingTimeService, Mock<IBookingHoldService> bookingHoldService, IDbContextFactory<AppDbContext> dbContextFactory, BookingResult createBooking, PaymentService paymentService, ApplicationUser newUser)> CreateSetupCheckout()
    {
        var helperClass = new RedisHelper();
        var(helper, dbContext, bookingTimeService, logger, connection, database, courtName, newCourt, newUser, duration, date, bookingTime, dbContextFactory) = await helperClass.CreateSetup();
        var cache = helper.DistributedCache();
        var bookingDate = date.ToDateTime(bookingTime);
        var bookingServiceLogger = NullLogger<BookingService>.Instance;
        var bookingHoldService = new Mock<IBookingHoldService>();
        var bookingService = new BookingService(dbContext, bookingTimeService, cache, bookingServiceLogger, bookingHoldService.Object, dbContextFactory);

        var holdService = new BookingHoldService(bookingTimeService, connection, dbContext, logger);
        var createHold = await holdService.CreateHoldAsync(date, bookingTime, duration, newCourt.Id, newUser.Id, CancellationToken.None);
        var createBooking = await bookingService.CreateBooking(newCourt.Id, bookingDate, duration, newUser.Id, CancellationToken.None, createHold.HoldId);

        var mock = new Mock<IPaymentProvider>();
        var paymentLogger = NullLogger<PaymentService>.Instance;
        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);
        var stripeClient = new StripeClient();


        return(helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser);
    }
}