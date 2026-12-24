using BookingSystem.Api.Database;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.StripeModels;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using BookingSystem.Api.Services.ReconciliationService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Stripe;

namespace BookingSystem.Tests;

public partial class RecoverCheckoutSessionTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public RecoverCheckoutSessionTests(DatabaseFixture databaseFixture)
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



    private async Task<(HelperUnit helper, AppDbContext dbContext, NullLogger<PaymentReconciliationService> logger, Mock<IPaymentProvider> mock, 
        PaymentReconciliationService service, Court newCourt)> CreateSetupCheckout()
    {
        var helperClass = new RedisHelper();
        var(helper, dbContext, bookingTimeService, _, connection, database, courtName, newCourt, newUser, duration, date, bookingTime, dbContextFactory) = await helperClass.CreateSetup();
        var logger = NullLogger<PaymentReconciliationService>.Instance;
        var paymentProvider = new Mock<IPaymentProvider>();

        var service = new PaymentReconciliationService(dbContext, paymentProvider.Object, logger);

        return (helper, dbContext, logger, 
        paymentProvider, service, newCourt);
    }

}