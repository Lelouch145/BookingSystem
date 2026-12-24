using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Services.PaymentProviders;
using Microsoft.EntityFrameworkCore;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services.interfaces;
using BookingSystem.Api.Models.StripeModels;
using System.IO.Compression;
using System.Data;
using Microsoft.Data.SqlClient;

namespace BookingSystem.Api.Services.ReconciliationService;

public class PaymentReconciliationService : IPaymentReconciliationService
{
    private readonly AppDbContext _dbContext;
    private readonly IPaymentProvider _stripePaymentProvider;
    private readonly ILogger<PaymentReconciliationService> _logger;
    public PaymentReconciliationService(AppDbContext dbContext, 
    IPaymentProvider stripePaymentProvider, 
    ILogger<PaymentReconciliationService> logger)
    {
        _dbContext = dbContext;
        _stripePaymentProvider = stripePaymentProvider;
        _logger = logger;
    }


    public async Task<CheckoutSessionRecoveryResponse>  RecoverCheckoutSessionAsync(int paymentId, CancellationToken cancellationToken)
    {
        var payment = await _dbContext.PaymentModell
        .Include(x => x.Booking)
        .Include(x => x.DuplicatePayments)
        .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken);

        if(payment == null)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.CouldNotFindPayment
            };
        }


        var findCheckoutSession = await _stripePaymentProvider.FindCheckoutSessionByPaymentIdAsync(
            payment.Id.ToString(), payment.CreatedAtUtc, cancellationToken);

        if(findCheckoutSession.ErrorMessage != Error.none 
        && findCheckoutSession.ErrorMessage != Error.MultipleCheckoutSessionFound)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = findCheckoutSession.ErrorMessage
            };
        }
        if(findCheckoutSession.ErrorMessage == Error.MultipleCheckoutSessionFound)
        {
            return await HandleMultipleMatchingSessionAsync(findCheckoutSession.MatchingSession, payment, cancellationToken);
        }
        var firstPayment = findCheckoutSession.MatchingSession[0];
        return await HandleSingleMatchingSessionAsync(firstPayment, payment, cancellationToken);


    }

    private async Task<CheckoutSessionRecoveryResponse> HandleSingleMatchingSessionAsync(
        PaymentStatusResponse findCheckoutSession, PaymentModell payment, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(findCheckoutSession.SessionId))
        {
            return new CheckoutSessionRecoveryResponse
            {
               ErrorMessage = Error.SessionIdIsEmpty
            };
        }
        if (!string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            && !string.IsNullOrWhiteSpace(findCheckoutSession.PaymentIntentId)
            && findCheckoutSession.PaymentIntentId != payment.StripePaymentIntentId)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.StripePaymentIntentIdDosentMatchWithPaymentPaymentIntentId
            };
        }
        if (!string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
            && payment.StripeCheckOutSessionId != findCheckoutSession.SessionId)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.PaymentSessionMismatch
            };
        }
        if (string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId))
        {
            payment.StripeCheckOutSessionId = findCheckoutSession.SessionId;
        }
        if (string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            && !string.IsNullOrWhiteSpace(findCheckoutSession.PaymentIntentId))
        {
            payment.StripePaymentIntentId = findCheckoutSession.PaymentIntentId;
        }
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch(DbUpdateConcurrencyException concurrency)
        {
            _dbContext.ChangeTracker.Clear();
            var getPayment = await _dbContext.PaymentModell.FirstOrDefaultAsync(
                x => x.Id == payment.Id, cancellationToken);

            if(getPayment == null)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.CouldNotFindPayment
                };
            }

            if (!string.IsNullOrWhiteSpace(getPayment.StripeCheckOutSessionId)
                && findCheckoutSession.SessionId == getPayment.StripeCheckOutSessionId
                && (string.IsNullOrWhiteSpace(findCheckoutSession.PaymentIntentId)
                || getPayment.StripePaymentIntentId == findCheckoutSession.PaymentIntentId))
            {
                return new CheckoutSessionRecoveryResponse
                {
                    Success = true,
                };
            }
            
            _logger.LogWarning(concurrency,
                "Concurrency conflict while recovering Stripe Checkout Session for Payment {PaymentId}.",
                payment.Id);
            
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.CheckoutSessionRecoveryConcurrencyConflict
            };
        }
        catch(DbUpdateException ex)
        {
            _logger.LogError(ex,
                "Failed to save recovered Stripe Checkout Session for Payment {PaymentId}.",
                payment.Id);
            
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.CheckoutSessionRecoveryUpdateFailed
            };
        }
        return new CheckoutSessionRecoveryResponse
        {
            Success = true
        };

    }
    private async Task<CheckoutSessionRecoveryResponse> HandleMultipleMatchingSessionAsync(
        List<PaymentStatusResponse> matchingSessions, PaymentModell payment, 
        CancellationToken cancellationToken
    )
    {
        if(matchingSessions.Any(x => string.IsNullOrWhiteSpace(x.SessionId)))
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.SessionIdIsEmpty
            };
        }
        var eligibleMainSessions = matchingSessions.Where(
        checkoutSessionFromStripe => !payment.DuplicatePayments.Any(
            duplicatePaymentFromDatabase => duplicatePaymentFromDatabase.StripeCheckOutSessionId == checkoutSessionFromStripe.SessionId
                && (duplicatePaymentFromDatabase.Status == PaymentStatus.Refunded
                || duplicatePaymentFromDatabase.Status == PaymentStatus.RefundPending)));

        if(eligibleMainSessions.Any(x => GetSessionPriority(x) == 0))
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.InvalidPaymentState
            };
        }
        

        
        var mainSession = eligibleMainSessions
        .OrderByDescending(x => GetSessionPriority(x))
        .ThenByDescending(x => x.SessionId == payment.StripeCheckOutSessionId
        || (string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
        && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
        && x.PaymentIntentId == payment.StripePaymentIntentId))
        .ThenBy(x => x.SessionId)
        .FirstOrDefault();

        if(mainSession == null)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.InvalidPaymentState
            };
        }

        var previouslyRegisteredDuplicate = payment.DuplicatePayments.FirstOrDefault(
            x => x.StripeCheckOutSessionId == mainSession.SessionId);
        if(previouslyRegisteredDuplicate != null)
        {
            var hasPreviouslyRegisteredDuplicatePaymentIntentMismatch = !string.IsNullOrWhiteSpace(previouslyRegisteredDuplicate.StripePaymentIntentId)
                && !string.IsNullOrWhiteSpace(mainSession.PaymentIntentId)
                && previouslyRegisteredDuplicate.StripePaymentIntentId != mainSession.PaymentIntentId;
            if(hasPreviouslyRegisteredDuplicatePaymentIntentMismatch)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.PaymentSessionMismatch
                };
            }
            payment.DuplicatePayments.Remove(previouslyRegisteredDuplicate);
        }

        var missmatch = !string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
            && !string.IsNullOrWhiteSpace(mainSession.SessionId)
            && payment.StripeCheckOutSessionId == mainSession.SessionId
            && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            && !string.IsNullOrWhiteSpace(mainSession.PaymentIntentId)
            && payment.StripePaymentIntentId != mainSession.PaymentIntentId;
        if(missmatch)
        {
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.PaymentSessionMismatch
            };
        }
        var canRestoreCheckoutSessionId = string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
            && !string.IsNullOrWhiteSpace(mainSession.SessionId)
            && (string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            || payment.StripePaymentIntentId == mainSession.PaymentIntentId);
        if (canRestoreCheckoutSessionId)
        {
            payment.StripeCheckOutSessionId = mainSession.SessionId;
        }
        if(string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            && !string.IsNullOrWhiteSpace(mainSession.PaymentIntentId)
            && payment.StripeCheckOutSessionId == mainSession.SessionId)
        {
            payment.StripePaymentIntentId = mainSession.PaymentIntentId;
        }
        PaymentStatusResponse? oldMainSession;
        var requiresMainSessionChange = (!string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
            && payment.StripeCheckOutSessionId != mainSession.SessionId)
            || (string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId)
            && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
            && payment.StripePaymentIntentId != mainSession.PaymentIntentId);
        if(requiresMainSessionChange)
        {
            if (string.IsNullOrWhiteSpace(payment.StripeCheckOutSessionId))
            {
                oldMainSession = matchingSessions.FirstOrDefault(
                    x => x.PaymentIntentId == payment.StripePaymentIntentId);
            }
            else
            {
                oldMainSession = matchingSessions.FirstOrDefault(
                    x => x.SessionId == payment.StripeCheckOutSessionId);
            }
            if(oldMainSession == null)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.PaymentSessionMismatch
                };
            }
            var paymentIntentIdMismatchBetweenDatabaseAndOldMainSession = !string.IsNullOrWhiteSpace(oldMainSession.PaymentIntentId)
                && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId)
                && oldMainSession.PaymentIntentId != payment.StripePaymentIntentId;
            if (paymentIntentIdMismatchBetweenDatabaseAndOldMainSession)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.PaymentSessionMismatch
                };
            }
            if (string.IsNullOrWhiteSpace(oldMainSession.PaymentIntentId)
                && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId))
            {
                oldMainSession.PaymentIntentId = payment.StripePaymentIntentId;
            }
            payment.StripeCheckOutSessionId = mainSession.SessionId;
            payment.StripePaymentIntentId = mainSession.PaymentIntentId;
        }

        foreach(var stripeDuplicate in eligibleMainSessions)
        {
            if(stripeDuplicate.SessionId == mainSession.SessionId)
            {
                continue;
            }
            var existingDuplicateinDatabase = payment.DuplicatePayments.FirstOrDefault(
                x => x.StripeCheckOutSessionId == stripeDuplicate.SessionId
            );
            if(existingDuplicateinDatabase == null)
            {
                existingDuplicateinDatabase = new DuplicatePayment
                {
                    PaymentId = payment.Id,
                    StripeCheckOutSessionId = stripeDuplicate.SessionId,
                    StripePaymentIntentId = stripeDuplicate.PaymentIntentId,
                    StripeRefundId = null
                };
                payment.DuplicatePayments.Add(existingDuplicateinDatabase);
            }
            if(!string.IsNullOrWhiteSpace(stripeDuplicate.PaymentIntentId)
                && stripeDuplicate.PaymentIntentId == payment.StripePaymentIntentId)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.DuplicateSharesMainPaymentIntentId
                };
            }
            var paymentIntentIdMismatchBetweenStripeDuplicateAndDatabaseDuplicate = !string.IsNullOrWhiteSpace(existingDuplicateinDatabase.StripePaymentIntentId)
                && !string.IsNullOrWhiteSpace(stripeDuplicate.PaymentIntentId)
                && existingDuplicateinDatabase.StripePaymentIntentId != stripeDuplicate.PaymentIntentId;
            if(paymentIntentIdMismatchBetweenStripeDuplicateAndDatabaseDuplicate)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.PaymentSessionMismatch
                };
            }
            switch ((stripeDuplicate.SessionStatus, stripeDuplicate.PaymentStatus))
            {
                case ("complete", "paid"):
                    if (!string.IsNullOrWhiteSpace(stripeDuplicate.PaymentIntentId)
                        && !string.IsNullOrWhiteSpace(payment.StripePaymentIntentId))
                    {
                        existingDuplicateinDatabase.StripePaymentIntentId = stripeDuplicate.PaymentIntentId;
                        existingDuplicateinDatabase.Status = PaymentStatus.RefundPending;
                        break;
                    }
                    return new CheckoutSessionRecoveryResponse
                    {
                        ErrorMessage = Error.PaymentIntentIdIsNull
                    };

                case ("complete", "unpaid"):
                    if (string.IsNullOrWhiteSpace(existingDuplicateinDatabase.StripePaymentIntentId)
                        && !string.IsNullOrWhiteSpace(stripeDuplicate.PaymentIntentId))
                    {
                        existingDuplicateinDatabase.StripePaymentIntentId = stripeDuplicate.PaymentIntentId;
                    }
                    existingDuplicateinDatabase.Status = PaymentStatus.Processing;

                    break;

                case ("open", "unpaid"):
                    var expireDuplicate = await _stripePaymentProvider.ExpireCheckoutSessionAsync(existingDuplicateinDatabase.StripeCheckOutSessionId);

                    if (expireDuplicate.ErrorMessage != Error.none)
                    {
                        return new CheckoutSessionRecoveryResponse
                        {
                            ErrorMessage = expireDuplicate.ErrorMessage
                        };
                    }
                    if(expireDuplicate.PaymentStatus != "unpaid")
                    {
                        return new CheckoutSessionRecoveryResponse
                        {
                            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
                        };
                    }
                    existingDuplicateinDatabase.Status = PaymentStatus.Expired;

                    break;

                case ("expired", "unpaid"):

                    existingDuplicateinDatabase.Status = PaymentStatus.Expired;
                    break;

                default:
                    return new CheckoutSessionRecoveryResponse
                    {
                        ErrorMessage = Error.InvalidPaymentState
                    };
            }
        }
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }catch(DbUpdateConcurrencyException concurrency)
        {
            _logger.LogWarning(concurrency,
                "Concurrency conflict while recovering multiple Stripe Checkout Sessions for Payment {PaymentId}. Reloading payment and duplicate payments to verify the current state.",
                payment.Id);
            return await VerifyRecoveryStateAsync(payment, mainSession, cancellationToken);            

        }
        catch(DbUpdateException ex)
        {
            if(ex.InnerException is SqlException sqlException
                && sqlException.Number == 2601
                && sqlException.Message.Contains("IX_DuplicatePayments_StripeCheckOutSessionId"))
            {
                return await VerifyRecoveryStateAsync(payment, mainSession, cancellationToken);
            }
            _logger.LogError(ex,
                "Failed to save recovered Stripe Checkout Sessions and duplicate payments for Payment {PaymentId}.",
                payment.Id);

            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.CheckoutSessionRecoveryUpdateFailed
            };
        }
        return new CheckoutSessionRecoveryResponse
        {
            Success = true
        };
    }

    private static int GetSessionPriority(PaymentStatusResponse session)
    {
        return (session.SessionStatus, session.PaymentStatus) switch
        {
            ("complete", "paid") => 4,
            ("complete", "unpaid") => 3,
            ("open", "unpaid") => 2,
            ("expired", "unpaid") => 1,
            _ => 0
        };
    }

    private async Task<CheckoutSessionRecoveryResponse> VerifyRecoveryStateAsync(
        PaymentModell payment,
        PaymentStatusResponse mainSession,
        CancellationToken cancellationToken
    )
    {
        _dbContext.ChangeTracker.Clear();

            var currentPayment = await _dbContext.PaymentModell.Include(x => x.DuplicatePayments)
            .FirstOrDefaultAsync(
                x => x.Id == payment.Id, cancellationToken
            );

            if(currentPayment == null)
            {
                return new CheckoutSessionRecoveryResponse
                {
                    ErrorMessage = Error.CouldNotFindPayment
                };
            }

            var mainSessionMatchesExpectedIdentifiersAndIsNotRegisteredAsDuplicate = currentPayment.StripeCheckOutSessionId == mainSession.SessionId
                && currentPayment.StripePaymentIntentId == payment.StripePaymentIntentId
                && !currentPayment.DuplicatePayments.Any(x => x.StripeCheckOutSessionId == mainSession.SessionId);
            if(mainSessionMatchesExpectedIdentifiersAndIsNotRegisteredAsDuplicate)
            {
                foreach(var expectedDuplicate in payment.DuplicatePayments)
                {
                    var currentDatabaseDuplicate = currentPayment.DuplicatePayments.FirstOrDefault(
                        x => x.StripeCheckOutSessionId == expectedDuplicate.StripeCheckOutSessionId
                    );
                    if(currentDatabaseDuplicate == null)
                    {
                        return new CheckoutSessionRecoveryResponse
                        {
                            ErrorMessage = Error.CheckoutSessionRecoveryConcurrencyConflict
                        };
                    }
                    var matchesExpectedDuplicateState =
                        expectedDuplicate.StripeCheckOutSessionId == currentDatabaseDuplicate.StripeCheckOutSessionId
                        && (string.IsNullOrWhiteSpace(expectedDuplicate.StripePaymentIntentId)
                            || expectedDuplicate.StripePaymentIntentId == currentDatabaseDuplicate.StripePaymentIntentId)
                        && (expectedDuplicate.Status == currentDatabaseDuplicate.Status
                            || (expectedDuplicate.Status == PaymentStatus.RefundPending
                                && currentDatabaseDuplicate.Status == PaymentStatus.Refunded
                                && !string.IsNullOrWhiteSpace(currentDatabaseDuplicate.StripeRefundId)));
                    if(!matchesExpectedDuplicateState)
                    {
                        return new CheckoutSessionRecoveryResponse
                        {
                            ErrorMessage = Error.CheckoutSessionRecoveryConcurrencyConflict
                        };
                    }
                }
                return new CheckoutSessionRecoveryResponse
                {
                    Success = true
                };
                
            }
            return new CheckoutSessionRecoveryResponse
            {
                ErrorMessage = Error.CheckoutSessionRecoveryConcurrencyConflict
            };
                

    }
}