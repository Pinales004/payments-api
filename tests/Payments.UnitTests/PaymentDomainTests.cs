using Payments.Api.Modules.Payments.Domain;
using Payments.Api.Modules.Payments.Features.CreatePayment;
using Payments.Api.Modules.Webhooks.Domain;
using Payments.Api.Modules.Webhooks.Features.DeliverWebhook;

namespace Payments.UnitTests;

public class PaymentDomainTests
{
    private static Payment NewPayment(decimal amount = 100m) =>
        Payment.Create("merchant-1", new Money(amount, "usd"), new IdempotencyKey("key-1"), "hash", null);

    [Fact]
    public void FlujoFeliz_PendingProcessingApproved_ConAuditoria()
    {
        var p = NewPayment();
        p.StartProcessing();
        p.Approve("sim_123");
        Assert.Equal(PaymentStatus.Approved, p.Status);
        Assert.True(p.IsFinal);
        Assert.Equal(3, p.History.Count);
    }

    [Theory]
    [InlineData("approve-from-pending")]
    [InlineData("process-twice")]
    [InlineData("reject-after-approved")]
    public void TransicionesInvalidas_SeRechazan(string caso)
    {
        var p = NewPayment();
        switch (caso)
        {
            case "approve-from-pending":
                Assert.Throws<InvalidOperationException>(() => p.Approve("x")); break;
            case "process-twice":
                p.StartProcessing();
                Assert.Throws<InvalidOperationException>(() => p.StartProcessing()); break;
            default:
                p.StartProcessing(); p.Approve("x");
                Assert.Throws<InvalidOperationException>(() => p.Reject("tarde")); break;
        }
    }

    [Fact]
    public void Money_ValidaMontoYMoneda()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(0, "USD"));
        Assert.Throws<ArgumentException>(() => new Money(10, "US"));
        Assert.Equal("USD", new Money(10, "usd").Currency);
    }

    [Fact]
    public void PayloadHash_DistinguePayloads()
    {
        var a = CreatePaymentHandler.PayloadHash("m", new CreatePaymentRequest(100, "USD", null));
        var b = CreatePaymentHandler.PayloadHash("m", new CreatePaymentRequest(101, "USD", null));
        var c = CreatePaymentHandler.PayloadHash("m", new CreatePaymentRequest(100, "usd", null));
        Assert.NotEqual(a, b);
        Assert.Equal(a, c);
    }

    [Fact]
    public void WebhookSigner_FirmaYVerifica_RechazaPayloadAlterado()
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sig = WebhookSigner.Sign("secreto", ts, "{\"a\":1}");
        Assert.True(WebhookSigner.Verify("secreto", sig, "{\"a\":1}", TimeSpan.FromMinutes(5)));
        Assert.False(WebhookSigner.Verify("secreto", sig, "{\"a\":2}", TimeSpan.FromMinutes(5)));
        Assert.False(WebhookSigner.Verify("otro", sig, "{\"a\":1}", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void WebhookDelivery_TrasMaxIntentos_VaADeadLetter()
    {
        var d = WebhookDelivery.Create(Guid.NewGuid(), "https://example.com/hook", "{}", "sig");
        for (var i = 0; i < WebhookDelivery.MaxAttempts; i++) d.MarkFailed(500);
        Assert.Equal(WebhookDeliveryStatus.DeadLetter, d.Status);
        Assert.Equal(WebhookDelivery.MaxAttempts, d.Attempts);
    }
}
