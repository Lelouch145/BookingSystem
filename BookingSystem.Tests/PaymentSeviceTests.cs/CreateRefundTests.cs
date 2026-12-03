using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Castle.Core.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;
using BookingSystem.Api.Models.StripeModels;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BookingSystem.Tests;

public class CreateRefundAsyncTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public CreateRefundAsyncTests(DatabaseFixture databaseFixture)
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
    public async Task CreateRefund_Succeeds()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetupCheckout();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.RefundPending,
            StripePaymentIntentId = "placeholder"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.Cancelled;
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "test",
            RefundStatus = "succeeded",
            PaymentIntentId = "placeholder"

        });
        
        var test = await paymentService.CreateRefundAsync(createBooking.ClientBooking.Id, paymentModell.Id, CancellationToken.None);
        var getRefundId = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        Assert.Equal("test", getRefundId.StripeRefundId);
        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public async Task CreateRefund_IsPending()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetupCheckout();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.RefundPending,
            StripePaymentIntentId = "placeholder"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.Cancelled;
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "test",
            RefundStatus = "pending",
            PaymentIntentId = "placeholder"

        });
        
        var test = await paymentService.CreateRefundAsync(createBooking.ClientBooking.Id, paymentModell.Id, CancellationToken.None);
        var getRefundId = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        Assert.Equal("test", getRefundId.StripeRefundId);
        Assert.Equal(Error.RefundIsPending, test.ErrorMessage);
    }
    [Fact]
    public async Task CreateRefund_Fails()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetupCheckout();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.RefundPending,
            StripePaymentIntentId = "placeholder"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.Cancelled;
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "test",
            RefundStatus = "failed",
            PaymentIntentId = "placeholder"

        });
        
        var test = await paymentService.CreateRefundAsync(createBooking.ClientBooking.Id, paymentModell.Id, CancellationToken.None);
        var getRefundId = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        Assert.Equal("test", getRefundId.StripeRefundId);
        Assert.Equal(Error.RefundStatusIsFailed, test.ErrorMessage);
        Assert.False(test.Success);
    }
    [Fact]
    public async Task CreateRefund_AlreadyRefunded()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetupCheckout();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Refunded,
            StripePaymentIntentId = "placeholder",
            StripeRefundId = "notNull"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.Cancelled;
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        
        var test = await paymentService.CreateRefundAsync(createBooking.ClientBooking.Id, paymentModell.Id, CancellationToken.None);
        var getRefundId = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        Assert.Equal("notNull", getRefundId.StripeRefundId);
        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.Equal(getRefundId.Status, paymentModell.Status);
        mock.Verify(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
        Times.Never());
    }
    [Fact]
    public async Task CreateRefund_InvalidState()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetupCheckout();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Expired,
            StripePaymentIntentId = "placeholder"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.Status = BookingStatus.Cancelled;
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        
        var test = await paymentService.CreateRefundAsync(createBooking.ClientBooking.Id, paymentModell.Id, CancellationToken.None);
        var getRefundId = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        Assert.Equal(Error.BookingAndPaymentStatusIsIneligible, test.ErrorMessage);
        mock.Verify(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
        Times.Never());
    }
    [Fact]
public async Task CreateRefund_ConcurrencyConflict()
{
    // Arrange
    var (helper, _, dbContext, paymentLogger, mock, _, _,
        dbContextFactory, _, _, newUser) = await CreateSetupCheckout();

    var booking = await dbContext.Bookings
        .SingleAsync(x => x.UserId == newUser.Id);

    booking.Status = BookingStatus.Cancelled;

    var payment = new PaymentModell
    {
        BookingId = booking.Id,
        Status = PaymentStatus.RefundPending,
        StripePaymentIntentId = "pi_test",
        StripeCheckOutSessionId = "cs_test"
    };

    dbContext.PaymentModell.Add(payment);

    await dbContext.SaveChangesAsync();

    mock.Setup(x => x.CreateRefundAsync(
        payment.StripePaymentIntentId,
        It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "re_test",
            PaymentIntentId = payment.StripePaymentIntentId,
            RefundStatus = "succeeded"
        });

    var interceptor = new ConcurrencyException();
    var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(dbContext.Database.GetConnectionString())
        .AddInterceptors(interceptor)
        .Options;

    await using var concurrencyContext = new AppDbContext(options);

    var bookingMock = new Mock<IBookingService>();
    var paymentService = new PaymentService(
        concurrencyContext,
        mock.Object,
        paymentLogger,
        dbContextFactory,
        helper.DistributedCache(),
        bookingMock.Object);

    // Act
    var result = await paymentService.CreateRefundAsync(
        booking.Id,
        payment.Id,
        CancellationToken.None);

    // Assert
    Assert.False(result.Success);
    Assert.Equal(
        Error.RefundFailureConcurrencyConflict,
        result.ErrorMessage);

    var savedPayment = await dbContext.PaymentModell
        .AsNoTracking()
        .SingleAsync(x => x.Id == payment.Id);

    Assert.Equal(PaymentStatus.RefundPending, savedPayment.Status);
    Assert.Null(savedPayment.StripeRefundId);

    mock.Verify(x => x.CreateRefundAsync(
        payment.StripePaymentIntentId,
        It.IsAny<CancellationToken>()), Times.Once);
}

    private async Task<(HelperUnit helper, StripeClient stripeClient, AppDbContext dbContext, Microsoft.Extensions.Logging.ILogger<PaymentService> paymentLogger, Mock<IPaymentProvider> mock, BookingTimeService bookingTimeService, Mock<IBookingHoldService> bookingHoldService, IDbContextFactory<AppDbContext> dbContextFactory, BookingResult createBooking, PaymentService paymentService, ApplicationUser newUser)> CreateSetupCheckout()
    {
        var helperClass = new RedisHelper();
        var(helper, dbContext, bookingTimeService, logger, connection, database, courtName, newCourt, newUser, duration, date, bookingTime, dbContextFactory) = await helperClass.CreateSetup();
        var cache = helper.DistributedCache();
        var bookingDate = date.ToDateTime(bookingTime);
        var bookingServiceLogger =  NullLogger<BookingService>.Instance;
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