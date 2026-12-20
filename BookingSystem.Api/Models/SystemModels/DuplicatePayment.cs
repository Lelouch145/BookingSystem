namespace BookingSystem.Api.Models.SystemModels;

public class DuplicatePayment
{
    public int Id {get;set;}
    public PaymentModell Payment {get;set;} = null!;
    public int PaymentId {get;set;}
    public string StripeCheckOutSessionId {get;set;} = "";
    public string? StripePaymentIntentId {get;set;} = "";
    public string? StripeRefundId {get;set;} = "";
    public PaymentStatus Status {get;set;}
    public byte[] RowVersion {get;set;} = null!;
}