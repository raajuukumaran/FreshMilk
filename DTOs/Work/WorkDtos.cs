namespace FreshMilk.API.DTOs.Work;

public class SaveRouteRequest
{
    public long OwnerUserId { get; set; }
    public long ManagerUserId { get; set; }
    public string RouteName { get; set; } = string.Empty;
    public string? RouteCode { get; set; }
    public DateTime RouteDate { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;
}

public class SaveManagerWorkerRequest
{
    public long OwnerUserId { get; set; }
    public long ManagerUserId { get; set; }
    public long WorkerUserId { get; set; }
}

public class SaveRouteStopRequest
{
    public long RouteId { get; set; }
    public int SequenceNo { get; set; }
    public string StopType { get; set; } = "collect";
    public long? TargetUserId { get; set; }
    public long? SupplierId { get; set; }
    public long? ConsumerId { get; set; }
    public long? SupplyId { get; set; }
    public long? OrderId { get; set; }
    public string? Address { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public decimal? PlannedLitres { get; set; }
    public string? Notes { get; set; }
}

public class SaveRouteStopsRequest
{
    public List<SaveRouteStopRequest> Stops { get; set; } = [];
}

public class SaveWorkAssignmentRequest
{
    public long OwnerUserId { get; set; }
    public long ManagerUserId { get; set; }
    public long WorkerUserId { get; set; }
    public List<long> SupplierUserIds { get; set; } = [];
    public List<long> ConsumerUserIds { get; set; } = [];
    public long? RouteId { get; set; }
    public DateTime AssignmentDate { get; set; }
    public string WorkType { get; set; } = "both";
    public string? MilkType { get; set; }
    public string Status { get; set; } = "assigned";
    public string? Notes { get; set; }
}

public class UpdateWorkStatusRequest
{
    public string Status { get; set; } = "started";
    public string? Notes { get; set; }
}

public class UpdateRouteStopStatusRequest
{
    public string Status { get; set; } = string.Empty;
}

public class SaveWorkerLocationRequest
{
    public long WorkerUserId { get; set; }
    public long? AssignmentId { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public decimal? Accuracy { get; set; }
    public decimal? Heading { get; set; }
    public decimal? Speed { get; set; }
}
