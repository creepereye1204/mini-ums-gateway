using MiniUms.Core.Repositories;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

var connStr = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default not configured.");

builder.Services.AddScoped<MessageRepository>(_ => new MessageRepository(connStr));

var app = builder.Build();

// DB 스키마 초기화 (재시도 포함 — SQL Server 컨테이너 기동 대기)
var logger = app.Logger;
for (var attempt = 1; attempt <= 15; attempt++)
{
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MessageRepository>().InitializeSchemaAsync();
        logger.LogInformation("DB schema initialized successfully.");
        break;
    }
    catch (Exception ex)
    {
        logger.LogWarning("DB init attempt {Attempt}/15 failed: {Message}", attempt, ex.Message);
        if (attempt == 15) throw;
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
}

app.MapControllers();
app.Run();
