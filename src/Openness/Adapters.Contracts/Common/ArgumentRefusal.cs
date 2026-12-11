using System;

namespace TiaMcp.Adapters.Contracts;

#if TIA_STANDALONE_VERSION_CATALOG
internal static class ArgumentRefusal
#else
public static class ArgumentRefusal
#endif
{
    private const string ReplyTextKey = "argumentRefusalText";

    // These validators historically published only the reason. Keep newly attached field metadata out of that text.
    public static ArgumentException WithParameter(string reason, string? parameter)
        => new ArgumentException(WithoutParameterSuffix(reason, parameter), parameter) { Data = { [ReplyTextKey] = reason } };

    internal static string? StoredMessage(Exception error) => error is ArgumentException ? error.Data[ReplyTextKey] as string : null;

    public static string Message(Exception error) => StoredMessage(error) ?? error.Message;

    public static string WithoutParameterSuffix(string message, string? parameter)
    {
        if (string.IsNullOrEmpty(parameter)) return message;
        string modern = " (Parameter '" + parameter + "')";
        string framework = "\r\nParameter name: " + parameter;
        if (message.EndsWith(modern, StringComparison.Ordinal)) return message.Substring(0, message.Length - modern.Length);
        if (message.EndsWith(framework, StringComparison.Ordinal)) return message.Substring(0, message.Length - framework.Length);
        string localized = new ArgumentException("", parameter).Message;
        return localized.Length > 0 && message.EndsWith(localized, StringComparison.Ordinal)
            ? message.Substring(0, message.Length - localized.Length) : message;
    }
}
