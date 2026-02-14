using Microsoft.AspNetCore.Mvc;
using MiniUms.Api.Models;
using MiniUms.Core.Models;
using MiniUms.Core.Repositories;

namespace MiniUms.Api.Controllers;

[ApiController]
[Route("api/messages")]
public class MessageController : ControllerBase
{
    private readonly MessageRepository _repo;

    public MessageController(MessageRepository repo) => _repo = repo;

    // POST /api/messages — 전송 요청 접수 후 즉시 202 반환 (v2: Producer-Consumer 패턴)
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] MessageRequest req)
    {
        if (!new[] { "SMS", "FAX" }.Contains(req.Type.ToUpper()))
            return BadRequest(new { error = "type must be SMS or FAX" });

        var message = new Message
        {
            Id = Guid.NewGuid(),
            Type = req.Type.ToUpper(),
            Recipient = req.Recipient,
            Content = req.Content
        };

        var id = await _repo.InsertAsync(message);
        return StatusCode(202, new
        {
            messageId = id,
            status = MessageStatus.Pending,
            createdAt = DateTime.UtcNow
        });
    }

    // GET /api/messages/{id} — 메시지 상태 단건 조회
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var msg = await _repo.GetByIdAsync(id);
        if (msg is null) return NotFound(new { error = $"Message {id} not found" });

        return Ok(new
        {
            messageId = msg.Id,
            type = msg.Type,
            recipient = msg.Recipient,
            content = msg.Content,
            status = msg.Status,
            retryCount = msg.RetryCount,
            createdAt = msg.CreatedAt,
            lastTriedAt = msg.LastTriedAt
        });
    }

    // GET /api/messages — 전체 이력 페이지 조회 (status 필터 선택)
    [HttpGet]
    public async Task<IActionResult> GetList(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20)
    {
        if (status != null && !MessageStatus.All.Contains(status))
            return BadRequest(new { error = $"invalid status. allowed: {string.Join(", ", MessageStatus.All)}" });

        if (page < 1 || size < 1 || size > 100)
            return BadRequest(new { error = "page >= 1, 1 <= size <= 100" });

        var (total, items) = await _repo.GetListAsync(status, page, size);
        return Ok(new
        {
            total,
            page,
            size,
            items = items.Select(m => new
            {
                messageId = m.Id,
                type = m.Type,
                status = m.Status,
                retryCount = m.RetryCount,
                createdAt = m.CreatedAt,
                lastTriedAt = m.LastTriedAt
            })
        });
    }
}
