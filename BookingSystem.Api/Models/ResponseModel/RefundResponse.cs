using BookingSystem.Api.Models.SystemModels;

namespace BookingSystem.Api.Models.ResponseModel;

public class RefundResponse
{
    public bool Success {get;set;}
    public PaymentStatus? Status {get;set;}
    public Error ErrorMessage {get;set;} = Error.none;

}