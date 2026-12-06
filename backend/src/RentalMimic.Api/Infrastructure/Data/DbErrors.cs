using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace RentalMimic.Api.Infrastructure.Data;

public static class DbErrors
{
    /// <summary>
    /// A save broke a unique index. Endpoints check for duplicates first and give a field error;
    /// this catches the same duplicate when two requests race past that check.
    /// </summary>
    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}
