using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4;
using TiaOpenness.Shared;
using Matcher = TiaOpenness.Shared.CallJournalPayload.CredentialMatcher;

namespace TiaMcpServer.ModelContextProtocol;

internal sealed class CredentialScope : IDisposable
{
    internal const string PreviewWarning = "Workbench credential not resolved in preview";
    private static readonly AsyncLocal<CredentialScope?> Current = new();
    private readonly CredentialScope? previous;
    private readonly ApprovalOutcome? approval;
    private Matcher? matcher;

    private CredentialScope(ApprovalOutcome? outcome)
    {
        previous = Current.Value;
        approval = outcome;
        Current.Value = this;
    }

    internal static CredentialScope? Enter(ApprovalOutcome? outcome)
        => outcome?.Credentials == null && Current.Value == null ? null : new(outcome);

    public void Dispose()
    {
        approval?.ClearCredentials();
        matcher?.ForgetPlaintext();
        matcher = null;
        Current.Value = previous;
    }

    // Only leaf dispatchers call this. Wrappers pass the reference form down to the approved leaf.
    internal static Error? Resolve(string tool, JsonElement input, bool preview,
        out Dictionary<string, string>? fields, out bool previewed)
    {
        fields = null;
        previewed = false;
        if (!CredentialParameters.AcceptsReferences(tool)) return null;
        var refs = CredentialParameters.ReadReferences(tool, input, "", out var invalid);
        if (invalid != null) return new Error(invalid.Message, new InvalidArgumentDetails(invalid.ParamName!, []));
        if (refs.Length == 0) return null;
        previewed = preview || McpServer.IsReadOnlyApprovalPreview || AuditInvocation.IsReadOnlyPreview;
        var scope = Current.Value;
        var grant = scope?.approval;
        var values = grant?.Credentials;
        if (!previewed)
        {
            if (grant is not { Disabled: false, Reason: null, Delegated: false } || grant.Request.Tool != tool || values == null
                || grant.Request.CredentialReferences is not { } names || values.Count != names.Length
                || names.Any(name => !values.TryGetValue(name, out var value) || value is not { Length: >= 1 and <= 1024 })
                || refs.Any(field => !names.Contains(field.Name, StringComparer.Ordinal)))
                return new Error("Enter every referenced credential in the Workbench approval card.", new ConfirmationRequiredDetails(null));
            scope!.matcher = new Matcher(refs.Select(field => values[field.Name]));
#if TIA_ENGINE_HOST
            TiaMcp.FoundationHost.LateCalls.UseCredentialMatcher(scope.matcher);
#endif
        }
        fields = new(StringComparer.Ordinal);
        foreach (var (pointer, name) in refs)
            fields[pointer.Substring(1)] = previewed ? "" : values![name];
        if (!previewed) grant!.ClearCredentials();
        return null;
    }

    internal static Matcher? CurrentMatcher => Current.Value?.matcher;

    internal static CallToolResult Finish(CallToolResult result, bool previewed = false)
    {
        if (previewed && result.StructuredContent?["meta"]?["warnings"] is JsonArray warnings
            && !warnings.Any(item => (string?)item?["message"] == PreviewWarning))
        {
            warnings.Add(new JsonObject { ["code"] = "NATIVE_WARNING", ["message"] = PreviewWarning, ["details"] = new JsonObject() });
            var blocks = result.Content.ToArray();
            if (blocks.FirstOrDefault() is TextContentBlock first)
            {
                blocks[0] = new TextContentBlock { Text = result.StructuredContent.ToJsonString(), Meta = first.Meta, Annotations = first.Annotations };
                result.Content = blocks;
            }
            else result.Content = [.. blocks, new TextContentBlock { Text = PreviewWarning }];
        }
        return Scrub(result, Current.Value?.matcher);
    }

    internal static CallToolResult Scrub(CallToolResult result, Matcher? matcher)
    {
        if (matcher == null) return result;
        return new CallToolResult
        {
            IsError = result.IsError, StructuredContent = matcher.Scrub(result.StructuredContent), Meta = matcher.Scrub(result.Meta)?.AsObject(),
            Content = result.Content.Select(block => ScrubBlock(block, matcher)).ToArray()
        };
    }

    private static ContentBlock ScrubBlock(ContentBlock block, Matcher matcher)
    {
        if (block is TextContentBlock text) return new TextContentBlock { Text = matcher.ScrubBlock(text.Text),
            Meta = matcher.Scrub(text.Meta)?.AsObject(), Annotations = text.Annotations };
        if (block is not EmbeddedResourceBlock) return block;
        var options = global::ModelContextProtocol.McpJsonUtilities.DefaultOptions;
        var node = JsonSerializer.SerializeToNode(block, options)!.AsObject();
        if (node["resource"] is JsonObject resource && (string?)resource["blob"] is string blob)
        {
            resource.Remove("blob");
            var safe = matcher.Scrub(node)!;
            byte[] bytes = Convert.FromBase64String(blob);
            bool ContainsEcho(Encoding encoding, int offset = 0)
            {
                string decoded = encoding.GetString(bytes, offset, bytes.Length - offset);
                return matcher.ScrubBlock(decoded) != decoded;
            }
            bool echo = matcher.Scrub(blob) != blob || ContainsEcho(Encoding.UTF8)
                || bytes.Length >= 8 && (ContainsEcho(Encoding.Unicode) || ContainsEcho(Encoding.BigEndianUnicode)
                    || ContainsEcho(Encoding.Unicode, 1) || ContainsEcho(Encoding.BigEndianUnicode, 1));
            safe["resource"]!["blob"] = echo ? "" : blob;
            return safe.Deserialize<ContentBlock>(options)!;
        }
        return matcher.Scrub(node)!.Deserialize<ContentBlock>(options)!;
    }
}
