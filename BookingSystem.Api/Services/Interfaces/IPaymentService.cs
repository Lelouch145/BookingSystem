using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using Stripe;

namespace BookingSystem.Api.Services.interfaces;

public interface IPaymentService
{
    Task<StartPaymentModell> StartPaymentAsync(string userId, int bookingId);
    Task<PaymentConfirmationResponse> HandlePaymentSucceededAsync(string userId, int bookingId, int paymentId);
    Task<PaymentConfirmationResponse> HandleWebhookSucceededAsync(string sessionId, CancellationToken cancellationToken);
    Task<PaymentConfirmationResponse> HandlePaymentFailedAsync(string sessionId);
    Task<ExpirationModel> HandlePaymentExpirationAsync(int bookingId, CancellationToken cancellationToken);
    Task<RefundResponse> CreateRefundAsync(int bookingId, int paymentId, CancellationToken cancellationToken);
    Task<RefundResponse> UserRequestedRefundAsync(string userId, int bookingId, CancellationToken cancellationToken);
    Task<RefundResponse> LatePaymentRefundAsync(int bookingId, int paymentId, CancellationToken cancellationToken);
    Task<RefundResponse> HandleRefundWebhookAsync(Refund refund, CancellationToken cancellationToken);
    Task<RefundResponse> CancelBooking(int bookingId, string userId, bool isAdmin, CancellationToken cancellationToken);
}