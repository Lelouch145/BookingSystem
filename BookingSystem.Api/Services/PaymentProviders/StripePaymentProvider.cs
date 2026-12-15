using BookingSystem.Api.Database;
using BookingSystem.Api.Models.StripeModels;
using Stripe;
using Stripe.Checkout;
using Stripe.V2;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services.interfaces;

namespace BookingSystem.Api.Services.PaymentProviders;

public class StripePaymentProvider : IPaymentProvider
{
    private readonly StripeClient _stripeClient;
    private readonly ILogger<StripePaymentProvider> _logger;

    public StripePaymentProvider(StripeClient stripeClient, ILogger<StripePaymentProvider> logger)
    {
        _stripeClient = stripeClient;
        _logger = logger;
    }

    public async Task<CheckoutSessionResponse> CreateCheckoutSessionAsync(decimal amount, string currency, int paymentId)
    {
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            SuccessUrl = "http://localhost:5183/payment/success",
            CancelUrl = "http://localhost:5183/payment/cancel",
            ClientReferenceId = paymentId.ToString(),
            

            LineItems = new List<SessionLineItemOptions>
            {
                new SessionLineItemOptions
                {
                    Quantity = 1,

                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = currency.ToLowerInvariant(),
                        UnitAmount = (long)(amount * 100m),

                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = "Padelbana"
                        }
                    }
                }
            }
        };
        var requestOptions = new RequestOptions
        {
            IdempotencyKey = $"checkout-{paymentId}"
        };
        var service = new SessionService(_stripeClient);
        Session session;
        try
        {
            session = await service.CreateAsync(options, requestOptions);
        }
        catch(StripeException ex)
        {
            _logger.LogError(ex, "Stripe Checkout failed");
            return new CheckoutSessionResponse
            {
                ErrorMessage = Error.StripeServiceUnavailable
            };
        }
        if(session.Url == null)
        {
            return new CheckoutSessionResponse
            {
                ErrorMessage = Error.StripeSessionUrlIsNull
            };
        }

        return new CheckoutSessionResponse
        {
            SessionId = session.Id,
            CheckoutUrl = session.Url
        };
    }

    public async Task<PaymentStatusResponse> GetPaymentStatusAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.SessionIdIsEmpty
            };
        }

        var service = new SessionService(_stripeClient);

        Session session;
        try
        {
            session = await service.GetAsync(sessionId);
        }
        catch(StripeException ex)
        {
            _logger.LogError(ex, "Stripe get status failed");

            return new PaymentStatusResponse
            {
                ErrorMessage = Error.StripeServiceUnavailable
            };
        }

        if(session == null || 
            string.IsNullOrWhiteSpace(session.Status) ||
            string.IsNullOrWhiteSpace(session.PaymentStatus))
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.StripeStatusIsNull
            };
        }

        return new PaymentStatusResponse
        {
            SessionId = session.Id,
            SessionStatus = session.Status,
            PaymentStatus = session.PaymentStatus,
            PaymentIntentId = session.PaymentIntentId,
            ClientReferenceId = session.ClientReferenceId
        };
    }

    public async Task<PaymentStatusResponse> ExpireCheckoutSessionAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.SessionIdIsEmpty
            };
        }

        var service = new SessionService(_stripeClient);
        var options = new SessionGetOptions();
        options.AddExpand("payment_intent");

        Session session;
        try
        {
            session = await service.GetAsync(sessionId, options);
        }
        catch(StripeException ex)
        {
            _logger.LogError(ex, "Stripe expire checkout failed {SessionId}", sessionId);

            return new PaymentStatusResponse
            {
                ErrorMessage = Error.StripeSessionStateUnknown
            };
        }

            if(session == null || 
            string.IsNullOrWhiteSpace(session.Status) ||
            string.IsNullOrWhiteSpace(session.PaymentStatus))
        {
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.StripeStatusIsNull
            };
        }
        if(session.Status == "open" && session.PaymentStatus == "unpaid")
        {
            Session expiredSession;
            try
            {
                expiredSession = await service.ExpireAsync(sessionId);
            }
            catch(StripeException ex)
            {
                _logger.LogWarning(ex, "Stripe failed when trying to expire payment");
                return new PaymentStatusResponse
                {
                    ErrorMessage = Error.StripeServiceUnavailable
                };
            }
            if(expiredSession == null || string.IsNullOrWhiteSpace(expiredSession.Status) ||
                string.IsNullOrWhiteSpace(expiredSession.PaymentStatus))
            {
                return new PaymentStatusResponse
                {
                    ErrorMessage = Error.ExpiredSessionStatusIsNull
                };
            }
            if(expiredSession.Status == "expired")
            {
                return new PaymentStatusResponse
                {
                    SessionId = expiredSession.Id,
                    SessionStatus = expiredSession.Status,
                    PaymentStatus = expiredSession.PaymentStatus,
                    PaymentIntentId = expiredSession.PaymentIntentId,
                    ClientReferenceId = expiredSession.ClientReferenceId
                };
            }
            return new PaymentStatusResponse
            {
                ErrorMessage = Error.CouldNotSetPaymentStatusToExpired
            };
        }
        var paymentIntentStatus = session.PaymentIntent?.Status;
        return new PaymentStatusResponse
        {
            SessionId = session.Id,
            SessionStatus = session.Status,
            PaymentStatus = session.PaymentStatus,
            PaymentIntentId = session.PaymentIntentId,
            ClientReferenceId = session.ClientReferenceId,
            PaymentIntetStatus = paymentIntentStatus,
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        };

        

    }

    public async Task<StripeRefundResponse> CreateRefundAsync(string paymentIntentId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(paymentIntentId))
        {
            return new StripeRefundResponse
            {
                ErrorMessage = Error.PaymentIntentIdIsNull
            };
        }

        var idempotencyKey = $"refund-{paymentIntentId}";

        var refund = new RefundService(_stripeClient);
        var createOptions = new RefundCreateOptions
        {
            PaymentIntent = paymentIntentId
        };
        var requestOptions = new RequestOptions
        {
            IdempotencyKey = idempotencyKey
        };

        Refund createRefund;
        try
        {
            createRefund = await refund.CreateAsync(createOptions, requestOptions, cancellationToken);
        }
        catch(StripeException ex)
        {
            _logger.LogError(ex, "Stripe refund request failed for PaymentIntent {PaymentIntentId}", paymentIntentId);
            return new StripeRefundResponse
            {
                ErrorMessage = Error.StripeRefundRequestFailed
            };
        }

        var validate = ValidateRefund(createRefund);
        if(validate != Error.none)
        {
            return new StripeRefundResponse
            {
                ErrorMessage = validate
            };
        }

        return new StripeRefundResponse
        {
            Success = true,
            RefundId = createRefund.Id,
            RefundStatus = createRefund.Status,
            PaymentIntentId = createRefund.PaymentIntentId,
        };

    }
    public async Task<CheckoutSessionLookupResponse> FindCheckoutSessionByPaymentIdAsync(string clientReferenceId,
        DateTime createdAtUtc, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientReferenceId))
        {
            return new CheckoutSessionLookupResponse
            {
                ErrorMessage = Error.ClientReferenceIdIsEmpty
            };
        }
        if(createdAtUtc == default || createdAtUtc > DateTime.UtcNow)
        {
            return new CheckoutSessionLookupResponse
            {
                ErrorMessage = Error.InvalidCreatedAtUtc
            };
        }

        var service = new SessionService(_stripeClient);

       

        var options = new SessionListOptions
        {
            Created = new DateRangeOptions
            {
                GreaterThanOrEqual = createdAtUtc
            },
            Limit = 100
            
            
        };

        var matchingSessions = new List<PaymentStatusResponse>();
        try
        {
            await foreach (var session in service.ListAutoPagingAsync(
                options, cancellationToken: cancellationToken))
            {
                    if(session.ClientReferenceId == clientReferenceId)
                {
                    var statusReturn = new PaymentStatusResponse
                    {
                        SessionId = session.Id,
                        SessionStatus = session.Status,
                        PaymentStatus = session.PaymentStatus,
                        PaymentIntentId = session.PaymentIntentId,
                        ClientReferenceId = session.ClientReferenceId
                    };
                    matchingSessions.Add(statusReturn);
                }
            }
        }
        
        catch (StripeException ex)
        {
            _logger.LogError(ex,
                "Failed to retrieve Stripe Checkout Sessions for ClientReferenceId {ClientReferenceId}",
                clientReferenceId);

            return new CheckoutSessionLookupResponse
            {
                ErrorMessage = Error.StripeServiceUnavailable
            };
        }

        if(matchingSessions.Count == 0)
        {
            return new CheckoutSessionLookupResponse
            {
                ErrorMessage = Error.CheckoutSessionNotFound
            };
        }
        var nullCheckForStatus = matchingSessions.Any(x => string.IsNullOrWhiteSpace(x.SessionStatus)
            || string.IsNullOrWhiteSpace(x.PaymentStatus));
        if(nullCheckForStatus)
        {
            return new CheckoutSessionLookupResponse
            {
                ErrorMessage = Error.StripeStatusIsNull
            };
        }
        if(matchingSessions.Count > 1)
        {
            _logger.LogError(
                "Found {SessionCount} Stripe Checkout Sessions for ClientReferenceId {ClientReferenceId}. Manual or automated reconciliation is required.",
                matchingSessions.Count,
                clientReferenceId);
            return new CheckoutSessionLookupResponse
            {
                MatchingSession = matchingSessions,
                ErrorMessage = Error.MultipleCheckoutSessionFound
            };
        }

        return new CheckoutSessionLookupResponse
        {
            MatchingSession = matchingSessions
        };


    }

    private Error ValidateRefund(Refund? createRefund)
    {
        if(createRefund == null)
        {
            return Error.RefundIdIsNull;
        }
        if (string.IsNullOrWhiteSpace(createRefund.Id))
        {
            return Error.RefundIdIsNull;
        }
        if (string.IsNullOrWhiteSpace(createRefund.Status))
        {
            return Error.RefundStatusIsNull;
        }
        if (string.IsNullOrWhiteSpace(createRefund.PaymentIntentId))
        {
            return Error.RefundPaymentIntentIdIsNull;
        }
        return Error.none;
    }
}