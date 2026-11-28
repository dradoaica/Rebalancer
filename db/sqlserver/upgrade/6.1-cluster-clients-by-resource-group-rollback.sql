-- Rolls back 6.1-cluster-clients-by-resource-group.sql (ADR-0043): RBR.Clients clustered on its primary key
-- ClientId, as in 6.0. Run as the schema owner. Idempotent: does nothing when CX_Clients_ResourceGroup does not
-- exist. One transaction; offline outside Enterprise and Azure SQL (milliseconds for one row per node).

SET XACT_ABORT ON;

IF EXISTS (SELECT 1
           FROM sys.indexes
           WHERE object_id = OBJECT_ID(N'RBR.Clients')
             AND name = N'CX_Clients_ResourceGroup')
BEGIN
    BEGIN TRANSACTION;

    ALTER TABLE RBR.Clients DROP CONSTRAINT ConsumersPK;
    DROP INDEX CX_Clients_ResourceGroup ON RBR.Clients;
    ALTER TABLE RBR.Clients
        ADD CONSTRAINT ConsumersPK PRIMARY KEY CLUSTERED (ClientId ASC);

    COMMIT TRANSACTION;
END;
