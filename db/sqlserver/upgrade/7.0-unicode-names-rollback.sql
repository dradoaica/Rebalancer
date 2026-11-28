-- Rolls back 7.0-unicode-names.sql (ADR-0048): group and resource names as VARCHAR again, as before 7.0. Run as the
-- schema owner. Idempotent: does nothing while RBR.Resources.ResourceName is VARCHAR. One transaction.
-- Refuses to run while a name has a character the database's code page cannot store: VARCHAR would turn it into '?',
-- and distinct names could collide.

SET XACT_ABORT ON;

IF EXISTS (SELECT 1
           FROM sys.columns c
                    JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID(N'RBR.Resources')
             AND c.name = N'ResourceName'
             AND t.name = N'nvarchar')
BEGIN
    -- compared in binary: the columns' collation may treat a look-alike VARCHAR keeps instead (full-width 'ｉ' becomes
    -- 'i') as equal
    IF EXISTS (SELECT 1
               FROM RBR.ResourceGroups
               WHERE ResourceGroup COLLATE Latin1_General_BIN2
                         <> CONVERT(NVARCHAR(100), CONVERT(VARCHAR(100), ResourceGroup)) COLLATE Latin1_General_BIN2)
        OR EXISTS (SELECT 1
                   FROM RBR.Resources
                   WHERE ResourceName COLLATE Latin1_General_BIN2
                             <> CONVERT(NVARCHAR(350), CONVERT(VARCHAR(350), ResourceName)) COLLATE Latin1_General_BIN2)
        OR EXISTS (SELECT 1
                   FROM RBR.Clients
                   WHERE ResourceGroup COLLATE Latin1_General_BIN2
                             <> CONVERT(NVARCHAR(100), CONVERT(VARCHAR(100), ResourceGroup)) COLLATE Latin1_General_BIN2
                      OR Resources COLLATE Latin1_General_BIN2
                             <> CONVERT(NVARCHAR(MAX), CONVERT(VARCHAR(MAX), Resources)) COLLATE Latin1_General_BIN2)
    BEGIN
        DECLARE @lossy NVARCHAR(300) = N'A group or resource name has characters VARCHAR cannot store; rename it, '
            + N'and wait until no client record lists it (stop the nodes holding it), before rolling back (ADR-0048).';
        THROW 50002, @lossy, 1;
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

    ALTER TABLE RBR.ResourceGroups ALTER COLUMN ResourceGroup VARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Resources ALTER COLUMN ResourceGroup VARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Resources ALTER COLUMN ResourceName VARCHAR(1000) NOT NULL;
    ALTER TABLE RBR.Clients ALTER COLUMN ResourceGroup VARCHAR(100) NOT NULL;
    ALTER TABLE RBR.Clients ALTER COLUMN Resources VARCHAR(MAX) NOT NULL;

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
