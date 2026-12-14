using System.Net;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services.PaymentProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;
using Stripe;

namespace BookingSystem.Tests;

public class FindCheckoutSessionByPaymentIdTests
{

    [Fact]
    public async Task FindCheckoutSessionByPaymentIdAsync_SingleMatch_ReturnsSession()
    {
        var firstResponse = """
            {
                "object": "list",
                "data": [
                    {
                        "id": "cs_test_456",
                        "object": "checkout.session",
                        "status": "open",
                        "payment_status": "unpaid",
                        "client_reference_id": "456"
                    }
                ],
                "has_more": true,
                "url": "/v1/checkout/sessions"
            }
            """;

        var secondResponse = """
            {
                "object": "list",
                "data": [
                    {
                        "id": "cs_test_123",
                        "object": "checkout.session",
                        "status": "complete",
                        "payment_status": "paid",
                        "payment_intent": "pi_test_123",
                        "client_reference_id": "123"
                    }
                ],
                "has_more": false,
                "url": "/v1/checkout/sessions"
            }
            """;

        var (mockHttp, httpClient, stripeService) = CreateSetup(firstResponse, secondResponse);
        using var client = httpClient;

        var test = await stripeService.FindCheckoutSessionByPaymentIdAsync(
            "123", DateTime.UtcNow.AddMinutes(-10), CancellationToken.None);

        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.Single(test.MatchingSession);

        var session = test.MatchingSession[0];

        Assert.Equal("cs_test_123", session.SessionId);
        Assert.Equal("complete", session.SessionStatus);
        Assert.Equal("paid", session.PaymentStatus);
        Assert.Equal("pi_test_123", session.PaymentIntentId);
        Assert.Equal("123", session.ClientReferenceId);

        mockHttp.Protected().Verify(
            "SendAsync", Times.Exactly(2),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task FindCheckoutSessionByPaymentIdAsync_NoMatch_ReturnsError()
    {
        var response = """
            {
                "object": "list",
                "data": [
                    {
                        "id": "cs_test_456",
                        "object": "checkout.session",
                        "status": "open",
                        "payment_status": "unpaid",
                        "client_reference_id": "456"
                    }
                ],
                "has_more": false,
                "url": "/v1/checkout/sessions"
            }
            """;

        var (mockHttp, httpClient, stripeService) = CreateSetup(response);
        using var client = httpClient;

        var test = await stripeService.FindCheckoutSessionByPaymentIdAsync(
            "123", DateTime.UtcNow.AddMinutes(-10), CancellationToken.None);

        Assert.Equal(Error.CheckoutSessionNotFound, test.ErrorMessage);
        Assert.Empty(test.MatchingSession);
    }

    [Fact]
    public async Task FindCheckoutSessionByPaymentIdAsync_MultipleMatches_ReturnsAllSessions()
    {
        var response = """
            {
                "object": "list",
                "data": [
                    {
                        "id": "cs_test_123",
                        "object": "checkout.session",
                        "status": "complete",
                        "payment_status": "paid",
                        "payment_intent": "pi_test_123",
                        "client_reference_id": "123"
                    },
                    {
                        "id": "cs_test_456",
                        "object": "checkout.session",
                        "status": "open",
                        "payment_status": "unpaid",
                        "client_reference_id": "123"
                    }
                ],
                "has_more": false,
                "url": "/v1/checkout/sessions"
            }
            """;

        var (mockHttp, httpClient, stripeService) = CreateSetup(response);
        using var client = httpClient;

        var test = await stripeService.FindCheckoutSessionByPaymentIdAsync(
            "123", DateTime.UtcNow.AddMinutes(-10), CancellationToken.None);

        Assert.Equal(Error.MultipleCheckoutSessionFound, test.ErrorMessage);
        Assert.Equal(2, test.MatchingSession.Count);

        Assert.Contains(test.MatchingSession, x => 
            x.SessionId == "cs_test_123" && x.PaymentStatus == "paid");

        Assert.Contains(test.MatchingSession, x => 
            x.SessionId == "cs_test_456" && x.PaymentStatus == "unpaid");

        Assert.All(test.MatchingSession, x => 
            Assert.Equal("123", x.ClientReferenceId));
    }

    private (Mock<HttpMessageHandler> mockHttp,HttpClient httpClient,
    StripePaymentProvider stripeService) CreateSetup(
        params string[] responseBodies)
    {
        var mockHttp = new Mock<HttpMessageHandler>();

        var sequence = mockHttp.Protected()
            .SetupSequence<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());

        foreach (var responseBody in responseBodies)
        {
            sequence.ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(responseBody)
            });
        }

        var httpClient = new HttpClient(mockHttp.Object);

        var stripeClient = new StripeClient(
            "sk_test_fake",
            httpClient: new SystemNetHttpClient(httpClient));

        var logger = NullLogger<StripePaymentProvider>.Instance;

        var stripeService = new StripePaymentProvider(
            stripeClient, logger);

        return (mockHttp, httpClient, stripeService);
    }
}