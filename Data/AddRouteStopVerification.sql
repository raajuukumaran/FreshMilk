IF OBJECT_ID('dbo.RouteStops', 'U') IS NOT NULL
BEGIN
    IF EXISTS (
        SELECT 1
        FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID('dbo.RouteStops')
          AND name = N'CK_RouteStops_Status'
          AND definition NOT LIKE N'%verified%'
    )
        ALTER TABLE dbo.RouteStops DROP CONSTRAINT CK_RouteStops_Status;

    IF NOT EXISTS (
        SELECT 1
        FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID('dbo.RouteStops')
          AND name = N'CK_RouteStops_Status'
    )
    BEGIN
        ALTER TABLE dbo.RouteStops
            ADD CONSTRAINT CK_RouteStops_Status
            CHECK (Status IN ('pending', 'arrived', 'completed', 'verified', 'skipped'));
    END;
END;
