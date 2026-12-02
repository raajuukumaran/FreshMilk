IF OBJECT_ID('dbo.ManagerWorkers', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ManagerWorkers (
        ManagerWorkerId BIGINT IDENTITY(1,1) PRIMARY KEY,
        OwnerUserId BIGINT NOT NULL,
        ManagerUserId BIGINT NOT NULL,
        WorkerUserId BIGINT NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_ManagerWorkers_IsActive DEFAULT 1,
        AssignedAt DATETIME2 NOT NULL CONSTRAINT DF_ManagerWorkers_AssignedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ManagerWorkers UNIQUE (ManagerUserId, WorkerUserId)
    );
    CREATE INDEX IX_ManagerWorkers_Manager ON dbo.ManagerWorkers (ManagerUserId, IsActive);
END;

IF OBJECT_ID('dbo.DeliveryRoutes', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.DeliveryRoutes (
        RouteId BIGINT IDENTITY(1,1) PRIMARY KEY,
        OwnerUserId BIGINT NOT NULL,
        ManagerUserId BIGINT NOT NULL,
        RouteName NVARCHAR(100) NOT NULL,
        RouteCode NVARCHAR(30) NULL,
        RouteDate DATE NOT NULL CONSTRAINT DF_DeliveryRoutes_RouteDate DEFAULT CONVERT(DATE, SYSUTCDATETIME()),
        IsActive BIT NOT NULL CONSTRAINT DF_DeliveryRoutes_IsActive DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_DeliveryRoutes_CreatedAt DEFAULT SYSUTCDATETIME()
    );
END;

IF OBJECT_ID('dbo.WorkAssignments', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WorkAssignments (
        AssignmentId BIGINT IDENTITY(1,1) PRIMARY KEY,
        OwnerUserId BIGINT NOT NULL,
        ManagerUserId BIGINT NOT NULL,
        WorkerUserId BIGINT NOT NULL,
        RouteId BIGINT NULL,
        AssignmentDate DATE NOT NULL,
        WorkType NVARCHAR(20) NOT NULL CONSTRAINT DF_WorkAssignments_WorkType DEFAULT 'both',
        MilkType NVARCHAR(30) NULL,
        Status NVARCHAR(30) NOT NULL CONSTRAINT DF_WorkAssignments_Status DEFAULT 'assigned',
        Notes NVARCHAR(1000) NULL,
        StartedAt DATETIME2 NULL,
        CompletedAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_WorkAssignments_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT CK_WorkAssignments_WorkType CHECK (WorkType IN ('collect','supply','both')),
        CONSTRAINT CK_WorkAssignments_Status CHECK (Status IN ('assigned','started','completed','cancelled')),
        CONSTRAINT FK_WorkAssignments_Route FOREIGN KEY (RouteId) REFERENCES dbo.DeliveryRoutes(RouteId)
    );
    CREATE INDEX IX_WorkAssignments_WorkerDate ON dbo.WorkAssignments (WorkerUserId, AssignmentDate DESC);
END;

IF EXISTS (
    SELECT 1
    FROM sys.columns
    WHERE object_id = OBJECT_ID('dbo.WorkAssignments')
      AND name = N'MilkType'
      AND max_length < 1000
)
    ALTER TABLE dbo.WorkAssignments ALTER COLUMN MilkType NVARCHAR(500) NULL;

IF OBJECT_ID('dbo.RouteStops', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.RouteStops (
        StopId BIGINT IDENTITY(1,1) PRIMARY KEY,
        RouteId BIGINT NOT NULL,
        SequenceNo INT NOT NULL,
        StopType NVARCHAR(20) NOT NULL,
        TargetUserId BIGINT NULL,
        SupplierId BIGINT NULL,
        ConsumerId BIGINT NULL,
        SupplyId BIGINT NULL,
        OrderId BIGINT NULL,
        Address NVARCHAR(500) NULL,
        Latitude DECIMAL(9,6) NULL,
        Longitude DECIMAL(9,6) NULL,
        PlannedLitres DECIMAL(10,2) NULL,
        Status NVARCHAR(30) NOT NULL CONSTRAINT DF_RouteStops_Status DEFAULT 'pending',
        CompletedAt DATETIME2 NULL,
        Notes NVARCHAR(500) NULL,
        CONSTRAINT CK_RouteStops_StopType CHECK (StopType IN ('collect','supply')),
        CONSTRAINT CK_RouteStops_Status CHECK (Status IN ('pending','arrived','completed','verified','skipped')),
        CONSTRAINT UQ_RouteStops_Sequence UNIQUE (RouteId, SequenceNo),
        CONSTRAINT FK_RouteStops_Route FOREIGN KEY (RouteId) REFERENCES dbo.DeliveryRoutes(RouteId) ON DELETE CASCADE,
        CONSTRAINT FK_RouteStops_Supply FOREIGN KEY (SupplyId) REFERENCES dbo.Supplies(SupplyId),
        CONSTRAINT FK_RouteStops_Order FOREIGN KEY (OrderId) REFERENCES dbo.ConsumerOrders(OrderId)
    );
END;

IF OBJECT_ID('dbo.WorkerLocations', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WorkerLocations (
        LocationId BIGINT IDENTITY(1,1) PRIMARY KEY,
        WorkerUserId BIGINT NOT NULL,
        AssignmentId BIGINT NULL,
        Latitude DECIMAL(9,6) NOT NULL,
        Longitude DECIMAL(9,6) NOT NULL,
        Accuracy DECIMAL(9,2) NULL,
        Heading DECIMAL(9,2) NULL,
        Speed DECIMAL(9,2) NULL,
        RecordedAt DATETIME2 NOT NULL CONSTRAINT DF_WorkerLocations_RecordedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_WorkerLocations_Assignment FOREIGN KEY (AssignmentId) REFERENCES dbo.WorkAssignments(AssignmentId)
    );
    CREATE INDEX IX_WorkerLocations_WorkerTime ON dbo.WorkerLocations (WorkerUserId, RecordedAt DESC);
END;

IF OBJECT_ID('dbo.WorkStopActions', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WorkStopActions (
        ActionId BIGINT IDENTITY(1,1) PRIMARY KEY,
        AssignmentId BIGINT NOT NULL,
        StopId BIGINT NOT NULL,
        WorkerUserId BIGINT NOT NULL,
        ActionType NVARCHAR(30) NOT NULL,
        Litres DECIMAL(10,2) NULL,
        Amount DECIMAL(12,2) NULL,
        PhotoUrl NVARCHAR(500) NULL,
        Notes NVARCHAR(1000) NULL,
        ActionAt DATETIME2 NOT NULL CONSTRAINT DF_WorkStopActions_ActionAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_WorkStopActions_Assignment FOREIGN KEY (AssignmentId) REFERENCES dbo.WorkAssignments(AssignmentId),
        CONSTRAINT FK_WorkStopActions_Stop FOREIGN KEY (StopId) REFERENCES dbo.RouteStops(StopId)
    );
    CREATE INDEX IX_WorkStopActions_Assignment ON dbo.WorkStopActions (AssignmentId, ActionAt DESC);
END;
