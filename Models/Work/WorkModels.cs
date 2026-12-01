namespace FreshMilk.API.Models.Work;

public class DeliveryRoute
{
    public long RouteId { get; set; }
    public long OwnerUserId { get; set; }
    public string RouteName { get; set; } = string.Empty;
    public string? RouteCode { get; set; }
    public bool IsActive { get; set; } = true;
}

public class RouteStop
{
    public long StopId { get; set; }
    public long RouteId { get; set; }
    public int SequenceNo { get; set; }
    public string TargetType { get; set; } = "consumer";
    public long TargetUserId { get; set; }
    public string? Address { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

public class WorkAssignment
{
    public long AssignmentId { get; set; }
    public long OwnerUserId { get; set; }
    public long? ManagerUserId { get; set; }
    public long WorkerUserId { get; set; }
    public long? RouteId { get; set; }
    public DateTime AssignmentDate { get; set; }
    public string? MilkType { get; set; }
    public string Status { get; set; } = "assigned";
    public string? Notes { get; set; }
}

public class WorkerLocation
{
    public long LocationId { get; set; }
    public long WorkerUserId { get; set; }
    public long? AssignmentId { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public decimal? Accuracy { get; set; }
    public decimal? Heading { get; set; }
    public decimal? Speed { get; set; }
    public DateTime RecordedAt { get; set; }
}
