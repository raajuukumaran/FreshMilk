using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace FreshMilk.API.Controllers;

[ApiController]
[Route("api/activity")]
public sealed class ActivityController : ControllerBase
{
    private readonly IConfiguration _configuration;

    public ActivityController(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    private SqlConnection CreateConnection()
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing.");
        return new SqlConnection(connectionString);
    }

    [HttpPost("enter")]
    public async Task<IActionResult> Enter(
        [FromQuery] long userId,
        [FromQuery] string role,
        [FromQuery] string menuName,
        [FromQuery] string? screenName)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            UPDATE dbo.UserMenuActivity
            SET ExitedAt = CONVERT(DATETIME2, SYSDATETIMEOFFSET() AT TIME ZONE 'UTC' AT TIME ZONE 'India Standard Time'),
                DurationSeconds = CASE
                    WHEN EnteredAt IS NULL THEN 0
                    ELSE DATEDIFF(SECOND, EnteredAt,
                        CONVERT(DATETIME2, SYSDATETIMEOFFSET() AT TIME ZONE 'UTC' AT TIME ZONE 'India Standard Time'))
                END
            WHERE UserId = @UserId
              AND ExitedAt IS NULL;

            INSERT INTO dbo.UserMenuActivity
                (UserId, [Role], MenuName, ScreenName, EnteredAt)
            OUTPUT INSERTED.ActivityId
            VALUES
                (@UserId, @Role, @MenuName, @ScreenName,
                 CONVERT(DATETIME2, SYSDATETIMEOFFSET() AT TIME ZONE 'UTC' AT TIME ZONE 'India Standard Time'));", connection);
        command.Parameters.Add("@UserId", SqlDbType.BigInt).Value = userId;
        command.Parameters.Add("@Role", SqlDbType.NVarChar, 20).Value = role.Trim().ToLowerInvariant();
        command.Parameters.Add("@MenuName", SqlDbType.NVarChar, 100).Value = menuName.Trim();
        command.Parameters.Add("@ScreenName", SqlDbType.NVarChar, 100).Value = (object?)screenName?.Trim() ?? DBNull.Value;
        await connection.OpenAsync();
        var activityId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, activityId });
    }

    [HttpPost("exit")]
    public async Task<IActionResult> Exit([FromQuery] long userId)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            DECLARE @Now DATETIME2 = CONVERT(DATETIME2, SYSDATETIMEOFFSET() AT TIME ZONE 'UTC' AT TIME ZONE 'India Standard Time');

            UPDATE dbo.UserMenuActivity
            SET ExitedAt = @Now,
                DurationSeconds = DATEDIFF(SECOND, EnteredAt, @Now)
            WHERE ActivityId = (
                SELECT TOP (1) ActivityId
                FROM dbo.UserMenuActivity
                WHERE UserId = @UserId AND ExitedAt IS NULL
                ORDER BY EnteredAt DESC
            );", connection);
        command.Parameters.Add("@UserId", SqlDbType.BigInt).Value = userId;
        await connection.OpenAsync();
        await command.ExecuteNonQueryAsync();
        return Ok(new { success = true });
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var start = from?.Date ?? DateTime.UtcNow.AddDays(-7).Date;
        var end = (to?.Date ?? DateTime.UtcNow.Date).AddDays(1);

        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT u.UserId, u.FullName, u.UserRole,
                   a.MenuName,
                   COUNT(*) AS VisitCount,
                   SUM(a.DurationSeconds) AS TotalSeconds,
                   MAX(a.ExitedAt) AS LastUsedAt
            FROM dbo.UserMenuActivity a
            INNER JOIN dbo.Users u ON u.UserId = a.UserId
            WHERE a.EnteredAt >= @Start AND a.EnteredAt < @End
            GROUP BY u.UserId, u.FullName, u.UserRole, a.MenuName
            ORDER BY u.FullName, TotalSeconds DESC", connection);
        command.Parameters.Add("@Start", SqlDbType.DateTime2).Value = start;
        command.Parameters.Add("@End", SqlDbType.DateTime2).Value = end;
        await connection.OpenAsync();

        var rows = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new
            {
                userId = reader.GetInt64(0),
                userName = reader.GetString(1),
                role = reader.GetString(2),
                menuName = reader.GetString(3),
                visitCount = reader.GetInt32(4),
                totalSeconds = reader.GetInt32(5),
                lastUsedAt = reader.IsDBNull(6) ? (DateTime?)null : reader.GetDateTime(6)
            });
        }
        return Ok(new { success = true, data = rows });
    }
}
