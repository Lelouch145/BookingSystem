using BookingSystem.Api.Database;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Models.ResponseModel;

namespace BookingSystem.Api.Services;

public class ExpirationBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ExpirationBackgroundService> _logger;

    public ExpirationBackgroundService(IServiceScopeFactory scopeFactory, ILogger<ExpirationBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {

            List<int> getBookings;
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                getBookings = await dbContext.Bookings.Where(x => x.Status == BookingStatus.PendingPayment && x.ExpiresAtUtc <= DateTime.UtcNow)
                    .Select(x => x.Id).ToListAsync(stoppingToken);
            }
            catch(OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Failed to retrieve bookings for payment expiration");
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            foreach(var booking in getBookings)
            {

                ExpirationModel expiration;
                try
                {
                    await using var newScope = _scopeFactory.CreateAsyncScope();
                    var service = newScope.ServiceProvider.GetRequiredService<IPaymentService>();
                    expiration = await service.HandlePaymentExpirationAsync(booking, stoppingToken);

                    if(expiration.ErrorMessage != Error.none)
                    {
                        _logger.LogWarning(
                            "Payment expiration failed for booking {BookingId} with error {ErrorMessage}",
                            booking, expiration.ErrorMessage);
                    }
                }
                catch(OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch(Exception ex)
                {
                     _logger.LogError(ex,
                        "Unexpected error while processing payment expiration for booking {BookingId}",
                        booking);
   
                }

            }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        }
    }
}