using BookingSystem.Api.Models.ResponseModel;

namespace BookingSystem.Api.Services.interfaces;

public interface IPaymentReconciliationService
{
    Task<CheckoutSessionRecoveryResponse>  RecoverCheckoutSessionAsync(int paymentId, CancellationToken cancellationToken);
}