using System.Net;
using BookingSystem.Api.Services.PaymentProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;
using Stripe;
using BookingSystem.Api.Models.SystemModels;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace BookingSystem.Tests;

public class CreateRefundTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public CreateRefundTests(DatabaseFixture databaseFixture)
    {
        _databaseFixture = databaseFixture;
    }


    public async Task InitializeAsync()
    {
        await _databaseFixture.ResetDatabaseAsync();
    }
    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task CreateRefund_Succeeds()
    {
        var mockHttp = new Mock<HttpMessageHandler>();
        mockHttp.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(
                """
                {
                    "id": "random",
                    "object": "refund",
                    "status": "succeeded",
                    "payment_intent": "test"
                }
            """)

        });

        using var httpClient = new HttpClient(mockHttp.Object);

        var stripeClient = new StripeClient("random", httpClient: new SystemNetHttpClient(httpClient));
        var logger = NullLogger<StripePaymentProvider>.Instance;

        var stripeService = new StripePaymentProvider(stripeClient, logger);

        var refund = await stripeService.CreateRefundAsync("test", CancellationToken.None);

        Assert.Equal(Api.Models.SystemModels.Error.none, refund.ErrorMessage);
        Assert.True(refund.Success);
    }
    [Fact]
    public async Task CreateRefund_PaymentIntentIdIsEmpty()
    {
        var mockHttp = new Mock<HttpMessageHandler>();
        mockHttp.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(
                """
                {
                    "id": "random",
                    "object": "refund",
                    "status": "succeeded",
                    "payment_intent": ""
                }
            """)

        });

        using var httpClient = new HttpClient(mockHttp.Object);

        var stripeClient = new StripeClient("random", httpClient: new SystemNetHttpClient(httpClient));
        var logger = NullLogger<StripePaymentProvider>.Instance;

        var stripeService = new StripePaymentProvider(stripeClient, logger);

        var refund = await stripeService.CreateRefundAsync("test", CancellationToken.None);

        Assert.Equal(Api.Models.SystemModels.Error.RefundPaymentIntentIdIsNull, refund.ErrorMessage);
        Assert.False(refund.Success);
    }
    [Fact]
    public async Task CreateRefund_StripeFails()
    {
        var mockHttp = new Mock<HttpMessageHandler>();
        mockHttp.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(
                """
                {
                    "id": "random,
                    "object": "refund",
                    "status": "succeeded",
                    "payment_intent": "refund-test"
                }
            """)

        });

        using var httpClient = new HttpClient(mockHttp.Object);

        var stripeClient = new StripeClient("random", httpClient: new SystemNetHttpClient(httpClient));
        var logger = NullLogger<StripePaymentProvider>.Instance;

        var stripeService = new StripePaymentProvider(stripeClient, logger);

        var refund = await stripeService.CreateRefundAsync("test", CancellationToken.None);

        Assert.Equal(Api.Models.SystemModels.Error.StripeRefundRequestFailed, refund.ErrorMessage);
        Assert.False(refund.Success);
    }
[Fact]
public async Task CreateRefund_UsesDeterministicIdempotencyKey()
{
    var idempotencyKeys = new List<string>();
    var mockHttp = new Mock<HttpMessageHandler>();

    mockHttp.Protected()
        .Setup<Task<HttpResponseMessage>>(
            "SendAsync",
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>())
        .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
        {
            var key = request.Headers.GetValues("Idempotency-Key").Single();
            idempotencyKeys.Add(key);
        })
        .ReturnsAsync(() => new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(
                """
                {
                    "id": "random",
                    "object": "refund",
                    "status": "succeeded",
                    "payment_intent": "test"
                }
                """)
        });

    using var httpClient = new HttpClient(mockHttp.Object);

    var stripeClient = new StripeClient("random",
        httpClient: new SystemNetHttpClient(httpClient));

    var logger = NullLogger<StripePaymentProvider>.Instance;
    var stripeService = new StripePaymentProvider(stripeClient, logger);

    var first = await stripeService.CreateRefundAsync("test", CancellationToken.None);
    var second = await stripeService.CreateRefundAsync("test", CancellationToken.None);

    Assert.True(first.Success);
    Assert.True(second.Success);

    Assert.Equal(2, idempotencyKeys.Count);
    Assert.Equal(idempotencyKeys[0], idempotencyKeys[1]);
    Assert.All(idempotencyKeys, key => Assert.Equal("refund-test", key));
}
}