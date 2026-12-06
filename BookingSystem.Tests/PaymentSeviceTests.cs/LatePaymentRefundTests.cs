using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;
using BookingSystem.Api.Models.StripeModels;

namespace BookingSystem.Tests;

public class LatePaymentRefundTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public LatePaymentRefundTests(DatabaseFixture databaseFixture)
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
    public async Task LatePaymentRefund_Succeeds()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, _) = await CreateSetupCheckout();
        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id
        );
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(
            x => x.BookingId == booking.Id
        ).ToListAsync();
        dbContext.RemoveRange(slots);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Expired
        }; 
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "placeholder",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntent"
        });
        mock.Setup(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "refund",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            RefundStatus = "succeeded",
            ErrorMessage = Error.none
        });

        var test = await paymentService.LatePaymentRefundAsync(booking.Id, paymentModell.Id, CancellationToken.None);

        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public  async Task LatePaymentRefund_StripePaymentNotPaid()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, _) = await CreateSetupCheckout();
        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id
        );
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(
            x => x.BookingId == booking.Id
        ).ToListAsync();
        dbContext.RemoveRange(slots);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Expired
        }; 
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "placeholder",
            SessionStatus = "notPaid",
            PaymentStatus = "nono",
            PaymentIntentId = "paymentIntent"
        });

        var test = await paymentService.LatePaymentRefundAsync(booking.Id, paymentModell.Id, CancellationToken.None);

        Assert.Equal(Error.StripePaymentStatusIsInvalidForRefund, test.ErrorMessage);
    }
    [Fact]
    public async Task LatePaymentRefund_BookingSlotsExists()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, _) = await CreateSetupCheckout();
        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id
        );
        booking.Status = BookingStatus.Cancelled;

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Expired
        }; 
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        var test = await paymentService.LatePaymentRefundAsync(booking.Id, paymentModell.Id, CancellationToken.None);

        Assert.Equal(Error.BookingSlotsExistAndCannotIssueLatePaymentRefudnAsync, test.ErrorMessage);
    }
    [Fact]
    public async Task LatePaymentRefund_AlreadyRefunded()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser, _) = await CreateSetupCheckout();
        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id
        );
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(
            x => x.BookingId == booking.Id
        ).ToListAsync();
        dbContext.RemoveRange(slots);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Refunded,
            StripeRefundId = "notNull"
        }; 
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "placeholder",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntent"
        });

        var test = await paymentService.LatePaymentRefundAsync(booking.Id, paymentModell.Id, CancellationToken.None);
        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.Equal(PaymentStatus.Refunded, test.Status);
    }
    [Fact]
    public async Task LatePaymentRefund_ConcurrencyConflict()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser, bookingMock) = await CreateSetupCheckout();
        var cache = helper.DistributedCache();
        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id
        );
        booking.Status = BookingStatus.Cancelled;
        var slots = await dbContext.BookingSlots.Where(
            x => x.BookingId == booking.Id
        ).ToListAsync();
        dbContext.RemoveRange(slots);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Expired
        }; 
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "placeholder",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntent"
        });
        var interceptor = new ConcurrencyException();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(dbContext.Database.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options;
        await using var secondContext = new AppDbContext(options);

        var paymentService = new PaymentService(secondContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);
        var test = await paymentService.LatePaymentRefundAsync(booking.Id, paymentModell.Id, CancellationToken.None);

        Assert.Equal(Error.LatePaymentRefundUpdateConcurrencyExceptionFailure, test.ErrorMessage);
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