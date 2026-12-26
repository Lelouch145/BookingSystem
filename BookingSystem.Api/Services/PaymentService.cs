using System.Data.Common;
using System.IO.Compression;
using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services.interfaces;
using BookingSystem.Api.Services.PaymentProviders;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic;
using BookingSystem.Api.Models.Enums;
using Stripe;
using Microsoft.Extensions.Caching.Distributed;
using StackExchange.Redis;
using Microsoft.Identity.Client;
using System.Reflection.Metadata.Ecma335;

namespace BookingSystem.Api.Services;

public class PaymentService : IPaymentService
{
    private const string Currency = "SEK";
    private const string BookingsAll = "bookings:all";
    private const string BookingsUser = "bookings:user:";
    private const string Availability = "Availability";
    private readonly AppDbContext _dbContext;
    private readonly IPaymentProvider _stripePaymentProvider;
    private readonly ILogger<PaymentService> _logger;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IDistributedCache _cache;
    private readonly IBookingService _bookingService;
    private static readonly SaveOptions BookingSlotReleaseOption = new
    (
        ConcurrencyLog: "Concurrency conflict while releasing booking slots for booking {BookingId}",
        UpdateLog: 	"Failed to release booking slots for booking {BookingId}",
        ConcurrencyError: Error.BookingSlotReleaseConcurrencyConflict,
        UpdateError: Error.BookingSlotReleaseFailed  
    );

    public PaymentService(AppDbContext dbContext, IPaymentProvider stripePaymentProvider, 
    ILogger<PaymentService> logger, IDbContextFactory<AppDbContext> dbContextFactory, 
    IDistributedCache cache, IBookingService bookingService)
    {
        _dbContext = dbContext;
        _stripePaymentProvider = stripePaymentProvider;
        _logger = logger;
        _dbContextFactory = dbContextFactory;
        _cache = cache;
        _bookingService = bookingService;
    }


    public async Task<StartPaymentModell> StartPaymentAsync(string userId, int bookingId)
    {
        var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.UserId == userId  && x.Id == bookingId);

        var validate = ValidateStartPaymentBooking(getBooking);

        if(validate != Error.none)
        {
            return new StartPaymentModell
            {
                ErrorMessage = validate
            };
        }

        var booking = await _dbContext.PaymentModell
            .AnyAsync(x => x.BookingId == bookingId &&(
                x.Status == PaymentStatus.Pending
                || x.Status == PaymentStatus.Processing));

        if (booking)
        {
            return new StartPaymentModell
            {
                ErrorMessage = Error.AnotherPaymentIsAlreadyProccessing
            };
        }

        decimal amount;
        var durationTime = getBooking!.EndTime - getBooking.StartTime;
        int duration = (int)durationTime.TotalMinutes;

        if(duration == 60)
        {
            amount = 300;
        }
        else
        {
            amount = 400;
        }
        var paymentModell = new PaymentModell
        {
            BookingId = getBooking.Id,
            Booking = getBooking,
            Status = PaymentStatus.Pending,
            Amount = amount,
            Currency = Currency,
            StripePaymentIntentId = null
        };
        _dbContext.PaymentModell.Add(paymentModell);
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch(DbUpdateException ex)
        {
            _logger.LogError(ex, "Failed to save payment");
            return new StartPaymentModell
            {
                ErrorMessage = Error.CouldNotSavePayment
            };
        }

        var stripe = await _stripePaymentProvider.CreateCheckoutSessionAsync(amount, Currency, paymentModell.Id);
        if(stripe.ErrorMessage != Error.none)
        {
            return new StartPaymentModell
            {
                ErrorMessage = stripe.ErrorMessage
            };
        }
        paymentModell.StripeCheckOutSessionId = stripe.SessionId;
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch(DbUpdateException ex)
        {
            _logger.LogError(ex, "Failed to save CheckoutSessionId");

            try
            {
                await _stripePaymentProvider.ExpireCheckoutSessionAsync(stripe.SessionId);
            }
            catch(StripeException x)
            {
                _logger.LogError(x, "Could not expire Stripe session {SessionId} for payment {PaymentId}"
                ,   stripe.SessionId, paymentModell.Id);

                return new StartPaymentModell
                {
                    ErrorMessage = Error.StripeSessionStateUnknown
                };
            }
            await using var factory = _dbContextFactory.CreateDbContext();
            PaymentModell? findPaymentModell;
            try
            {
                findPaymentModell = await factory.PaymentModell.FirstOrDefaultAsync(x => x.Id == paymentModell.Id);
            }
            catch(DbException d)
            {
                _logger.LogError(d, "Failed to retrieve payment {PaymentId} during recovery", paymentModell.Id);

                return new StartPaymentModell
                {
                    ErrorMessage = Error.CouldNotRetrievePayment
                };
            }

            if(findPaymentModell == null)
            {
                return new StartPaymentModell
                {
                    ErrorMessage = Error.CouldNotsaveCheckoutSessionId
                };
            }
            findPaymentModell.Status = PaymentStatus.Cancelled;
            try
            {
                await factory.SaveChangesAsync();

                return new StartPaymentModell
                {
                    ErrorMessage = Error.CouldNotsaveCheckoutSessionId
                };
            }
            catch(DbUpdateException e)
            {
                _logger.LogError(e, "Could not change the status with dbContextFactory");

                return new StartPaymentModell
                {
                    ErrorMessage = Error.CouldNotUpdatepaymentStatus
                };
            }


        }
        return new StartPaymentModell
        {
            PaymentId = paymentModell.Id,
            BookingId = getBooking.Id,
            Amount = amount,
            Currency = Currency,
            CheckoutUrl = stripe.CheckoutUrl
            
        };
    }
    
    private async Task<PaymentStatusResponse> PaymentStatusAsync(PaymentModell payment)
    {
        if(payment == null)
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        if(string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId))
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.CheckoutSessionIdIsNull
            };
        }
        
        var getSessionStatus = await _stripePaymentProvider.GetPaymentStatusAsync(payment.StripeCheckOutSessionId);

        if(getSessionStatus.ErrorMessage != Error.none)
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = getSessionStatus.ErrorMessage
            };
        }
        if(getSessionStatus.SessionId != payment.StripeCheckOutSessionId)
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.PaymentSessionMismatch
            };
        }

        return getSessionStatus;
    }

    public async Task<PaymentConfirmationResponse> HandlePaymentSucceededAsync(string userId, int bookingId, int paymentId)
    {
        var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == bookingId && x.UserId == userId);

        if(getBooking == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }

        var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId && x.Id == paymentId);

        if(getPayment == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }

        if(getBooking.Status == BookingStatus.Confirmed && getPayment.Status == PaymentStatus.Paid)
        {
            return new PaymentConfirmationResponse
            {
                Success = true
            };
        }

        var validState = 
        getBooking.Status == BookingStatus.PendingPayment && 
            (getPayment.Status == PaymentStatus.Pending ||
                getPayment.Status == PaymentStatus.Processing);

        if(!validState)
        {
            return new PaymentConfirmationResponse
            {
                Success = false,
                ErrorMessage = Error.InvalidPaymentState
            };
        }

        var getStatus = await PaymentStatusAsync(getPayment);

        if(getStatus.ErrorMessage != Error.none)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = getStatus.ErrorMessage
            };
        }
        if(getStatus.SessionStatus == "complete" && getStatus.PaymentStatus == "paid")
        {
            getBooking.Status = BookingStatus.Confirmed;
            getPayment.Status = PaymentStatus.Paid;
            getPayment.StripePaymentIntentId = getStatus.PaymentIntentId;
            try
            {
                await _dbContext.SaveChangesAsync();
            }
            catch(DbUpdateConcurrencyException ex)
            {
                _logger.LogWarning(ex, "Concurrency conflict while confirming payment {PaymentId} for booking {BookingId}", getPayment.Id, getBooking.Id);

                var bookingSql = await _dbContext.Bookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bookingId && x.UserId == userId);
                if(bookingSql == null)
                {
                    return new PaymentConfirmationResponse
                    {
                        ErrorMessage = Error.BookingNotFound
                    };
                }
                var paymentSql = await _dbContext.PaymentModell.AsNoTracking().FirstOrDefaultAsync(x => x.Id == paymentId && x.BookingId == bookingId);
                if(paymentSql == null)
                {
                    return new PaymentConfirmationResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }

                if(bookingSql.Status == BookingStatus.Confirmed && paymentSql.Status == PaymentStatus.Paid)
                {
                    return new PaymentConfirmationResponse
                    {
                        Success = true
                    };
                }
                return new PaymentConfirmationResponse
                {
                    Success = false,
                    ErrorMessage = Error.PaymentSuccessConcurrencyConflict
                };
            }
            catch(DbUpdateException x)
            {
                _logger.LogError(x, "Database error while confirming payment {PaymentId} for booking {BookingId}", paymentId, bookingId);

                return new PaymentConfirmationResponse
                {
                    Success = false,
                    ErrorMessage = Error.PaymentSuccessUpdateFailed
                };
            }
            return new PaymentConfirmationResponse
            {
                Success = true
            };
        }
        return new PaymentConfirmationResponse
        {
            Success = false,
            ErrorMessage = Error.PaymentIsNotPayedYet
        };
    }

    public async Task<PaymentConfirmationResponse> HandleWebhookSucceededAsync(string sessionId, CancellationToken cancellationToken)
    {
        var findPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.StripeCheckOutSessionId  == sessionId, cancellationToken);

        if(findPayment == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }

        var findBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == findPayment.BookingId, cancellationToken);

        if(findBooking == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        if(findBooking.Status == BookingStatus.Cancelled)
        {
            var latePaymentRefund = await LatePaymentRefundAsync(findBooking.Id, findPayment.Id, cancellationToken);
            return new PaymentConfirmationResponse
            {
                Success = latePaymentRefund.Success,
                ErrorMessage = latePaymentRefund.ErrorMessage
            };
        }

        return await HandlePaymentSucceededAsync(findBooking.UserId, findBooking.Id, findPayment.Id);
    }

    public async Task<PaymentConfirmationResponse> HandlePaymentFailedAsync(string sessionId)
    {
        var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.StripeCheckOutSessionId == sessionId);

        if(getPayment == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }

        var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == getPayment.BookingId);

        if(getBooking == null)
        {
            return new PaymentConfirmationResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }

        if(getPayment.Status == PaymentStatus.Failed)
        {
            return new PaymentConfirmationResponse
            {
                Success = true
            };
        }
        var validState =
            (getBooking.Status == BookingStatus.PendingPayment &&
                (getPayment.Status == PaymentStatus.Pending ||
                    getPayment.Status == PaymentStatus.Processing))
            ||
            (getBooking.Status == BookingStatus.Cancelled &&
                getPayment.Status == PaymentStatus.Processing);

        if (!validState)
        {
            return new PaymentConfirmationResponse
            {
                Success = false,
                ErrorMessage = Error.InvalidPaymentState
            };
        }

        getPayment.Status = PaymentStatus.Failed;
        try
        {
            await _dbContext.SaveChangesAsync();
        }
            catch(DbUpdateConcurrencyException ex)
            {
                _logger.LogWarning(ex, "Concurrency conflict while marking payment {paymentId} as failed for booking {BookingId}", 
                    getPayment.Id, getBooking.Id);

                var paymentSql = await _dbContext.PaymentModell.AsNoTracking().FirstOrDefaultAsync(x => x.StripeCheckOutSessionId == sessionId);
                if(paymentSql == null)
                {
                    return new PaymentConfirmationResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }

                if(paymentSql.Status == PaymentStatus.Failed)
                {
                    return new PaymentConfirmationResponse
                    {
                        Success = true
                    };
                }
                return new PaymentConfirmationResponse
                {
                    Success = false,
                    ErrorMessage = Error.PaymentFailureConcurrencyConflict 
                };
            }
            catch(DbUpdateException x)
            {
                _logger.LogError(x, "Database error while marking payment {PaymentId} as failed for booking {BookingId}",   
                    getPayment.Id, getBooking.Id);
                return new PaymentConfirmationResponse
                {
                    Success = false,
                    ErrorMessage = Error.PaymentFailureUpdateFailed
                };
            }
        
        return new PaymentConfirmationResponse
        {
            Success = true
        };

    }

    public async Task<ExpirationModel> HandlePaymentExpirationAsync(int bookingId, CancellationToken cancellationToken)
    {
        var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == bookingId, cancellationToken);

        var validate = ValidateHandlePaymentExpirationBooking(getBooking);

        if(validate != Error.none)
        {
            return new ExpirationModel
            {
                ErrorMessage = validate
            };
        }
        if(getBooking!.Status == BookingStatus.Completed || getBooking.Status == BookingStatus.Cancelled ||
         getBooking.Status == BookingStatus.Confirmed)
        {
            return new ExpirationModel
            {
                Success = true,
                Expiration = ExpirationOutcome.AlreadyHandled
            };
        }
        if(getBooking!.ExpiresAtUtc > DateTime.UtcNow)
        {
            return new ExpirationModel
            {
                Success = false,
                ErrorMessage = Error.ExpirationLimitIsStillActive
            };
        }

        var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == getBooking!.Id 
        && (x.Status == PaymentStatus.Pending || x.Status == PaymentStatus.Processing), cancellationToken);

        if(getPayment == null)
        {
            return await HandleNoActivePaymentAsync(cancellationToken, bookingId, getBooking);
        }
        
        if(getPayment.StripeCheckOutSessionId == null)
        {
            return new ExpirationModel
            {
                Success = false,
                ErrorMessage = Error.CheckoutSessionIdIsNull
            };
        }

        var stripeExpiration = await _stripePaymentProvider.ExpireCheckoutSessionAsync(getPayment.StripeCheckOutSessionId);

        if(stripeExpiration.ErrorMessage != Error.none && stripeExpiration.ErrorMessage != Error.PaymentExpirationNotChangedWaitingFurtherValidation)
        {
            return new ExpirationModel
            {
                Success = false,
                ErrorMessage = stripeExpiration.ErrorMessage
            };
        }
        if(stripeExpiration.ErrorMessage == Error.PaymentExpirationNotChangedWaitingFurtherValidation)
        {
            if(stripeExpiration.SessionStatus == "complete" && stripeExpiration.PaymentStatus == "unpaid")
            {
                return await HandleCompletedUnpaidSessionAsync(stripeExpiration, bookingId, getBooking, getPayment, cancellationToken);
            }
            if(stripeExpiration.SessionStatus == "complete" && stripeExpiration.PaymentStatus == "paid")
            {
                var handleSuccess = await HandlePaymentSucceededAsync(getBooking.UserId, bookingId, getPayment.Id);

                if(handleSuccess.ErrorMessage != Error.none)
                {
                    return new ExpirationModel
                    {
                        Success = false,
                        ErrorMessage = handleSuccess.ErrorMessage
                    };
                }
                return new ExpirationModel
                {
                    Success = true,
                    Expiration = ExpirationOutcome.Confirmed
                };
            }
        }
        if(stripeExpiration.SessionStatus == "expired" && stripeExpiration.PaymentStatus == "unpaid")
        {
            return await HandleExpiredUnpaidSessionAsync(bookingId, cancellationToken, getPayment, getBooking);
        }
        return new ExpirationModel
        {
            Success = false,
            ErrorMessage = Error.UnknownStatus
        };
        
    }

    private async Task<ExpirationModel> HandleProcessingPaymentAsync(int bookingId, Booking getBooking, PaymentModell getPayment, CancellationToken cancellationToken)
    {
        var deadline = getBooking.ExpiresAtUtc!.Value.AddMinutes(30);
        if(getPayment.Status == PaymentStatus.Pending)
        {
            getPayment.Status = PaymentStatus.Processing;

            var saveOptions = new SaveOptions
            (ConcurrencyLog: "Concurrency conflict while setting payment to Processing for booking {BookingId}",
            UpdateLog: "Failed to save Processing status for payment associated with booking {BookingId}",
            ConcurrencyError: Error.PaymentProcessingConcurrencyConflict,
            UpdateError: Error.PaymentProcessingUpdateFailed
            );

            var saveChanges = await SaveChangesHandling(bookingId, saveOptions);

            if(saveChanges != Error.none)
            {
                return new ExpirationModel
                {
                    ErrorMessage = saveChanges
                };
            }
        
        }

        if(getPayment.Status == PaymentStatus.Processing)
        {
            if(DateTime.UtcNow >= deadline)
            {
                var getBookingSlots = await _dbContext.BookingSlots.Where(x => x.BookingId == bookingId).ToListAsync();
                if(getBookingSlots.Count == 0)
                {
                    return new ExpirationModel
                    {
                        ErrorMessage = Error.CouldNotFindBookingSlotsForTheBooking
                    };
                }
                getBooking.Status = BookingStatus.Cancelled;
                _dbContext.RemoveRange(getBookingSlots);

                var saveOptions = new SaveOptions
                (
                   ConcurrencyLog:  "Concurrency conflict while expiring booking {BookingId}",
                   UpdateLog: "Failed to save payment expiration changes for booking {BookingId}",
                   ConcurrencyError: Error.PaymentExpirationConcurrencyConflict,
                   UpdateError: Error.PaymentExpirationUpdateFailed
                );

                var saveChanges = await SaveChangesHandling(getBooking.Id, saveOptions);

                if(saveChanges != Error.none)
                {
                    return new ExpirationModel
                    {
                        ErrorMessage = saveChanges
                    };
                }
                var dateStartTime = DateOnly.FromDateTime(getBooking.StartTime);
                await RemoveAvailabilityCacheAsync(getBooking.CourtId, dateStartTime, cancellationToken);
                return new ExpirationModel
                {
                    Success = true,
                    Expiration = ExpirationOutcome.ReservationReleased
                };
            }

        }
        return new ExpirationModel
        {
            Success = true,
            Expiration = ExpirationOutcome.Processing
        };
    }

    private async Task<ExpirationModel> HandleNoActivePaymentAsync(CancellationToken cancellationToken, int bookingId, Booking getBooking)
    {
            var payments = await _dbContext.PaymentModell.Where(x => x.BookingId == bookingId).ToListAsync(cancellationToken);

            if(payments.Count == 0)
            {
                return new ExpirationModel
                {
                    ErrorMessage = Error.CouldNotFindPayment
                };
            }
            if(payments.All(x => x.Status == PaymentStatus.Failed ||
                x.Status == PaymentStatus.Expired ||
                x.Status == PaymentStatus.Cancelled))
            {
                var findBookingSlots = await _dbContext.BookingSlots.Where(x => x.BookingId == bookingId).ToListAsync(cancellationToken);

                if(findBookingSlots.Count == 0)
                {
                    return new ExpirationModel
                    {
                        ErrorMessage = Error.CouldNotFindBookingSlotsForTheBooking
                    };
                }

                _dbContext.RemoveRange(findBookingSlots);
                getBooking.Status = BookingStatus.Cancelled;

                var saveChange = await SaveChangesHandling(bookingId, BookingSlotReleaseOption);

                if(saveChange != Error.none)
                {
                    return new ExpirationModel
                    {
                        ErrorMessage = saveChange
                    };
                }
                var dateStartTime = DateOnly.FromDateTime(getBooking.StartTime);
                await RemoveAvailabilityCacheAsync(getBooking.CourtId, dateStartTime, cancellationToken);
                return new ExpirationModel
                {
                    Success = true,
                    Expiration = ExpirationOutcome.Expired
                    
                };
            }

            return new ExpirationModel
            {
                Success = false,
                ErrorMessage = Error.PaymentStatePreventsReservationRelease
            };
    }
    private async Task<ExpirationModel> HandleCompletedUnpaidSessionAsync(PaymentStatusResponse stripeExpiration, int bookingId, Booking getBooking, PaymentModell getPayment, CancellationToken cancellationToken)
    {
        if(stripeExpiration.PaymentIntetStatus == null)
        {
            return new ExpirationModel
            {
                ErrorMessage = Error.PaymentIntentStatusIsNull
            };
        }
        if(stripeExpiration.PaymentIntetStatus == "processing")
        {
            return await HandleProcessingPaymentAsync(bookingId, getBooking, getPayment, cancellationToken);
        }
        if(stripeExpiration.PaymentIntetStatus == "requires_payment_method")
        {
            var failed = await HandlePaymentFailedAsync(getPayment.StripeCheckOutSessionId!);

            if(failed.ErrorMessage != Error.none)
            {
                return new ExpirationModel
                {
                    ErrorMessage = failed.ErrorMessage
                };
            }
            var slots = await _dbContext.BookingSlots.Where(x => x.BookingId == bookingId).ToListAsync(cancellationToken);
            if(slots.Count == 0)
            {
                return new ExpirationModel
                {
                    ErrorMessage = Error.CouldNotFindBookingSlotsForTheBooking
                };
            }
            _dbContext.RemoveRange(slots);

            getBooking.Status = BookingStatus.Cancelled;
            var saveChanges = await SaveChangesHandling(bookingId, BookingSlotReleaseOption);

            if(saveChanges != Error.none)
            {
                return new ExpirationModel
                {
                    ErrorMessage = saveChanges
                };
            }
            var dateStartTime = DateOnly.FromDateTime(getBooking.StartTime);
            await RemoveAvailabilityCacheAsync(getBooking.CourtId, dateStartTime, cancellationToken);
            return new ExpirationModel
            {
                Success = true,
                Expiration = ExpirationOutcome.Expired
            };
        }
        return new ExpirationModel
        {
            Success = false,
            ErrorMessage = Error.UnknownStatus
        };
    }
    private async Task<ExpirationModel> HandleExpiredUnpaidSessionAsync(int bookingId, CancellationToken cancellationToken, PaymentModell getPayment, Booking getBooking)
    {
        var getSlots = await _dbContext.BookingSlots.Where(x => x.BookingId == bookingId).ToListAsync(cancellationToken);

        if(getSlots.Count == 0)
        {
            return new ExpirationModel
            {
                ErrorMessage = Error.CouldNotFindBookingSlotsForTheBooking
            };
        }
        getPayment.Status = PaymentStatus.Expired;
        getBooking.Status = BookingStatus.Cancelled;
        _dbContext.RemoveRange(getSlots);
        var saveOptions = new SaveOptions
        (
            ConcurrencyLog: "Concurrency conflict while expiring payment and releasing reservation for booking {BookingId}",
            UpdateLog: "Failed to save payment expiration changes for booking {BookingId}",
            ConcurrencyError: Error.PaymentExpirationConcurrencyConflict,
            UpdateError: Error.PaymentExpirationUpdateFailed
        );
        var saveChanges = await SaveChangesHandling(bookingId, saveOptions);

        if(saveChanges != Error.none)
        {
            return new ExpirationModel
            {
                ErrorMessage = saveChanges
            };
        }
        var dateStartTime = DateOnly.FromDateTime(getBooking.StartTime);
        await RemoveAvailabilityCacheAsync(getBooking.CourtId, dateStartTime, cancellationToken);
        return new ExpirationModel
        {
            Success = true,
            Expiration = ExpirationOutcome.Expired
        };
    }
    private Error ValidateHandlePaymentExpirationBooking(Booking? booking)
    {
        if(booking == null)
        {
            return  Error.BookingNotFound;
        }
        if (!booking.ExpiresAtUtc.HasValue)
        {
            return Error.ExpirationAtUtcDoesNotHaveValue;
        }
        return Error.none;
    }
    public async Task<RefundResponse> CreateRefundAsync(int bookingId, int paymentId, CancellationToken cancellationToken)
    {
        var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == bookingId, cancellationToken);

        if(getBooking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        
        var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId && x.Id == paymentId, cancellationToken);

        if(getPayment == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        if(getPayment.StripePaymentIntentId == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentIntentIdIsNull
            };
        }
        var validRefund = getBooking.Status == BookingStatus.Cancelled &&
            getPayment.Status == PaymentStatus.Refunded && !string.IsNullOrWhiteSpace(getPayment.StripeRefundId);

        if (validRefund)
        {
            return new RefundResponse
            {
                Success = true,
                Status = getPayment.Status
            };
        }
        var validState = getBooking.Status == BookingStatus.Cancelled &&
            getPayment.Status == PaymentStatus.RefundPending;

        if (!validState)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingAndPaymentStatusIsIneligible
            };
        }
        var stripeRefund = await _stripePaymentProvider.CreateRefundAsync(getPayment.StripePaymentIntentId, cancellationToken);

        if(stripeRefund.ErrorMessage != Error.none)
        {
            return new RefundResponse
            {
                ErrorMessage = stripeRefund.ErrorMessage
            };
        }
        if(stripeRefund.PaymentIntentId != getPayment.StripePaymentIntentId)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.StripePaymentIntentIdDosentMatchWithPaymentPaymentIntentId
            };
        }
        if(string.IsNullOrWhiteSpace(getPayment.StripeRefundId))
        {
            getPayment.StripeRefundId = stripeRefund.RefundId;
        }
        else if(getPayment.StripeRefundId != stripeRefund.RefundId)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.RefundIdDoesNotMatch
            };
        }
        if(stripeRefund.RefundStatus == "succeeded")
        {
            getPayment.Status = PaymentStatus.Refunded;
        }
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch(DbUpdateConcurrencyException ex)
        {
            _logger.LogError(ex, "Database concurrency problem for {paymentId} when updating refund status", getPayment.Id);

            var payment = await _dbContext.PaymentModell.AsNoTracking().FirstOrDefaultAsync(x => x.BookingId == bookingId && x.Id == paymentId, cancellationToken);
            if(payment == null)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.CouldNotFindPayment
                };
            }
            if(payment.Status == PaymentStatus.RefundPending && payment.StripeRefundId == stripeRefund.RefundId &&
                (stripeRefund.RefundStatus == "pending" || stripeRefund.RefundStatus == "requires_action"))
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status,
                    ErrorMessage = Error.RefundIsPending
                };
            }
            if(payment.Status == PaymentStatus.Refunded && payment.StripeRefundId == stripeRefund.RefundId)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status
                };
            }
            return new RefundResponse
            {
                ErrorMessage = Error.RefundFailureConcurrencyConflict
            };
        }
        catch(DbUpdateException x)
        {
            _logger.LogError(x, "Database update problem for {paymentId} when updating refund status", getPayment.Id);
            return new RefundResponse
            {
                ErrorMessage = Error.RefundFailureUpdateConflict
            };
        }

        if(stripeRefund.RefundStatus == "failed")
        {
            return new RefundResponse
            {
                Success = false,
                Status = getPayment.Status,
                ErrorMessage = Error.RefundStatusIsFailed
            };
        }
        if(stripeRefund.RefundStatus == "canceled")
        {
            return new RefundResponse
            {
                Success = false,
                Status = getPayment.Status,
                ErrorMessage = Error.StripeRefundStatusIsCanceled
            };
        }
        if(stripeRefund.RefundStatus == "pending" || stripeRefund.RefundStatus == "requires_action")
        {
            return new RefundResponse
            {
                Success = true,
                Status = getPayment.Status,
                ErrorMessage = Error.RefundIsPending
            };
        }
        if(stripeRefund.RefundStatus == "succeeded")
        {
            return new RefundResponse
            {
                Success = true,
                Status = getPayment.Status
            };
        }
        return new RefundResponse
        {
            Success = false,
            Status = getPayment.Status,
            ErrorMessage = Error.UnhandledStripeRefundStatus
        };

    }
    public async Task<RefundResponse> UserRequestedRefundAsync(string userId, int bookingId, CancellationToken cancellationToken)
    {
        var booking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.UserId == userId 
            && x.Id == bookingId 
            && x.Status == BookingStatus.Confirmed, cancellationToken);
        if(booking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        var payment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId
            && x.Status == PaymentStatus.Paid, cancellationToken);
        if(payment == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        payment.Status = PaymentStatus.RefundPending;

        var cancelBooking = await _bookingService.CancelBooking(userId, bookingId
            ,cancellationToken, isAdmin: false);
        
        if(cancelBooking.ErrorMessage != Error.none)
        {
            if(cancelBooking.ErrorMessage == Error.BookingWasModifiedByAnotherRequest)
            {
                _dbContext.ChangeTracker.Clear();

                var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(
                    x => x.Id == bookingId && x.UserId == userId,
                    cancellationToken
                );
                if(getBooking == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingNotFound
                    };
                }
                var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                    x => x.BookingId == bookingId && x.Id == payment.Id
                    , cancellationToken
                );
                if(getPayment == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }
                var slots = await _dbContext.BookingSlots.AnyAsync(
                    x => x.BookingId == bookingId, cancellationToken
                );
                if(getPayment.Status == PaymentStatus.Refunded 
                    && !string.IsNullOrWhiteSpace(getPayment.StripeRefundId)
                    && getBooking.Status == BookingStatus.Cancelled
                    && !slots)
                {
                    return new RefundResponse
                    {
                        Success = true,
                        Status = getPayment.Status
                    };
                }
                if(getBooking.Status == BookingStatus.Cancelled
                    && getPayment.Status == PaymentStatus.RefundPending
                    && !slots)
                {
                    return await CreateRefundAsync(bookingId,
                        getPayment.Id, cancellationToken);
                }
                return new RefundResponse
                {
                    ErrorMessage = cancelBooking.ErrorMessage
                };


            }
            payment.Status = PaymentStatus.Paid;
            return new RefundResponse
            {
                ErrorMessage = cancelBooking.ErrorMessage
            };
        }

        return await CreateRefundAsync(bookingId, payment.Id,
            cancellationToken);
    }
    private async Task<RefundResponse> UserRequestedRefundAsync(
    string userId, int bookingId, CancellationToken cancellationToken,
    bool isAdmin)
    {
            var booking = await _dbContext.Bookings.FirstOrDefaultAsync(x => (isAdmin || x.UserId == userId) 
            && x.Id == bookingId 
            && x.Status == BookingStatus.Confirmed, cancellationToken);
        if(booking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        var payment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId
            && x.Status == PaymentStatus.Paid, cancellationToken);
        if(payment == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        payment.Status = PaymentStatus.RefundPending;

        var cancelBooking = await _bookingService.CancelBooking(userId, bookingId
            ,cancellationToken, isAdmin);
        
        if(cancelBooking.ErrorMessage != Error.none)
        {
            if(cancelBooking.ErrorMessage == Error.BookingWasModifiedByAnotherRequest)
            {
                _dbContext.ChangeTracker.Clear();

                var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(
                    x => x.Id == bookingId && (isAdmin || x.UserId == userId),
                    cancellationToken
                );
                if(getBooking == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingNotFound
                    };
                }
                var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                    x => x.BookingId == bookingId && x.Id == payment.Id
                    , cancellationToken
                );
                if(getPayment == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }
                var slots = await _dbContext.BookingSlots.AnyAsync(
                    x => x.BookingId == bookingId, cancellationToken
                );
                if(getPayment.Status == PaymentStatus.Refunded 
                    && !string.IsNullOrWhiteSpace(getPayment.StripeRefundId)
                    && getBooking.Status == BookingStatus.Cancelled
                    && !slots)
                {
                    return new RefundResponse
                    {
                        Success = true,
                        Status = getPayment.Status
                    };
                }
                if(getBooking.Status == BookingStatus.Cancelled
                    && getPayment.Status == PaymentStatus.RefundPending
                    && !slots)
                {
                    return await CreateRefundAsync(bookingId,
                        getPayment.Id, cancellationToken);
                }
                return new RefundResponse
                {
                    ErrorMessage = cancelBooking.ErrorMessage
                };


            }
            payment.Status = PaymentStatus.Paid;
            return new RefundResponse
            {
                ErrorMessage = cancelBooking.ErrorMessage
            };
        }

        return await CreateRefundAsync(bookingId, payment.Id,
            cancellationToken);
    }
    public async Task<RefundResponse> LatePaymentRefundAsync(int bookingId, int paymentId, CancellationToken cancellationToken)
    {
        var booking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == bookingId
        , cancellationToken);

        if(booking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }

        if(booking.Status != BookingStatus.Cancelled)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingStatusIsIneligibleForRefund
            };
        }
        var payment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId
        && x.Id == paymentId, cancellationToken);

        if(payment == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        var getSlots = await _dbContext.BookingSlots.AnyAsync(x => x.BookingId == bookingId, cancellationToken);

        if (getSlots)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingSlotsExistAndCannotIssueLatePaymentRefudnAsync
            };
        }
        if(payment.Status == PaymentStatus.Refunded 
            && !string.IsNullOrWhiteSpace(payment.StripeRefundId))
        {
            return new RefundResponse
            {
                Success = true,
                Status = payment.Status
            };
        }
        var validPayment = payment.Status == PaymentStatus.Expired ||
            payment.Status == PaymentStatus.Processing 
            || payment.Status == PaymentStatus.Paid
            || payment.Status == PaymentStatus.RefundPending;
        if (!validPayment)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentStatusIsIneligibleForRefund
            };
        }
        if(payment.StripeCheckOutSessionId == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CheckoutSessionIdIsNull
            };
        }

        var status = await PaymentStatusAsync(payment);
        if(status.ErrorMessage != Error.none)
        {
            return new RefundResponse
            {
                ErrorMessage = status.ErrorMessage
            };
        }
        if (string.IsNullOrWhiteSpace(status.PaymentIntentId))
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentIntentIdIsNull
            };
        }
        var validPaymentIntent = status.PaymentIntentId == payment.StripePaymentIntentId;
        if (!validPaymentIntent)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.StripePaymentIntentIdDosentMatchWithPaymentPaymentIntentId
            };
        }
        var validStripeStatus = status.SessionStatus == "complete"
            && status.PaymentStatus == "paid";
        if (!validStripeStatus)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.StripePaymentStatusIsInvalidForRefund
            };
        }
        payment.Status = PaymentStatus.RefundPending;
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch(DbUpdateConcurrencyException concurrencyMessage)
        {
            _dbContext.ChangeTracker.Clear();
            _logger.LogError(concurrencyMessage, "Database concurrency problem for {paymentId} and {bookingId} when updating their status", payment.Id, bookingId);

            var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(
                x => x.Id == bookingId, cancellationToken
            );
            if(getBooking == null)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.BookingNotFoundInDbUpdateConcurrencyException
                };
            }
            var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                x => x.BookingId == bookingId 
                && x.Id == paymentId, cancellationToken
            );
            if(getPayment == null)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.PaymentModellNotFoundInDbUpdateConcurrencyException
                };
            }
            var bookingSlots = await _dbContext.BookingSlots.AnyAsync(
                x => x.BookingId == bookingId, cancellationToken
            );
            if (bookingSlots)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.BookingSlotsExistsInDbUpdateConcurrencyException
                };
            }
            var alreadyRefunded = getPayment.Status == PaymentStatus.Refunded
                && getBooking.Status == BookingStatus.Cancelled
                && getPayment.StripePaymentIntentId == status.PaymentIntentId
                && !string.IsNullOrWhiteSpace(getPayment.StripeRefundId);
            if(alreadyRefunded)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = getPayment.Status
                };
            }
            if(getBooking.Status == BookingStatus.Cancelled 
                && getPayment.Status == PaymentStatus.RefundPending
                && getPayment.StripePaymentIntentId == status.PaymentIntentId)
            {
                return await CreateRefundAsync(bookingId, paymentId, cancellationToken);
            }
            return new RefundResponse
            {
                ErrorMessage = Error.LatePaymentRefundUpdateConcurrencyExceptionFailure
            };
        }
        catch(DbUpdateException updateException)
        {
            _logger.LogError(updateException, "Database update problem for {paymentId} and {bookingId}", paymentId, bookingId);
            
            return new RefundResponse
            {
                ErrorMessage = Error.LatePaymentRefundUpdateExceptionFailure
            };
        }

        return await CreateRefundAsync(bookingId, paymentId, cancellationToken);


    }
    public async Task<RefundResponse> HandleRefundWebhookAsync(Refund refund, CancellationToken cancellationToken)
    {
        if(string.IsNullOrWhiteSpace(refund.Id))
        {
            return new RefundResponse
            {
                ErrorMessage = Error.RefundIdIsNull
            };
        }
        if (string.IsNullOrWhiteSpace(refund.PaymentIntentId))
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentIntentIdIsNull
            };
        }
        var payment = await _dbContext.PaymentModell.FirstOrDefaultAsync
        (
            x => x.StripePaymentIntentId == refund.PaymentIntentId
            , cancellationToken
        );

        if(payment == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }
        var booking = await _dbContext.Bookings.FirstOrDefaultAsync
        (
            x => x.Id == payment.BookingId, cancellationToken
        );
        if(booking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        if(booking.Status != BookingStatus.Cancelled)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingStatusIsIneligibleForRefund
            };
        }
        var validPaymetnState = payment.Status == PaymentStatus.Refunded
            || payment.Status == PaymentStatus.RefundPending;
        if (!validPaymetnState)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentStatusIsIneligibleForRefund
            };
        }
        if ((payment.Amount * 100m) != refund.Amount)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.PaymentAmountAndRefundAmountDosentMatch
            };
        }
        if (!string.IsNullOrWhiteSpace(payment.StripeRefundId))
        {
            if(refund.Id != payment.StripeRefundId)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.RefundIdDoesNotMatch
                };
            }
        }
        var slots = await _dbContext.BookingSlots.AnyAsync(
            x => x.BookingId == booking.Id, cancellationToken
            );
        if (slots)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingSlotsExistsCannotHandleRefundWebhook
            };
        }


        if(refund.Status == "succeeded")
        {
            return await HandleRefundWebhookSucceeded(refund, payment, cancellationToken);
        }
        if(refund.Status == "pending"
            || refund.Status == "requires_action")
        {
            return await HandleRefundWebhookPendingOrRequires_Action(payment, refund, cancellationToken);
        }
        if(refund.Status == "failed"
            || refund.Status == "canceled")
        {
            return await HandleRefundWebhookForFailedReturnStatusAndCaneled(payment, refund, cancellationToken);
        }
        return new RefundResponse
        {
            Success = false,
            Status = payment.Status,
            ErrorMessage = Error.UnhandledStripeRefundStatus
        };
    }
    private async Task<RefundResponse> HandleRefundWebhookSucceeded(Refund refund, PaymentModell payment, CancellationToken cancellationToken)
    {
        if(payment.Status == PaymentStatus.Refunded
                && payment.StripeRefundId == refund.Id)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status
                };
            }
            payment.Status = PaymentStatus.Refunded;
            payment.StripeRefundId = refund.Id;

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch(DbUpdateConcurrencyException concurrencyException)
            {
                _dbContext.ChangeTracker.Clear();
                _logger.LogError(concurrencyException, "concurrencyException in HandleRefundWebhookAsync for {paymentId}", payment.Id);

                var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                    x => x.StripePaymentIntentId == refund.PaymentIntentId
                    , cancellationToken
                );
                if(getPayment == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }
                var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(
                    x => x.Id == getPayment.BookingId,  cancellationToken
                );
                if(getBooking == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingNotFound
                    };
                }
                var getSlots = await _dbContext.BookingSlots.AnyAsync(
                    x => x.BookingId == getBooking.Id, cancellationToken
                );
                if (getSlots)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingSlotsExistsCannotHandleRefundWebhook
                    };
                }
                if(getPayment.Status == PaymentStatus.Refunded
                    && getBooking.Status == BookingStatus.Cancelled
                    && getPayment.StripeRefundId == refund.Id)
                {
                    return new RefundResponse
                    {
                        Success = true,
                        Status = getPayment.Status
                    };
                }
                return new RefundResponse
                {
                    Status = getPayment.Status,
                    ErrorMessage = Error.HandleRefundWebhookConcurrencyFailed
                };
            }
            catch(DbUpdateException updateException)
            {
                _logger.LogError(updateException, "UpdateException in HandleRefundWebhook for {paymentId}", payment.Id);
                return new RefundResponse
                {
                    ErrorMessage = Error.DbUpdateExceptionFailureForHandleRefund
                };
            }
            return new RefundResponse
            {
                Success = true,
                Status = payment.Status
            };
    }
    private async Task<RefundResponse> HandleRefundWebhookPendingOrRequires_Action(PaymentModell payment, Refund refund, CancellationToken cancellationToken)
    {
            if(payment.Status == PaymentStatus.Refunded
                && payment.StripeRefundId == refund.Id)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status
                };
            }
            if (string.IsNullOrWhiteSpace(payment.StripeRefundId))
            {
                payment.StripeRefundId = refund.Id;
                try
                {
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                catch(DbUpdateConcurrencyException concurrency)
                {
                    _dbContext.ChangeTracker.Clear();
                    _logger.LogError(concurrency, "Database problem while adding StripeRefundId to payment {paymentId}", payment.Id);

                    var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                        x => x.StripePaymentIntentId == refund.PaymentIntentId
                        , cancellationToken
                    );
                    if(getPayment == null)
                    {
                        return new RefundResponse
                        {
                            ErrorMessage = Error.CouldNotFindPayment
                        };
                    }
                    if (string.IsNullOrWhiteSpace(getPayment.StripeRefundId))
                    {
                        return new RefundResponse
                        {
                            ErrorMessage = Error.HandleRefundWebhookConcurrencyFailed
                        };
                    }
                    if(getPayment.StripeRefundId == refund.Id)
                    {
                        if(getPayment.Status == PaymentStatus.Refunded)
                        {
                            return new RefundResponse
                            {
                                Success = true,
                                Status = getPayment.Status,
                            };
                        }
                        if(refund.Status == "pending"
                            && getPayment.Status == PaymentStatus.RefundPending)
                        {
                            return new RefundResponse
                            {
                                Success = true,
                                Status = getPayment.Status,
                                ErrorMessage = Error.RefundIsPending
                            };
                        }
                        if(getPayment.Status == PaymentStatus.RefundPending
                            && refund.Status == "requires_action")
                        {
                            _logger.LogInformation("Stripe status is 'requires_action' and need to take futher action for payment. {paymentId}", payment.Id);
                            return new RefundResponse
                            {
                                Success = true,
                                Status = getPayment.Status,
                                ErrorMessage = Error.PaymentRequiresAction
                            };
                        }
                        return new RefundResponse
                        {
                            Success = false,
                            ErrorMessage = Error.HandleRefundWebhookConcurrencyFailed
                        };

                    }
                    return new RefundResponse
                    {
                        ErrorMessage = Error.RefundIdDoesNotMatch
                    };

                }
                catch(DbUpdateException update)
                {
                    _logger.LogError(update, "Update exception when adding refundId to payment for {paymentId}", payment.Id);
                    return new RefundResponse
                    {
                        ErrorMessage = Error.DbUpdateExceptionFailureForHandleRefund
                    };
                }
                if(payment.Status == PaymentStatus.Refunded)
                {
                    return new RefundResponse
                    {
                        Success = true,
                        Status = payment.Status,
                    };
                }
            }
            if(refund.Status == "requires_action")
            {
                _logger.LogInformation("Stripe status is 'requires_action' and need to take futher action for payment. {paymentId}", payment.Id);
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status,
                    ErrorMessage = Error.PaymentRequiresAction
                };

            }
            return new RefundResponse
            {
                Success = true,
                Status = payment.Status,
                ErrorMessage = Error.RefundIsPending
            };
    }
    private async Task<RefundResponse> HandleRefundWebhookForFailedReturnStatusAndCaneled(PaymentModell payment, Refund refund, CancellationToken cancellationToken)
    {
            if(payment.Status == PaymentStatus.Refunded
                && payment.StripeRefundId == refund.Id)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status
                };
            }
            if (string.IsNullOrWhiteSpace(payment.StripeRefundId))
            {
                payment.StripeRefundId = refund.Id;

                try
                {
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                catch(DbUpdateConcurrencyException concurrency)
                {
                    _dbContext.ChangeTracker.Clear();
                    _logger.LogError(concurrency, "Database Concurrency conflict while handling refund webhook refund status faield for payment {paymentId}", payment.Id);


                    var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                        x => x.StripePaymentIntentId == refund.PaymentIntentId
                        , cancellationToken
                    );
                    if(getPayment == null)
                    {
                        return new RefundResponse
                        {
                            ErrorMessage = Error.CouldNotFindPayment
                        };
                    }
                    if(getPayment.Status == PaymentStatus.Refunded
                        && getPayment.StripeRefundId == refund.Id)
                    {
                       return new RefundResponse
                       {
                           Success = true,
                           Status = getPayment.Status
                       };
                    }
                    if(getPayment.Status == PaymentStatus.RefundPending
                        && getPayment.StripeRefundId == refund.Id
                        && refund.Status == "failed")
                    {
                        _logger.LogWarning(
                            "Stripe refund {refundId} failed for payment {paymentId}. Failure reason: {failureReason}",
                            refund.Id, getPayment.Id, refund.FailureReason);
                        return new RefundResponse
                        {
                            Success = false,
                            Status = getPayment.Status,
                            ErrorMessage = Error.RefundStatusIsFailed
                        };
                    }
                        if(getPayment.Status == PaymentStatus.RefundPending
                        && getPayment.StripeRefundId == refund.Id
                        && refund.Status == "canceled")
                        {
                            _logger.LogWarning(
                                "Stripe refund {refundId} was canceled for payment {paymentId}.",
                                refund.Id, getPayment.Id);
                            return new RefundResponse
                            {
                                Success = false,
                                Status = getPayment.Status,
                                ErrorMessage = Error.StripeRefundStatusIsCanceled
                            };
                            
                        }
                    return new RefundResponse
                    {
                        ErrorMessage = Error.HandleRefundWebhookConcurrencyFailed
                    };
                }
                catch(DbUpdateException update)
                {
                    _logger.LogError(update, "Database update conflict while handling refund webhook refund status faield for payment {paymentId}", payment.Id);
                    return new RefundResponse
                    {
                        ErrorMessage = Error.DbUpdateExceptionFailureForHandleRefund
                    };
                }
            }
            if(payment.StripeRefundId == refund.Id
                && payment.Status == PaymentStatus.Refunded)
            {
                return new RefundResponse
                {
                    Success = true,
                    Status = payment.Status
                };
            }
            if(refund.Status == "failed")
        {
            _logger.LogWarning(
                "Stripe refund {refundId} failed for payment {paymentId}. Failure reason: {failureReason}",
                refund.Id, payment.Id, refund.FailureReason);
            return new RefundResponse
            {
                Success = false,
                Status = payment.Status,
                ErrorMessage = Error.RefundStatusIsFailed
            };
        }
        _logger.LogWarning(
            "Stripe refund {refundId} was canceled for payment {paymentId}.",
            refund.Id, payment.Id);
        
        return new RefundResponse
        {
            Success = false,
            Status = payment.Status,
            ErrorMessage = Error.StripeRefundStatusIsCanceled
        };
    }
    public async Task<RefundResponse> CancelBooking(int bookingId, string userId, bool isAdmin, CancellationToken cancellationToken)
    {
        var booking = await _dbContext.Bookings
        .Include(x => x.Payments)
        .FirstOrDefaultAsync(
            x => x.Id == bookingId, cancellationToken
        );
        if(booking == null)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingNotFound
            };
        }
        if(!isAdmin && booking.UserId != userId)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.UserDoesNotOwnBooking
            };
        }
        if(booking.Status == BookingStatus.Cancelled)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingIsAlreadyCancelled
            };
        }
        if(booking.Status == BookingStatus.Completed)
        {
            return new RefundResponse
            {
                ErrorMessage = Error.BookingIsCompletedAndCannotBeCancelled
            };
        }
        if(!isAdmin && DateTime.Now >= booking.StartTime.AddHours(-24))
        {
            return new RefundResponse
            {
                ErrorMessage = Error.CannotCancelBooking24HoursBeforeTheBooking
            };
        }
        var activePayment = booking.Payments.Where(
            x => x.Status == PaymentStatus.Pending
            || x.Status == PaymentStatus.Processing
            || x.Status == PaymentStatus.Paid
        ).ToList();

        if (!booking.Payments.Any())
        {
            var cancelBooking = await _bookingService.CancelBooking(userId, bookingId, cancellationToken, isAdmin);

            if(cancelBooking.ErrorMessage != Error.none)
            {
                return new RefundResponse
                {
                    ErrorMessage = cancelBooking.ErrorMessage
                };
            }
            return new RefundResponse
            {
                Success = cancelBooking.Success
            };
        }
        if(activePayment.Count > 1)
        {
            _logger.LogError(
                "Booking {BookingId} has {ActivePaymentCount} active payments. Cancellation aborted due to inconsistent payment state.",
                bookingId, activePayment.Count);
            
            return new RefundResponse
            {
                ErrorMessage = Error.InvalidPaymentState
            };
        }

        var historicPayment = booking.Payments.Where(x => !activePayment.Contains(x)).ToList();
        
            foreach(var paymentLoop in historicPayment)
            {


                switch (paymentLoop.Status)
                {
                    case PaymentStatus.Expired:
                    case PaymentStatus.Failed:
                        continue;

                    case PaymentStatus.Cancelled:
                        var paymentStatus = await PaymentStatusAsync(paymentLoop);
                        if(paymentStatus.ErrorMessage != Error.none)
                        {
                            return new RefundResponse
                            {
                                ErrorMessage = paymentStatus.ErrorMessage
                            };
                        }
                        if(paymentStatus.SessionStatus == "expired" && paymentStatus.PaymentStatus == "unpaid")
                        {
                            paymentLoop.Status = PaymentStatus.Expired;
                            try
                            {
                                await _dbContext.SaveChangesAsync(cancellationToken);
                            }
                            catch (DbUpdateConcurrencyException ex)
                            {
                                _logger.LogWarning(ex,
                                    "Concurrency conflict while expiring payment {PaymentId}",
                                    paymentLoop.Id);

                                return new RefundResponse
                                {
                                    ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
                                };
                            }
                            catch (DbUpdateException ex)
                            {
                                _logger.LogError(ex,
                                    "Failed to save expired status for payment {PaymentId}",
                                    paymentLoop.Id);

                                return new RefundResponse
                                {
                                    ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
                                };
                            }

                            continue;

                        }
                        return new RefundResponse
                        {
                            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
                        };

                    case PaymentStatus.Refunded:

                        if(!string.IsNullOrWhiteSpace(paymentLoop.StripeRefundId))
                        {
                            continue;
                        }
                        return new RefundResponse
                        {
                            ErrorMessage = Error.InvalidPaymentState
                        };
                    case PaymentStatus.RefundPending:
                        return new RefundResponse
                        {
                            ErrorMessage = Error.InvalidPaymentState
                        };
                    
                    default:
                        return new RefundResponse
                        {
                            ErrorMessage = Error.InvalidPaymentState
                        };
                }
            }
            if (!activePayment.Any())
            {
                var cancel_Booking = await _bookingService.CancelBooking(userId, bookingId, cancellationToken, isAdmin);
                if(cancel_Booking.ErrorMessage != Error.none)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = cancel_Booking.ErrorMessage
                    };
                }
                return new RefundResponse
                {
                    Success = cancel_Booking.Success,
                }; 
            }


        var payment = activePayment.Single();

        var stripeStatus = await PaymentStatusAsync(payment);

        if(stripeStatus.ErrorMessage != Error.none)
        {
            return new RefundResponse
            {
                ErrorMessage = stripeStatus.ErrorMessage
            };
        }
        if(stripeStatus.SessionStatus == "open" && stripeStatus.PaymentStatus == "unpaid")
        {
            var expirePaymnet = await _stripePaymentProvider.ExpireCheckoutSessionAsync(payment.StripeCheckOutSessionId!);
            if(expirePaymnet.ErrorMessage != Error.none)
            {
                return new RefundResponse
                {
                    ErrorMessage = expirePaymnet.ErrorMessage
                };
            }
            if(expirePaymnet.SessionStatus != "expired" || expirePaymnet.PaymentStatus != "unpaid")
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
                };
            }

            return await CancelBookingWithExpiredPaymentAsync(bookingId, payment,  userId, 
            PaymentStatus.Expired, isAdmin, cancellationToken);
        }
        if(stripeStatus.SessionStatus == "expired" && stripeStatus.PaymentStatus == "unpaid")
        {
            return await CancelBookingWithExpiredPaymentAsync(bookingId, payment, userId, 
            PaymentStatus.Expired, isAdmin, cancellationToken);
        }
        if(stripeStatus.SessionStatus == "complete" && stripeStatus.PaymentStatus == "unpaid")
        {
            if(string.IsNullOrWhiteSpace(stripeStatus.PaymentIntentId))
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.PaymentIntentIdIsNull
                };
            }
            if(!string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
                && payment.StripePaymentIntentId != stripeStatus.PaymentIntentId)
            {
                return new RefundResponse
                {
                    ErrorMessage = Error.StripePaymentIntentIdDosentMatchWithPaymentPaymentIntentId
                };
            }
            payment.StripePaymentIntentId = stripeStatus.PaymentIntentId;
            return await CancelBookingWithExpiredPaymentAsync(bookingId, payment, userId, 
            PaymentStatus.Processing, isAdmin, cancellationToken);
        }
        if(stripeStatus.SessionStatus == "complete" && stripeStatus.PaymentStatus == "paid")
        {
            if(booking.Status != BookingStatus.Confirmed
                || payment.Status != PaymentStatus.Paid)
            {
                var handlePayment = await HandlePaymentSucceededAsync(booking.UserId, bookingId, payment.Id);

                if(handlePayment.ErrorMessage != Error.none)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = handlePayment.ErrorMessage
                    };
                }
            }

            return await UserRequestedRefundAsync(userId, bookingId, cancellationToken, isAdmin);
        }
        return new RefundResponse
        {
            ErrorMessage = Error.UnknownStatus
        };

    }
    private async Task<RefundResponse> CancelBookingWithExpiredPaymentAsync(int bookingId, PaymentModell payment, string userId,
    PaymentStatus targetStatus, bool isAdmin, CancellationToken cancellationToken)
    {
            payment.Status = targetStatus;
            var cancelBooking = await _bookingService.CancelBooking(userId, bookingId, cancellationToken, isAdmin);

            if(cancelBooking.ErrorMessage != Error.none)
            {
                if(cancelBooking.ErrorMessage != Error.BookingWasModifiedByAnotherRequest)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = cancelBooking.ErrorMessage
                    };
                }
                _dbContext.ChangeTracker.Clear();
                var getBooking = await _dbContext.Bookings.FirstOrDefaultAsync(x => x.Id == bookingId, cancellationToken);
                
                if(getBooking == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingNotFound
                    };
                }
                var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(x => x.BookingId == bookingId
                    && x.Id == payment.Id, cancellationToken);
                if(getPayment == null)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.CouldNotFindPayment
                    };
                }
                var slots = await _dbContext.BookingSlots.AnyAsync(x => x.BookingId == bookingId, cancellationToken);
                if (slots)
                {
                    return new RefundResponse
                    {
                        ErrorMessage = Error.BookingSlotsExistsInDbUpdateConcurrencyException
                    };
                }
                if(getBooking.Status == BookingStatus.Cancelled
                    && getPayment.Status == targetStatus)
                {
                    return new RefundResponse
                    {
                        Success = true,
                        Status = getPayment.Status
                    };
                }
                _logger.LogWarning(
                    "Booking cancellation concurrency conflict for BookingId: {BookingId}, PaymentId: {PaymentId}. Expected cancellation state could not be verified.",
                    bookingId, payment.Id);

                return new RefundResponse
                {
                    ErrorMessage = Error.BookingWasModifiedByAnotherRequest
                };
            }

            return new RefundResponse
            {
                Success = true,
                Status = payment.Status
            };
    }
    private Error ValidateStartPaymentBooking(Booking? booking)
    {
        if(booking == null)
        {
            return Error.BookingNotFound;
        }

        if(booking.Status != BookingStatus.PendingPayment)
        {
            return Error.BookingStatusIsNotPendingPayment;
        };

        if(booking.ExpiresAtUtc <= DateTime.UtcNow || booking.ExpiresAtUtc == null)
        {
            return Error.TimeExpiredForPendingPayment;
        };
        return Error.none;
    }
    private async Task RemoveAvailabilityCacheAsync(int courtId, DateOnly date, CancellationToken cancellationToken)
    {
        try
        {
            await _cache.RemoveAsync(cacheKey.AvailabilityKey(courtId,date,60), cancellationToken);
            await _cache.RemoveAsync(cacheKey.AvailabilityKey(courtId,date,90), cancellationToken);
        }
        catch(RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis is down");
        }
        catch(RedisTimeoutException ex)
        {
            _logger.LogWarning(ex, "Redis timedout operation taking to long");
        }
    }

    private sealed record SaveOptions
    (
        string ConcurrencyLog,
        string UpdateLog,
        Error ConcurrencyError,
        Error UpdateError
    );

    private async Task<Error> SaveChangesHandling(int bookindId, SaveOptions options)
    {
        try
        {
            await _dbContext.SaveChangesAsync();
            return Error.none;
        }
        catch(DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex, options.ConcurrencyLog, bookindId);
            return options.ConcurrencyError;
        }
        catch(DbUpdateException x)
        {
            _logger.LogError(x, options.UpdateLog, bookindId);

            return options.UpdateError;
        }
    }

}