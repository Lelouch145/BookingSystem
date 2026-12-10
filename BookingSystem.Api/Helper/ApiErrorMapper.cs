namespace BookingSystem.Api.Helper;

using BookingSystem.Api.Models.SystemModels;

public class ErrorMessageHandler
{
    public static IResult MapError(Error error)
    {
        return error switch
        {
            // 202 Accepted
            Error.RefundIsPending or
            Error.PaymentRequiresAction
                => Results.Json(error, statusCode: 202),
            // 400 Bad Request
            Error.InvalidCourtName or
            Error.InvalidCourtSearchName or
            Error.MailCannotBeEmpty or
            Error.UserNameCannotBeEmpty or
            Error.BookingCannotBeInThePast or
            Error.InvalidDuration or
            Error.CannotCancelBooking24HoursBeforeTheBooking or
            Error.CannotRescheduleBooking24HoursBeforeTheBooking or
            Error.SessionIdIsEmpty
                => Results.BadRequest(error),


            // 401 Unauthorized – Ogiltiga inloggningsuppgifter
            Error.InvalidCredentials
                => Results.Json(error, statusCode: 401),

            // 403 Forbidden – Saknar behörighet
            Error.UserDoesNotOwnBooking or
            Error.BookingDosentBelongToTheUser or
            Error.HoldBookingDosentBelongToTheUser
                => Results.Json(error, statusCode: 403),

            // 404 Not Found – Resursen finns inte
            Error.CouldNotFindTheCourtInDataBase or
            Error.BookingNotFound or
            Error.CouldNotFins or
            Error.CouldNotFindPayment or
            Error.BookingHoldNotFound or
            Error.BookingNotFoundInDbUpdateConcurrencyException or
            Error.PaymentModellNotFoundInDbUpdateConcurrencyException
                => Results.NotFound(error),

            // 409 Conflict – Konflikt med befintligt tillstånd
            Error.CourtAlreadyExists or
            Error.CourtIsAlreadyInActive or
            Error.CourtIsNotAvailable or
            Error.BookingTimeIsOverlappingWithAnotherBooking or
            Error.BookingTimeIsNotAvailable or
            Error.BookingIsAlreadyCancelled or
            Error.BookingIsCompletedAndCannotBeCancelled or
            Error.BookingIsCancelledAndCannotBeChanged or
            Error.BookingIsCompletedAndCannotBeChanged or
            Error.BookingWasModifiedByAnotherRequest or
            Error.TheBookingIsAlreadyOnHold or
            Error.DontHaveAHold or
            Error.UserDosentHaveAnActiveHold or
            Error.HoldDataHasChanged or
            Error.OldSlotsNoLongerBelongToHold or
            Error.UserAlreadyHasAnActiveHold or
            Error.BookingSlotAlreadyOnHold or
            Error.HoldExpirationTimeUnavailable or
            Error.InvalidPaymentState or
            Error.PaymentIsNotPayedYet or
            Error.PaymentConfirmationConcurrencyConflict or
            Error.PaymentFailureConcurrencyConflict or
            Error.PaymentSuccessConcurrencyConflict or
            Error.HoldFinalizationInProgress or
            Error.FinalizationLockMismatch or
            Error.DuplicateHoldId or
            Error.BookingStatusIsNotPendingPayment or
            Error.TimeExpiredForPendingPayment or
            Error.AnotherPaymentIsAlreadyProccessing or
            Error.ExpirationLimitIsStillActive or
            Error.PaymentExpirationNotChangedWaitingFurtherValidation or
            Error.PaymentExpirationConcurrencyConflict or
            Error.PaymentProcessingConcurrencyConflict or
            Error.BookingSlotReleaseConcurrencyConflict or
            Error.PaymentStatePreventsReservationRelease or
            Error.BookingAndPaymentStatusIsIneligible or
            Error.RefundFailureConcurrencyConflict or
            Error.RefundStatusIsFailed or
            Error.StripeRefundStatusIsCanceled or
            Error.BookingStatusIsIneligibleForRefund or
            Error.PaymentStatusIsIneligibleForRefund or
            Error.StripePaymentStatusIsInvalidForRefund or
            Error.BookingSlotsExistAndCannotIssueLatePaymentRefudnAsync or
            Error.BookingSlotsExistsInDbUpdateConcurrencyException or
            Error.LatePaymentRefundUpdateConcurrencyExceptionFailure or
            Error.BookingSlotsExistsCannotHandleRefundWebhook or
            Error.HandleRefundWebhookConcurrencyFailed
                => Results.Conflict(error),

            // 503 Service Unavailable
            Error.HoldServiceUnavailable or
            Error.StripeServiceUnavailable
                => Results.Problem(title: "Hold service unavailable",
                statusCode: 503),

            // 500 Internal Server Error
            Error.CouldNotDeserializeJson or
            Error.CouldNotGetOldBookingSlots or
            Error.CheckoutSessionIdIsNull or
            Error.PaymentSessionMismatch or
            Error.PaymentConfirmationFailed or
            Error.StripeStatusIsNull or
            Error.PaymentFailureUpdateFailed or
            Error.PaymentSuccessUpdateFailed
                => Results.Problem(title: "Internal server error",
                statusCode: 500),
            
            Error.none
                => throw new ArgumentException("MapError should not be called with Error.none"),

            // unforseen errors
            _ => Results.Problem(title: "Unexpected server error",
                statusCode: 500)
            
        };
    }
}