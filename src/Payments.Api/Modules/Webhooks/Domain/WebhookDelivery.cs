namespace Payments.Api.Modules.Webhooks.Domain;

public enum WebhookDeliveryStatus { Pending, Delivered, DeadLetter }

public sealed class WebhookDelivery
{
    public const int MaxAttempts = 5;
    private WebhookDelivery() { }
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PaymentId { get; private set; }
    public string Url { get; private set; } = "";
    public string Payload { get; private set; } = "";
    public string Signature { get; private set; } = "";
    public int Attempts { get; private set; }
    public int? LastStatusCode { get; private set; }
    public WebhookDeliveryStatus Status { get; private set; } = WebhookDeliveryStatus.Pending;
    public DateTimeOffset NextRetryAt { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;

    public static WebhookDelivery Create(Guid paymentId, string url, string payload, string signature)
        => new() { PaymentId = paymentId, Url = url, Payload = payload, Signature = signature };

    public void MarkDelivered(int statusCode)
    {
        Attempts++; LastStatusCode = statusCode;
        Status = WebhookDeliveryStatus.Delivered; DeliveredAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Backoff exponencial con jitter; tras MaxAttempts va a DeadLetter.</summary>
    public void MarkFailed(int? statusCode, Random? random = null)
    {
        Attempts++; LastStatusCode = statusCode;
        if (Attempts >= MaxAttempts) { Status = WebhookDeliveryStatus.DeadLetter; return; }
        var backoff = TimeSpan.FromSeconds(Math.Pow(2, Attempts) * 5);
        var jitter = TimeSpan.FromMilliseconds((random ?? Random.Shared).Next(0, 1000));
        NextRetryAt = DateTimeOffset.UtcNow + backoff + jitter;
    }
}
