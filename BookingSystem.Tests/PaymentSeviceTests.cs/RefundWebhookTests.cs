using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualBasic;
using Moq;
using Stripe;

namespace BookingSystem.Tests;

public class RefundWebhookTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public RefundWebhookTests(DatabaseFixture databaseFixture)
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
    public async Task RefundWebhook_Succeeded()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, bookingMock) = await CreateSetupCheckout();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Amount = 300m,
            Status = PaymentStatus.RefundPending
        };
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == booking.Id).ToListAsync();
        dbContext.RemoveRange(slots);
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        var refund = new Refund
        {
            Id = "test",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            Amount = (long)(paymentModell.Amount * 100m),
            Status = "succeeded"
        };

        var test = await paymentService.HandleRefundWebhookAsync(refund, CancellationToken.None);
        Assert.Equal(PaymentStatus.Refunded, paymentModell.Status);
        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Theory]
    [InlineData("requires_action", Error.PaymentRequiresAction)]
    [InlineData("pending", Error.RefundIsPending)]
    public async Task RefundWebhook_RequiresAction_Pending(string status, Error error)
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, bookingMock) = await CreateSetupCheckout();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Amount = 300m,
            Status = PaymentStatus.RefundPending
        };
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == booking.Id).ToListAsync();
        dbContext.RemoveRange(slots);
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        var refund = new Refund
        {
            Id = "test",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            Amount = (long)(paymentModell.Amount * 100m),
            Status = status
        };

        var test = await paymentService.HandleRefundWebhookAsync(refund, CancellationToken.None);
        Assert.Equal(PaymentStatus.RefundPending, paymentModell.Status);
        Assert.Equal(error, test.ErrorMessage);
    }
    [Theory]
    [InlineData("failed", Error.RefundStatusIsFailed)]
    [InlineData("canceled", Error.StripeRefundStatusIsCanceled)]
    public async Task RefundWebhook_Failed_AlreadyRefunded(string status, Error error)
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, bookingMock) = await CreateSetupCheckout();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Amount = 300m,
            Status = PaymentStatus.RefundPending
        };
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == booking.Id).ToListAsync();
        dbContext.RemoveRange(slots);
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        var refund = new Refund
        {
            Id = "test",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            Amount = (long)(paymentModell.Amount * 100m),
            Status = status
        };

        var test = await paymentService.HandleRefundWebhookAsync(refund, CancellationToken.None);
        Assert.Equal(PaymentStatus.RefundPending, paymentModell.Status);
        Assert.Equal(error, test.ErrorMessage);
    }
    [Fact]
    public async Task RefundWebhook_AlreadyRefunded()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, bookingMock) = await CreateSetupCheckout();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Amount = 300m,
            Status = PaymentStatus.Refunded,
            StripeRefundId = "test"
        };
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == booking.Id).ToListAsync();
        dbContext.RemoveRange(slots);
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        var refund = new Refund
        {
            Id = "test",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            Amount = (long)(paymentModell.Amount * 100m),
            Status = "pending"
        };

        var test = await paymentService.HandleRefundWebhookAsync(refund, CancellationToken.None);
        Assert.Equal(PaymentStatus.Refunded, paymentModell.Status);
        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public async Task RefundWebhook_ConcurrencyConflict()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser, bookingMock) = await CreateSetupCheckout();
        var cache = helper.DistributedCache();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Amount = 300m,
            Status = PaymentStatus.RefundPending
        };
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == booking.Id).ToListAsync();
        dbContext.RemoveRange(slots);
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        var refund = new Refund
        {
            Id = "test",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            Amount = (long)(paymentModell.Amount * 100m),
            Status = "pending"
        };

        var interceptor = new ConcurrencyException();
        var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(dbContext.Database.GetConnectionString())
        .AddInterceptors(interceptor)
        .Options;

        await using var secondContext = new AppDbContext(options);

        var paymentService = new PaymentService(secondContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);
        var test = await paymentService.HandleRefundWebhookAsync(refund, CancellationToken.None);
        Assert.Equal(PaymentStatus.RefundPending, paymentModell.Status);
        Assert.Equal(Error.HandleRefundWebhookConcurrencyFailed, test.ErrorMessage);
    }

    private async Task<(HelperUnit helper, StripeClient stripeClient, AppDbContext dbContext, ILogger<PaymentService> paymentLogger, Mock<IPaymentProvider> mock, BookingTimeService bookingTimeService, Mock<IBookingHoldService> bookingHoldService, IDbContextFactory<AppDbContext> dbContextFactory, BookingResult createBooking, PaymentService paymentService, ApplicationUser newUser, Mock<IBookingService> bookingMock)> CreateSetupCheckout()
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


        return(helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, bookingMock);
    }
}