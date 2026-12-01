using BookingSystem.Api.Models.SystemModels;

namespace BookingSystem.Api.Models.StripeModels;

public class StripeRefundResponse
{
    public bool Success {get;set;}
    public string? RefundId {get;set;}
    public string? RefundStatus {get;set;}
    public string? PaymentIntentId {get;set;}
    public Error ErrorMessage {get;set;} = Error.none;
}