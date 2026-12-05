using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Adapters.Contracts;

public static class PlcTagTableDeletionText
{
    public static string Constants(int user, int system)
    {
        string Count(int count, string kind) => $"{count} {kind} constant{(count == 1 ? "" : "s")}";
        return Count(user, "user") + " and " + Count(system, "system");
    }

    public static string CountsWarning(IReadOnlyCollection<string>? unavailableFields, out bool countsAreLowerBounds)
    {
        countsAreLowerBounds = unavailableFields?.Any(field => field is "tags" or "userConstants" or "systemConstants") == true;
        if (unavailableFields == null || unavailableFields.Count == 0) return "Some fields could not be read.";
        string warning = $"Some fields could not be read ({string.Join(", ", unavailableFields)}).";
        return countsAreLowerBounds ? warning + " The counts shown are lower bounds." : warning;
    }
}
