using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using FreshMilk.API.DTOs.Work;
using FreshMilk.API.Models.Notifications;
using FreshMilk.API.Services.Interfaces;

namespace FreshMilk.API.Controllers;

[ApiController]
[Route("api/work")]
public class WorkController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly IAppNotificationsService _notifications;
    private readonly ILogger<WorkController> _logger;

    public WorkController(
        IConfiguration configuration,
        IAppNotificationsService notifications,
        ILogger<WorkController> logger)
    {
        _configuration = configuration;
        _notifications = notifications;
        _logger = logger;
    }

    private SqlConnection CreateConnection()
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing.");
        return new SqlConnection(connectionString);
    }

    private static async Task<bool> CanManageRouteAsync(
        SqlConnection connection,
        long routeId,
        long actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.DeliveryRoutes
                WHERE RouteId = @RouteId
                  AND (
                    (@ActorRole = N'owner' AND OwnerUserId = @ActorUserId)
                    OR (@ActorRole = N'manager' AND ManagerUserId = @ActorUserId)
                  )
            ) THEN 1 ELSE 0 END AS bit)", connection);
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        command.Parameters.Add("@ActorUserId", SqlDbType.BigInt).Value = actorUserId;
        command.Parameters.Add("@ActorRole", SqlDbType.NVarChar, 20).Value =
            actorRole.Trim().ToLowerInvariant();
        return Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<bool> AreActiveUsersWithRoleAsync(
        SqlConnection connection,
        IReadOnlyCollection<long> userIds,
        string role,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0) return true;

        var parameterNames = userIds
            .Select((_, index) => $"@UserId{index}")
            .ToArray();
        await using var command = new SqlCommand($@"
            SELECT COUNT_BIG(*)
            FROM dbo.Users
            WHERE IsActive = 1
              AND LOWER(UserRole) = @Role
              AND UserId IN ({string.Join(", ", parameterNames)})", connection);
        command.Parameters.Add("@Role", SqlDbType.NVarChar, 20).Value = role;
        var index = 0;
        foreach (var userId in userIds)
            command.Parameters.Add(parameterNames[index++], SqlDbType.BigInt).Value = userId;

        return (long)(await command.ExecuteScalarAsync(cancellationToken))! == userIds.Count;
    }

    private async Task NotifyAsync(
        long actorUserId,
        string actorRole,
        long recipientUserId,
        string recipientRole,
        string type,
        string title,
        string body,
        CancellationToken cancellationToken)
    {
        try
        {
            await _notifications.CreateAsync(new CreateAppNotificationRequest
            {
                ToUserId = recipientUserId,
                ToRole = recipientRole,
                NotificationType = type,
                Title = title,
                Body = body
            }, actorUserId, actorRole, cancellationToken);
        }
        catch (SqlException exception)
        {
            _logger.LogError(
                exception,
                "Could not save work notification {NotificationType} for user {RecipientUserId}.",
                type,
                recipientUserId);
        }
    }

    [HttpGet("chat-contacts")]
    public async Task<IActionResult> GetChatContacts(
        [FromQuery] long userId,
        [FromQuery] string role)
    {
        var normalizedRole = role.Trim().ToLowerInvariant();
        if (userId <= 0 ||
            normalizedRole is not ("owner" or "manager" or "worker" or "supplier" or "consumer"))
        {
            return BadRequest(new { success = false, message = "A valid user and role are required." });
        }

        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT UserId, UserCode, FullName, PhoneNumber, ProfileImageUrl,
                   UserRole, IsActive
            FROM dbo.Users
            WHERE IsActive = 1
              AND UserId <> @UserId
              AND LOWER(LTRIM(RTRIM(UserRole))) IN
                    ('owner', 'manager', 'worker', 'supplier', 'consumer')
            ORDER BY FullName", connection);
        command.Parameters.Add("@UserId", SqlDbType.BigInt).Value = userId;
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
            SELECT mw.OwnerUserId, u.UserId, u.UserCode, u.FullName, u.PhoneNumber,
                   u.ProfileImageUrl, u.IsActive, mw.IsActive AS IsAssigned
            FROM dbo.ManagerWorkers mw
            INNER JOIN dbo.Users u ON u.UserId = mw.WorkerUserId
            WHERE mw.ManagerUserId = @ManagerUserId
              AND (@IncludeInactive = 1 OR (mw.IsActive = 1 AND u.IsActive = 1))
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
                ownerUserId = reader.GetInt64(0),
                userId = reader.GetInt64(1),
                userCode = reader.IsDBNull(2) ? null : reader.GetString(2),
                fullName = reader.GetString(3),
                phoneNumber = reader.GetString(4),
                profileImageUrl = reader.IsDBNull(5) ? null : reader.GetString(5),
                isActive = reader.GetBoolean(6),
                isAssigned = reader.GetBoolean(7)
            });
        }
        return Ok(new { success = true, data = workers });
    }

    [HttpPost("manager-workers")]
    public async Task<IActionResult> AssignManagerWorker(
        [FromBody] SaveManagerWorkerRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OwnerUserId <= 0 ||
            request.ManagerUserId <= 0 ||
            request.WorkerUserId <= 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "Select a valid manager and worker."
            });
        }

        await using var connection = CreateConnection();
        await using var validationCommand = new SqlCommand("""
            SELECT CASE WHEN
                EXISTS (
                SELECT 1 FROM dbo.Users
                WHERE UserId = @OwnerUserId
                  AND LOWER(UserRole) = N'owner'
                  AND IsActive = 1
                )
                AND EXISTS (
                SELECT 1 FROM dbo.Users
                WHERE UserId = @ManagerUserId
                  AND LOWER(UserRole) = N'manager'
                  AND IsActive = 1
                )
                AND EXISTS (
                SELECT 1 FROM dbo.Users
                WHERE UserId = @WorkerUserId
                  AND LOWER(UserRole) = N'worker'
                  AND IsActive = 1
                )
                THEN 1 ELSE 0 END;
            """, connection);
        validationCommand.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
        validationCommand.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
        validationCommand.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
        await connection.OpenAsync(cancellationToken);
        var validUsers = Convert.ToInt32(
            await validationCommand.ExecuteScalarAsync(cancellationToken));
        if (validUsers != 1)
        {
            return BadRequest(new
            {
                success = false,
                message = "Owner, manager, and worker must be active accounts."
            });
        }

        await using var command = new SqlCommand("""
            DECLARE @WasAlreadyActive BIT = 0;
            IF EXISTS (
                SELECT 1 FROM dbo.ManagerWorkers
                WHERE OwnerUserId = @OwnerUserId
                  AND ManagerUserId = @ManagerUserId
                  AND WorkerUserId = @WorkerUserId
                  AND IsActive = 1
            )
                SET @WasAlreadyActive = 1;

            UPDATE dbo.ManagerWorkers
            SET IsActive = 1
            WHERE OwnerUserId = @OwnerUserId
              AND ManagerUserId = @ManagerUserId
              AND WorkerUserId = @WorkerUserId;

            IF @@ROWCOUNT = 0
                INSERT INTO dbo.ManagerWorkers
                    (OwnerUserId, ManagerUserId, WorkerUserId, IsActive)
                VALUES
                    (@OwnerUserId, @ManagerUserId, @WorkerUserId, 1);
            SELECT @WasAlreadyActive;
            """, connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
        var wasAlreadyActive = Convert.ToBoolean(
            await command.ExecuteScalarAsync(cancellationToken));
        if (!wasAlreadyActive)
        {
            await NotifyAsync(
                request.OwnerUserId,
                "Owner",
                request.ManagerUserId,
                "Manager",
                "TEAM_WORKER_ASSIGNED",
                "Worker added to your team",
                $"Worker #{request.WorkerUserId} has been assigned to your team.",
                cancellationToken);
            await NotifyAsync(
                request.OwnerUserId,
                "Owner",
                request.WorkerUserId,
                "Worker",
                "TEAM_MANAGER_ASSIGNED",
                "Manager assigned",
                $"You have been assigned to Manager #{request.ManagerUserId}.",
                cancellationToken);
        }
        return Ok(new { success = true, message = "Worker assigned to manager." });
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
        await connection.OpenAsync();
        if (request.ManagerUserId > 0)
        {
            await using var ownership = new SqlCommand("""
                SELECT COUNT_BIG(*)
                FROM dbo.ManagerWorkers
                WHERE OwnerUserId = @OwnerUserId
                  AND ManagerUserId = @ManagerUserId
                  AND IsActive = 1
                """, connection);
            ownership.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
            ownership.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
            if ((long)(await ownership.ExecuteScalarAsync())! == 0)
                return Conflict(new { success = false, message = "Manager is not assigned to this owner." });
        }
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
        var routeId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, routeId });
    }

    [HttpGet("routes/{routeId:long}/stops")]
    public async Task<IActionResult> GetRouteStops(
        long routeId,
        [FromQuery] long actorUserId,
        [FromQuery] string actorRole,
        CancellationToken cancellationToken)
    {
        var normalizedRole = actorRole?.Trim().ToLowerInvariant();
        if (actorUserId <= 0 ||
            normalizedRole is not ("owner" or "manager" or "worker"))
        {
            return BadRequest(new
            {
                success = false,
                message = "A valid user and role are required."
            });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await using var accessCommand = new SqlCommand(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.DeliveryRoutes dr
                WHERE dr.RouteId = @RouteId
                  AND (
                    (@ActorRole = N'owner' AND dr.OwnerUserId = @ActorUserId)
                    OR (@ActorRole = N'manager' AND dr.ManagerUserId = @ActorUserId)
                    OR (@ActorRole = N'worker' AND EXISTS (
                        SELECT 1
                        FROM dbo.WorkAssignments wa
                        WHERE wa.RouteId = dr.RouteId
                          AND wa.WorkerUserId = @ActorUserId
                    ))
                  )
            ) THEN 1 ELSE 0 END AS bit)", connection);
        accessCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        accessCommand.Parameters.Add("@ActorUserId", SqlDbType.BigInt).Value = actorUserId;
        accessCommand.Parameters.Add("@ActorRole", SqlDbType.NVarChar, 20).Value = normalizedRole;
        if (!Convert.ToBoolean(await accessCommand.ExecuteScalarAsync(cancellationToken)))
        {
            return NotFound(new { success = false, message = "Route was not found." });
        }

        await using var command = new SqlCommand(@"
            SELECT StopId, RouteId, SequenceNo, StopType, TargetUserId,
                   SupplierId, ConsumerId, SupplyId, OrderId, Address,
                   Latitude, Longitude, PlannedLitres, Status, Notes,
                   u.FullName, u.PhoneNumber, u.AddressLine1, u.AddressLine2,
                   u.VillageOrTown, u.District, u.State, u.Country, u.Pincode
            FROM dbo.RouteStops rs
            LEFT JOIN dbo.Users u
                ON u.UserId = COALESCE(rs.SupplierId, rs.ConsumerId, rs.TargetUserId)
            WHERE rs.RouteId = @RouteId
            ORDER BY rs.SequenceNo", connection);
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;

        var stops = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var profileAddress = string.Join(", ", Enumerable.Range(17, 7)
                .Where(index => !reader.IsDBNull(index))
                .Select(index => reader.GetString(index).Trim())
                .Where(value => value.Length > 0));
            var routeAddress = reader.IsDBNull(9) ? null : reader.GetString(9);
            var routeAddressIsProfileLine1 =
                !reader.IsDBNull(17) &&
                string.Equals(
                    routeAddress?.Trim(),
                    reader.GetString(17).Trim(),
                    StringComparison.OrdinalIgnoreCase);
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
                address = string.IsNullOrWhiteSpace(routeAddress) || routeAddressIsProfileLine1
                    ? profileAddress
                    : routeAddress,
                latitude = reader.IsDBNull(10) ? (decimal?)null : reader.GetDecimal(10),
                longitude = reader.IsDBNull(11) ? (decimal?)null : reader.GetDecimal(11),
                plannedLitres = reader.IsDBNull(12) ? (decimal?)null : reader.GetDecimal(12),
                status = reader.GetString(13),
                notes = reader.IsDBNull(14) ? null : reader.GetString(14),
                contactName = reader.IsDBNull(15) ? null : reader.GetString(15),
                phoneNumber = reader.IsDBNull(16) ? null : reader.GetString(16)
            });
        }
        return Ok(new { success = true, data = stops });
    }

    [HttpPut("routes/{routeId:long}/stops/{stopId:long}/status")]
    public async Task<IActionResult> UpdateRouteStopStatus(
        long routeId,
        long stopId,
        [FromBody] UpdateRouteStopStatusRequest request,
        [FromQuery] long actorUserId,
        [FromQuery] string actorRole,
        CancellationToken cancellationToken)
    {
        var role = actorRole?.Trim().ToLowerInvariant();
        var requestedStatus = request.Status?.Trim().ToLowerInvariant();
        if (routeId <= 0 || stopId <= 0 || actorUserId <= 0 ||
            role is not ("owner" or "manager" or "worker") ||
            (role == "worker" && requestedStatus != "completed") ||
            ((role == "owner" || role == "manager") &&
             requestedStatus != "verified"))
        {
            return BadRequest(new
            {
                success = false,
                message = "Workers can complete stops; owners and managers can verify completed stops."
            });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        string currentStatus;
        long managerUserId;
        await using (var lookup = new SqlCommand(@"
            SELECT rs.Status, dr.ManagerUserId
            FROM dbo.RouteStops rs
            INNER JOIN dbo.DeliveryRoutes dr ON dr.RouteId = rs.RouteId
            WHERE rs.RouteId = @RouteId
              AND rs.StopId = @StopId
              AND (
                (@ActorRole = N'owner' AND dr.OwnerUserId = @ActorUserId)
                OR (@ActorRole = N'manager' AND dr.ManagerUserId = @ActorUserId)
                OR (@ActorRole = N'worker' AND EXISTS (
                    SELECT 1
                    FROM dbo.WorkAssignments wa
                    WHERE wa.RouteId = rs.RouteId
                      AND wa.WorkerUserId = @ActorUserId
                      AND wa.Status NOT IN (N'completed', N'cancelled')
                ))
              )", connection))
        {
            lookup.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
            lookup.Parameters.Add("@StopId", SqlDbType.BigInt).Value = stopId;
            lookup.Parameters.Add("@ActorUserId", SqlDbType.BigInt).Value = actorUserId;
            lookup.Parameters.Add("@ActorRole", SqlDbType.NVarChar, 20).Value = role;
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return NotFound(new { success = false, message = "Route stop was not found." });

            currentStatus = reader.GetString(0).Trim().ToLowerInvariant();
            managerUserId = reader.GetInt64(1);
        }

        if ((role == "worker" && currentStatus == "completed") ||
            ((role == "owner" || role == "manager") &&
             currentStatus == requestedStatus))
        {
            return Ok(new { success = true, status = currentStatus });
        }

        var validTransition = role == "worker"
            ? currentStatus is "pending" or "arrived"
            : currentStatus == "completed";
        if (!validTransition)
        {
            return Conflict(new
            {
                success = false,
                message = "The stop status changed or is not ready for this action. Refresh and try again."
            });
        }

        await using var update = new SqlCommand(@"
            UPDATE dbo.RouteStops
            SET Status = @Status,
                CompletedAt = CASE
                    WHEN @Status = N'completed' THEN COALESCE(CompletedAt, SYSUTCDATETIME())
                    ELSE CompletedAt
                END
            WHERE RouteId = @RouteId
              AND StopId = @StopId
              AND Status = @CurrentStatus", connection);
        update.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = requestedStatus!;
        update.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        update.Parameters.Add("@StopId", SqlDbType.BigInt).Value = stopId;
        update.Parameters.Add("@CurrentStatus", SqlDbType.NVarChar, 30).Value = currentStatus;
        if (await update.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            return Conflict(new
            {
                success = false,
                message = "The stop status changed. Refresh and try again."
            });
        }

        if (role == "worker")
        {
            await NotifyAsync(
                actorUserId,
                role,
                managerUserId,
                "Manager",
                "WORK_STOP_COMPLETED",
                "Route stop ready for verification",
                $"Worker #{actorUserId} marked route stop #{stopId} complete.",
                cancellationToken);
        }

        return Ok(new { success = true, status = requestedStatus });
    }

    [HttpPost("routes/{routeId:long}/stops")]
    public async Task<IActionResult> AddRouteStop(
        long routeId,
        [FromBody] SaveRouteStopRequest request,
        [FromQuery] long actorUserId,
        [FromQuery] string actorRole,
        CancellationToken cancellationToken)
    {
        var stopType = request.StopType.Trim().ToLowerInvariant();
        if (stopType != "collect" && stopType != "supply")
            return BadRequest(new { success = false, message = "Stop type must be collect or supply." });
        if (routeId <= 0 ||
            actorUserId <= 0 ||
            actorRole.Trim().ToLowerInvariant() is not ("owner" or "manager") ||
            request.SequenceNo <= 0 ||
            (stopType == "collect" && request.SupplierId is not > 0) ||
            (stopType == "supply" && request.ConsumerId is not > 0))
        {
            return BadRequest(new { success = false, message = "Choose a valid route stop and route owner or manager." });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        if (!await CanManageRouteAsync(
                connection, routeId, actorUserId, actorRole, cancellationToken))
        {
            return NotFound(new { success = false, message = "Route was not found." });
        }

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
        var stopId = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        return Ok(new { success = true, stopId });
    }

    [HttpPost("routes/{routeId:long}/stops/bulk")]
    public async Task<IActionResult> AddRouteStops(
        long routeId,
        [FromBody] SaveRouteStopsRequest request,
        [FromQuery] long actorUserId,
        [FromQuery] string actorRole,
        CancellationToken cancellationToken)
    {
        var role = actorRole?.Trim().ToLowerInvariant();
        if (routeId <= 0 || actorUserId <= 0 ||
            role is not ("owner" or "manager") ||
            request.Stops is null || request.Stops.Count == 0 || request.Stops.Count > 100)
        {
            return BadRequest(new
            {
                success = false,
                message = "Select a valid route and between 1 and 100 route stops."
            });
        }

        foreach (var stop in request.Stops)
        {
            var stopType = stop.StopType.Trim().ToLowerInvariant();
            if ((stopType == "collect" && stop.SupplierId is > 0 && stop.ConsumerId is null) ||
                (stopType == "supply" && stop.ConsumerId is > 0 && stop.SupplierId is null))
            {
                continue;
            }

            return BadRequest(new
            {
                success = false,
                message = "Each collect stop needs one supplier; each supply stop needs one consumer."
            });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        if (!await CanManageRouteAsync(
                connection, routeId, actorUserId, role, cancellationToken))
        {
            return NotFound(new { success = false, message = "Route was not found." });
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var sequenceCommand = new SqlCommand(@"
                SELECT ISNULL(MAX(SequenceNo), 0) + 1
                FROM dbo.RouteStops WITH (UPDLOCK, HOLDLOCK)
                WHERE RouteId = @RouteId", connection, (SqlTransaction)transaction);
            sequenceCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
            var nextSequenceNo = Convert.ToInt32(
                await sequenceCommand.ExecuteScalarAsync(cancellationToken));

            var stopIds = new List<long>(request.Stops.Count);
            for (var index = 0; index < request.Stops.Count; index++)
            {
                var stop = request.Stops[index];
                var stopId = await InsertRouteStopAsync(
                    connection,
                    (SqlTransaction)transaction,
                    routeId,
                    nextSequenceNo + index,
                    stop,
                    cancellationToken);
                stopIds.Add(stopId);
            }

            await transaction.CommitAsync(cancellationToken);
            return Ok(new { success = true, data = stopIds, count = stopIds.Count });
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static async Task<long> InsertRouteStopAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        long routeId,
        int sequenceNo,
        SaveRouteStopRequest request,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(@"
            INSERT INTO dbo.RouteStops
                (RouteId, SequenceNo, StopType, TargetUserId, SupplierId, ConsumerId,
                 SupplyId, OrderId, Address, Latitude, Longitude, PlannedLitres, Notes)
            OUTPUT INSERTED.StopId
            VALUES
                (@RouteId, @SequenceNo, @StopType, @TargetUserId, @SupplierId, @ConsumerId,
                 @SupplyId, @OrderId, @Address, @Latitude, @Longitude, @PlannedLitres, @Notes)",
            connection,
            transaction);
        command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId;
        command.Parameters.Add("@SequenceNo", SqlDbType.Int).Value = sequenceNo;
        command.Parameters.Add("@StopType", SqlDbType.NVarChar, 20).Value =
            request.StopType.Trim().ToLowerInvariant();
        command.Parameters.Add("@TargetUserId", SqlDbType.BigInt).Value =
            request.TargetUserId.HasValue ? request.TargetUserId.Value : DBNull.Value;
        command.Parameters.Add("@SupplierId", SqlDbType.BigInt).Value =
            request.SupplierId.HasValue ? request.SupplierId.Value : DBNull.Value;
        command.Parameters.Add("@ConsumerId", SqlDbType.BigInt).Value =
            request.ConsumerId.HasValue ? request.ConsumerId.Value : DBNull.Value;
        command.Parameters.Add("@SupplyId", SqlDbType.BigInt).Value =
            request.SupplyId.HasValue ? request.SupplyId.Value : DBNull.Value;
        command.Parameters.Add("@OrderId", SqlDbType.BigInt).Value =
            request.OrderId.HasValue ? request.OrderId.Value : DBNull.Value;
        command.Parameters.Add("@Address", SqlDbType.NVarChar, 500).Value =
            (object?)request.Address?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@Latitude", SqlDbType.Decimal).Value =
            request.Latitude.HasValue ? request.Latitude.Value : DBNull.Value;
        command.Parameters.Add("@Longitude", SqlDbType.Decimal).Value =
            request.Longitude.HasValue ? request.Longitude.Value : DBNull.Value;
        command.Parameters.Add("@PlannedLitres", SqlDbType.Decimal).Value =
            request.PlannedLitres.HasValue ? request.PlannedLitres.Value : DBNull.Value;
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value =
            (object?)request.Notes?.Trim() ?? DBNull.Value;
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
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
    public async Task<IActionResult> CreateAssignment(
        [FromBody] SaveWorkAssignmentRequest request,
        CancellationToken cancellationToken)
    {
        var workType = request.WorkType.Trim().ToLowerInvariant();
        if (workType != "collect" && workType != "supply" && workType != "both")
            return BadRequest(new { success = false, message = "Work type must be collect, supply, or both." });

        var supplierUserIds = request.SupplierUserIds?.Distinct().ToList() ?? [];
        var consumerUserIds = request.ConsumerUserIds?.Distinct().ToList() ?? [];
        if (supplierUserIds.Any(id => id <= 0) ||
            consumerUserIds.Any(id => id <= 0) ||
            supplierUserIds.Count + consumerUserIds.Count > 100 ||
            (workType == "collect" && consumerUserIds.Count > 0) ||
            (workType == "supply" && supplierUserIds.Count > 0))
        {
            return BadRequest(new
            {
                success = false,
                message = "Choose valid users for this work type and assign no more than 100 route stops."
            });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        if (request.ManagerUserId > 0)
        {
            await using var ownership = new SqlCommand(@"
                SELECT COUNT_BIG(*)
                FROM dbo.ManagerWorkers
                WHERE OwnerUserId = @OwnerUserId
                  AND ManagerUserId = @ManagerUserId
                  AND WorkerUserId = @WorkerUserId
                  AND IsActive = 1", connection);
            ownership.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
            ownership.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
            ownership.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
            if ((long)(await ownership.ExecuteScalarAsync())! == 0)
                return Conflict(new { success = false, message = "This worker is not assigned to the manager." });
        }
        else
        {
            await using var ownership = new SqlCommand(@"
                SELECT COUNT_BIG(*)
                FROM dbo.Users
                WHERE UserId = @WorkerUserId
                  AND LOWER(UserRole) = 'worker'
                  AND IsActive = 1", connection);
            ownership.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
            if ((long)(await ownership.ExecuteScalarAsync())! == 0)
                return Conflict(new { success = false, message = "Select an active worker." });
        }

        var routeStopsToAdd = new List<SaveRouteStopRequest>();
        if (request.RouteId is > 0)
        {
            var routeRole = request.ManagerUserId > 0 ? "manager" : "owner";
            if (!await CanManageRouteAsync(
                    connection, request.RouteId.Value, request.ManagerUserId > 0 ? request.ManagerUserId : request.OwnerUserId,
                    routeRole, cancellationToken))
            {
                return NotFound(new { success = false, message = "Route was not found." });
            }

            if (!await AreActiveUsersWithRoleAsync(
                    connection, supplierUserIds, "supplier", cancellationToken) ||
                !await AreActiveUsersWithRoleAsync(
                    connection, consumerUserIds, "consumer", cancellationToken))
            {
                return Conflict(new
                {
                    success = false,
                    message = "Choose active supplier and consumer accounts."
                });
            }

            var existingSupplierIds = new HashSet<long>();
            var existingConsumerIds = new HashSet<long>();
            await using (var existingStopsCommand = new SqlCommand(@"
                SELECT StopType, SupplierId, ConsumerId, TargetUserId
                FROM dbo.RouteStops
                WHERE RouteId = @RouteId", connection))
            {
                existingStopsCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = request.RouteId.Value;
                await using var reader = await existingStopsCommand.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var targetUserId = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3);
                    if (string.Equals(reader.GetString(0), "collect", StringComparison.OrdinalIgnoreCase))
                    {
                        var supplierId = reader.IsDBNull(1) ? targetUserId : reader.GetInt64(1);
                        if (supplierId is > 0) existingSupplierIds.Add(supplierId.Value);
                    }
                    else
                    {
                        var consumerId = reader.IsDBNull(2) ? targetUserId : reader.GetInt64(2);
                        if (consumerId is > 0) existingConsumerIds.Add(consumerId.Value);
                    }
                }
            }

            var hasSuppliers = existingSupplierIds.Count > 0 || supplierUserIds.Count > 0;
            var hasConsumers = existingConsumerIds.Count > 0 || consumerUserIds.Count > 0;
            if ((workType == "collect" && !hasSuppliers) ||
                (workType == "supply" && !hasConsumers) ||
                (workType == "both" && (!hasSuppliers || !hasConsumers)))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Add at least one supplier for collection and one consumer for supply before assigning this route."
                });
            }

            routeStopsToAdd.AddRange(supplierUserIds
                .Where(id => !existingSupplierIds.Contains(id))
                .Select(id => new SaveRouteStopRequest
                {
                    StopType = "collect",
                    SupplierId = id
                }));
            routeStopsToAdd.AddRange(consumerUserIds
                .Where(id => !existingConsumerIds.Contains(id))
                .Select(id => new SaveRouteStopRequest
                {
                    StopType = "supply",
                    ConsumerId = id
                }));
        }
        else if (supplierUserIds.Count > 0 || consumerUserIds.Count > 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "Select a route before assigning supplier or consumer users."
            });
        }

        long assignmentId;
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                if (request.RouteId is > 0 && routeStopsToAdd.Count > 0)
                {
                    await using var sequenceCommand = new SqlCommand(@"
                        SELECT ISNULL(MAX(SequenceNo), 0) + 1
                        FROM dbo.RouteStops WITH (UPDLOCK, HOLDLOCK)
                        WHERE RouteId = @RouteId", connection, (SqlTransaction)transaction);
                    sequenceCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = request.RouteId.Value;
                    var nextSequenceNo = Convert.ToInt32(
                        await sequenceCommand.ExecuteScalarAsync(cancellationToken));

                    for (var index = 0; index < routeStopsToAdd.Count; index++)
                    {
                        await InsertRouteStopAsync(
                            connection,
                            (SqlTransaction)transaction,
                            request.RouteId.Value,
                            nextSequenceNo + index,
                            routeStopsToAdd[index],
                            cancellationToken);
                    }
                }

                await using var command = new SqlCommand(@"
                    INSERT INTO dbo.WorkAssignments
                        (OwnerUserId, ManagerUserId, WorkerUserId, RouteId, AssignmentDate,
                         WorkType, MilkType, Status, Notes)
                    OUTPUT INSERTED.AssignmentId
                    VALUES
                        (@OwnerUserId, @ManagerUserId, @WorkerUserId, @RouteId, @AssignmentDate,
                         @WorkType, @MilkType, @Status, @Notes)", connection, (SqlTransaction)transaction);
                command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = request.OwnerUserId;
                command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = request.ManagerUserId;
                command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
                command.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = request.RouteId.HasValue ? request.RouteId.Value : DBNull.Value;
                command.Parameters.Add("@AssignmentDate", SqlDbType.Date).Value = request.AssignmentDate.Date;
                command.Parameters.Add("@WorkType", SqlDbType.NVarChar, 20).Value = workType;
                command.Parameters.Add("@MilkType", SqlDbType.NVarChar, 500).Value = (object?)request.MilkType?.Trim() ?? DBNull.Value;
                command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = request.Status.Trim().ToLowerInvariant();
                command.Parameters.Add("@Notes", SqlDbType.NVarChar, 1000).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
                assignmentId = (long)(await command.ExecuteScalarAsync(cancellationToken))!;

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }
        var actorUserId = request.ManagerUserId > 0
            ? request.ManagerUserId
            : request.OwnerUserId;
        var actorRole = request.ManagerUserId > 0 ? "Manager" : "Owner";
        await NotifyAsync(
            actorUserId,
            actorRole,
            request.WorkerUserId,
            "Worker",
            "WORK_ASSIGNED",
            "New work assigned",
            $"{workType.ToUpperInvariant()} work is assigned for {request.AssignmentDate:dd MMM yyyy}.",
            cancellationToken);

        if (request.RouteId is > 0)
        {
            await using var recipientsCommand = new SqlCommand(@"
                SELECT DISTINCT u.UserId, u.UserRole
                FROM dbo.RouteStops AS rs
                INNER JOIN dbo.DeliveryRoutes AS dr ON dr.RouteId = rs.RouteId
                INNER JOIN dbo.Users AS u
                    ON u.UserId = CASE
                        WHEN rs.StopType = N'collect' THEN rs.SupplierId
                        WHEN rs.StopType = N'supply' THEN rs.ConsumerId
                    END
                WHERE rs.RouteId = @RouteId
                  AND dr.IsActive = 1
                  AND u.IsActive = 1
                  AND u.UserId <> @WorkerUserId", connection);
            recipientsCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = request.RouteId.Value;
            recipientsCommand.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = request.WorkerUserId;
            var recipients = new List<(long UserId, string Role)>();
            await using (var recipientsReader = await recipientsCommand.ExecuteReaderAsync(cancellationToken))
            {
                while (await recipientsReader.ReadAsync(cancellationToken))
                    recipients.Add((recipientsReader.GetInt64(0), recipientsReader.GetString(1)));
            }

            foreach (var recipient in recipients)
            {
                var recipientRole = recipient.Role.Trim().ToLowerInvariant() switch
                {
                    "supplier" => "Supplier",
                    "consumer" => "Consumer",
                    _ => null
                };
                if (recipientRole is null) continue;

                await NotifyAsync(
                    actorUserId,
                    actorRole,
                    recipient.UserId,
                    recipientRole,
                    "TRACKING_WORKER_ASSIGNED",
                    "Worker assigned to your route stop",
                    $"Worker #{request.WorkerUserId} is assigned to a route stop. Their location appears while they share it.",
                    cancellationToken);
            }
        }

        return Ok(new { success = true, assignmentId });
    }

    [HttpPut("assignments/{assignmentId:long}/status")]
    public async Task<IActionResult> UpdateAssignmentStatus(
        long assignmentId,
        [FromBody] UpdateWorkStatusRequest request,
        CancellationToken cancellationToken)
    {
        var status = request.Status.Trim().ToLowerInvariant();
        if (status is not ("assigned" or "started" or "completed" or "cancelled"))
        {
            return BadRequest(new { success = false, message = "Choose a valid assignment status." });
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        long workerUserId;
        long? managerUserId;
        long? routeId;
        string previousStatus;
        await using (var lookup = new SqlCommand(@"
            SELECT WorkerUserId, ManagerUserId, Status, RouteId
            FROM dbo.WorkAssignments
            WHERE AssignmentId = @AssignmentId", connection))
        {
            lookup.Parameters.Add("@AssignmentId", SqlDbType.BigInt).Value = assignmentId;
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return NotFound(new { success = false, message = "Assignment not found." });

            workerUserId = reader.GetInt64(0);
            managerUserId = reader.IsDBNull(1) ? null : reader.GetInt64(1);
            previousStatus = reader.GetString(2);
            routeId = reader.IsDBNull(3) ? null : reader.GetInt64(3);
        }

        if (status == "completed" && routeId is > 0)
        {
            await using var stopsCommand = new SqlCommand(@"
                SELECT COUNT(*)
                FROM dbo.RouteStops
                WHERE RouteId = @RouteId
                  AND Status <> N'verified'", connection);
            stopsCommand.Parameters.Add("@RouteId", SqlDbType.BigInt).Value = routeId.Value;
            if (Convert.ToInt32(await stopsCommand.ExecuteScalarAsync(cancellationToken)) > 0)
            {
                return Conflict(new
                {
                    success = false,
                    message = "Every route stop must be completed and manager-verified before completing this assignment."
                });
            }
        }

        await using var command = new SqlCommand(@"
            UPDATE dbo.WorkAssignments
            SET Status = @Status, Notes = COALESCE(@Notes, Notes), UpdatedAt = SYSUTCDATETIME()
            WHERE AssignmentId = @AssignmentId", connection);
        command.Parameters.Add("@AssignmentId", SqlDbType.BigInt).Value = assignmentId;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = status;
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 1000).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        if (changed == 0)
            return NotFound(new { success = false, message = "Assignment not found." });

        if (managerUserId is > 0 &&
            !string.Equals(previousStatus, status, StringComparison.OrdinalIgnoreCase))
        {
            await NotifyAsync(
                workerUserId,
                "Worker",
                managerUserId.Value,
                "Manager",
                "WORK_STATUS_UPDATED",
                "Worker work status updated",
                $"Worker #{workerUserId} marked assignment #{assignmentId} as {status}.",
                cancellationToken);
        }

        return Ok(new { success = true });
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
    public async Task<IActionResult> GetLatestLocations(
        [FromQuery] long? ownerUserId,
        [FromQuery] long? managerUserId,
        [FromQuery] long? workerUserId,
        [FromQuery] long? supplierUserId,
        [FromQuery] long? consumerUserId)
    {
        if (ownerUserId is null && managerUserId is null && workerUserId is null &&
            supplierUserId is null && consumerUserId is null)
        {
            return BadRequest(new
            {
                success = false,
                message = "A user scope is required to retrieve worker locations."
            });
        }

        if (supplierUserId is <= 0 || consumerUserId is <= 0 ||
            (supplierUserId.HasValue && consumerUserId.HasValue))
        {
            return BadRequest(new
            {
                success = false,
                message = "Choose one valid supplier or consumer location scope."
            });
        }

        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            WITH Ranked AS (
                SELECT l.*, ROW_NUMBER() OVER (PARTITION BY l.WorkerUserId ORDER BY l.RecordedAt DESC) AS rn
                FROM dbo.WorkerLocations l
            )
            SELECT r.LocationId, r.WorkerUserId, u.FullName, u.PhoneNumber, r.AssignmentId,
                   r.Latitude, r.Longitude, r.Accuracy, r.Heading, r.Speed, r.RecordedAt
            FROM Ranked r
            INNER JOIN dbo.Users u ON u.UserId = r.WorkerUserId
            WHERE r.rn = 1
              AND (@WorkerUserId IS NULL OR r.WorkerUserId = @WorkerUserId)
              AND (@OwnerUserId IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.WorkAssignments wa
                    WHERE wa.WorkerUserId = r.WorkerUserId
                      AND wa.OwnerUserId = @OwnerUserId
                      AND wa.Status NOT IN (N'completed', N'cancelled')
              ))
              AND (@ManagerUserId IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.WorkAssignments wa
                    WHERE wa.WorkerUserId = r.WorkerUserId
                      AND wa.ManagerUserId = @ManagerUserId
                      AND wa.Status NOT IN (N'completed', N'cancelled')
              ))
              AND (@SupplierUserId IS NULL OR EXISTS (
                    SELECT 1
                    FROM dbo.WorkAssignments wa
                    INNER JOIN dbo.DeliveryRoutes dr ON dr.RouteId = wa.RouteId
                    INNER JOIN dbo.RouteStops rs ON rs.RouteId = dr.RouteId
                    WHERE wa.WorkerUserId = r.WorkerUserId
                      AND wa.Status NOT IN (N'completed', N'cancelled')
                      AND dr.IsActive = 1
                      AND rs.StopType = N'collect'
                      AND rs.SupplierId = @SupplierUserId
              ))
              AND (@ConsumerUserId IS NULL OR EXISTS (
                    SELECT 1
                    FROM dbo.WorkAssignments wa
                    INNER JOIN dbo.DeliveryRoutes dr ON dr.RouteId = wa.RouteId
                    INNER JOIN dbo.RouteStops rs ON rs.RouteId = dr.RouteId
                    WHERE wa.WorkerUserId = r.WorkerUserId
                      AND wa.Status NOT IN (N'completed', N'cancelled')
                      AND dr.IsActive = 1
                      AND rs.StopType = N'supply'
                      AND rs.ConsumerId = @ConsumerUserId
              ))
              AND r.RecordedAt >= DATEADD(MINUTE, -2, SYSUTCDATETIME())
            ORDER BY r.RecordedAt DESC", connection);
        command.Parameters.Add("@OwnerUserId", SqlDbType.BigInt).Value = ownerUserId.HasValue ? ownerUserId.Value : DBNull.Value;
        command.Parameters.Add("@ManagerUserId", SqlDbType.BigInt).Value = managerUserId.HasValue ? managerUserId.Value : DBNull.Value;
        command.Parameters.Add("@WorkerUserId", SqlDbType.BigInt).Value = workerUserId.HasValue ? workerUserId.Value : DBNull.Value;
        command.Parameters.Add("@SupplierUserId", SqlDbType.BigInt).Value = supplierUserId.HasValue ? supplierUserId.Value : DBNull.Value;
        command.Parameters.Add("@ConsumerUserId", SqlDbType.BigInt).Value = consumerUserId.HasValue ? consumerUserId.Value : DBNull.Value;
        await connection.OpenAsync();

        var locations = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            locations.Add(new
            {
                locationId = reader.GetInt64(0),
                workerUserId = reader.GetInt64(1),
                workerName = reader.GetString(2),
                phoneNumber = reader.IsDBNull(3) ? null : reader.GetString(3),
                assignmentId = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4),
                latitude = reader.GetDecimal(5),
                longitude = reader.GetDecimal(6),
                accuracy = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7),
                heading = reader.IsDBNull(8) ? (decimal?)null : reader.GetDecimal(8),
                speed = reader.IsDBNull(9) ? (decimal?)null : reader.GetDecimal(9),
                recordedAt = reader.GetDateTime(10)
            });
        }
        return Ok(new { success = true, data = locations });
    }
}
