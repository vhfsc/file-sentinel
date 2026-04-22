using FileSentinel.Application.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace FileSentinel.Infrastructure.Data;

public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var currentDirectory = Directory.GetCurrentDirectory();
        var consoleDirectory = Path.Combine(currentDirectory, "..", "FileSentinel.Console");
        var basePath = Directory.Exists(consoleDirectory) ? consoleDirectory : currentDirectory;

        var configuration = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.template.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var storagePath = AppPathResolver.ResolveFromAppBase(
            configuration[$"{StorageOptions.Section}:DatabasePath"] ?? "./data/filesentinel.db");

        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlite($"Data Source={storagePath}");
        return new ApplicationDbContext(optionsBuilder.Options);
    }
}