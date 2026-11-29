using BookingSystem.Api.Models.Enums;
using BookingSystem.Api.Models.SystemModels;

namespace BookingSystem.Api.Models.ResponseModel;

public class ExpirationModel
{
    public bool Success {get;set;}
    public ExpirationOutcome Expiration {get;set;} = ExpirationOutcome.None;
    public Error ErrorMessage {get;set;} = Error.none;
}