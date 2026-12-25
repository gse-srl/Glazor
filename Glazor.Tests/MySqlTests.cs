using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Glazor.Tests;

/// <summary>MySQL puts nulls first going up, as SQL Server does; its default collation ignores case and accents.</summary>
public class MySqlTests : DatabaseTests
{
    protected override string ServerVariable => "GLAZOR_MYSQL";

    protected override bool NullsLast => false;

    protected override bool StoresNaN => false;

    protected override string PagesByOffset => "Float";

    protected override string ConnectionString(string server, string database) =>
        new MySqlConnectionStringBuilder(server) { Database = database }.ConnectionString;

    protected override void Use(DbContextOptionsBuilder<TypesDb> builder, string connectionString) =>
        builder.UseMySql(connectionString, new MySqlServerVersion(new Version(9, 7, 0)));

    protected override void Configure(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<TypesRow>();
        row.Property(r => r.CText).UseCollation("utf8mb4_0900_bin");
        row.Property(r => r.IcuText).UseCollation("utf8mb4_0900_as_cs");
        row.Property(r => r.NoCaseText).UseCollation("utf8mb4_0900_as_ci");
        row.Property(r => r.FixedText).HasColumnType("char(12)").UseCollation("utf8mb4_0900_ai_ci");
    }
}
