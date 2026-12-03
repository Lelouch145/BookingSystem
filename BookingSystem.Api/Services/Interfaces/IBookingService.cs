using BookingSystem.Api.Models.ResponseModel;

namespace BookingSystem.Api.Services.interfaces;

public interface IBookingService
{
    Task<BookingResult> ConfirmBookingHold(string userId, CancellationToken cancellationToken);
    Task<BookingResult> CreateBooking(int courtId, DateTime startTime, int duration, string userId, CancellationToken cancellationToken, Guid? holdId);
    Task<IEnumerable<BookingDto>> GetUserBookings(string userId, CancellationToken cancellationToken);
    Task<IEnumerable<BookingDto>> GetAllBookings(CancellationToken cancellationToken);
    Task<CancelBookingOrUpdate> CancelBooking(string userId, int bookingId, CancellationToken cancellationToken, bool isAdmin);
    Task<CancelBookingOrUpdate> RescheduleBooking(string userId, int bookingId, int duration, DateTime newStartTime, bool isAdmin, CancellationToken cancellationToken);
    
    
}