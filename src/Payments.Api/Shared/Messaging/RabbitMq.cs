using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Payments.Api.Shared.Outbox;

namespace Payments.Api.Shared.Messaging;

public sealed class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string Exchange { get; set; } = "payments.events";
}

public sealed class RabbitMqConnection(RabbitMqOptions options)
{
    private IConnection? _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is { IsOpen: true }) return _connection;
        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;
            var factory = new ConnectionFactory
            {
                HostName = options.Host, Port = options.Port,
                UserName = options.Username, Password = options.Password
            };
            _connection = await factory.CreateConnectionAsync(ct);
            return _connection;
        }
        finally { _gate.Release(); }
    }
}

public sealed class RabbitMqPublisher(RabbitMqConnection connection, RabbitMqOptions options) : IEventPublisher
{
    public async Task PublishAsync(string type, string payloadJson, Guid messageId, CancellationToken ct)
    {
        var conn = await connection.GetAsync(ct);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: ct);
        await channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
        var props = new BasicProperties { Persistent = true, MessageId = messageId.ToString(), ContentType = "application/json" };
        await channel.BasicPublishAsync(options.Exchange, type, mandatory: false, props,
            Encoding.UTF8.GetBytes(payloadJson), ct);
    }
}

/// <summary>
/// Consumidor base: cola durable con DLQ (x-dead-letter-exchange), ack manual.
/// El handler decide; si lanza, el mensaje va a la DLQ tras nack sin requeue.
/// </summary>
public abstract class RabbitMqConsumer(
    RabbitMqConnection connection, RabbitMqOptions options, ILogger logger) : BackgroundService
{
    protected abstract string QueueName { get; }
    protected abstract string RoutingKey { get; }
    protected abstract Task HandleAsync(Guid messageId, string payloadJson, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var conn = await connection.GetAsync(stoppingToken);
                await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
                await channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);
                await channel.ExchangeDeclareAsync(options.Exchange + ".dlx", ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);
                await channel.QueueDeclareAsync(QueueName + ".dlq", durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(QueueName + ".dlq", options.Exchange + ".dlx", RoutingKey, cancellationToken: stoppingToken);
                var args = new Dictionary<string, object?> { ["x-dead-letter-exchange"] = options.Exchange + ".dlx" };
                await channel.QueueDeclareAsync(QueueName, durable: true, exclusive: false, autoDelete: false, arguments: args, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(QueueName, options.Exchange, RoutingKey, cancellationToken: stoppingToken);
                await channel.BasicQosAsync(0, 10, false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    try
                    {
                        var id = Guid.TryParse(ea.BasicProperties.MessageId, out var g) ? g : Guid.NewGuid();
                        await HandleAsync(id, Encoding.UTF8.GetString(ea.Body.Span), stoppingToken);
                        await channel.BasicAckAsync(ea.DeliveryTag, false, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Error procesando mensaje en {Queue}; va a DLQ", QueueName);
                        await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, stoppingToken);
                    }
                };
                await channel.BasicConsumeAsync(QueueName, autoAck: false, consumer, stoppingToken);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Consumidor {Queue}: reconectando en 5s", QueueName);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
