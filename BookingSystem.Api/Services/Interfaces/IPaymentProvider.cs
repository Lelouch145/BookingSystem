using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;

namespace BookingSystem.Api.Services.interfaces;

public interface IPaymentProvider
{
    Task<CheckoutSessionResponse> CreateCheckoutSessionAsync(decimal amount, string currency, int paymentId);
    Task <PaymentStatusResponse> ExpireCheckoutSessionAsync(string sessionId);
    Task<PaymentStatusResponse> GetPaymentStatusAsync(string sessionId);
    Task<StripeRefundResponse> CreateRefundAsync(string sessionId, CancellationToken cancellationToken);
    Task<CheckoutSessionLookupResponse> FindCheckoutSessionByPaymentIdAsync(string clientReferenceId,
        DateTime createdAtUtc, CancellationToken cancellationToken);

}