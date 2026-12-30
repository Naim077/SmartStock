using System.Text.RegularExpressions;

namespace AIMS.Web.Ui.Services;

/// <summary>
/// Converts EF Core type/action names into readable audit-log labels.
/// Entity identifiers remain stored in the audit trail; the UI resolves them
/// into names instead of displaying database keys.
/// </summary>
public static class AuditLogDisplayFormatter
{
    public static string EntityLabel(string? entityType)
    {
        if (string.IsNullOrWhiteSpace(entityType))
            return "System activity";

        var name = entityType.Trim();
        if (name.StartsWith("AIMS.Entities.", StringComparison.Ordinal))
            name = name["AIMS.Entities.".Length..];

        if (name.Equals("IdentityUser`1", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("IdentityUser", StringComparison.OrdinalIgnoreCase))
            return "User Account";
        if (name.Equals("IdentityUserRole`1", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("IdentityUserRole", StringComparison.OrdinalIgnoreCase))
            return "User Role Assignment";
        if (name.Equals("IdentityRole`1", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("IdentityRole", StringComparison.OrdinalIgnoreCase))
            return "Security Role";
        if (name.Equals("WarehouseUserAssignment", StringComparison.OrdinalIgnoreCase))
            return "Warehouse Access";
        if (name.Equals("UserProfile", StringComparison.OrdinalIgnoreCase))
            return "User Profile";
        if (name.Equals("AuditLog", StringComparison.OrdinalIgnoreCase))
            return "Audit Log";

        name = Regex.Replace(name, "`[0-9]+$", string.Empty);
        name = Regex.Replace(name, "([a-z0-9])([A-Z])", "$1 $2");
        name = Regex.Replace(name, "([A-Z])([A-Z][a-z])", "$1 $2");
        return name.Trim();
    }

    public static string ActionLabel(string? action, string? entityType)
    {
        var rawAction = action?.Trim() ?? string.Empty;
        var suffix = rawAction.Contains('.')
            ? rawAction[(rawAction.LastIndexOf('.') + 1)..]
            : rawAction;
        var normalizedAction = suffix.ToLowerInvariant();
        var entity = EntityLabel(entityType);

        if (entity.Equals("User Role Assignment", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedAction switch
            {
                "created" or "added" => "User role assigned",
                "deleted" or "removed" => "User role removed",
                "updated" => "User role updated",
                _ => $"User role {HumanizeAction(suffix)}"
            };
        }

        if (entity.Equals("Warehouse Access", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedAction switch
            {
                "created" or "assigned" => "Warehouse access assigned",
                "deleted" or "removed" => "Warehouse access removed",
                "updated" => "Warehouse access updated",
                _ => $"Warehouse access {HumanizeAction(suffix)}"
            };
        }

        return $"{entity} {HumanizeAction(suffix)}".Trim();
    }

    public static Dictionary<string, string> ParseReference(string? reference)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(reference))
            return values;

        foreach (var segment in reference.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = segment.IndexOf('=');
            if (separator <= 0 || separator == segment.Length - 1)
                continue;

            var key = segment[..separator].Trim();
            var value = segment[(separator + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0)
                values[key] = value;
        }

        return values;
    }

    private static string HumanizeAction(string action) =>
        action.ToLowerInvariant() switch
        {
            "created" => "created",
            "updated" => "updated",
            "deleted" => "deleted",
            "view" => "viewed",
            "exportcsv" => "exported to CSV",
            "failed" => "failed",
            "denied" => "denied",
            _ => Regex.Replace(action, "([a-z0-9])([A-Z])", "$1 $2").ToLowerInvariant()
        };
}
