using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using Microsoft.EntityFrameworkCore;
using Moq;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace BookingSystem.Tests;

public partial class RecoverCheckoutSessionTests
{
    [Fact]
    public async Task RecoverCheckoutSessionAsync_PaymentnotFound_Fails()
    {
        var (helper, dbContext, logger, paymentProvider, service, _) = await CreateSetupCheckout();

        var test = await service.RecoverCheckoutSessionAsync(2, CancellationToken.None);

        Assert.Equal(Api.Models.SystemModels.Error.CouldNotFindPayment, test.ErrorMessage);
    }

    [Fact]
    public async Task RecoveryCheckoutSessionAsync_NoMatchingSession_Fails()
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

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync (It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                ErrorMessage = Api.Models.SystemModels.Error.CheckoutSessionNotFound
            });
        
        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.Equal(Api.Models.SystemModels.Error.CheckoutSessionNotFound, test.ErrorMessage);
    }
    [Fact]
    public async Task RecoverCheckoutSessionAsync_StripeUnavailable_Fails()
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

        paymentProvider.Setup(x => x.FindCheckoutSessionByPaymentIdAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutSessionLookupResponse
            {
                ErrorMessage = Api.Models.SystemModels.Error.StripeServiceUnavailable
            });

        var test = await service.RecoverCheckoutSessionAsync(payment.Id, CancellationToken.None);

        Assert.False(test.Success);
        Assert.Equal(Api.Models.SystemModels.Error.StripeServiceUnavailable, test.ErrorMessage);

        var getPayment = await dbContext.PaymentModell.AsNoTracking()
            .FirstAsync(x => x.Id == payment.Id);

        Assert.Null(getPayment.StripeCheckOutSessionId);
        Assert.Null(getPayment.StripePaymentIntentId);
    }
}