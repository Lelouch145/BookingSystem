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
using Xunit.Sdk;

namespace BookingSystem.Tests;

public class UserRequestedRefundTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public UserRequestedRefundTests(DatabaseFixture databaseFixture)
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
    public async Task UserRequestedRefund_Succeeds()
    {
       var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser, _) = await CreateSetupCheckout();
        var cache = helper.DistributedCache();
        var bookingLogger = NullLogger<BookingService>.Instance;
       var paymentModell = new PaymentModell
       {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Paid,
            StripeRefundId = "notNull",
            StripePaymentIntentId = "notNull"
       };
       dbContext.PaymentModell.Add(paymentModell);
       var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
       booking.Status = BookingStatus.Confirmed;
       await dbContext.SaveChangesAsync();
       var bookingService = new BookingService(dbContext, bookingTimeService, 
       cache, bookingLogger, 
       bookingHoldService.Object, dbContextFactory);

        mock.Setup(x => x.CreateRefundAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new StripeRefundResponse
        {
            Success = true,
            RefundId = "notNull",
            PaymentIntentId = paymentModell.StripePaymentIntentId,
            RefundStatus = "succeeded",
            ErrorMessage = Error.none
        });
       var paymentService = new PaymentService(dbContext, mock.Object,
       paymentLogger, dbContextFactory, cache, bookingService);

       var test = await paymentService.UserRequestedRefundAsync(newUser.Id, booking.Id, CancellationToken.None);
       var bookingStatus = await dbContext.Bookings.FirstAsync(x => x.Id == booking.Id);
       var paymentStatus = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == booking.Id);
       var rows = await dbContext.BookingSlots.AnyAsync(x => x.BookingId == booking.Id);

       Assert.Equal(BookingStatus.Cancelled, bookingStatus.Status);
       Assert.Equal(PaymentStatus.Refunded, paymentStatus.Status);
       Assert.False(rows);
       Assert.Equal(Error.none, test.ErrorMessage);

    }
    [Fact]
    public async Task UserRequestedRefund_InvalidState()
    {       
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser, bookingMock) = await CreateSetupCheckout();
        var cache = helper.DistributedCache();
        var bookingLogger = NullLogger<BookingService>.Instance;
       var paymentModell = new PaymentModell
       {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Paid,
            StripeRefundId = "notNull",
            StripePaymentIntentId = "notNull"
       };
       dbContext.PaymentModell.Add(paymentModell);
       var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
       booking.Status = BookingStatus.Confirmed;
       await dbContext.SaveChangesAsync();
       bookingMock.Setup(x => x.CancelBooking(It.IsAny<string>(), 
       It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
       .ReturnsAsync(new CancelBookingOrUpdate
       {
           ErrorMessage = Error.CannotCancelBooking24HoursBeforeTheBooking
       });
       
       var paymentService = new PaymentService(dbContext, mock.Object,
       paymentLogger, dbContextFactory, cache, bookingMock.Object);

       var test = await paymentService.UserRequestedRefundAsync(newUser.Id, booking.Id, CancellationToken.None);
       var bookingStatus = await dbContext.Bookings.FirstAsync(x => x.Id == booking.Id);
       var paymentStatus = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == booking.Id);
       var rows = await dbContext.BookingSlots.AnyAsync(x => x.BookingId == booking.Id);

       Assert.Equal(BookingStatus.Confirmed, bookingStatus.Status);
       Assert.Equal(PaymentStatus.Paid, paymentStatus.Status);
       Assert.True(rows);
       Assert.Equal(Error.CannotCancelBooking24HoursBeforeTheBooking, test.ErrorMessage);
    }
    [Fact]
    public async Task UserRequestedRefund_ConcurrencyResolved()
    {
        
        var (helper, _, dbContext, paymentLogger, mock, _, _,
            dbContextFactory, _, _, newUser, bookingMock) = await CreateSetupCheckout();

        var booking = await dbContext.Bookings
            .FirstAsync(x => x.UserId == newUser.Id);

        booking.Status = BookingStatus.Confirmed;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Paid,
            StripePaymentIntentId = "pi_test",
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();


        bookingMock.Setup(x => x.CancelBooking(
            newUser.Id,
            booking.Id,
            It.IsAny<CancellationToken>(),
            false))
            .Returns(async () =>
            {
                await using var otherContext =
                    await dbContextFactory.CreateDbContextAsync();

                var otherBooking = await otherContext.Bookings
                    .Include(x => x.BookingSlots)
                    .FirstAsync(x => x.Id == booking.Id);

                var otherPayment = await otherContext.PaymentModell
                    .FirstAsync(x => x.Id == payment.Id);

                otherBooking.Status = BookingStatus.Cancelled;
                otherPayment.Status = PaymentStatus.RefundPending;

                otherContext.BookingSlots.RemoveRange(
                    otherBooking.BookingSlots);

                await otherContext.SaveChangesAsync();

                return new CancelBookingOrUpdate
                {
                    ErrorMessage = Error.BookingWasModifiedByAnotherRequest
                };
            });

        mock.Setup(x => x.CreateRefundAsync(
            payment.StripePaymentIntentId,
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeRefundResponse
            {
                Success = true,
                RefundId = "re_test",
                PaymentIntentId = payment.StripePaymentIntentId,
                RefundStatus = "succeeded",
                ErrorMessage = Error.none
            });

        var paymentService = new PaymentService(
            dbContext,
            mock.Object,
            paymentLogger,
            dbContextFactory,
            helper.DistributedCache(),
            bookingMock.Object);


        var result = await paymentService.UserRequestedRefundAsync(
            newUser.Id, booking.Id, CancellationToken.None);


        Assert.True(result.Success);
        Assert.Equal(PaymentStatus.Refunded, result.Status);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal(PaymentStatus.Refunded, savedPayment.Status);
        Assert.Equal("re_test", savedPayment.StripeRefundId);

        mock.Verify(x => x.CreateRefundAsync(
            payment.StripePaymentIntentId,
            It.IsAny<CancellationToken>()), Times.Once);
    }
    [Fact]
    public async Task UserRequestedRefund_ConcurrencyConflict()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser, bookingMock) = await CreateSetupCheckout();
        var cache = helper.DistributedCache();
        var bookingLogger = NullLogger<BookingService>.Instance;
       var paymentModell = new PaymentModell
       {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Paid,
            StripeRefundId = "notNull",
            StripePaymentIntentId = "notNull"
       };
       dbContext.PaymentModell.Add(paymentModell);
       var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
       booking.Status = BookingStatus.Confirmed;
       await dbContext.SaveChangesAsync();
       bookingMock.Setup(x => x.CancelBooking(It.IsAny<string>(), 
       It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
       .ReturnsAsync(new CancelBookingOrUpdate
       {
           ErrorMessage = Error.BookingWasModifiedByAnotherRequest
       });
       
       var paymentService = new PaymentService(dbContext, mock.Object,
       paymentLogger, dbContextFactory, cache, bookingMock.Object);

       var test = await paymentService.UserRequestedRefundAsync(newUser.Id, booking.Id, CancellationToken.None);
       var bookingStatus = await dbContext.Bookings.FirstAsync(x => x.Id == booking.Id);
       var paymentStatus = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == booking.Id);
       var rows = await dbContext.BookingSlots.AnyAsync(x => x.BookingId == booking.Id);

       Assert.Equal(BookingStatus.Confirmed, bookingStatus.Status);
       Assert.Equal(PaymentStatus.Paid, paymentStatus.Status);
       Assert.True(rows);
       Assert.Equal(Error.BookingWasModifiedByAnotherRequest, test.ErrorMessage);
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