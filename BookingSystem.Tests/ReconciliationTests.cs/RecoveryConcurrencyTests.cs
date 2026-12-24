using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace BookingSystem.Tests;

public partial class RecoverCheckoutSessionTests
{
    [Fact]
    public async Task RecoverCheckoutSessionAsync_AlreadyRecoveredConcurrently_Success()
    {
        var (helper, dbContext, logger, paymentProvider, service, newCourt) = await CreateSetupCheckout();
        var newUser = helper.CreateNewUser();
        var booking = new Booking
        {
            CourtId = newCourt.Id,
            UserId = newUser.Id,
        };
        var payment = new PaymentModell
        {
            Booking = booking,
            Status = PaymentStatus.Pending
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        var paymentStatusResponse = new PaymentStatusResponse
        {
            SessionId = "sessionId",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };

        await using var secondDbContext = helper.DbContextHellper();

        var concurrentPayment = await secondDbContext.PaymentModell
            .FirstAsync(x => x.Id == payment.Id);

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // Another process recovers the payment while waiting for Stripe.
                concurrentPayment.StripeCheckOutSessionId = paymentStatusResponse.SessionId;
                concurrentPayment.StripePaymentIntentId = paymentStatusResponse.PaymentIntentId;

                await secondDbContext.SaveChangesAsync();

                return new CheckoutSessionLookupResponse
                {
                    MatchingSession = new List<PaymentStatusResponse>
                    {
                        paymentStatusResponse
                    },
                    ErrorMessage = Error.none
                };
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
        Assert.Equal(concurrentPayment.RowVersion, getPayment.RowVersion);
    }


    [Fact]
    public async Task RecoverCheckoutSessionAsync_AlreadyRecovered_Success()
    {
        var (helper, dbContext, logger, paymentProvider, service, newCourt) = await CreateSetupCheckout();
        var newUser = helper.CreateNewUser();
        var booking = new Booking
        {
            CourtId = newCourt.Id,
            UserId = newUser.Id,
        };
        var payment = new PaymentModell
        {
            Booking = booking,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "sessionId"
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        var mainSession = new PaymentStatusResponse
        {
            SessionId = "sessionId",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };

        var duplicateSession = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId2",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };

        var paymentList = new List<PaymentStatusResponse>();
        paymentList.AddRange(mainSession, duplicateSession);

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var firstRecovery = await service.RecoverCheckoutSessionAsync(
            payment.Id, CancellationToken.None);

        Assert.True(firstRecovery.Success);
        Assert.Equal(Error.none, firstRecovery.ErrorMessage);

        var firstDuplicate = await dbContext.DuplicatePayments.AsNoTracking()
            .SingleAsync(x => x.PaymentId == payment.Id);

        Assert.Equal(PaymentStatus.RefundPending, firstDuplicate.Status);

        dbContext.ChangeTracker.Clear();

        var secondRecovery = await service.RecoverCheckoutSessionAsync(
            payment.Id, CancellationToken.None);

        Assert.True(secondRecovery.Success);
        Assert.Equal(Error.none, secondRecovery.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);

        Assert.Equal(firstDuplicate.Id, getDuplicate.Id);
        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Equal(PaymentStatus.RefundPending, getDuplicate.Status);

        paymentProvider.Verify(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_MultipleSessionsAlreadyRecoveredConcurrently_Success()
    {
        var (test, getPayment) = await RunMultipleSessionConcurrencyAsync(
            PaymentStatus.RefundPending, null, false);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Equal(PaymentStatus.RefundPending, getDuplicate.Status);
        Assert.Null(getDuplicate.StripeRefundId);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_MainSessionStillRegisteredAsDuplicate_Fails()
    {
        var (test, getPayment) = await RunMultipleSessionConcurrencyAsync(
            PaymentStatus.RefundPending, null, true);

        Assert.False(test.Success);
        Assert.Equal(Error.CheckoutSessionRecoveryConcurrencyConflict,
            test.ErrorMessage);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);

        Assert.Equal(2, getPayment.DuplicatePayments.Count);

        Assert.Contains(getPayment.DuplicatePayments,
            x => x.StripeCheckOutSessionId == "sessionId");

        Assert.Contains(getPayment.DuplicatePayments,
            x => x.StripeCheckOutSessionId == "sessionId2");
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_DuplicateAlreadyRefundedConcurrently_Success()
    {
        var (test, getPayment) = await RunMultipleSessionConcurrencyAsync(
            PaymentStatus.Refunded, "refundId", false);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Equal(PaymentStatus.Refunded, getDuplicate.Status);
        Assert.Equal("refundId", getDuplicate.StripeRefundId);
    }
    private async Task<(CheckoutSessionRecoveryResponse test, PaymentModell getPayment)>
        RunMultipleSessionConcurrencyAsync(
            PaymentStatus concurrentDuplicateStatus,
            string? stripeRefundId,
            bool registerMainSessionAsDuplicate)
    {
        var (helper, dbContext, logger, paymentProvider, service, newCourt) = await CreateSetupCheckout();
        var newUser = helper.CreateNewUser();

        var booking = new Booking
        {
            CourtId = newCourt.Id,
            UserId = newUser.Id,
        };

        var payment = new PaymentModell
        {
            Booking = booking,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "sessionId"
        };

        var duplicate = new DuplicatePayment
        {
            Payment = payment,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "sessionId2",
            StripePaymentIntentId = "paymentIntentId2",
            StripeRefundId = null
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.DuplicatePayments.Add(duplicate);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        dbContext.ChangeTracker.Clear();

        var mainSession = new PaymentStatusResponse
        {
            SessionId = "sessionId",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var duplicateSession = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId2",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var paymentList = new List<PaymentStatusResponse>
        {
            mainSession,
            duplicateSession
        };

        await using var secondDbContext = helper.DbContextHellper();

        var concurrentPayment = await secondDbContext.PaymentModell
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var concurrentDuplicate = concurrentPayment.DuplicatePayments
            .Single(x => x.StripeCheckOutSessionId == "sessionId2");

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // Another process updates the payment while Recovery waits for Stripe.
                concurrentPayment.StripePaymentIntentId = "paymentIntentId";

                concurrentDuplicate.Status = concurrentDuplicateStatus;
                concurrentDuplicate.StripeRefundId = stripeRefundId;

                if(registerMainSessionAsDuplicate)
                {
                    var invalidDuplicate = new DuplicatePayment
                    {
                        Payment = concurrentPayment,
                        StripeCheckOutSessionId = "sessionId",
                        StripePaymentIntentId = "paymentIntentId",
                        Status = PaymentStatus.Processing
                    };

                    secondDbContext.DuplicatePayments.Add(invalidDuplicate);
                }

                await secondDbContext.SaveChangesAsync();

                return new CheckoutSessionLookupResponse
                {
                    MatchingSession = paymentList,
                    ErrorMessage = Error.MultipleCheckoutSessionFound
                };
            });

        var test = await service.RecoverCheckoutSessionAsync(
            payment.Id, CancellationToken.None);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal(concurrentPayment.RowVersion, getPayment.RowVersion);

        paymentProvider.Verify(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);

        return (test, getPayment);
    }
}