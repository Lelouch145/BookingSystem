namespace BookingSystem.Api.Models.Enums;

public enum ExpirationOutcome
{
    None,
    Expired,
    Processing,
    Confirmed,
    NotExpiredYet,
    AlreadyHandled,
    ReservationReleased
}