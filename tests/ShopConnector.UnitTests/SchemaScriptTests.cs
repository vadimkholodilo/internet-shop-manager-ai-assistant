using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShopConnector.Persistence;

namespace ShopConnector.UnitTests;

/// <summary>
/// Research R4: the schema the connector applies at start-up (src/ShopConnector/Persistence/Schema/schema.sql) is the
/// one the migrations produce, and the migrations match the model. No database is needed. After adding a migration,
/// regenerate the script: <c>UPDATE_SCHEMA=1 dotnet test tests/ShopConnector.UnitTests --filter SchemaScript</c>.
/// </summary>
public sealed class SchemaScriptTests : UnitTest
{
    private static ConnectorDbContext NewContext() => new DesignTimeDbContextFactory().CreateDbContext([]);

    [Fact]
    public void TheModelHasNoChangesWithoutAMigration()
    {
        using var context = NewContext();

        Assert.False(context.Database.HasPendingModelChanges(),
            "The model changed without a migration: run dotnet ef migrations add <Name> --project src/ShopConnector "
            + "--output-dir Persistence/Migrations, then regenerate the schema script with UPDATE_SCHEMA=1.");
    }

    [Fact]
    public async Task TheCommittedScriptIsTheOneTheMigrationsGenerate()
    {
        using var context = NewContext();
        var generated = context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        if (Environment.GetEnvironmentVariable("UPDATE_SCHEMA") == "1")
        {
            await File.WriteAllTextAsync(Repository.SchemaScript, generated);
            return;
        }

        Assert.True(File.Exists(Repository.SchemaScript), $"{Repository.SchemaScript} is missing; generate it with UPDATE_SCHEMA=1.");
        Assert.True(Normalized(await File.ReadAllTextAsync(Repository.SchemaScript)) == Normalized(generated),
            "schema.sql differs from the script the migrations generate. Regenerate it with UPDATE_SCHEMA=1 and review the diff.");
    }

    private static string Normalized(string script) => script.TrimStart('﻿').ReplaceLineEndings("\n").Trim();
}
