using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TeknikServis.Core.Data;

namespace TeknikServis.Infrastructure.Data;

/// <summary>İşlem başına yeni DbContext üretir (masaüstünde uzun ömürlü bağlam tutulmaz).</summary>
public sealed class AppDbFactory : IAppDbFactory
{
    private readonly DbContextOptions<AppDbContext> _options;

    public AppDbFactory(string databasePath, params IInterceptor[] interceptors)
    {
        DatabasePath = databasePath;
        ConnectionString = BuildConnectionString(databasePath);
        var b = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(ConnectionString, o => o.CommandTimeout(60))
            .EnableDetailedErrors(false)
            .EnableSensitiveDataLogging(false);
        if (interceptors.Length > 0) b.AddInterceptors(interceptors);
        _options = b.Options;
    }

    public string DatabasePath { get; }
    public string ConnectionString { get; }

    public static string BuildConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true,
        Pooling = true,
        DefaultTimeout = 30,
    }.ToString();

    public AppDbContext CreateContext() => new(_options);

    public IAppDb Create() => CreateContext();
}

/// <summary>dotnet-ef aracı için tasarım zamanı fabrikası (migration üretimi).</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "teknikservis-design.sqlite3");
        return new AppDbFactory(path).CreateContext();
    }
}
