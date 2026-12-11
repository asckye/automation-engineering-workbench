namespace TiaMcp.Adapters.Contracts;

#if TIA_PLCSIM_COMPONENT
internal static class PlcSimInstanceName
#else
public static class PlcSimInstanceName
#endif
{
    public static string? Problem(string? name)
    {
        string value = (name ?? "").Trim();
        if (value.Length == 0) return "instanceName is empty.";
        // Use the same characters on every OS, including the offline test host.
        return value.Length > 64 || value.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0' }) >= 0
            ? "instanceName must be 1..64 characters without path separators or wildcard characters." : null;
    }
}
