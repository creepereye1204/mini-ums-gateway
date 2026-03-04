using MiniUms.Core.Repositories;
using MiniUms.Worker.Services;
using MiniUms.Worker.Workers;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices((ctx, services) =>
    {
        var connStr = ctx.Configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default not configured.");

        services.AddSingleton<MessageRepository>(_ => new MessageRepository(connStr));
        services.AddSingleton<RetryService>();
        services.AddHostedService<MessageDispatchWorker>();
    })
    .Build();

// DB 스키마 초기화 (재시도 포함 — SQL Server 컨테이너 기동 대기)
var repo = host.Services.GetRequiredService<MessageRepository>();
var logger = host.Services.GetRequiredService<ILogger<Program>>();
for (var attempt = 1; attempt <= 15; attempt++)
{
    try
    {
        await repo.InitializeSchemaAsync();
        logger.LogInformation("DB schema initialized.");
        break;
    }
    catch (Exception ex)
    {
        logger.LogWarning("DB init attempt {Attempt}/15 failed: {Message}", attempt, ex.Message);
        if (attempt == 15) throw;
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
}

await host.RunAsync();
