using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace FreshMilk.API.Controllers;

[ApiController]
[Route("api/payments")]
public sealed class PaymentsController : ControllerBase
{
    private readonly IConfiguration _configuration;

    public PaymentsController(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    private SqlConnection CreateConnection()
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing.");
        return new SqlConnection(connectionString);
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] long? partyUserId, [FromQuery] string? partyType)
    {
        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            SELECT
                u.UserId,
                u.FullName,
                LOWER(u.UserRole) AS PartyType,
                ISNULL(s.TotalLitres, 0) AS TotalLitres,
                ISNULL(s.TotalAmount, 0) AS SupplyAmount,
                ISNULL(o.TotalLitres, 0) AS ConsumerLitres,
                ISNULL(o.TotalAmount, 0) AS ConsumerAmount,
                ISNULL(p.SupplierPaid, 0) AS SupplierPaid,
                ISNULL(p.ConsumerPaid, 0) AS ConsumerPaid,
                ISNULL(p.SupplierRemaining, 0) AS SupplierRemaining,
                ISNULL(p.ConsumerRemaining, 0) AS ConsumerRemaining
            FROM dbo.Users u
            OUTER APPLY (
                SELECT SUM(sa.Litres) TotalLitres, SUM(sa.TotalAmount) TotalAmount
                FROM dbo.Supplies sa
                WHERE sa.SupplierId = u.UserId
            ) s
            OUTER APPLY (
                SELECT SUM(co.Litres) TotalLitres, SUM(co.TotalAmount) TotalAmount
                FROM dbo.ConsumerOrders co
                WHERE co.ConsumerId = u.UserId
            ) o
            OUTER APPLY (
                SELECT
                    SUM(CASE WHEN pa.PartyType = 'supplier' THEN pa.PaidAmount ELSE 0 END) SupplierPaid,
                    SUM(CASE WHEN pa.PartyType = 'consumer' THEN pa.PaidAmount ELSE 0 END) ConsumerPaid,
                    SUM(CASE WHEN pa.PartyType = 'supplier' THEN pa.TotalAmount - pa.PaidAmount ELSE 0 END) SupplierRemaining,
                    SUM(CASE WHEN pa.PartyType = 'consumer' THEN pa.TotalAmount - pa.PaidAmount ELSE 0 END) ConsumerRemaining
                FROM dbo.Payments pa
                WHERE pa.PartyUserId = u.UserId
            ) p
            WHERE u.IsActive = 1
              AND (@PartyUserId IS NULL OR u.UserId = @PartyUserId)
              AND (@PartyType IS NULL OR LOWER(u.UserRole) = @PartyType)
              AND LOWER(u.UserRole) IN ('supplier','consumer')
            ORDER BY u.FullName", connection);
        command.Parameters.Add("@PartyUserId", SqlDbType.BigInt).Value = partyUserId.HasValue ? partyUserId.Value : DBNull.Value;
        command.Parameters.Add("@PartyType", SqlDbType.NVarChar, 20).Value = (object?)partyType?.Trim().ToLowerInvariant() ?? DBNull.Value;
        await connection.OpenAsync();

        var rows = new List<object>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new
            {
                userId = reader.GetInt64(0),
                userName = reader.GetString(1),
                partyType = reader.GetString(2),
                supplyLitres = reader.GetDecimal(3),
                supplyAmount = reader.GetDecimal(4),
                consumerLitres = reader.GetDecimal(5),
                consumerAmount = reader.GetDecimal(6),
                supplierPaid = reader.GetDecimal(7),
                consumerPaid = reader.GetDecimal(8),
                supplierRemaining = reader.GetDecimal(9),
                consumerRemaining = reader.GetDecimal(10)
            });
        }
        return Ok(new { success = true, data = rows });
    }

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] PaymentRecordRequest request)
    {
        var partyType = request.PartyType.Trim().ToLowerInvariant();
        if (partyType != "supplier" && partyType != "consumer")
            return BadRequest(new { success = false, message = "Party type must be supplier or consumer." });

        await using var connection = CreateConnection();
        await using var command = new SqlCommand(@"
            INSERT INTO dbo.Payments
                (PartyType, PartyUserId, SupplyId, OrderId, TotalAmount, PaidAmount,
                 PaymentMode, ReferenceNo, Notes, RecordedByUserId, PaymentDate)
            OUTPUT INSERTED.PaymentId
            VALUES
                (@PartyType, @PartyUserId, @SupplyId, @OrderId, @TotalAmount, @PaidAmount,
                 @PaymentMode, @ReferenceNo, @Notes, @RecordedByUserId, @PaymentDate)", connection);
        command.Parameters.Add("@PartyType", SqlDbType.NVarChar, 20).Value = partyType;
        command.Parameters.Add("@PartyUserId", SqlDbType.BigInt).Value = request.PartyUserId;
        command.Parameters.Add("@SupplyId", SqlDbType.BigInt).Value = request.SupplyId.HasValue ? request.SupplyId.Value : DBNull.Value;
        command.Parameters.Add("@OrderId", SqlDbType.BigInt).Value = request.OrderId.HasValue ? request.OrderId.Value : DBNull.Value;
        command.Parameters.Add("@TotalAmount", SqlDbType.Decimal).Value = request.TotalAmount;
        command.Parameters.Add("@PaidAmount", SqlDbType.Decimal).Value = request.PaidAmount;
        command.Parameters.Add("@PaymentMode", SqlDbType.NVarChar, 30).Value = (object?)request.PaymentMode?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@ReferenceNo", SqlDbType.NVarChar, 100).Value = (object?)request.ReferenceNo?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@Notes", SqlDbType.NVarChar, 500).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
        command.Parameters.Add("@RecordedByUserId", SqlDbType.BigInt).Value = request.RecordedByUserId.HasValue ? request.RecordedByUserId.Value : DBNull.Value;
        command.Parameters.Add("@PaymentDate", SqlDbType.Date).Value = request.PaymentDate?.Date ?? DateTime.Now.Date;
        await connection.OpenAsync();
        var paymentId = (long)(await command.ExecuteScalarAsync())!;
        return Ok(new { success = true, paymentId });
    }
}

public sealed class PaymentRecordRequest
{
    public string PartyType { get; set; } = "supplier";
    public long PartyUserId { get; set; }
    public long? SupplyId { get; set; }
    public long? OrderId { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public string? PaymentMode { get; set; }
    public string? ReferenceNo { get; set; }
    public string? Notes { get; set; }
    public long? RecordedByUserId { get; set; }
    public DateTime? PaymentDate { get; set; }
}
