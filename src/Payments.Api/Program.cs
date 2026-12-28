using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Features.CreatePayment;
using Payments.Api.Modules.Payments.Features.GetPayment;
using Payments.Api.Modules.Payments.Features.ProcessPayment;
using Payments.Api.Modules.Payments.Infrastructure;
using Payments.Api.Modules.Webhooks.Features.DeliverWebhook;
using Payments.Api.Modules.Webhooks.Features.GetDeliveries;
using Payments.Api.Shared.Messaging;
using Payments.Api.Shared.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new() { Title = "Payments API", Version = "v1" });
    options.OperationFilter<CreatePaymentSwaggerFilter>();
});

builder.Services.AddDbContext<PaymentsDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Payments")));
builder.Services.AddScoped<CreatePaymentHandler>();
builder.Services.AddScoped<GetPaymentHandler>();
builder.Services.AddScoped<ProcessPaymentHandler>();
builder.Services.AddScoped<ScheduleWebhookHandler>();
builder.Services.AddSingleton<IPaymentProvider, SimulatedPaymentProvider>();
builder.Services.AddHttpClient<IWebhookSender, HttpWebhookSender>(c => c.Timeout = TimeSpan.FromSeconds(10));

var rabbit = builder.Configuration.GetSection("RabbitMq").Get<RabbitMqOptions>() ?? new RabbitMqOptions();
builder.Services.AddSingleton(rabbit);
builder.Services.AddSingleton<RabbitMqConnection>();
builder.Services.AddSingleton<IEventPublisher, RabbitMqPublisher>();

if (builder.Configuration.GetValue("Workers:Enabled", true))
{
    builder.Services.AddHostedService<OutboxRelayService>();
    builder.Services.AddHostedService<ProcessPaymentConsumer>();
    builder.Services.AddHostedService<ScheduleWebhookConsumer>();
    builder.Services.AddHostedService<DeliverWebhookWorker>();
}

var app = builder.Build();
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseExceptionHandler(err => err.Run(async ctx =>
    await Results.Problem("Error interno.", statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(ctx)));

if (app.Configuration.GetValue("Database:AutoMigrate", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
CreatePaymentEndpoint.Map(app);
GetPaymentEndpoint.Map(app);
GetDeliveriesEndpoint.Map(app);
app.Run();

public partial class Program { }
