using BookingSystem.Api.Models.SystemModels;

namespace BookingSystem.Api.Models.StripeModels;

public class CheckoutSessionLookupResponse
{
    public List<PaymentStatusResponse> MatchingSession {get;set;} = new();
    public Error ErrorMessage {get;set;} = Error.none;
}