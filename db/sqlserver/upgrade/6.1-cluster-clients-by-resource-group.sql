-- Rebalancer 6.1 (ADR-0043), optional: store RBR.Clients by resource group, for a database created before 6.1
-- (RebalancerTables.sql creates this shape since 6.1). No node depends on it; nodes of every version run on either
-- shape.
-- Run as the schema owner: the rebalancer_node role (RebalancerLeastPrivilege.sql) has no ALTER and needs none.
-- Idempotent: does nothing once CX_Clients_ResourceGroup exists. One transaction: on any error nothing changes.
-- The primary key ConsumersPK is rebuilt as nonclustered. That is offline outside Enterprise and Azure SQL: the table
-- is locked (keep-alives wait) while it runs, milliseconds for one row per node. Rollback:
-- 6.1-cluster-clients-by-resource-group-rollback.sql.

SET XACT_ABORT ON;

IF NOT EXISTS (SELECT 1
               FROM sys.indexes
               WHERE object_id = OBJECT_ID(N'RBR.Clients')
                 AND name = N'CX_Clients_ResourceGroup')
BEGIN
    BEGIN TRANSACTION;

    -- from a pre-release build of ADR-0040 (superseded), if present
    IF EXISTS (SELECT 1
               FROM sys.indexes
               WHERE object_id = OBJECT_ID(N'RBR.Clients')
                 AND name = N'IX_Clients_ResourceGroup')
        DROP INDEX IX_Clients_ResourceGroup ON RBR.Clients;

    ALTER TABLE RBR.Clients DROP CONSTRAINT ConsumersPK;
    CREATE CLUSTERED INDEX CX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup, ClientId);
    ALTER TABLE RBR.Clients
        ADD CONSTRAINT ConsumersPK PRIMARY KEY NONCLUSTERED (ClientId);

    COMMIT TRANSACTION;
END;
