using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Contracts;
using Payments.Api.Modules.Payments.Infrastructure;
using Payments.Api.Modules.Webhooks.Domain;
using Payments.Api.Shared.Messaging;
using Payments.Api.Shared.Outbox;

namespace Payments.Api.Modules.Webhooks.Features.DeliverWebhook;

/// <summary>Firma HMAC-SHA256 sobre "timestamp.payload" (ventana anti-replay al verificar).</summary>
public static class WebhookSigner
{
    public static string Sign(string secret, long timestamp, string payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{payload}"));
        return $"t={timestamp},v1={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    public static bool Verify(string secret, string signatureHeader, string payload, TimeSpan tolerance)
    {
        var parts = signatureHeader.Split(',').Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        if (!parts.TryGetValue("t", out var t) || !long.TryParse(t, out var ts)) return false;
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) > tolerance.TotalSeconds) return false;
        var expected = Sign(secret, ts, payload);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signatureHeader));
    }
}

public interface IWebhookSender
{
    Task<int?> SendAsync(WebhookDelivery delivery, CancellationToken ct);
}

public sealed class HttpWebhookSender(HttpClient http) : IWebhookSender
{
    public async Task<int?> SendAsync(WebhookDelivery delivery, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, delivery.Url)
        {
            Content = new StringContent(delivery.Payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Webhook-Signature", delivery.Signature);
        req.Headers.Add("X-Webhook-Id", delivery.Id.ToString());
        try
        {
            using var res = await http.SendAsync(req, ct);
            return (int)res.StatusCode;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}

/// <summary>Reacciona a payment.finalized creando la entrega (no lee tablas de Payments).</summary>
public sealed class ScheduleWebhookHandler(PaymentsDbContext db, IConfiguration config)
{
    public async Task HandleAsync(Guid messageId, PaymentFinalized evt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(evt.WebhookUrl)) return;
        if (await db.InboxMessages.AnyAsync(m => m.MessageId == messageId && m.Consumer == nameof(ScheduleWebhookHandler), ct))
            return;
        var payload = JsonSerializer.Serialize(new
        {
            type = "payment.finalized", paymentId = evt.PaymentId, status = evt.Status,
            amount = evt.Amount, currency = evt.Currency, occurredAt = evt.OccurredAt
        });
        var secret = config["Webhooks:SigningSecret"] ?? "dev-secret-change-me";
        var signature = WebhookSigner.Sign(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), payload);
        db.WebhookDeliveries.Add(WebhookDelivery.Create(evt.PaymentId, evt.WebhookUrl, payload, signature));
        db.InboxMessages.Add(new InboxMessage { MessageId = messageId, Consumer = nameof(ScheduleWebhookHandler) });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class ScheduleWebhookConsumer(
    RabbitMqConnection connection, RabbitMqOptions options, IServiceScopeFactory scopes,
    ILogger<ScheduleWebhookConsumer> logger) : RabbitMqConsumer(connection, options, logger)
{
    protected override string QueueName => "webhooks.schedule";
    protected override string RoutingKey => PaymentEventTypes.Finalized;
    protected override async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken ct)
    {
        var evt = JsonSerializer.Deserialize<PaymentFinalized>(payloadJson)
            ?? throw new InvalidOperationException("Evento payment.finalized inválido.");
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ScheduleWebhookHandler>().HandleAsync(messageId, evt, ct);
    }
}

/// <summary>Worker que entrega webhooks vencidos con reintentos (at-least-once).</summary>
public sealed class DeliverWebhookWorker(IServiceScopeFactory scopes, ILogger<DeliverWebhookWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                var sender = scope.ServiceProvider.GetRequiredService<IWebhookSender>();
                var due = await db.WebhookDeliveries
                    .Where(d => d.Status == WebhookDeliveryStatus.Pending && d.NextRetryAt <= DateTimeOffset.UtcNow)
                    .OrderBy(d => d.NextRetryAt).Take(20).ToListAsync(stoppingToken);
                foreach (var delivery in due)
                {
                    var status = await sender.SendAsync(delivery, stoppingToken);
                    if (status is >= 200 and < 300) delivery.MarkDelivered(status.Value);
                    else delivery.MarkFailed(status);
                }
                if (due.Count > 0) await db.SaveChangesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning(ex, "DeliverWebhook: reintentando"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
