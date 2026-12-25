using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Data;

// PostgreSQL has its own migrations in Migrations/Postgres, next to the SQL Server ones.
public class PostgresAppDbContext : AppDbContext
{
    public PostgresAppDbContext(DbContextOptions<PostgresAppDbContext> options) : base(options) { }
}
