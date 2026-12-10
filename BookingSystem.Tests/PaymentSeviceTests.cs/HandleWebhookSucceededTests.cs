using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;

namespace BookingSystem.Tests;

public class HandleWebhookSucceededTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public HandleWebhookSucceededTests(DatabaseFixture databaseFixture)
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
    public async Task HandleWebhookSucceeded_ConfirmedPayment()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock,
            bookingTimeService, bookingHoldService, dbContextFactory,
            createBooking, paymentService, newUser) = await CreateSetupCheckout();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            StripeCheckOutSessionId = "placeholder",
            StripePaymentIntentId = "paymentIntent",
            Status = PaymentStatus.Pending
        };

        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "placeholder",
                SessionStatus = "complete",
                PaymentStatus = "paid",
                PaymentIntentId = "paymentIntent",
                ErrorMessage = Error.none
            });

        var test = await paymentService.HandleWebhookSucceededAsync(
            paymentModell.StripeCheckOutSessionId,
            CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var bookingSql = await dbContext.Bookings.AsNoTracking()
            .FirstAsync(x => x.Id == createBooking.ClientBooking.Id);

        var paymentSql = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == paymentModell.Id);

        Assert.Equal(BookingStatus.Confirmed, bookingSql.Status);
        Assert.Equal(PaymentStatus.Paid, paymentSql.Status);

        mock.Verify(x => x.CreateRefundAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }
    [Fact]
    public async Task HandleWebhookSucceeded_LatePaymentRefund()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock,
            bookingTimeService, bookingHoldService, dbContextFactory,
            createBooking, paymentService, newUser) = await CreateSetupCheckout();

        var booking = await dbContext.Bookings.FirstAsync(
            x => x.Id == createBooking.ClientBooking.Id);

        booking.Status = BookingStatus.Cancelled;

        var slots = await dbContext.BookingSlots
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        dbContext.RemoveRange(slots);

        var paymentModell = new PaymentModell
        {
            BookingId = booking.Id,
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
                PaymentIntentId = "paymentIntent",
                ErrorMessage = Error.none
            });

        mock.Setup(x => x.CreateRefundAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeRefundResponse
            {
                Success = true,
                RefundId = "refund",
                PaymentIntentId = paymentModell.StripePaymentIntentId,
                RefundStatus = "succeeded",
                ErrorMessage = Error.none
            });

        var test = await paymentService.HandleWebhookSucceededAsync(
            paymentModell.StripeCheckOutSessionId,
            CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var bookingSql = await dbContext.Bookings.AsNoTracking()
            .FirstAsync(x => x.Id == booking.Id);

        var paymentSql = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == paymentModell.Id);

        Assert.Equal(BookingStatus.Cancelled, bookingSql.Status);
        Assert.Equal(PaymentStatus.Refunded, paymentSql.Status);
        Assert.Equal("refund", paymentSql.StripeRefundId);

        mock.Verify(x => x.CreateRefundAsync(
            paymentModell.StripePaymentIntentId,
            It.IsAny<CancellationToken>()), Times.Once);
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