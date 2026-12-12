using System.ComponentModel.DataAnnotations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace PaymentWebhooks.Data;

// [S3 on-screen start]
[Index(nameof(EventId), IsUnique = true)]
public sealed class ProcessedEvent
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string EventId { get; set; }

    public DateTimeOffset ProcessedAt { get; set; }
}

public static class DuplicateKey
{
    /// <summary>2601 = unique index, 2627 = unique constraint. Any other SQL error is a real failure.</summary>
    public static bool IsDuplicateKey(this DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };
}
// [S3 on-screen end]
