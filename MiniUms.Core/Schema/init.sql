IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = N'UmsDb')
    CREATE DATABASE UmsDb;
GO

USE UmsDb;
GO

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

    -- Worker 폴링 성능을 위한 복합 인덱스 (Index Seek 유도)
    CREATE INDEX IX_Messages_Status ON Messages (status, created_at);
END
