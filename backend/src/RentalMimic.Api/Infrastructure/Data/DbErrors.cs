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

    /// <summary>
    /// A save broke a foreign key, such as deleting a row that another row started to use after
    /// the endpoint checked that nothing did.
    /// </summary>
    public static bool IsForeignKeyViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 547 };
}
