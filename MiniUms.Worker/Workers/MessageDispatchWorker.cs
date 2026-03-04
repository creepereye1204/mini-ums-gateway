using MiniUms.Core.Repositories;
using MiniUms.Worker.Services;

namespace MiniUms.Worker.Workers;

public class MessageDispatchWorker : BackgroundService
{
    private readonly MessageRepository _repo;
    private readonly RetryService _retryService;
    private readonly ILogger<MessageDispatchWorker> _logger;

    // v2: SemaphoreSlim으로 최대 동시 처리 수 제한 (과도한 DB 연결 방지)
    private readonly SemaphoreSlim _semaphore = new(Environment.ProcessorCount * 2);

    public MessageDispatchWorker(
        MessageRepository repo,
        RetryService retryService,
        ILogger<MessageDispatchWorker> logger)
    {
        _repo = repo;
        _retryService = retryService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Worker started (concurrency={Max})", Environment.ProcessorCount * 2);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var messages = (await _repo.GetPendingForDispatchAsync()).ToList();

                if (messages.Count > 0)
                {
                    _logger.LogInformation("Dispatching {Count} messages", messages.Count);

                    // v2: Task.WhenAll + SemaphoreSlim 병렬 처리
                    var tasks = messages.Select(async msg =>
                    {
                        await _semaphore.WaitAsync(stoppingToken);
                        try
                        {
                            await _retryService.ProcessAsync(msg);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Unhandled error processing {Id}", msg.Id);
                        }
                        finally
                        {
                            _semaphore.Release();
                        }
                    });

                    await Task.WhenAll(tasks);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker polling error");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }

        _logger.LogInformation("Worker stopped.");
    }
}
