using Dapper;
using Microsoft.Data.SqlClient;
using MiniUms.Core.Models;

namespace MiniUms.Core.Repositories;

public class MessageRepository
{
    private readonly string _connStr;

    public MessageRepository(string connectionString)
    {
        _connStr = connectionString;
    }

    private SqlConnection CreateConnection() => new(_connStr);

    public async Task InitializeSchemaAsync()
    {
        // master DB에 접속해 UmsDb 생성
        var masterBuilder = new SqlConnectionStringBuilder(_connStr) { InitialCatalog = "master" };
        using (var masterConn = new SqlConnection(masterBuilder.ConnectionString))
        {
            await masterConn.ExecuteAsync(
                "IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = N'UmsDb') CREATE DATABASE UmsDb");
        }

        using var conn = CreateConnection();
        await conn.ExecuteAsync("""
            IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Messages')
            BEGIN
                CREATE TABLE Messages (
                    id            UNIQUEIDENTIFIER  PRIMARY KEY DEFAULT NEWID(),
                    type          NVARCHAR(10)      NOT NULL CHECK (type IN ('SMS', 'FAX')),
                    recipient     NVARCHAR(20)      NOT NULL,
                    content       NVARCHAR(MAX)     NOT NULL,
                    status        NVARCHAR(20)      NOT NULL DEFAULT 'Pending'
                                  CHECK (status IN ('Pending','Sent','Failed','Retrying','PermanentFail')),
                    retry_count   INT               NOT NULL DEFAULT 0,
                    created_at    DATETIME          NOT NULL DEFAULT GETUTCDATE(),
                    last_tried_at DATETIME          NULL
                );
                CREATE INDEX IX_Messages_Status ON Messages (status, created_at);
            END
            """);
    }

    public async Task<Guid> InsertAsync(Message message)
    {
        const string sql = """
            INSERT INTO Messages (id, type, recipient, content, status, retry_count, created_at)
            OUTPUT INSERTED.id
            VALUES (@Id, @Type, @Recipient, @Content, 'Pending', 0, GETUTCDATE())
            """;
        using var conn = CreateConnection();
        return await conn.ExecuteScalarAsync<Guid>(sql, new
        {
            message.Id,
            message.Type,
            message.Recipient,
            message.Content
        });
    }

    public async Task<Message?> GetByIdAsync(Guid id)
    {
        const string sql = """
            SELECT id, type, recipient, content, status,
                   retry_count AS RetryCount, created_at AS CreatedAt, last_tried_at AS LastTriedAt
            FROM Messages
            WHERE id = @Id
            """;
        using var conn = CreateConnection();
        return await conn.QueryFirstOrDefaultAsync<Message>(sql, new { Id = id });
    }

    public async Task<(int Total, IEnumerable<Message> Items)> GetListAsync(
        string? status, int page, int size)
    {
        var where = status != null ? "WHERE status = @Status" : string.Empty;
        var countSql = $"SELECT COUNT(*) FROM Messages {where}";
        var itemsSql = $"""
            SELECT id, type, recipient, content, status,
                   retry_count AS RetryCount, created_at AS CreatedAt, last_tried_at AS LastTriedAt
            FROM Messages {where}
            ORDER BY created_at DESC
            OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
            """;
        using var conn = CreateConnection();
        var total = await conn.ExecuteScalarAsync<int>(countSql, new { Status = status });
        var items = await conn.QueryAsync<Message>(itemsSql, new
        {
            Status = status,
            Offset = (page - 1) * size,
            Size = size
        });
        return (total, items);
    }

    // v2: TOP 10 배치 + 복합 인덱스(status, created_at) + 지수 백오프 조건
    public async Task<IEnumerable<Message>> GetPendingForDispatchAsync()
    {
        const string sql = """
            SELECT TOP 10 id, type, recipient, content,
                          retry_count AS RetryCount, last_tried_at AS LastTriedAt
            FROM Messages WITH (ROWLOCK)
            WHERE status IN ('Pending', 'Retrying')
              AND (
                status = 'Pending'
                OR last_tried_at <= DATEADD(MINUTE, -POWER(2, retry_count - 1), GETUTCDATE())
              )
            ORDER BY created_at ASC
            """;
        using var conn = CreateConnection();
        return await conn.QueryAsync<Message>(sql);
    }

    public async Task UpdateStatusAsync(Guid id, string status, int retryCount)
    {
        const string sql = """
            UPDATE Messages
            SET status = @Status, retry_count = @RetryCount, last_tried_at = GETUTCDATE()
            WHERE id = @Id
            """;
        using var conn = CreateConnection();
        await conn.ExecuteAsync(sql, new { Id = id, Status = status, RetryCount = retryCount });
    }
}
