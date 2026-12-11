using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SensitiveNames = TiaMcp.Core.Security.SensitiveNames;

namespace TiaOpenness.Gui.Services;

/// <summary>Display and clipboard share the producer privacy boundary.</summary>
public static class FeatureJson
{
    public static string Redact(string json) => TiaOpenness.Shared.CallJournalPayload.Redact(json);

    internal static JsonNode? ApprovalParameters(string json) => ApprovalParameters(json, out _);

    // masked counts the values this screen hides in addition to those the host already masked. A card that carries the
    // host's numeric "$masked" marker is an online-write card the host checked: the host alone decides what it masks, and
    // the approver sees every value the host shows. Other cards, generation plans with online steps included, keep the
    // screen masking.
    internal static JsonNode? ApprovalParameters(string json, out int masked)
    {
        masked = 0;
        try
        {
            var node = JsonNode.Parse(json);
            if (!(node is JsonObject card && card["$masked"] is JsonValue marker && marker.TryGetValue<int>(out _)))
                masked = MaskCredentials(node);
            return node;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Malformed or duplicate fields cannot be displayed safely.
            return null;
        }
    }

    private static int MaskCredentials(JsonNode? node)
    {
        int masked = 0;
        if (node is JsonArray items)
            foreach (var item in items) masked += MaskCredentials(item);
        if (node is not JsonObject fields) return masked;
        foreach (var field in fields.ToArray())
        {
            if (!IsCredential(field.Key)) masked += MaskCredentials(field.Value);
            else
            {
                // A value the host already masked (the bullet, or "Bearer" and the bullet) is counted by the host.
                if (!(field.Value is JsonValue value && value.TryGetValue<string>(out var text)
                    && text.Contains(SensitiveNames.Bullet, StringComparison.Ordinal))) masked++;
                fields[field.Key] = SensitiveNames.Bullet;
            }
        }
        return masked;
    }

    private static bool IsCredential(string name)
    {
        string normalized = SensitiveNames.WithoutSeparatorsLower(name);
        if (DeclaredCredential(normalized) || normalized == SensitiveNames.SecretKeyAbbreviation
            || normalized.Contains(SensitiveNames.PasswordAbbreviation, StringComparison.Ordinal)) return true;
        if (name.Length == 0 || !char.IsAsciiLetterLower(name[0]) || !name.All(char.IsAsciiLetterOrDigit)) return false;

        bool endsInKey = name.EndsWith("Key", StringComparison.Ordinal) || name.EndsWith("Keys", StringComparison.Ordinal);
        for (int i = name.Length - 1; i > 0; i--)
        {
            if (!char.IsAsciiLetterUpper(name[i])) continue;
            var suffix = normalized.AsSpan(i);
            if (!endsInKey) return DeclaredCredential(suffix);
            // A key suffix needs a credential qualifier such as Api, Access or Private.
            if (suffix is not ("key" or "keys") && DeclaredCredential(suffix)) return true;
        }
        return false;
    }

    private static readonly string[] CredentialFields = TiaOpenness.Shared.CredentialParameters.Names.Select(field => field.ToLowerInvariant()).ToArray();

    private static bool DeclaredCredential(ReadOnlySpan<char> name)
    {
        foreach (string field in CredentialFields)
            if (name.SequenceEqual(field)) return true;
        foreach (string field in SensitiveNames.ApprovalParameterNames)
            if (name.SequenceEqual(field)) return true;
        return false;
    }
}
