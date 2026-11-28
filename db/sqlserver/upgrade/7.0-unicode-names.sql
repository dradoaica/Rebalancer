-- Rebalancer 7.0 (ADR-0048), optional: group and resource names as NVARCHAR, so any Unicode name survives, for a
-- database created before 7.0 (RebalancerTables.sql creates them so since 7.0). Nodes of 6.x and 7.0 run on either
-- form; until a database is converted, it keeps only names its code page can store.
-- Run as the schema owner: the rebalancer_node role (RebalancerLeastPrivilege.sql) has no ALTER and needs none.
-- Idempotent: does nothing once RBR.Resources.ResourceName is NVARCHAR. One transaction: on any error nothing
-- changes. Works on the 6.0 table shape and on the 6.1 one (CX_Clients_ResourceGroup, ADR-0043).
-- The keys QueuesPK and ResourceGroupsPK, the foreign key and CX_Clients_ResourceGroup are rebuilt: offline outside
-- Enterprise and Azure SQL, milliseconds for one row per node and resource. Rollback:
-- 7.0-unicode-names-rollback.sql.

SET XACT_ABORT ON;

IF NOT EXISTS (SELECT 1
               FROM sys.columns c
                        JOIN sys.types t ON t.user_type_id = c.user_type_id
               WHERE c.object_id = OBJECT_ID(N'RBR.Resources')
                 AND c.name = N'ResourceName'
                 AND t.name = N'nvarchar')
BEGIN
    -- QueuesPK's 900-byte key holds a 100-character group and a 350-character name as NVARCHAR
    IF EXISTS (SELECT 1 FROM RBR.Resources WHERE LEN(ResourceName) > 350)
    BEGIN
        DECLARE @tooLong NVARCHAR(200) = N'RBR.Resources has names longer than 350 characters, which NVARCHAR(350) '
            + N'cannot hold; shorten them first (ADR-0048).';
        THROW 50001, @tooLong, 1;
    END;

    BEGIN TRANSACTION;

    DECLARE @hadCx BIT = CASE
                             WHEN EXISTS (SELECT 1
                                          FROM sys.indexes
                                          WHERE object_id = OBJECT_ID(N'RBR.Clients')
                                            AND name = N'CX_Clients_ResourceGroup') THEN 1
                             ELSE 0 END;

    ALTER TABLE RBR.Resources DROP CONSTRAINT FK_Resources_ResourceGroups;
    ALTER TABLE RBR.Resources DROP CONSTRAINT QueuesPK;
    ALTER TABLE RBR.ResourceGroups DROP CONSTRAINT ResourceGroupsPK;
    IF @hadCx = 1
        DROP INDEX CX_Clients_ResourceGroup ON RBR.Clients;
    -- from a pre-release build of ADR-0040 (superseded), if present
    IF EXISTS (SELECT 1
               FROM sys.indexes
               WHERE object_id = OBJECT_ID(N'RBR.Clients')
                 AND name = N'IX_Clients_ResourceGroup')
        DROP INDEX IX_Clients_ResourceGroup ON RBR.Clients;

    ALTER TABLE RBR.ResourceGroups ALTER COLUMN ResourceGroup NVARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Resources ALTER COLUMN ResourceGroup NVARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Resources ALTER COLUMN ResourceName NVARCHAR(350) NOT NULL;
    ALTER TABLE RBR.Clients ALTER COLUMN ResourceGroup NVARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Clients ALTER COLUMN Resources NVARCHAR(MAX) NOT NULL;

    ALTER TABLE RBR.ResourceGroups
        ADD CONSTRAINT ResourceGroupsPK PRIMARY KEY CLUSTERED (ResourceGroup ASC);
    ALTER TABLE RBR.Resources
        ADD CONSTRAINT QueuesPK PRIMARY KEY CLUSTERED (ResourceGroup ASC, ResourceName ASC);
    ALTER TABLE RBR.Resources WITH CHECK
        ADD CONSTRAINT FK_Resources_ResourceGroups FOREIGN KEY (ResourceGroup)
            REFERENCES RBR.ResourceGroups (ResourceGroup);
    IF @hadCx = 1
        CREATE CLUSTERED INDEX CX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup, ClientId);

    COMMIT TRANSACTION;
END;
