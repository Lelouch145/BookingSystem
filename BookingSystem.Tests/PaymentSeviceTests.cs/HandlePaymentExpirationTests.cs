using BookingSystem.Api.Database;
using BookingSystem.Api.Models.Enums;
using BookingSystem.Api.Models.ResponseModel;
using BookingSystem.Api.Models.SystemModels;
using BookingSystem.Api.Services;
using BookingSystem.Api.Services.Caching;
using BookingSystem.Api.Services.interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BookingSystem.Api.Models.StripeModels;
using Microsoft.VisualBasic;
using Moq;
using Stripe;
using System.Net;

namespace BookingSystem.Tests;

public class HandlePaymentExpirationTests : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private readonly DatabaseFixture _databaseFixture;

    public HandlePaymentExpirationTests(DatabaseFixture databaseFixture)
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

    [Theory]
    [InlineData(BookingStatus.Completed)]
    [InlineData(BookingStatus.Cancelled)]
    [InlineData(BookingStatus.Confirmed)]
    public async Task Expiration_AlreadyHandled(BookingStatus status)
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, _, createBooking, paymentService, newUser) = await CreateSetup();
        
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.Status = status;
        await dbContext.SaveChangesAsync();

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(ExpirationOutcome.AlreadyHandled, test.Expiration);
        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiration_ExpirationLimitStillActive()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, _, createBooking, paymentService, newUser) = await CreateSetup();

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        Assert.Equal(Error.ExpirationLimitIsStillActive, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiration_StripeProviderFails()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        booking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "random"
        };
        dbContext.PaymentModell.Add(paymentModell);

        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync (It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "random",
            ErrorMessage = Error.StripeSessionStateUnknown
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);

        Assert.Equal(Error.StripeSessionStateUnknown, test.ErrorMessage);
        
    }
    [Fact]
    public async Task Expiration_NoPaymentsFound()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetup();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await dbContext.SaveChangesAsync();
        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);

        Assert.Equal(Error.CouldNotFindPayment, test.ErrorMessage);


    }
    [Fact]
    public async Task Expiration_ReleaseReservationWhenAllPaymentsFailed()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetup();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Failed,
            StripeCheckOutSessionId = "random"
        };
        var secondPaymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Expired,
            StripeCheckOutSessionId = "random2"
        };
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        dbContext.PaymentModell.AddRange(paymentModell, secondPaymentModell);
        await dbContext.SaveChangesAsync();

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var getSlots = await dbContext.BookingSlots.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        Assert.Empty(getSlots);
        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.True(test.Success);
        Assert.Equal(ExpirationOutcome.Expired, test.Expiration);
    }
    [Fact]
    public async Task Expiration_PreviousPaymentIsPaid()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser) = await CreateSetup();

        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Paid,
            StripeCheckOutSessionId = "random"
        };
        dbContext.PaymentModell.Add(paymentModell);
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await dbContext.SaveChangesAsync();

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var getSlots = await dbContext.BookingSlots.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        Assert.NotEmpty(getSlots);
        Assert.Equal(Error.PaymentStatePreventsReservationRelease, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiration_SelecsActivePayment()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Failed,
            StripeCheckOutSessionId = "old_session"
        };
        var newPaymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "active_session"
        };
        dbContext.PaymentModell.AddRange(paymentModell, newPaymentModell);
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await dbContext.SaveChangesAsync();

        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "expired",
            PaymentStatus = "unpaid"
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var getPayments = await dbContext.PaymentModell.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        Assert.Single(getPayments, x => x.Status == PaymentStatus.Expired);
        Assert.Single(getPayments, x => x.Status == PaymentStatus.Failed);
        mock.Verify(x => x.ExpireCheckoutSessionAsync("active_session"), Times.Once);
        mock.Verify(x => x.ExpireCheckoutSessionAsync("old_session"), Times.Never);
        Assert.Equal(ExpirationOutcome.Expired, test.Expiration);
        var checkBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        Assert.Equal(BookingStatus.Cancelled, checkBooking.Status);

    }
    [Fact]
    public async Task Expiration_PaymentIsProccessing()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Pending,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            
            SessionId = "test",
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntetStatus = "processing",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);
        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);

        Assert.True(test.Success);
        Assert.Equal(ExpirationOutcome.Processing, test.Expiration);
        Assert.Equal(Error.none, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiration_ProccessingDeadLineExpired()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "Test",
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntetStatus = "processing",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.Equal(ExpirationOutcome.ReservationReleased, test.Expiration);
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        var getSlots = await dbContext.BookingSlots.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Empty(getSlots);
    }
    [Fact]
    public async Task Expiration_PaymentFailed()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "Test",
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntetStatus = "requires_payment_method",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        var payment = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        var slots = await dbContext.BookingSlots.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        Assert.Equal(ExpirationOutcome.Expired, test.Expiration);
        Assert.True(test.Success);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Empty(slots);

    }
    [Fact]
    public async Task Expiration_PaymentFailureHandlingFails()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            PaymentIntetStatus = "requires_payment_method",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        });
        paymentModell.StripeCheckOutSessionId = "random";
        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var slots = await dbContext.PaymentModell.Where(x => x.BookingId == createBooking.ClientBooking.Id).ToListAsync();
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        Assert.Equal(BookingStatus.PendingPayment, booking.Status);
        Assert.NotEmpty(slots);
        Assert.Equal(Error.CouldNotFindPayment, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiratio_PaymentIntentStatusIsNull()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionStatus = "complete",
            PaymentStatus = "unpaid",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);

        Assert.Equal(Error.PaymentIntentStatusIsNull, test.ErrorMessage);
    }
    [Fact]
    public async Task Expiration_PaymentSucceeded()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        }); 

        mock.Setup(x => x.GetPaymentStatusAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "complete",
            PaymentStatus = "paid",
            PaymentIntentId = "pi_test",
            ErrorMessage = Error.none
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var payment = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        Assert.Equal(PaymentStatus.Paid, payment.Status);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(Error.none, test.ErrorMessage);
        Assert.Equal(ExpirationOutcome.Confirmed, test.Expiration);
    }
    [Fact]
    public async Task Expiration_SessionExpired()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "expired",
            PaymentStatus = "unpaid",
            ErrorMessage = Error.PaymentExpirationNotChangedWaitingFurtherValidation
        }); 

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var payment = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        Assert.Equal(PaymentStatus.Expired, payment.Status);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(ExpirationOutcome.Expired, test.Expiration);
    }
    [Fact]
    public async Task Expiration_SaveChangesFails()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "expired",
            PaymentStatus = "unpaid",
            ErrorMessage = Error.none
        });
        var interceptor = new UpdateException();
        var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(dbContext.Database.GetConnectionString())
        .AddInterceptors(interceptor)
        .Options;

        await using var interceptedContext = new AppDbContext(options);

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(interceptedContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        Assert.Equal(Error.PaymentExpirationUpdateFailed, test.ErrorMessage);

    }
    [Fact]
    public async Task Expiration_ConcurrencyConflict()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "expired",
            PaymentStatus = "unpaid",
            ErrorMessage = Error.none
        });
        var interceptor = new ConcurrencyException();
        var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(dbContext.Database.GetConnectionString())
        .AddInterceptors(interceptor)
        .Options;
        await using var interceptedContext = new AppDbContext(options);
        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(interceptedContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        Assert.Equal(Error.PaymentExpirationConcurrencyConflict, test.ErrorMessage);

    }
    [Fact]
    public async Task Expiration_UnknownStripeStatus()
    {
        var (helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, _, newUser) = await CreateSetup();
        var cache = helper.DistributedCache();
        var getBooking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        getBooking.ExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
        var paymentModell = new PaymentModell
        {
            BookingId = createBooking.ClientBooking.Id,
            Status = PaymentStatus.Processing,
            StripeCheckOutSessionId = "test"
        };
        dbContext.PaymentModell.Add(paymentModell);
        await dbContext.SaveChangesAsync();
        mock.Setup(x => x.ExpireCheckoutSessionAsync(It.IsAny<string>()))
        .ReturnsAsync(new PaymentStatusResponse
        {
            SessionId = "test",
            SessionStatus = "test",
            PaymentStatus = "test",
            ErrorMessage = Error.none
        });

        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);

        var test = await paymentService.HandlePaymentExpirationAsync(createBooking.ClientBooking.Id, CancellationToken.None);
        var payment = await dbContext.PaymentModell.FirstAsync(x => x.BookingId == createBooking.ClientBooking.Id);
        var booking = await dbContext.Bookings.FirstAsync(x => x.Id == createBooking.ClientBooking.Id);
        Assert.Equal(BookingStatus.PendingPayment, booking.Status);
        Assert.Equal(PaymentStatus.Processing, payment.Status);
        Assert.Equal(Error.UnknownStatus, test.ErrorMessage);
        Assert.False(test.Success);


    }
    private async Task<(HelperUnit helper, StripeClient stripeClient, AppDbContext dbContext, ILogger<PaymentService> paymentLogger, Mock<IPaymentProvider> mock, BookingTimeService bookingTimeService, Mock<IBookingHoldService> bookingHoldService, IDbContextFactory<AppDbContext> dbContextFactory, BookingResult createBooking, PaymentService paymentService, ApplicationUser newUser)> CreateSetup()
    {
        var helperClass = new RedisHelper();
        var(helper, dbContext, bookingTimeService, logger, connection, database, courtName, newCourt, newUser, duration, date, bookingTime, dbContextFactory) = await helperClass.CreateSetup();
        var cache = helper.DistributedCache();
        var bookingDate = date.ToDateTime(bookingTime);
        var bookingServiceLogger = NullLogger<BookingService>.Instance;
        var bookingHoldService = new Mock<IBookingHoldService>();
        var bookingService = new BookingService(dbContext, bookingTimeService, cache, bookingServiceLogger, bookingHoldService.Object, dbContextFactory);

        var holdService = new BookingHoldService(bookingTimeService, connection, dbContext, logger);
        var createHold = await holdService.CreateHoldAsync(date, bookingTime, duration, newCourt.Id, newUser.Id, CancellationToken.None);
        var createBooking = await bookingService.CreateBooking(newCourt.Id, bookingDate, duration, newUser.Id, CancellationToken.None, createHold.HoldId);

        var mock = new Mock<IPaymentProvider>();
        var paymentLogger = NullLogger<PaymentService>.Instance;
        var bookingMock = new Mock<IBookingService>();
        var paymentService = new PaymentService(dbContext, mock.Object, paymentLogger, dbContextFactory, cache, bookingMock.Object);
        var stripeClient = new StripeClient();


        return(helper, stripeClient, dbContext, paymentLogger, mock, bookingTimeService, bookingHoldService, dbContextFactory, createBooking, paymentService, newUser);
    }
}