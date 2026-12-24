using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace BookingSystem.Tests;

public partial class RecoverCheckoutSessionTests
{
        [Fact]
    public async Task RecoverCheckoutSessionAsync_MultiplePaidSession_Success()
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
        var paymentStatus = new PaymentStatusResponse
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
        paymentList.AddRange(paymentStatusResponse, paymentStatus);
        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync (It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });
        
        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);
        Assert.Equal(Error.none, test.ErrorMessage);
        var getPayment = await dbContext.PaymentModell.FirstAsync(x => x.Id == payment.Id);
        var getDuplicate = await dbContext.DuplicatePayments.FirstAsync(x => x.StripeCheckOutSessionId == "sessionId2");
        var totalOfDuplicate = await dbContext.DuplicatePayments.Where(x => x.PaymentId == payment.Id).ToListAsync();
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal(PaymentStatus.RefundPending, getDuplicate.Status);
        Assert.Single(totalOfDuplicate);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_PreviousDuplicateBecomesMainSession_Success()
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
            StripeCheckOutSessionId = "sessionId2"
        };
        var duplicate = new DuplicatePayment
        {
            Payment = payment,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "sessionId",
            StripePaymentIntentId = "paymentIntentId"
        };
        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.DuplicatePayments.Add(duplicate);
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
        var paymentStatus = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntentId = "paymentIntentId2",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };
        var paymentList = new List<PaymentStatusResponse>();
        paymentList.AddRange(paymentStatusResponse, paymentStatus);
        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync (It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });
        
        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);
        Assert.Equal(Error.none, test.ErrorMessage);
        var getMainSession = await dbContext.PaymentModell.FirstAsync(x => x.StripeCheckOutSessionId == "sessionId");
        var getDuplicate = await dbContext.DuplicatePayments.FirstAsync(x => x.StripeCheckOutSessionId == "sessionId2");
        var duplicateCount = await dbContext.DuplicatePayments.Where(x => x.PaymentId == payment.Id).ToListAsync();
        Assert.Equal("paymentIntentId", getMainSession.StripePaymentIntentId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Single(duplicateCount);
        Assert.Equal(PaymentStatus.Processing, getDuplicate.Status);
        
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_OpenDuplicate_Success()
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
            StripeCheckOutSessionId = "sessionId",
            StripePaymentIntentId = "paymentIntentId"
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

        var openDuplicate = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "open",
            PaymentStatus = "unpaid",
            ClientReferenceId = payment.Id.ToString(),
            ErrorMessage = Error.none
        };

        var paymentList = new List<PaymentStatusResponse>();
        paymentList.AddRange(mainSession, openDuplicate);

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        paymentProvider.Setup(x => x.ExpireCheckoutSessionAsync("sessionId2"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "sessionId2",
                SessionStatus = "expired",
                PaymentStatus = "unpaid",
                ErrorMessage = Error.none
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal(PaymentStatus.Expired, getDuplicate.Status);

        paymentProvider.Verify(x => x.ExpireCheckoutSessionAsync("sessionId2"), Times.Once);
        paymentProvider.Verify(x => x.ExpireCheckoutSessionAsync("sessionId"), Times.Never);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_EqualPriorityMatchesPaymentIntentId_Success()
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
            StripePaymentIntentId = "paymentIntentId2"
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        var firstSession = new PaymentStatusResponse
        {
            SessionId = "sessionId1",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId1",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var secondSession = new PaymentStatusResponse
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
            firstSession,
            secondSession
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId2", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getPayment.StripePaymentIntentId);

        Assert.Equal("sessionId1", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId1", getDuplicate.StripePaymentIntentId);
        Assert.Equal(PaymentStatus.RefundPending, getDuplicate.Status);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_EqualPriorityWithoutIdentifiers_Success()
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

        var firstSession = new PaymentStatusResponse
        {
            SessionId = "sessionId1",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId1",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var secondSession = new PaymentStatusResponse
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
            secondSession,
            firstSession
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId1", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId1", getPayment.StripePaymentIntentId);

        Assert.Equal("sessionId2", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getDuplicate.StripePaymentIntentId);
        Assert.Equal(PaymentStatus.RefundPending, getDuplicate.Status);
    }
    [Theory]
    [InlineData(PaymentStatus.Refunded, "refundId")]
    [InlineData(PaymentStatus.RefundPending, null)]
    public async Task RecoverCheckoutSessionAsync_RefundDuplicatesExcluded_Success(
        PaymentStatus duplicateStatus, string? refundId)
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
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "sessionId2",
            StripePaymentIntentId = "paymentIntentId2"
        };

        var duplicate = new DuplicatePayment
        {
            Payment = payment,
            Status = duplicateStatus,
            StripeCheckOutSessionId = "sessionId1",
            StripePaymentIntentId = "paymentIntentId1",
            StripeRefundId = refundId
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.DuplicatePayments.Add(duplicate);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        dbContext.ChangeTracker.Clear();

        var excludedSession = new PaymentStatusResponse
        {
            SessionId = "sessionId1",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId1",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var mainSession = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntentId = "paymentIntentId2",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "processing"
        };

        var paymentList = new List<PaymentStatusResponse>
        {
            excludedSession,
            mainSession
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(Error.none, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        var getDuplicate = Assert.Single(getPayment.DuplicatePayments);

        Assert.Equal("sessionId2", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId2", getPayment.StripePaymentIntentId);

        Assert.Equal(duplicate.Id, getDuplicate.Id);
        Assert.Equal("sessionId1", getDuplicate.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId1", getDuplicate.StripePaymentIntentId);
        Assert.Equal(duplicateStatus, getDuplicate.Status);
        Assert.Equal(refundId, getDuplicate.StripeRefundId);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_NoEligibleMainSession_Fails()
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

        var firstDuplicate = new DuplicatePayment
        {
            Payment = payment,
            Status = PaymentStatus.Refunded,
            StripeCheckOutSessionId = "sessionId1",
            StripePaymentIntentId = "paymentIntentId1",
            StripeRefundId = "refundId"
        };

        var secondDuplicate = new DuplicatePayment
        {
            Payment = payment,
            Status = PaymentStatus.RefundPending,
            StripeCheckOutSessionId = "sessionId2",
            StripePaymentIntentId = "paymentIntentId2"
        };

        dbContext.Bookings.Add(booking);
        dbContext.PaymentModell.Add(payment);
        dbContext.DuplicatePayments.AddRange(firstDuplicate, secondDuplicate);
        dbContext.Users.Add(newUser);
        await dbContext.SaveChangesAsync();

        dbContext.ChangeTracker.Clear();

        var firstSession = new PaymentStatusResponse
        {
            SessionId = "sessionId1",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId1",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var secondSession = new PaymentStatusResponse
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
            firstSession,
            secondSession
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(Error.InvalidPaymentState, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Null(getPayment.StripeCheckOutSessionId);
        Assert.Null(getPayment.StripePaymentIntentId);
        Assert.Equal(2, getPayment.DuplicatePayments.Count);

        var getFirstDuplicate = getPayment.DuplicatePayments
            .Single(x => x.StripeCheckOutSessionId == "sessionId1");

        var getSecondDuplicate = getPayment.DuplicatePayments
            .Single(x => x.StripeCheckOutSessionId == "sessionId2");

        Assert.Equal(PaymentStatus.Refunded, getFirstDuplicate.Status);
        Assert.Equal("refundId", getFirstDuplicate.StripeRefundId);
        Assert.Equal(PaymentStatus.RefundPending, getSecondDuplicate.Status);
        Assert.Empty(getSecondDuplicate.StripeRefundId!);
    }
    [Theory]
    [InlineData("paymentIntentId", Error.DuplicateSharesMainPaymentIntentId)]
    [InlineData(null, Error.PaymentIntentIdIsNull)]
    public async Task RecoverCheckoutSessionAsync_DuplicateSharesMainPaymentIntentId_Fails(
        string? duplicatePaymentIntentId, Error expectedError)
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
            StripeCheckOutSessionId = "sessionId",
            StripePaymentIntentId = "paymentIntentId"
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
            PaymentIntetStatus = "succeeded"
        };

        var duplicateSession = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = duplicatePaymentIntentId,
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded"
        };

        var paymentList = new List<PaymentStatusResponse>
        {
            mainSession,
            duplicateSession
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        var test = await service.RecoverCheckoutSessionAsync(
            payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(expectedError, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
        Assert.Empty(getPayment.DuplicatePayments);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_DuplicatePaidDuringExpiration_Fails()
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
            StripeCheckOutSessionId = "sessionId",
            StripePaymentIntentId = "paymentIntentId"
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
            PaymentIntetStatus = "succeeded"
        };

        var openDuplicate = new PaymentStatusResponse
        {
            SessionId = "sessionId2",
            SessionStatus = "open",
            PaymentStatus = "unpaid",
            ClientReferenceId = payment.Id.ToString()
        };

        var paymentList = new List<PaymentStatusResponse>
        {
            mainSession,
            openDuplicate
        };

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            });

        paymentProvider.Setup(x => x.ExpireCheckoutSessionAsync("sessionId2"))
            .ReturnsAsync(new PaymentStatusResponse
            {
                SessionId = "sessionId2",
                SessionStatus = "complete",
                PaymentStatus = "paid",
                PaymentIntentId = "paymentIntentId2",
                ClientReferenceId = payment.Id.ToString(),
                PaymentIntetStatus = "succeeded",
                ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
            });

        var test = await service.RecoverCheckoutSessionAsync(
            payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(Error.PaymentExpirationNotChangedWaitingFurtherValidation,
            test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .Include(x => x.DuplicatePayments)
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
        Assert.Empty(getPayment.DuplicatePayments);

        paymentProvider.Verify(x => x.ExpireCheckoutSessionAsync("sessionId2"), Times.Once);
        paymentProvider.Verify(x => x.ExpireCheckoutSessionAsync("sessionId"), Times.Never);
    }
}