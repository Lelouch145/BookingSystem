
using BookingSystem.Api.Database;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BookingSystem.Tests;

public class CancelBookingTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public CancelBookingTests(DatabaseFixture databaseFixture)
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
    public async Task CancelBooking_NoPayments_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        Assert.False(await dbContext.PaymentModell
            .AnyAsync(x => x.BookingId == booking.Id));

        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancelBooking_OnlyHistoricalPayments_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var expiredPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Expired
        };

        var failedPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Failed
        };

        var refundedPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Refunded,
            StripeRefundId = "re_test"
        };

        dbContext.PaymentModell.AddRange(
            expiredPayment, failedPayment, refundedPayment);

        await dbContext.SaveChangesAsync();

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var payments = await dbContext.PaymentModell
            .AsNoTracking()
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        Assert.Equal(3, payments.Count);

        Assert.Equal(PaymentStatus.Expired,
            payments.Single(x => x.Id == expiredPayment.Id).Status);

        Assert.Equal(PaymentStatus.Failed,
            payments.Single(x => x.Id == failedPayment.Id).Status);

        Assert.Equal(PaymentStatus.Refunded,
            payments.Single(x => x.Id == refundedPayment.Id).Status);

        Assert.Equal("re_test",
            payments.Single(x => x.Id == refundedPayment.Id).StripeRefundId);

        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancelBooking_MultipleActivePayments_Fails()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var initialStatus = booking.Status;
        var expiresAtUtc = booking.ExpiresAtUtc;

        var pendingPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_pending"
        };

        var processingPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "cs_processing"
        };

        dbContext.PaymentModell.AddRange(
            pendingPayment, processingPayment);

        await dbContext.SaveChangesAsync();

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(Error.InvalidPaymentState, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, initialStatus, 2, expiresAtUtc);

        var payments = await dbContext.PaymentModell
            .AsNoTracking()
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        Assert.Equal(2, payments.Count);

        Assert.Equal(PaymentStatus.Pending,
            payments.Single(x => x.Id == pendingPayment.Id).Status);

        Assert.Equal(PaymentStatus.Processing,
            payments.Single(x => x.Id == processingPayment.Id).Status);

        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancelBooking_ActiveAndValidHistoricalPayments_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var historicPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Cancelled,
            StripeCheckOutSessionId = "cs_historic"
        };

        var activePayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_active"
        };

        dbContext.PaymentModell.AddRange(
            historicPayment, activePayment);

        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_historic"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_historic",
                SessionStatus = "expired",
                PaymentStatus = "unpaid",
                ErrorMessage = Error.none
            });

        mock.Setup(x => x.GetPaymentStatusAsync("cs_active"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_active",
                SessionStatus = "expired",
                PaymentStatus = "unpaid",
                ErrorMessage = Error.none
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Expired, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var payments = await dbContext.PaymentModell
            .AsNoTracking()
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        Assert.Equal(2, payments.Count);

        Assert.Equal(PaymentStatus.Expired,
            payments.Single(x => x.Id == historicPayment.Id).Status);

        Assert.Equal(PaymentStatus.Expired,
            payments.Single(x => x.Id == activePayment.Id).Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_historic"),
            Times.Once());

        mock.Verify(x => x.GetPaymentStatusAsync("cs_active"),
            Times.Once());

        mock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CancelBooking_ActiveAndUnverifiedHistoricalPayment_Fails()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var initialStatus = booking.Status;
        var expiresAtUtc = booking.ExpiresAtUtc;

        var historicPayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Cancelled,
            StripeCheckOutSessionId = "cs_historic"
        };

        var activePayment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_active"
        };

        dbContext.PaymentModell.AddRange(
            historicPayment, activePayment);

        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_historic"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_historic",
                SessionStatus = "complete",
                PaymentStatus = "paid",
                ErrorMessage = Error.none
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.False(result.Success);

        Assert.Equal(
            Error.PaymentExpirationNotChangedWaitingFurtherValidation,
            result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, initialStatus, 2, expiresAtUtc);

        var payments = await dbContext.PaymentModell
            .AsNoTracking()
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        Assert.Equal(2, payments.Count);

        Assert.Equal(PaymentStatus.Cancelled,
            payments.Single(x => x.Id == historicPayment.Id).Status);

        Assert.Equal(PaymentStatus.Pending,
            payments.Single(x => x.Id == activePayment.Id).Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_historic"),
            Times.Once());

        mock.Verify(x => x.GetPaymentStatusAsync("cs_active"),
            Times.Never());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_OpenUnpaidPayment_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "open",
                PaymentStatus = "unpaid"
            });

        mock.Setup(x => x.ExpireCheckoutSessionAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "expired",
                PaymentStatus = "unpaid"
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Expired, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Expired, savedPayment.Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"), Times.Once());
        mock.Verify(x => x.ExpireCheckoutSessionAsync("cs_test"), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_ExpiredUnpaidPayment_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "expired",
                PaymentStatus = "unpaid"
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Expired, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Expired, savedPayment.Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"), Times.Once());

        mock.Verify(x => x.ExpireCheckoutSessionAsync(
            It.IsAny<string>()), Times.Never());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_CompleteUnpaidPayment_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "complete",
                PaymentStatus = "unpaid",
                PaymentIntentId = "pi_test"
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Processing, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Processing, savedPayment.Status);
        Assert.Equal("pi_test", savedPayment.StripePaymentIntentId);
        Assert.Null(savedPayment.StripeRefundId);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_CompletePaidPayment_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        booking.Status = BookingStatus.PendingPayment;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "complete",
                PaymentStatus = "paid",
                PaymentIntentId = "pi_test"
            });

        mock.Setup(x => x.CreateRefundAsync(
            "pi_test", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeRefundResponse
            {
                Success = true,
                RefundId = "re_test",
                PaymentIntentId = "pi_test",
                RefundStatus = "succeeded",
                ErrorMessage = Error.none
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Refunded, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Refunded, savedPayment.Status);
        Assert.Equal("pi_test", savedPayment.StripePaymentIntentId);
        Assert.Equal("re_test", savedPayment.StripeRefundId);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"),
            Times.Exactly(2));

        mock.Verify(x => x.CreateRefundAsync(
            "pi_test", It.IsAny<CancellationToken>()), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_StripeServiceUnavailable_Fails()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var initialStatus = booking.Status;
        var expiresAtUtc = booking.ExpiresAtUtc;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                ErrorMessage = Error.StripeServiceUnavailable
            });

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(Error.StripeServiceUnavailable, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, initialStatus, 2, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Pending, savedPayment.Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_UserDoesNotOwnBooking_Fails()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var initialStatus = booking.Status;
        var expiresAtUtc = booking.ExpiresAtUtc;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        var result = await paymentService.CancelBooking(
            booking.Id, "wrong_user_id", false, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(Error.UserDoesNotOwnBooking, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, initialStatus, 2, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Pending, savedPayment.Status);

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_Within24Hours_Fails()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var initialStatus = booking.Status;
        var expiresAtUtc = booking.ExpiresAtUtc;

        var now = DateTime.Now;

        var newStartTime = now.Date
            .AddHours(now.Hour)
            .AddHours(12);

        var timeDifference = newStartTime - booking.StartTime;

        booking.StartTime = newStartTime;
        booking.EndTime = booking.EndTime.Add(timeDifference);

        var bookingSlots = await dbContext.BookingSlots
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        foreach (var slot in bookingSlots)
        {
            slot.SlotStart = slot.SlotStart.Add(timeDifference);
        }

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        var result = await paymentService.CancelBooking(
            booking.Id, booking.UserId, false, CancellationToken.None);

        Assert.False(result.Success);

        Assert.Equal(
            Error.CannotCancelBooking24HoursBeforeTheBooking,
            result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, initialStatus, 2, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(payment.Id, savedPayment.Id);
        Assert.Equal(PaymentStatus.Pending, savedPayment.Status);

        mock.VerifyNoOtherCalls();
    }

    private async Task AssertBookingStateAsync(
        AppDbContext dbContext,
        int bookingId,
        BookingStatus expectedStatus,
        int expectedSlots,
        DateTime? expectedExpiresAtUtc)
    {
        var booking = await dbContext.Bookings
            .AsNoTracking()
            .FirstAsync(x => x.Id == bookingId);

        var slots = await dbContext.BookingSlots
            .CountAsync(x => x.BookingId == bookingId);

        Assert.Equal(expectedStatus, booking.Status);
        Assert.Equal(expectedSlots, slots);
        Assert.Equal(expectedExpiresAtUtc, booking.ExpiresAtUtc);
    }
    [Fact]
    public async Task CancelBooking_AdminCancelsAnotherUsersBooking_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        var result = await paymentService.CancelBooking(
            booking.Id,
            "admin_user_id",
            cancellationToken: CancellationToken.None,
            isAdmin: true);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_AdminCancelsWithin24Hours_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        await MoveBookingWithin24HoursAsync(dbContext, booking);

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "expired",
                PaymentStatus = "unpaid"
            });

        var result = await paymentService.CancelBooking(
            booking.Id,
            "admin_user_id",
            cancellationToken: CancellationToken.None,
            isAdmin: true);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Expired, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(PaymentStatus.Expired, savedPayment.Status);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CancelBooking_AdminCancelsPaidBooking_Success()
    {
        var (dbContext, paymentService, mock, booking) = await CreateSetup();
        await using var context = dbContext;

        var expiresAtUtc = booking.ExpiresAtUtc;

        await MoveBookingWithin24HoursAsync(dbContext, booking);

        booking.Status = BookingStatus.PendingPayment;

        var payment = new PaymentModell
        {
            BookingId = booking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "cs_test"
        };

        dbContext.PaymentModell.Add(payment);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.GetPaymentStatusAsync("cs_test"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "cs_test",
                SessionStatus = "complete",
                PaymentStatus = "paid",
                PaymentIntentId = "pi_test"
            });

        mock.Setup(x => x.CreateRefundAsync(
            "pi_test", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeRefundResponse
            {
                Success = true,
                RefundId = "re_test",
                PaymentIntentId = "pi_test",
                RefundStatus = "succeeded",
                ErrorMessage = Error.none
            });

        var result = await paymentService.CancelBooking(
            booking.Id,
            "admin_user_id",
            cancellationToken: CancellationToken.None,
            isAdmin: true);

        Assert.True(result.Success);
        Assert.Equal(Error.none, result.ErrorMessage);
        Assert.Equal(PaymentStatus.Refunded, result.Status);

        await AssertBookingStateAsync(
            dbContext, booking.Id, BookingStatus.Cancelled, 0, expiresAtUtc);

        var savedPayment = await dbContext.PaymentModell
            .AsNoTracking()
            .SingleAsync(x => x.BookingId == booking.Id);

        Assert.Equal(PaymentStatus.Refunded, savedPayment.Status);
        Assert.Equal("pi_test", savedPayment.StripePaymentIntentId);
        Assert.Equal("re_test", savedPayment.StripeRefundId);

        mock.Verify(x => x.GetPaymentStatusAsync("cs_test"),
            Times.Exactly(2));

        mock.Verify(x => x.CreateRefundAsync(
            "pi_test", It.IsAny<CancellationToken>()), Times.Once());

        mock.VerifyNoOtherCalls();
    }
    private async Task MoveBookingWithin24HoursAsync(
        AppDbContext dbContext, Booking booking)
    {
        var now = DateTime.Now;

        var newStartTime = now.Date
            .AddHours(now.Hour)
            .AddHours(12);

        var timeDifference = newStartTime - booking.StartTime;

        booking.StartTime = newStartTime;
        booking.EndTime = booking.EndTime.Add(timeDifference);

        var bookingSlots = await dbContext.BookingSlots
            .Where(x => x.BookingId == booking.Id)
            .ToListAsync();

        foreach (var slot in bookingSlots)
        {
            slot.SlotStart = slot.SlotStart.Add(timeDifference);
        }

        await dbContext.SaveChangesAsync();
    }

    private async Task<(
        AppDbContext dbContext,
        PaymentService paymentService,
        Mock<IPaymentProvider> mock,
        Booking booking)> CreateSetup()
    {
        var helperClass = new RedisHelper();

        var (helper, dbContext, bookingTimeService, logger,
            connection, _, _, newCourt, newUser, duration,
            date, bookingTime, dbContextFactory) =
            await helperClass.CreateSetup();

        var cache = helper.DistributedCache();

        var bookingHoldService = new Mock<IBookingHoldService>();

        var bookingService = new BookingService(
            dbContext,
            bookingTimeService,
            cache,
            NullLogger<BookingService>.Instance,
            bookingHoldService.Object,
            dbContextFactory);

        var holdService = new BookingHoldService(
            bookingTimeService, connection, dbContext, logger);

        var createHold = await holdService.CreateHoldAsync(
            date,
            bookingTime,
            duration,
            newCourt.Id,
            newUser.Id,
            CancellationToken.None);

        var createBooking = await bookingService.CreateBooking(
            newCourt.Id,
            date.ToDateTime(bookingTime),
            duration,
            newUser.Id,
            CancellationToken.None,
            createHold.HoldId);

        var booking = await dbContext.Bookings
            .FirstAsync(x => x.Id == createBooking.ClientBooking.Id);

        var mock = new Mock<IPaymentProvider>();

        var paymentService = new PaymentService(
            dbContext,
            mock.Object,
            NullLogger<PaymentService>.Instance,
            dbContextFactory,
            cache,
            bookingService);

        Assert.Equal(2, await dbContext.BookingSlots
            .CountAsync(x => x.BookingId == booking.Id));

        return (dbContext, paymentService, mock, booking);
    }
}
