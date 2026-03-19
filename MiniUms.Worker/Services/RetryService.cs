using MiniUms.Core.Models;
using MiniUms.Core.Repositories;

namespace MiniUms.Worker.Services;

public class RetryService
{
    private static readonly Random Rng = new();
    private readonly MessageRepository _repo;
    private readonly ILogger<RetryService> _logger;

    public RetryService(MessageRepository repo, ILogger<RetryService> logger)
    {
        _repo = repo;
        _logger = logger;
    }

    public async Task ProcessAsync(Message message)
    {
        _logger.LogInformation("Dispatching {Id} type={Type} retryCount={Retry}",
            message.Id, message.Type, message.RetryCount);

        // 전송 시뮬레이션 (I/O 바운드): 50~300ms 지연, 70% 성공률
        await Task.Delay(Rng.Next(50, 300));
        var success = Rng.NextDouble() >= 0.3;

        if (success)
        {
            await _repo.UpdateStatusAsync(message.Id, MessageStatus.Sent, message.RetryCount);
            _logger.LogInformation("{Id} → Sent", message.Id);
            return;
        }

        // 실패 분기: retry_count >= 3이면 영구 실패
        if (message.RetryCount >= 3)
        {
            await _repo.UpdateStatusAsync(message.Id, MessageStatus.PermanentFail, message.RetryCount);
            _logger.LogWarning("{Id} → PermanentFail (retried {Count} times)", message.Id, message.RetryCount);
        }
        else
        {
            var nextCount = message.RetryCount + 1;
            await _repo.UpdateStatusAsync(message.Id, MessageStatus.Retrying, nextCount);
            _logger.LogWarning("{Id} → Retrying (attempt {Next}, backoff {Min}min)",
                message.Id, nextCount, Math.Pow(2, nextCount - 1));
        }
    }
}
