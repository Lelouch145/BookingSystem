using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace BookingSystem.Tests;

public partial class RecoverCheckoutSessionTests
{
    [Fact]
    public async Task RecoverCheckoutSessionAsync_MissingIdentifiers_Success()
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
        var paymentList = new List<PaymentStatusResponse>();
        paymentList.Add(paymentStatusResponse);
        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync (It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
            });
        
        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);
        var testPayment = await dbContext.PaymentModell.AsNoTracking().FirstAsync(x => x.Id == payment.Id);
        Assert.Equal("sessionId", testPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", testPayment.StripePaymentIntentId);

        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_SessionIdMismatch_Fails()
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
            StripeCheckOutSessionId = "Random"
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
        var paymentList = new List<PaymentStatusResponse>();
        paymentList.Add(paymentStatusResponse);
        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync (It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList,
            });
        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);
        Assert.Equal(Error.PaymentSessionMismatch, test.ErrorMessage);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_PaymentIntentIdMismatch_Fails()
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

        var paymentStatusResponse = new PaymentStatusResponse
        {
            SessionId = "sessionId",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId2",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };

        var paymentList = new List<PaymentStatusResponse>();
        paymentList.Add(paymentStatusResponse);

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(Error.StripePaymentIntentIdDosentMatchWithPaymentPaymentIntentId,
            test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Equal("sessionId", getPayment.StripeCheckOutSessionId);
        Assert.Equal("paymentIntentId", getPayment.StripePaymentIntentId);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_EmptySessionId_Fails()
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
            SessionId = "",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "paymentIntentId",
            ClientReferenceId = payment.Id.ToString(),
            PaymentIntetStatus = "succeeded",
            ErrorMessage = Error.none
        };

        var paymentList = new List<PaymentStatusResponse>();
        paymentList.Add(paymentStatusResponse);

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                MatchingSession = paymentList
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(Error.SessionIdIsEmpty, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Null(getPayment.StripeCheckOutSessionId);
        Assert.Null(getPayment.StripePaymentIntentId);
    } 
}