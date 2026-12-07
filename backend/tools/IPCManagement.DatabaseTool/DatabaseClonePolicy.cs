using System.Text.RegularExpressions;

namespace IPCManagement.DatabaseTool;

public static partial class DatabaseClonePolicy
{
    public const string TemplateDatabase = "ipc_e2e_template";

    public static void ValidateTransition(string sourceDatabase, string targetDatabase)
    {
        if (!AllowedDatabaseName().IsMatch(sourceDatabase) || !AllowedDatabaseName().IsMatch(targetDatabase))
        {
            throw new ArgumentException(
                "Database clone is restricted to ipc_lane1..ipc_lane9 and ipc_e2e_template.");
        }

        var sourceIsTemplate = sourceDatabase == TemplateDatabase;
        var targetIsTemplate = targetDatabase == TemplateDatabase;
        if (sourceIsTemplate == targetIsTemplate)
        {
            throw new ArgumentException(
                "Database clone must run between one IPC lane database and ipc_e2e_template.");
        }
    }

    public static void ValidateSanitizeTarget(string database)
    {
        if (!LaneDatabaseName().IsMatch(database))
        {
            throw new ArgumentException("E2E sanitization is restricted to ipc_lane1..ipc_lane9.");
        }
    }

    public static void ValidateEvidenceTarget(string database)
    {
        if (!AllowedDatabaseName().IsMatch(database))
        {
            throw new ArgumentException(
                "Database evidence is restricted to ipc_lane1..ipc_lane9 and ipc_e2e_template.");
        }
    }

    public static void ValidateRemediationEvidenceTarget(string database)
    {
        if (!string.Equals(database, "ipc_lane9", StringComparison.Ordinal) &&
            !string.Equals(database, "ipcmanagement", StringComparison.Ordinal))
        {
            throw new ArgumentException("Database remediation evidence is restricted to ipc_lane9 and ipcmanagement.");
        }
    }

    public static void ValidateDisposableTestTarget(string database)
    {
        if (!DisposableTestDatabaseName().IsMatch(database))
        {
            throw new ArgumentException(
                "Disposable MySQL test database must match ipc_mrx_test_<hex>.");
        }
    }

    [GeneratedRegex("^ipc_(?:lane[1-9]|e2e_template)$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedDatabaseName();

    [GeneratedRegex("^ipc_lane[1-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex LaneDatabaseName();

    [GeneratedRegex("^ipc_mrx_test_[a-f0-9]{12,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex DisposableTestDatabaseName();
}
