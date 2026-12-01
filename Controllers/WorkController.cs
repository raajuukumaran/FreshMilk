using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using FreshMilk.API.DTOs.Work;

namespace FreshMilk.API.Controllers;

[ApiController]
[Route("api/work")]
public class WorkController : ControllerBase
{
    private readonly IConfiguration _configuration;

    public WorkController(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    private SqlConnection CreateConnection()
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing.");
        return new SqlConnection(connectionString);
    }

    [HttpGet("chat-contacts")]
    public async Task<IActionResult> GetChatContacts(
        [FromQuery] long userId,
        [FromQuery] string role)
    {
        await using var connection = CreateConnection();

        if (role.Equals("owner", StringComparison.OrdinalIgnoreCase))
        {
            await using var ownerCommand = new SqlCommand(@"
                SELECT UserId, UserCode, FullName, PhoneNumber, ProfileImageUrl,
                       UserRole, IsActive
                FROM dbo.Users
                WHERE IsActive = 1
                  AND LOWER(UserRole) IN ('manager','worker','supplier','consumer')
                  AND UserId <> @UserId
                ORDER BY FullName", connection);
            ownerCommand.Parameters.Add("@UserId", SqlDbType.BigInt).Value = userId;
            await connection.OpenAsync();
            await using var ownerReader = await ownerCommand.ExecuteReaderAsync();
            var ownerContacts = new List<object>();
            while (await ownerReader.ReadAsync())
            {
                ownerContacts.Add(new
                {
                    userId = ownerReader.GetInt64(0),
                    userCode = ownerReader.IsDBNull(1) ? null : ownerReader.GetString(1),
                    fullName = ownerReader.GetString(2),
                    phoneNumber = ownerReader.GetString(3),
                    profileImageUrl = ownerReader.IsDBNull(4) ? null : ownerReader.GetString(4),
                    userRole = ownerReader.GetString(5),
                    isActive = ownerReader.GetBoolean(6)
                });
            }
            return Ok(new { success = true, data = ownerContacts });
        }

        await using var command = new SqlCommand(@"
            SELECT DISTINCT u.UserId, u.UserCode, u.FullName, u.PhoneNumber,
                   u.ProfileImageUrl, u.UserRole, u.IsActive
            FROM dbo.RouteStops rs
            INNER JOIN dbo.DeliveryRoutes dr ON dr.RouteId = rs.RouteId
            INNER JOIN dbo.WorkAssignments wa ON wa.RouteId = dr.RouteId
            INNER JOIN dbo.Users u ON u.UserId IN (wa.ManagerUserId, wa.WorkerUserId)
            WHERE u.IsActive = 1
              AND (
                    (@Role = 'supplier' AND rs.SupplierId = @UserId)
                 OR (@Role = 'consumer' AND rs.ConsumerId = @UserId)
                 OR (@Role = 'manager' AND wa.ManagerUserId = @UserId)
                 OR (@Role = 'worker' AND wa.WorkerUserId = @UserId)
              )
            ORDER BY u.FullName", connection);
        command.Parameters.Add("@UserId", SqlDbType.BigInt).Value = userId;
        command.Parameters.Add("@Role", SqlDbType.NVarChar, 20).Value = role.Trim().ToLowerInvariant();
        await connection.OpenAsync();

        var contacts = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            contacts.Add(new
            {
                userId = reader.GetInt64(0),
                userCode = reader.IsDBNull(1) ? null : reader.GetString(1),
                fullName = reader.GetString(2),
                phoneNumber = reader.GetString(3),
                profileImageUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                userRole = reader.GetString(5),
                isActive = reader.GetBoolean(6)
            });
        }
        return Ok(new { success = true, data = contacts });
    }

    [HttpGet("manager-workers")]
    public async Task<IActionResult> GetManagerWorkers(
        [FromQuery] long managerUserId,
        [FromQuery] bool includeInactive = false)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT u.UserId, u.UserCode, u.FullName, u.PhoneNumber,
                   u.ProfileImageUrl, u.IsActive, mw.IsActive AS IsAssigned
            FROM dbo.ManagerWorkers mw
            INNER JOIN dbo.Users u ON u.UserId = mw.WorkerUserId
            WHERE mw.ManagerUserId = @ManagerUserId
              AND (@IncludeInactive = 1 OR mw.IsActive = 1)
            ORDER BY u.FullName", connection);
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = managerUserId;
        command.Parameters.Add("@IncludeInactive", SqlDbType.Bit).Value = includeInactive;
        await connection.OpenAsync();

        var workers = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            workers.Add(new
            {
                userId = reader.GetInt64(0),
                userCode = reader.IsDBNull(1) ? null : reader.GetString(1),
                fullName = reader.GetString(2),
                phoneNumber = reader.GetString(3),
                profileImageUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                isActive = reader.GetBoolean(5),
                isAssigned = reader.GetBoolean(6)
            });
        }
        return Ok(new { success = true, data = workers });
    }

    [HttpGet("routes")]
    public async Task<IActionResult> GetRoutes([FromQuery] long ownerUserId, [FromQuery] long? managerUserId)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT RouteId, OwnerUserId, ManagerUserId, RouteName, RouteCode, RouteDate, IsActive
            FROM dbo.DeliveryRoutes
            WHERE OwnerUserId = @OwnerUserId
              AND (@ManagerUserId IS NULL OR ManagerUserId = @ManagerUserId)
            ORDER BY RouteDate DESC, RouteName", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = ownerUserId;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = managerUserId.HasValue ? managerUserId.Value : DBNull.Value;
        await connection.OpenAsync();

        var routes = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            routes.Add(new
            {
                routeId = reader.GetInt64(0),
                ownerUserId = reader.GetInt64(1),
                managerUserId = reader.GetInt64(2),
                routeName = reader.GetString(3),
                routeCode = reader.IsDBNull(4) ? null : reader.GetString(4),
                routeDate = reader.GetDateTime(5),
                isActive = reader.GetBoolean(6)
            });
        }
        return Ok(new { success = true, data = routes });
    }

    [HttpPost("routes")]
    public async Task<IActionResult> CreateRoute([FromBody] SaveRouteRequest request)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            INSERT INTO dbo.DeliveryRoutes
                (OwnerUserId, ManagerUserId, RouteName, RouteCode, RouteDate, IsActive)
            OUTPUT INSERTED.RouteId
            VALUES
                (@OwnerUserId, @ManagerUserId, @RouteName, @RouteCode, @RouteDate, @IsActive)", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
        command.Parameters.Add("@RouteName", SqlDbType.NVarChar, 100).Value = request.RouteName.Trim();
        command.Parameters.Add("@RouteCode", SqlDbType.NVarChar, 30).Value = (object?)request.RouteCode?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@RouteDate", SqlDbType.Date).Value = request.RouteDate.Date;
        command.Parameters.Add("@IsActive", SqlDbType.Bit).Value = request.IsActive;
        await connection.OpenAsync();
        var routeId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, routeId });
    }

    [HttpGet("routes/{routeId:long}/stops")]
    public async Task<IActionResult> GetRouteStops(long routeId)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT StopId, RouteId, SequenceNo, StopType, TargetUserId,
                   SupplierId, ConsumerId, SupplyId, OrderId, Address,
                   Latitude, Longitude, PlannedLitres, Status, Notes
            FROM dbo.RouteStops
            WHERE RouteId = @RouteId
            ORDER BY SequenceNo", connection);
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        await connection.OpenAsync();

        var stops = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            stops.Add(new
            {
                stopId = reader.GetInt64(0),
                routeId = reader.GetInt64(1),
                sequenceNo = reader.GetInt32(2),
                stopType = reader.GetString(3),
                targetUserId = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4),
                supplierId = reader.IsDBNull(5) ? (long?)null : reader.GetInt64(5),
                consumerId = reader.IsDBNull(6) ? (long?)null : reader.GetInt64(6),
                supplyId = reader.IsDBNull(7) ? (long?)null : reader.GetInt64(7),
                orderId = reader.IsDBNull(8) ? (long?)null : reader.GetInt64(8),
                address = reader.IsDBNull(9) ? null : reader.GetString(9),
                latitude = reader.IsDBNull(10) ? (decimal?)null : reader.GetDecimal(10),
                longitude = reader.IsDBNull(11) ? (decimal?)null : reader.GetDecimal(11),
                plannedLitres = reader.IsDBNull(12) ? (decimal?)null : reader.GetDecimal(12),
                status = reader.GetString(13),
                notes = reader.IsDBNull(14) ? null : reader.GetString(14)
            });
        }
        return Ok(new { success = true, data = stops });
    }

    [HttpPost("routes/{routeId:long}/stops")]
    public async Task<IActionResult> AddRouteStop(long routeId, [FromBody] SaveRouteStopRequest request)
    {
        var stopType = request.StopType.Trim().ToLowerInvariant();
        if (stopType != "collect" && stopType != "supply")
            return BadRequest(new { success = false, message = "Stop type must be collect or supply." });

        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            INSERT INTO dbo.RouteStops
                (RouteId, SequenceNo, StopType, TargetUserId, SupplierId, ConsumerId,
                 SupplyId, OrderId, Address, Latitude, Longitude, PlannedLitres, Notes)
            OUTPUT INSERTED.StopId
            VALUES
                (@RouteId, @SequenceNo, @StopType, @TargetUserId, @SupplierId, @ConsumerId,
                 @SupplyId, @OrderId, @Address, @Latitude, @Longitude, @PlannedLitres, @Notes)", connection);
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        command.Parameters.Add("@SequenceNo", SqlDbType.Int).Value = request.SequenceNo;
        command.Parameters.Add("@StopType", SqlDbType.NVarChar, 20).Value = stopType;
        command.Parameters.Add("@TargetUserId", SqlDbType.BigInt).Value = request.TargetUserId.HasValue ? request.TargetUserId.Value : DBNull.Value;
        command.Parameters.Add("@SupplierId", SqlDbType.BigInt).Value = request.SupplierId.HasValue ? request.SupplierId.Value : DBNull.Value;
        command.Parameters.Add("@ConsumerId", SqlDbType.BigInt).Value = request.ConsumerId.HasValue ? request.ConsumerId.Value : DBNull.Value;
        command.Parameters.Add("@SupplyId", SqlDbType.BigInt).Value = request.SupplyId.HasValue ? request.SupplyId.Value : DBNull.Value;
        command.Parameters.Add("@OrderId", SqlDbType.BigInt).Value = request.OrderId.HasValue ? request.OrderId.Value : DBNull.Value;
        command.Parameters.Add("@Address", SqlDbType.NVarChar, 500).Value = (object?)request.Address?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@Latitude", SqlDbType.Decimal).Value = request.Latitude.HasValue ? request.Latitude.Value : DBNull.Value;
        command.Parameters.Add("@Longitude", SqlDbType.Decimal).Value = request.Longitude.HasValue ? request.Longitude.Value : DBNull.Value;
        command.Parameters.Add("@PlannedLitres", SqlDbType.Decimal).Value = request.PlannedLitres.HasValue ? request.PlannedLitres.Value : DBNull.Value;
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
        await connection.OpenAsync();
        var stopId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, stopId });
    }

    [HttpGet("assignments")]
    public async Task<IActionResult> GetAssignments([FromQuery] long? ownerUserId, [FromQuery] long? managerUserId, [FromQuery] long? workerUserId, [FromQuery] DateTime? date)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT AssignmentId, OwnerUserId, ManagerUserId, WorkerUserId, RouteId,
                   AssignmentDate, WorkType, MilkType, Status, Notes
            FROM dbo.WorkAssignments
            WHERE (@OwnerUserId IS NULL OR OwnerUserId = @OwnerUserId)
              AND (@ManagerUserId IS NULL OR ManagerUserId = @ManagerUserId)
              AND (@WorkerUserId IS NULL OR WorkerUserId = @WorkerUserId)
              AND (@Date IS NULL OR AssignmentDate = @Date)
            ORDER BY AssignmentDate DESC, AssignmentId DESC", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = ownerUserId.HasValue ? ownerUserId.Value : DBNull.Value;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = managerUserId.HasValue ? managerUserId.Value : DBNull.Value;
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = workerUserId.HasValue ? workerUserId.Value : DBNull.Value;
        command.Parameters.Add("@Date", SqlDbType.Date).Value = date.HasValue ? date.Value.Date : DBNull.Value;
        await connection.OpenAsync();

        var assignments = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            assignments.Add(new
            {
                assignmentId = reader.GetInt64(0),
                ownerUserId = reader.GetInt64(1),
                managerUserId = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2),
                workerUserId = reader.GetInt64(3),
                routeId = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4),
                assignmentDate = reader.GetDateTime(5),
                workType = reader.GetString(6),
                milkType = reader.IsDBNull(7) ? null : reader.GetString(7),
                status = reader.GetString(8),
                notes = reader.IsDBNull(9) ? null : reader.GetString(9)
            });
        }
        return Ok(new { success = true, data = assignments });
    }

    [HttpPost("assignments")]
    public async Task<IActionResult> CreateAssignment([FromBody] SaveWorkAssignmentRequest request)
    {
        var workType = request.WorkType.Trim().ToLowerInvariant();
        if (workType != "collect" && workType != "supply" && workType != "both")
            return BadRequest(new { success = false, message = "Work type must be collect, supply, or both." });

        await using var connection = CreateConnection();
        await using var ownership = new SqlCommand(@"
            SELECT COUNT_BIG(*)
            FROM dbo.ManagerWorkers
            WHERE ManagerUserId = @ManagerUserId
              AND WorkerUserId = @WorkerUserId
              AND IsActive = 1", connection);
        ownership.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
        ownership.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
        await connection.OpenAsync();
        if ((long)(await ownership.ExecuteScalarAsync())! == 0)
            return Conflict(new { success = false, message = "This worker is not assigned to the manager." });

        await using var command = new SqlCommand(@"
            INSERT INTO dbo.WorkAssignments
                (OwnerUserId, ManagerUserId, WorkerUserId, RouteId, AssignmentDate,
                 WorkType, MilkType, Status, Notes)
            OUTPUT INSERTED.AssignmentId
            VALUES
                (@OwnerUserId, @ManagerUserId, @WorkerUserId, @RouteId, @AssignmentDate,
                 @WorkType, @MilkType, @Status, @Notes)", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = request.RouteId.HasValue ? request.RouteId.Value : DBNull.Value;
        command.Parameters.Add("@AssignmentDate", SqlDbType.Date).Value = request.AssignmentDate.Date;
        command.Parameters.Add("@WorkType", SqlDbType.NVarChar, 20).Value = workType;
        command.Parameters.Add("@MilkType", SqlDbType.NVarChar, 30).Value = (object?)request.MilkType?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = request.Status.Trim().ToLowerInvariant();
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 1000).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
        var assignmentId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, assignmentId });
    }

    [HttpPut("assignments/{assignmentId:long}/status")]
    public async Task<IActionResult> UpdateAssignmentStatus(long assignmentId, [FromBody] UpdateWorkStatusRequest request)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            UPDATE dbo.WorkAssignments
            SET Status = @Status, Notes = COALESCE(@Notes, Notes), UpdatedAt = SYSUTCDATETIME()
            WHERE AssignmentId = @AssignmentId", connection);
        command.Parameters.Add("@AssignmentId", SqlDbType.BigInt).Value = assignmentId;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = request.Status.Trim().ToLowerInvariant();
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 1000).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
        await connection.OpenAsync();
        var changed = await command.ExecuteNonQueryAsync();
        return changed == 0 ? NotFound(new { success = false, message = "Assignment not found." }) : Ok(new { success = true });
    }

    [HttpPost("locations")]
    public async Task<IActionResult> SaveLocation([FromBody] SaveWorkerLocationRequest request)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            INSERT INTO dbo.WorkerLocations
                (WorkerUserId, AssignmentId, Latitude, Longitude, Accuracy, Heading, Speed)
            OUTPUT INSERTED.LocationId
            VALUES
                (@WorkerUserId, @AssignmentId, @Latitude, @Longitude, @Accuracy, @Heading, @Speed)", connection);
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
        command.Parameters.Add("@AssignmentId", SqlDbType.BigInt).Value = request.AssignmentId.HasValue ? request.AssignmentId.Value : DBNull.Value;
        command.Parameters.Add("@Latitude", SqlDbType.Decimal).Value = request.Latitude;
        command.Parameters.Add("@Longitude", SqlDbType.Decimal).Value = request.Longitude;
        command.Parameters.Add("@Accuracy", SqlDbType.Decimal).Value = request.Accuracy.HasValue ? request.Accuracy.Value : DBNull.Value;
        command.Parameters.Add("@Heading", SqlDbType.Decimal).Value = request.Heading.HasValue ? request.Heading.Value : DBNull.Value;
        command.Parameters.Add("@Speed", SqlDbType.Decimal).Value = request.Speed.HasValue ? request.Speed.Value : DBNull.Value;
        await connection.OpenAsync();
        var locationId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, locationId });
    }

    [HttpGet("locations")]
    public async Task<IActionResult> GetLatestLocations([FromQuery] long? ownerUserId, [FromQuery] long? workerUserId)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            WITH Ranked AS (
                SELECT l.*, ROW_NUMBER() OVER (PARTITION BY l.WorkerUserId ORDER BY l.RecordedAt DESC) AS rn
                FROM dbo.WorkerLocations l
            )
            SELECT r.LocationId, r.WorkerUserId, r.AssignmentId, r.Latitude, r.Longitude,
                   r.Accuracy, r.Heading, r.Speed, r.RecordedAt
            FROM Ranked r
            WHERE r.rn = 1
              AND (@WorkerUserId IS NULL OR r.WorkerUserId = @WorkerUserId)
              AND (@OwnerUserId IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.WorkAssignments wa
                    WHERE wa.WorkerUserId = r.WorkerUserId
                      AND wa.OwnerUserId = @OwnerUserId
              ))
            ORDER BY r.RecordedAt DESC", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = ownerUserId.HasValue ? ownerUserId.Value : DBNull.Value;
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = workerUserId.HasValue ? workerUserId.Value : DBNull.Value;
        await connection.OpenAsync();

        var locations = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            locations.Add(new
            {
                locationId = reader.GetInt64(0),
                workerUserId = reader.GetInt64(1),
                assignmentId = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2),
                latitude = reader.GetDecimal(3),
                longitude = reader.GetDecimal(4),
                accuracy = reader.IsDBNull(5) ? (decimal?)null : reader.GetDecimal(5),
                heading = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6),
                speed = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                recordedAt = reader.GetDateTime(8)
            });
        }
        return Ok(new { success = true, data = locations });
    }
}
