using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ledger.Api.Data;

public static class DbErrors
{
    /// <summary>
    /// True when a unique index refused the save. Letting the index decide is
    /// safer than checking first ("does this exist?"), because two requests at
    /// the same moment can both pass a check.
    /// </summary>
    public static bool IsUniqueViolation(this DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
