-- Rebalancer tables (SQL Server backend). Run in the Rebalancer database after RebalancerSchema.sql.
-- Identifiers are not bracketed: none needs quoting, and formatters that do not know T-SQL split bracketed names.
-- ADR-0048 (7.0): group and resource names are NVARCHAR, so any Unicode name survives; a resource's group (at most 100
-- characters) and name (at most 350) fill QueuesPK's 900-byte key exactly. A database created before 7.0 is converted
-- by upgrade/7.0-unicode-names.sql.

CREATE TABLE RBR.Clients
(
    ClientId          UNIQUEIDENTIFIER NOT NULL,
    ResourceGroup     NVARCHAR(100)    NOT NULL,
    LastKeepAlive     DATETIME         NOT NULL,
    ClientStatus      TINYINT          NOT NULL,
    CoordinatorStatus TINYINT          NOT NULL,
    Resources         NVARCHAR(MAX)    NOT NULL,
    FencingToken      INT              NOT NULL,
    CONSTRAINT ConsumersPK PRIMARY KEY NONCLUSTERED (ClientId ASC)
);

CREATE TABLE RBR.ResourceGroups
(
    ResourceGroup          NVARCHAR(100) NOT NULL,
    CoordinatorId          UNIQUEIDENTIFIER NULL,
    LastCoordinatorRenewal DATETIME NULL,
    CoordinatorServer      NCHAR(500) NULL,
    LockedByClient         UNIQUEIDENTIFIER NULL,
    FencingToken           INT          NOT NULL,
    LeaseExpirySeconds     INT          NOT NULL,
    HeartbeatSeconds       INT          NOT NULL,
    CONSTRAINT ResourceGroupsPK PRIMARY KEY CLUSTERED (ResourceGroup ASC)
);

CREATE TABLE RBR.Resources
(
    ResourceGroup NVARCHAR(100) NOT NULL,
    ResourceName  NVARCHAR(350) NOT NULL,
    CONSTRAINT QueuesPK PRIMARY KEY CLUSTERED (ResourceGroup ASC, ResourceName ASC)
);

-- ADR-0043: the coordinator reads and expires its group's records each tick, so the table is stored by group; the
-- primary key stays on ClientId (nonclustered) for the statements by client. Keep-alives change no column of either.
CREATE CLUSTERED INDEX CX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup, ClientId);

ALTER TABLE RBR.Clients
    ADD DEFAULT (1) FOR FencingToken;
-- No foreign key from RBR.Clients to RBR.ResourceGroups (ADR-0032): a client of a missing group must reach its lease
-- request, which reports the group missing, so it reports Aborted (US-0021) instead of failing to register.
ALTER TABLE RBR.Resources WITH CHECK ADD CONSTRAINT FK_Resources_ResourceGroups FOREIGN KEY (ResourceGroup)
    REFERENCES RBR.ResourceGroups (ResourceGroup);
ALTER TABLE RBR.Resources CHECK CONSTRAINT FK_Resources_ResourceGroups;
