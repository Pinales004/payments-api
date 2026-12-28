using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Infrastructure;

namespace Payments.Api.Shared.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }

    public static OutboxMessage From<T>(string type, T payload) => new()
    {
        Type = type,
        Payload = JsonSerializer.Serialize(payload)
    };
}

/// <summary>Inbox: deduplica mensajes ya procesados por cada consumidor.</summary>
public sealed class InboxMessage
{
    public Guid MessageId { get; set; }
    public string Consumer { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; } = DateTimeOffset.UtcNow;
}

public interface IEventPublisher
{
    Task PublishAsync(string type, string payloadJson, Guid messageId, CancellationToken ct);
}

/// <summary>Relay: publica mensajes del outbox pendientes y los marca publicados.</summary>
public sealed class OutboxRelayService(IServiceScopeFactory scopes, IEventPublisher publisher, ILogger<OutboxRelayService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                var pending = await db.OutboxMessages
                    .Where(m => m.PublishedAt == null)
                    .OrderBy(m => m.CreatedAt).Take(50)
                    .ToListAsync(stoppingToken);
                foreach (var msg in pending)
                {
                    await publisher.PublishAsync(msg.Type, msg.Payload, msg.Id, stoppingToken);
                    msg.PublishedAt = DateTimeOffset.UtcNow;
                }
                if (pending.Count > 0) await db.SaveChangesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning(ex, "Outbox relay: reintentando"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}
