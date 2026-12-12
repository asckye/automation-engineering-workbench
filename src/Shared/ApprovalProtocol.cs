#if !TIA_GENERATION_PLANNER
extern alias PlcRendering;
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TiaMcp.Core.Security;
#if TIA_APPROVAL_PRIVATE_JOURNAL
using ApprovalDisplayPayload = TiaOpenness.Shared.ApprovalJournalPayload;
#else
using ApprovalDisplayPayload = TiaOpenness.Shared.CallJournalPayload;
#endif

namespace TiaOpenness.Shared
{
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed class PendingApproval
    {
        public int Version { get; set; } = 1;
        public string Kind { get; set; } = "request";
        public string? Outcome { get; set; }
        public string RequestId { get; set; } = "";
        public string Host { get; set; } = "";
        public string ReleaseKey { get; set; } = "";
        public string Tool { get; set; } = "";
        public string Risk { get; set; } = "write";
        public string RiskAction { get; set; } = "execute";
        public bool OverwritesExisting { get; set; }
        public string PlanHash { get; set; } = "";
        public string ArgumentDigest { get; set; } = "";
        public string ProjectIdentity { get; set; } = "{}";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string[]? CredentialReferences { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string[]? CredentialTransportFlags { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? CredentialPrecheckMessage { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? CredentialTargetId { get; set; }
        public string ParametersJson { get; set; } = "{}";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? PlanJson { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        internal string InvocationArgumentsDigest { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore]
        internal JsonObject? BatchPlan { get; set; }
        public ApprovalAction[] Operations { get; set; } = Array.Empty<ApprovalAction>();
        public int TimeoutSeconds { get; set; } = 120;
        public DateTimeOffset Deadline { get; set; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Actor { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? OperatorCallId { get; set; }
        internal string EffectiveActor => Version == 1 ? ActorScope.Mcp : Actor!;

        internal static PendingApproval Create(string host, string release, string tool, string arguments,
            string? identity, int seconds, string? requestId = null)
        {
            var original = JsonNode.Parse(arguments)!.AsObject();
            var references = References(tool, original);
            var transportFlags = references.Length == 0 ? Array.Empty<string>()
                : new[] { "ignoreCertificateErrors", "allowNonTlsLogin", "trustDeviceCertificate" }.Where(key => Flag(original, key)).ToArray();
            var outputs = ApprovalOutputTargets.Normalize(tool, original);
            var args = ReviewArguments(tool, original);
            var target = JsonNode.Parse(identity ?? "{}")!.AsObject();
            foreach (string key in new[] { "expectedProjectFile", "projectFile", "projectPath", "projectName", "processId", "processStartUtc", "workspaceRoot"
                })
                if (original[key] != null) target["requested:" + key] = original[key]!.DeepClone();
            string digest = Hash(Canonical(new JsonObject { ["releaseKey"] = release, ["tool"] = tool,
                ["identity"] = DigestArguments(target), ["arguments"] = args.DeepClone() }));
            string? plan = args["expectedPlanHash"] is JsonValue value && value.TryGetValue<string>(out var hash) && IsHash(hash) ? hash : null;
            var display = Card(tool, original, references, outputs);
            if (Encoding.UTF8.GetByteCount(display.ToJsonString()) > DisplayBytes)
                throw new ArgumentException("Filesystem targets exceed the approval display limit.", nameof(arguments));
            bool TargetField(string key) => IsTargetField(tool, key, references, outputs);
            var objects = display.Where(p => TargetField(p.Key));
            string? credentialTargetId = null;
            if (references.Length != 0)
            {
                // Match exact identities, even when the human-readable display elides a long value.
                var fields = new JsonObject(original.Where(p => TargetField(p.Key) || p.Key is "action" or "accessLevel")
                    .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
                foreach (string flag in transportFlags) fields[flag] = true;
                credentialTargetId = Hash(Canonical(new JsonObject { ["tool"] = tool, ["release"] = release, ["identity"] = target.DeepClone(),
                    ["destination"] = DigestArguments(fields) }));
                objects = objects.OrderBy(p => p.Key, StringComparer.Ordinal);
            }
            string summary = string.Join(" · ", objects.Select(p => p.Key + "=" + p.Value?.ToJsonString().Replace("(U\\u002B", "(U+")));
            string risk = ClassifyRisk(tool, original);
            return new PendingApproval { RequestId = requestId ?? Guid.NewGuid().ToString("N"), Host = host, ReleaseKey = release,
                Tool = tool, Risk = risk, RiskAction = risk == "write" ? "execute" : Deletes(tool, original) ? "delete" : "online",
                OverwritesExisting = Flag(original, "overwrite"), PlanHash = plan ?? digest, ArgumentDigest = digest, ProjectIdentity =
                    Display(target, "identity").ToJsonString(),
                CredentialReferences = references.Length == 0 ? null : references,
                CredentialTransportFlags = transportFlags.Length == 0 ? null : transportFlags,
                CredentialTargetId = credentialTargetId, ParametersJson = display.ToJsonString(), TimeoutSeconds = seconds,
                BatchPlan = original["batchPlan"]?.DeepClone() as JsonObject,
                InvocationArgumentsDigest = Hash(Canonical(args)),
                Version = ActorScope.Actor == ActorScope.Workbench ? 2 : 1,
                Actor = ActorScope.Actor == ActorScope.Workbench ? ActorScope.Workbench : null,

                OperatorCallId = ActorScope.Actor == ActorScope.Workbench ? ActorScope.OperatorCallId : null,
                Deadline = DateTimeOffset.UtcNow.AddSeconds(seconds),
                Operations = outputs.Length == 0 || references.Length != 0
                    ? new[] { new ApprovalAction { Tool = tool, Action = display["action"]?.ToString() ?? tool, Target = summary } }
                    : outputs.Select(output => new ApprovalAction { Tool = tool, Action = display["action"]?.ToString() ?? tool,
                        Target = output.Value }).ToArray() };
        }
        internal bool WarnAboutCredentialPrecheck(JsonObject arguments, JsonNode? result)
        {
            if (CredentialReferences is not { Length: > 0 } || result?["error"] is not JsonObject error) return false;
            var details = error["details"];
            switch ((string?)error["code"])
            {
                case "AUTHENTICATION_REQUIRED":
                case "NATIVE_OPERATION_FAILED":
                    break;
                case "ACCESS_DENIED":
                    string? operation = (string?)details?["operation"];
                    if (operation != "safety-offline-login"
                        && !string.Equals(operation?.Replace("-", ""), Tool, StringComparison.OrdinalIgnoreCase)) return false;
                    break;
                case "INVALID_ARGUMENT":
                case "PRECONDITION_FAILED":
                    // Only the fields replaced by an empty password can explain this validation failure.
                    var references = CredentialParameters.References(Tool, JsonSerializer.SerializeToElement(arguments));
                    if (!CredentialParameters.OnlyReferencedFields(details, references.Select(reference => reference.Pointer))) return false;
                    break;
                default:
                    return false;
            }
            string message = (string?)error["message"] ?? "The preview did not establish success.";
            if ((string?)details?["nativeMessage"] is { Length: > 0 } diagnostic && diagnostic != message)
                message += " " + diagnostic;
            CredentialPrecheckMessage = ApprovalDisplayPayload.ApprovalWarning(arguments, message);
            return true;
        }
        // This is host policy, independent of MCP destructiveHint (which also covers ordinary overwrites).
        internal static string ClassifyRisk(string tool, JsonObject arguments)
        {
#if TIA_GENERATION_PLANNER
            var operation = TiaMcpServer.ModelContextProtocol.ToolTaxonomy.OperationOf(tool, null).Operation;
#else
            var operation = PlcRendering::TiaMcpServer.ModelContextProtocol.ToolTaxonomy.OperationOf(tool, null).Operation;
#endif
            return operation == "ONLINE-WRITE" || Deletes(tool, arguments)
                ? "destructive" : "write";
        }
        internal static bool Deletes(string tool, JsonObject arguments) => tool.StartsWith("Delete", StringComparison.OrdinalIgnoreCase)
            || tool == "ManageTechnologyObject" && arguments["action"] is JsonValue action && action.TryGetValue<string>(out var name) && name == "delete"
            || Flag(arguments, "confirmDelete") || Flag(arguments, "deleteAtTarget");
        internal static bool Flag(JsonObject arguments, string name) => arguments.Any(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)
            && p.Value is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled);
        internal static bool HasCompilePassword(string tool, JsonObject args)
            => tool is "CompilePlcSoftware" or "CompilePlcDiagnostics" && args["password"] is JsonValue password
                && password.TryGetValue<string>(out var text) && !string.IsNullOrEmpty(text);

        internal static JsonObject DigestArguments(JsonObject original) => ApprovalDisplayPayload.ProtectApprovalArguments(original);

        internal static JsonObject ReviewArguments(string tool, JsonObject original)
        {
            var args = DigestArguments(original);
            foreach (var output in ApprovalOutputTargets.Normalize(tool, original)) args[output.Key] = output.Value;
            return args;
        }
        internal const string OnlineWriteItemsMessage
            = "An approved online write shows every item; at most 128 items per call — split the call.";
        internal const string OnlineWriteDepthMessage
            = "An approved online write shows every item; values nest at most 16 levels — flatten the value or split the call.";
        internal const string OnlineWriteKeyMessage
            = "An approved online write shows every item; names are at most 128 characters — shorten the name.";
        internal const string OnlineWriteSizeMessage
            = "An approved online write shows every item; the approval card is at most 64 KB — split the call or shorten values.";
        internal const string OnlineWriteUnavailableMessage
            = "An approved online write shows every item; these arguments cannot be shown on the approval card — correct the arguments.";
        internal const string OnlineWriteSecretTextMessage
            = "An approved online write shows every item; a value contains text equal to a secret parameter and cannot be shown "
                + "— change the value or the secret.";
        internal const string OnlineWriteMaskedNameMessage
            = "An approved online write shows every value in full; a value under a name that reads like a credential would be masked on "
                + "the card — rename the field, or pass the credential in the tool's credential parameter where the tool has one.";
        internal const string OnlineWriteLongValueMessage
            = "An approved online write shows every value in full; a value longer than 4096 characters, or under a name ending in content, "
                + "text or base64, cannot be shown — shorten the value or split the call.";
        private const int DisplayItems = 128, DisplayDepth = 16, DisplayKeyLength = 128, DisplayBytes = 64 * 1024;
        private const string TruncatedKey = "$truncated", MaskedKey = "$masked";

        private static bool IsOnlineWrite(string tool)
#if TIA_GENERATION_PLANNER
            => TiaMcpServer.ModelContextProtocol.ToolTaxonomy.OperationOf(tool, null).Operation == "ONLINE-WRITE";
#else
            => PlcRendering::TiaMcpServer.ModelContextProtocol.ToolTaxonomy.OperationOf(tool, null).Operation == "ONLINE-WRITE";
#endif

        // An online-write card shows the value written under a "name" or "key" record whatever the name reads like; only credential
        // parameters and free-text secrets are masked there. Other cards also mask the value of a record named like a credential.
        private static bool NamedValues(string tool) => !IsOnlineWrite(tool);

        // The card shows such a string only as its byte length and sha256: long values and values under content, text or base64 names.
        private static bool SummarisedOnCard(string key, string text)
            => key.EndsWith("content", StringComparison.OrdinalIgnoreCase) || key.EndsWith("text", StringComparison.OrdinalIgnoreCase)
                || key.Equals("base64", StringComparison.OrdinalIgnoreCase) || text.Length > 4096;

        private static string[] References(string tool, JsonObject original)
            => CredentialParameters.References(tool, JsonSerializer.SerializeToElement(original)).Select(field => field.Name)
                .Distinct(StringComparer.Ordinal).ToArray();

        private static bool IsTargetField(string tool, string key, string[] references, KeyValuePair<string, string>[] outputs)
            => key.EndsWith("Path", StringComparison.Ordinal) || key.EndsWith("Name", StringComparison.Ordinal)
                || key.EndsWith("Directory", StringComparison.Ordinal) || key.EndsWith("Dir", StringComparison.Ordinal)
                || key is "dir" or "directory" or "plc" or "target" || tool == "DownloadPlc" && key == "targetIpAddress"
                || tool == "WriteUnifiedRuntimeTags" && key == "writes"
                || references.Length != 0 && outputs.Any(output => output.Key == key)
                || references.Length != 0 && key is "path" or "projectFile" or "expectedProjectFile" or "host" or "ipAddress" or "targetIpAddress"
                    or "hostUrl" or "loginUrl" or "rhTarget" or "pgPcInterface" or "driveObjectIndex" or "driveObjectNumber" or "runtimeGroup"
                    or "applicationId" or "instance" or "group" or "role" or "username" or "name" or "family" or "scope" or "unitKind" or "kind"
                    or "typeIdentifier" or "openMode" or "certificateId" or "assignment" or "userType" or "umacUserType";

        // The card Create queues: the display, its full output paths and the masked-value count, within the size limit when possible.
        private static JsonObject Card(string tool, JsonObject original, string[] references, KeyValuePair<string, string>[] outputs)
        {
            bool TargetField(string key) => IsTargetField(tool, key, references, outputs);
            var display = Display(original, tool, references.Length == 0 ? null : TargetField);
            foreach (var output in outputs) display[output.Key] = ApprovalDisplayPayload.DisplayText(output.Value);
            // Masked values get no hash: a short secret's hash is guessable. Every online-write card states how many values it
            // hides; the marker also tells the Workbench that the host alone decides what this card masks.
            if (IsOnlineWrite(tool) && SanitizedArguments(original, namedValues: false) is { } sanitized)
                display[MaskedKey] = MaskedValues(tool, original, sanitized).Credentials;
            if (Encoding.UTF8.GetByteCount(display.ToJsonString()) > DisplayBytes)
            {
                display = references.Length == 0 ? new JsonObject()
                    : new JsonObject(display.Where(p => TargetField(p.Key)).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
                display["displayTruncated"] = true;
                if (SanitizedArguments(original, NamedValues(tool)) is { } shown) display["sha256"] = Hash(Canonical(shown));
                foreach (var output in outputs) display[output.Key] = ApprovalDisplayPayload.DisplayText(output.Value);
            }
            return display;
        }

        // Online-write cards only. Compares each value with its sanitised form. A changed value that now shows the mask was hidden:
        // counted when it is one of the tool's declared credential parameters, otherwise reported by its top-level parameter.
        // NameMasked says the reported value was masked because its own or an enclosing field name reads like a credential;
        // SecretText says it was masked because it contains the text of a masked credential parameter. Reformatted embedded JSON
        // shows no mask.
        private static (int Credentials, string? Unseen, bool NameMasked, bool SecretText) MaskedValues(string tool, JsonObject original,
            JsonObject sanitized)
        {
            var leaves = new List<(JsonNode? Before, bool Credential, bool ByName, string Parameter)>();
            void Walk(JsonNode? before, JsonNode? after, bool credential, bool byName, bool argumentObject, string parameter)
            {
                if (before is JsonObject fields && after is JsonObject shownFields)
                {
                    foreach (var pair in fields)
                        Walk(pair.Value, shownFields[pair.Key], credential,
                            byName || ApprovalDisplayPayload.ApprovalCredentialField(fields, pair.Key, argumentObject, namedValues: false),
                            pair.Key.Equals("arguments", StringComparison.OrdinalIgnoreCase), parameter);
                    return;
                }
                if (before is JsonArray items && after is JsonArray shownItems && items.Count == shownItems.Count)
                {
                    for (int i = 0; i < items.Count; i++) Walk(items[i], shownItems[i], credential, byName, false, parameter);
                    return;
                }
                if (JsonNode.DeepEquals(before, after)) return;
                if (after is JsonValue value && value.TryGetValue<string>(out var text)
                    && text.IndexOf(ApprovalDisplayPayload.Hidden, StringComparison.Ordinal) >= 0)
                    leaves.Add((before, credential, byName, parameter));
            }
            foreach (var pair in original)
                Walk(pair.Value, sanitized[pair.Key], CredentialParameters.IsCredential(tool, pair.Key),
                    ApprovalDisplayPayload.ApprovalCredentialField(original, pair.Key, true, namedValues: false),
                    pair.Key.Equals("arguments", StringComparison.OrdinalIgnoreCase), pair.Key);
            var secrets = leaves.Where(leaf => leaf.Credential && leaf.Before is JsonValue secret && secret.TryGetValue<string>(out var s) && s.Length != 0)
                .Select(leaf => (string)leaf.Before!).ToArray();
            var unseen = leaves.FirstOrDefault(leaf => !leaf.Credential);
            bool secretText = unseen.Parameter != null && unseen.Before is JsonValue raw && raw.TryGetValue<string>(out var rawText)
                && secrets.Any(secret => rawText.IndexOf(secret, StringComparison.Ordinal) >= 0);
            return (leaves.Count(leaf => leaf.Credential), unseen.Parameter, unseen.ByName, secretText);
        }

        // An online-write card lists every item it approves and shows every value in full. Returns the parameter the card cannot show
        // completely and the reason, or null. The decision uses the card Create builds.
        internal static (string Parameter, string Message)? OnlineWriteDisplayRefusal(string tool, JsonObject args)
        {
            if (!IsOnlineWrite(tool)) return null;
            string first = args.Select(pair => pair.Key).FirstOrDefault() ?? "arguments";
            if (SanitizedArguments(args, namedValues: false) is not { } shown) return (first, OnlineWriteUnavailableMessage);
            if (shown.Count > DisplayItems) return (shown.ElementAt(DisplayItems).Key, OnlineWriteItemsMessage);
            foreach (var pair in shown)
            {
                if (pair.Key.Length > DisplayKeyLength) return (pair.Key, OnlineWriteKeyMessage);
                if (Incomplete(pair.Value, 1) is { } reason) return (pair.Key, reason);
            }
            // A value the card would show only as its sha256 is refused. Output paths are shown in full by Create, and masked values
            // are decided by MaskedValues below.
            KeyValuePair<string, string>[]? outputs = null;
            foreach (var pair in shown)
                if (Summarised(args[pair.Key], pair.Value, pair.Key)
                    && !(outputs ??= ApprovalOutputTargets.Normalize(tool, args)).Any(output => output.Key == pair.Key))
                    return (pair.Key, OnlineWriteLongValueMessage);
            // The approver never approves an online write value the card hides; only the tool's declared credential parameters stay hidden.
            if (MaskedValues(tool, args, shown) is { Unseen: { } unseen } masked)
                return (unseen, masked.NameMasked ? OnlineWriteMaskedNameMessage
                    : masked.SecretText ? OnlineWriteSecretTextMessage : OnlineWriteUnavailableMessage);
            string largest = shown.OrderByDescending(pair => pair.Value?.ToJsonString().Length ?? 0).Select(pair => pair.Key).FirstOrDefault() ?? first;
            var card = Card(tool, args, References(tool, args), outputs ?? ApprovalOutputTargets.Normalize(tool, args));
            if (card["displayUnavailable"] != null) return (first, OnlineWriteUnavailableMessage);
            if (card["displayTruncated"] != null || Encoding.UTF8.GetByteCount(card.ToJsonString()) > DisplayBytes)
                return (largest, OnlineWriteSizeMessage);
            return null;
            static string? Incomplete(JsonNode? node, int depth)
            {
                if (depth > DisplayDepth) return OnlineWriteDepthMessage;
                if (node is JsonArray array)
                    return array.Count > DisplayItems ? OnlineWriteItemsMessage
                        : array.Select(item => Incomplete(item, depth + 1)).FirstOrDefault(r => r != null);
                if (node is JsonObject obj)
                    return obj.Count > DisplayItems ? OnlineWriteItemsMessage
                        : obj.Select(pair => pair.Key.Length > DisplayKeyLength ? OnlineWriteKeyMessage : Incomplete(pair.Value, depth + 1))
                            .FirstOrDefault(r => r != null);
                return null;
            }
            // Walks the sanitised value with the keys Display.Summarize uses: a member passes its own key, array items their array's.
            static bool Summarised(JsonNode? before, JsonNode? after, string key)
            {
                if (after is JsonObject fields)
                    return fields.Any(pair => Summarised((before as JsonObject)?[pair.Key], pair.Value, pair.Key));
                if (after is JsonArray items)
                    return items.Select((item, i) => Summarised(before is JsonArray all && i < all.Count ? all[i] : null, item, key)).Any(hit => hit);
                return after is JsonValue value && value.TryGetValue<string>(out var text) && SummarisedOnCard(key, text)
                    && (text.IndexOf(ApprovalDisplayPayload.Hidden, StringComparison.Ordinal) < 0 || JsonNode.DeepEquals(before, after));
            }
        }

        private static JsonObject? SanitizedArguments(JsonObject args, bool namedValues = true)
        {
            try { return JsonNode.Parse(ApprovalDisplayPayload.SanitizeApprovalCard(args.ToJsonString(), namedValues: namedValues))!.AsObject(); }
            catch (Exception error) when (error is JsonException || error is InvalidOperationException) { return null; }
        }

        // A caller key that reads like a card marker is shown with a leading backslash, so it cannot pose as one.
        private static string DisplayKey(string key)
            => key.Length > DisplayKeyLength ? Hash(key) : key.TrimStart('\\') is TruncatedKey or MaskedKey ? "\\" + key : key;

        // Output paths are shown in full. File contents are summarized before applying the card size limit.
        // Every shortened array or object carries a "$truncated" marker with the sha256 of the complete sanitised value;
        // a nesting level past the review depth carries a "$truncated" depth marker.
        private static JsonObject Display(JsonObject args, string tool, Func<string, bool>? targetField = null)
        {
#if TIA_GENERATION_PLANNER
            var original = args;
#endif
            bool namedValues = NamedValues(tool);
            if (SanitizedArguments(args, namedValues) is not { } sanitized) return new JsonObject { ["displayUnavailable"] = true };
            args = sanitized;
            JsonObject Shortened(int shown, int total, JsonNode node)
                => new JsonObject { ["shown"] = shown, ["total"] = total, ["sha256"] = Hash(Canonical(node)) };
            // The display sanitiser hides structure below the review depth, so depth markers are placed after it runs.
            var depthMarkers = new HashSet<string>(StringComparer.Ordinal);
            string depthToken = "depth-" + Guid.NewGuid().ToString("N") + "-";
            JsonNode? PlaceDepthMarkers(JsonNode? node)
            {
                if (node is JsonValue value && value.TryGetValue<string>(out var text) && depthMarkers.Contains(text))
                    return new JsonObject { [TruncatedKey] = new JsonObject { ["reason"] = "depth" } };
                if (node is JsonArray array) return new JsonArray(array.Select(PlaceDepthMarkers).ToArray());
                if (node is JsonObject obj)
                    return new JsonObject(obj.Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, PlaceDepthMarkers(pair.Value))));
                return node?.DeepClone();
            }
            JsonNode? Summarize(JsonNode? node, string key = "", int depth = 0)
            {
                if (depth > DisplayDepth)
                {
                    string token = depthToken + depthMarkers.Count;
                    depthMarkers.Add(token);
                    return JsonValue.Create(token);
                }
                if (node is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    if (SummarisedOnCard(key, text))
                        return new JsonObject { ["byteLength"] = Encoding.UTF8.GetByteCount(text), ["sha256"] = Hash(text) };
                    return JsonValue.Create(text);
                }
                if (node is JsonArray array)
                {
                    var items = new JsonArray(array.Take(DisplayItems).Select(n => Summarize(n, key, depth + 1)).ToArray());
                    return array.Count <= DisplayItems ? items
                        : new JsonObject { [TruncatedKey] = Shortened(items.Count, array.Count, array), ["items"] = items };
                }
                if (node is JsonObject obj)
                {
                    var result = new JsonObject();
                    foreach (var pair in obj.Take(DisplayItems))
                    {
                        // A long name shown as its hash may meet a caller key with the same text; both stay on the card.
                        string name = DisplayKey(pair.Key), unique = name;
                        for (int suffix = 2; result.ContainsKey(unique); suffix++) unique = name + " [" + suffix + "]";
                        result[unique] = Summarize(pair.Value, pair.Key, depth + 1);
                    }
                    if (obj.Count > DisplayItems) result[TruncatedKey] = Shortened(DisplayItems, obj.Count, obj);
                    return result;
                }
                return node?.DeepClone();
            }
            void AddTargets(JsonObject card)
            {
                if (targetField != null)
                    foreach (var pair in args.Where(pair => targetField(pair.Key)))
                        if (!card.ContainsKey(pair.Key)) card[pair.Key] = Summarize(pair.Value, pair.Key);
            }
            JsonObject Finish(JsonObject card)
            {
                AddTargets(card);
                try
                {
                    var shown = JsonNode.Parse(ApprovalDisplayPayload.SanitizeApprovalCard(card.ToJsonString(), forDisplay: true,
                        namedValues))!.AsObject();
                    return depthMarkers.Count == 0 ? shown : PlaceDepthMarkers(shown)!.AsObject();
                }
                catch (Exception error) when (error is JsonException || error is InvalidOperationException)
                { return new JsonObject { ["displayUnavailable"] = true }; }
            }
            var compact = Summarize(args)!.AsObject();
            if (tool == "StageImportFiles")
            {
                var source = args["files"] as JsonArray ?? new JsonArray();
                var files = new JsonArray();
                foreach (var file in source.OfType<JsonObject>().Take(DisplayItems))
                {
                    string content = (string?)file["content"] ?? "";
                    files.Add(new JsonObject { ["fileName"] = Summarize(file["fileName"]), ["kind"] = Summarize(file["kind"]),
                        ["byteLength"] = Encoding.UTF8.GetByteCount(content), ["sha256"] = Hash(content) });
                }
                compact["files"] = source.Count <= DisplayItems ? files
                    : new JsonObject { [TruncatedKey] = Shortened(files.Count, source.Count, source), ["items"] = files };
                try { compact["stagingLocation"] = Path.Combine(BundleLayout.RequireRoot(AppContext.BaseDirectory), "staging"); }
                catch (IOException) /* swallow(privacy): the staging precheck reports the unavailable bundle before approval */
                { compact["stagingLocation"] = Path.Combine(AppContext.BaseDirectory, "staging"); }
            }
#if TIA_GENERATION_PLANNER
            // Download and upload prompts are answered during the native call; the approver sees every answer the call will give.
            if (TiaMcpServer.Siemens.DownloadPromptPolicy.ApprovalPlan(tool, original) is JsonObject plan) compact["promptAnswerPlan"] = plan;
#endif
            if (tool == "DownloadPlc")
                compact["onlineTarget"] = new JsonObject {
#if TIA_GENERATION_PLANNER
                    ["kind"] = TiaMcpServer.Siemens.DownloadTargetPolicy.OnlineTargetKind((string?)args["targetIpAddress"], (string?)args["pgPcInterface"]),
#else
                    ["kind"] = PlcRendering::TiaMcpServer.Siemens.DownloadTargetPolicy.OnlineTargetKind(
                        (string?)args["targetIpAddress"], (string?)args["pgPcInterface"]),
#endif
                    ["targetIpAddress"] = args["targetIpAddress"]?.DeepClone(),
                    ["pgPcInterface"] = string.IsNullOrWhiteSpace((string?)args["pgPcInterface"]) ? "automatic" : (string?)args["pgPcInterface"],
                    ["rhTarget"] = args["rhTarget"]?.DeepClone() ?? JsonValue.Create("") };
            // The limit applies to the finished card, markers included.
            var card = Finish(compact);
            if (Encoding.UTF8.GetByteCount(card.ToJsonString()) <= DisplayBytes) return card;
            return Finish(new JsonObject { ["displayTruncated"] = true, ["argumentByteLength"] = Encoding.UTF8.GetByteCount(args.ToJsonString()),
                ["sha256"] = Hash(Canonical(args)) });
        }
        internal void Validate()
        {
            ValidateAttribution();
            if (CredentialReferences is { } names && (names.Length > 31 || names.Any(name => !CredentialParameters.IsValidName(name))
                || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                throw new InvalidDataException("Invalid Workbench credential references.");
            if (string.IsNullOrWhiteSpace(RequestId) || string.IsNullOrWhiteSpace(Host)
                || string.IsNullOrWhiteSpace(ReleaseKey) || string.IsNullOrWhiteSpace(Tool)
                || !IsHash(PlanHash) || !IsHash(ArgumentDigest) || Risk is not ("write" or "destructive")
                || RiskAction is not ("execute" or "delete" or "online")
                || TimeoutSeconds < 1 || TimeoutSeconds > 3600 || Deadline <= DateTimeOffset.UtcNow
                || Deadline > DateTimeOffset.UtcNow.AddSeconds(TimeoutSeconds + 5) || Operations.Length == 0 || Operations
                    .Length > (Kind == "plan" ? 10000 : 50)
                || Kind == "plan" && (Tool != "ApplyGenerationPlan" || PlanJson == null))
                throw new InvalidDataException("Invalid approval request.");
            using (var project = JsonDocument.Parse(ProjectIdentity))
            using (var args = JsonDocument.Parse(ParametersJson))
                if (project.RootElement.ValueKind != JsonValueKind.Object || args.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Approval identity and arguments must be objects.");
            if (Kind == "plan")
            {
                var plan = JsonNode.Parse(PlanJson!)!.AsObject();
                if ((string?)plan["planHash"] != PlanHash) throw new InvalidDataException("Approval plan hash differs.");
#if TIA_GENERATION_PLANNER
                if (TiaMcp.Logic.Generation.GenerationDocuments.PlanHash(PlanJson!) != PlanHash)
                    throw new InvalidDataException("Approval plan content differs.");
#else
                if (PlcRendering::TiaMcp.Logic.Generation.GenerationDocuments.PlanHash(PlanJson!) != PlanHash)
                    throw new InvalidDataException("Approval plan content differs.");
#endif
            }
        }
        internal void ValidateAttribution()
        {
            if (Version == 1 ? Actor != null || OperatorCallId != null
                : Version != 2 || !ActorScope.IsValid(Actor)
                    || OperatorCallId != null && !Guid.TryParseExact(OperatorCallId, "N", out _))
                throw new InvalidDataException("Invalid approval attribution.");
        }
        internal static bool IsHash(string? hash)
        {
            return hash != null && hash.Length == 64 && hash.All(c => "0123456789abcdef".Contains(c));
        }
        internal static string Hash(string value)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant(); }
        internal static string Canonical(JsonNode? node)
        {
            if (node is JsonObject obj) return "{" + string.Join(",", obj.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => JsonSerializer.Serialize(p.Key) + ":" + Canonical(p.Value))) + "}";
            if (node is JsonArray array) return "[" + string.Join(",", array.Select(Canonical)) + "]";
            return node?.ToJsonString() ?? "null";
        }
    }
    // Caller output paths are shared by admission and approval display; other values retain normal redaction.
    internal static class ApprovalOutputTargets
    {
        private static readonly HashSet<string> FileSystemKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "allowedFilePath", "apiPath", "archivePath", "csvPath", "destinationDirectory", "destinationPath", "dir", "directory",
            "directoryPath", "evidenceDirectory", "exportDir", "exportPath", "exportFile", "exportDirectory", "sourceDirectory",
            "filePath", "importPath", "inputPath", "leftFilePath",
            "libraryPath", "logFilePath", "mappingFilePath", "newProjectPath", "offlineReleaseSuiteJsonPath", "outputDirectory", "outputPath",
            "plcXmlPath", "projectPath", "recordPath", "referenceAmlPath", "referenceDir", "referenceGlobalLibraryPath", "referenceProjectPath",
            "reportDirectory", "reportPath", "repositoryPath", "rightFilePath", "schemaDirectory", "sourceDir", "templateDirectory",
            "templatePath", "workingDirectory", "xmlPath"
        };

        private static IEnumerable<KeyValuePair<string, string>> ReviewTargets(string tool, JsonObject arguments)
        {
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in arguments)
            {
                bool fileSystem = FileSystemKeys.Contains(pair.Key)
                    || pair.Key == "folderPath" && tool == "CreateVersionControlWorkspace"
                    || pair.Key == "sourcePath" && tool is "ManageStandardPackage" or "ValidateStandardPackage";
                if (fileSystem && pair.Value is JsonValue value && value.TryGetValue<string>(out var path) && path.Length != 0)
                    paths[pair.Key] = path;
            }
            foreach (var pair in Arguments(tool, arguments))
                if (!paths.ContainsKey(pair.Key)) paths[pair.Key] = pair.Value;
            return paths;
        }

        internal static void ValidateWhitespace(string tool, JsonObject arguments)
        {
            foreach (var pair in ReviewTargets(tool, arguments))
                if (!string.Equals(pair.Value, pair.Value.Trim(), StringComparison.Ordinal))
                    throw new ArgumentException("Filesystem targets must not have leading or trailing whitespace.", pair.Key);
        }

        internal static IEnumerable<KeyValuePair<string, string>> Arguments(string tool, JsonObject arguments)
        {
            foreach (string canonical in new[] { "exportFile", "exportDirectory" })
                if (arguments[canonical] is JsonValue value && value.TryGetValue<string>(out var canonicalPath) && canonicalPath.Length != 0)
                    yield return new KeyValuePair<string, string>(canonical, canonicalPath);
            string action = TextArgument(arguments, "action");
            string? parameter = tool switch
            {
                "ExportAlarmClasses" or "ExportAlarmInstanceTexts" or "ExportAlarmTextLists" or "ExportDeviceAml"
                    or "ExportHmiConnection" or "ExportHmiScreen" or "ExportHmiTagTable" or "ExportOpcUaInterface"
                    or "ExportTechnologyObject" or "ExportPlcBlock" or "ExportPlcBlockDocuments" or "ExportPlcBlocks" or "ExportPlcBlocksDocuments"
                    or "ExportPlcTagTable" or "ExportPlcTagTables" or "ExportPlcType" or "ExportPlcTypes" or "ExportPlcWatchTable" => "exportPath",
                "ExportProjectTexts" or "ExportSafetyPrintout" or "GeneratePlcSourceFromBlocks"
                    or "ExportScadaData" or "GeneratePlcLoadableFile" => "filePath",
                "ExchangeSystemDiagnosticsSettings" when action == "export" => "filePath",
                "ManageHardwareUtilities" when action is "exportCardReaderPsc" or "exportOpcUa" => "filePath",
                "GenerateOpcUaModelledInterface" or "GeneratePlcDocumentation" or "PatchPlcBlockDocument" or "RenderPlcBlock"
                    or "RenderPlcBlockDocument" or "RenderPlcProgramAtlas" or "RenderPlcVisualDiff" or "SaveExportContent"
                    or "WritePlcSclSourceFile" or "BuildDeviceAmlDocument" => "outputPath",
                "ManageUnifiedCwcPackage" when action == "build" => "outputPath",
                "BuildReleaseHandoffArtifacts" or "GenerateAcceptanceReport" or "GenerateErrorReport" or "InstantiatePlcTemplates"
                    or "WriteClassicHmiMinimalPackageFiles" => "outputDirectory",
                "ExportHmiProgram" or "ExportTechnologyObjectsToDirectory" => "exportDir",
                "DownloadPlcToFolder" or "ExportUnifiedEngineeringList" => "destinationDirectory",
                "ExchangeUnifiedTags" or "ExchangeUnifiedScriptModules" when action == "export" => "directory",
                "ArchiveSavedProject" => "archivePath",
                "AuditEngineeringExports" => "reportPath",
                "ScanPlcSourceAnnotations" => "csvPath",
                "ExportPlcProDiagInfo" => "directoryPath",
                "ExportPlcWatchTablesToDirectory" => "dir",
                "ManagePlcGitRepository" when action is "stage" or "commit" => "repositoryPath",
                "RunClassicHmiOfflineValidationSuite" or "RunClassicHmiTemporaryImportPreflight"
                    or "RunHmiTemplatePlcSyncPrecheckSuite" or "RunOfflineReleaseValidationSuite" => "reportDirectory",
                "ExchangePlcAlarmTextLists" or "ExchangePlcSupervisions" or "ManageSivarcScreenLayout"
                    or "ManageClassicHmiCycle" or "ManageClassicHmiTextGraphicList" when action == "export" => "filePath",
                "ExchangeCfcCharts" when action != "import" => "filePath",
                "ExchangeMotionCamData" when action.StartsWith("export", StringComparison.Ordinal) => "filePath",
                _ => null
            };
            if (parameter == null) yield break;
            string path = TextArgument(arguments, parameter);
            if (string.IsNullOrWhiteSpace(path) && tool == "BuildReleaseHandoffArtifacts")
            {
                string input = TextArgument(arguments, "offlineReleaseSuiteJsonPath");
                if (!string.IsNullOrWhiteSpace(input))
                {
                    try { path = Path.GetDirectoryName(Path.GetFullPath(input))!; }
                    catch (Exception error) when (error is ArgumentException or IOException)
                    {
                        /* swallow(env-probe): invalid derived paths reach normal argument rejection before approval */
                        path = input;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(path)) yield return new KeyValuePair<string, string>(parameter, path);
        }

        internal static KeyValuePair<string, string>[] Normalize(string tool, JsonObject arguments)
        {
            ValidateWhitespace(tool, arguments);
            var normalized = ReviewTargets(tool, arguments).Select(pair =>
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(pair.Value); }
                catch (PathTooLongException error) { throw new ArgumentException("Output target is too long to display.", pair.Key, error); }
                if (fullPath.Length > 4096) throw new ArgumentException("Output target is too long to display.", pair.Key);
                return new KeyValuePair<string, string>(pair.Key, fullPath);
            }).ToArray();
            var display = new JsonObject { ["displayTruncated"] = true };
            foreach (var pair in normalized) display[pair.Key] = pair.Value;
            if (Encoding.UTF8.GetByteCount(display.ToJsonString()) > 64 * 1024)
                throw new ArgumentException("Filesystem targets exceed the approval display limit.", nameof(arguments));
            return normalized;
        }

        internal static JsonObject IdentityArguments(string tool, JsonObject arguments)
        {
            var normalized = (JsonObject)arguments.DeepClone();
            foreach (var target in ReviewTargets(tool, normalized).ToArray()) normalized[target.Key] = target.Value.Trim();
            foreach (var target in Normalize(tool, normalized)) normalized[target.Key] = target.Value.ToUpperInvariant();
            return normalized;
        }

        private static string TextArgument(JsonObject arguments, string name)
            => arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    }

    // An in-process, single-step grant. It is never accepted from MCP arguments or pipe metadata.
    internal static class GenerationStepApproval
    {
        private sealed class Grant
        {
            internal string Release = "", Tool = "", Digest = "";
            internal object? SessionKey;
            internal string? RunId;
            internal ApprovalOutcome Approval = null!;
            internal bool Used;
        }
        private static readonly AsyncLocal<Grant?> Current = new AsyncLocal<Grant?>();
        internal static IDisposable? EnterForwardedTool(string source, JsonObject arguments, string target, JsonObject forwardedArguments)
        {
            var previous = Current.Value;
            if (previous == null) return null;
            string Digest(JsonObject value) => PendingApproval.Hash(PendingApproval.Canonical(PendingApproval.DigestArguments(value)));
            if (previous.Used || previous.Tool != source || previous.Digest != Digest(arguments))
                throw new InvalidOperationException("Compatibility arguments differ from the approved step.");
            var forwarded = new Grant { Release = previous.Release, Tool = target, Digest = Digest(forwardedArguments),
                Approval = previous.Approval, SessionKey = previous.SessionKey, RunId = previous.RunId };
            Current.Value = forwarded;
            return new Scope(() => { previous.Used |= forwarded.Used; Current.Value = previous; });
        }
        internal static IDisposable EnterBatchItem(ApprovalOutcome approval, int index, string tool, JsonObject arguments)
        {
            if (approval.Reason != null || Current.Value != null) throw new InvalidOperationException("A granted non-nested batch is required.");
            var plan = approval.Request.BatchPlan ?? throw new InvalidOperationException("Approved batch plan missing.");
            var item = plan["items"]![index]!;
            if ((string?)item["tool"] != tool) throw new InvalidOperationException("Batch item differs from approval.");
            var expected = item["arguments"]!.DeepClone().AsObject(); expected["dryRun"] = false;
            if (arguments.ContainsKey("confirm")) expected["confirm"] = true;
            if (arguments.ContainsKey("expectedProjectFile")) expected["expectedProjectFile"] = plan["expectedProjectFile"]!.DeepClone();
            if (arguments.ContainsKey("expectedPlanHash")) expected["expectedPlanHash"] = item["canonicalPlanHash"]!.DeepClone();
            if (PendingApproval.Canonical(PendingApproval.DigestArguments(expected)) != PendingApproval.Canonical(PendingApproval.DigestArguments(arguments)))
                throw new InvalidOperationException("Canonical arguments differ from the approved batch item.");
            var previous = Current.Value;
            Current.Value = new Grant { Release = approval.Request.ReleaseKey, Tool = tool,
                Digest = PendingApproval.Hash(PendingApproval.Canonical(PendingApproval.DigestArguments(arguments))), Approval = approval };
            return new Scope(() => Current.Value = previous);
        }
#if TIA_GENERATION_PLANNER
        internal static IDisposable Enter(ApprovalOutcome approval, TiaMcp.Logic.Generation.GenerationPlanStepsItem step,
            JsonObject arguments, string? previewRequestId = null, string? previewHash = null, object? sessionKey = null, string? runId = null)

        {
            if (approval.Reason != null || approval.Request.Kind != "plan") throw new InvalidOperationException("A granted plan is required.");
            if (Current.Value != null) throw new InvalidOperationException("Nested generation grants are refused.");
            var approved = JsonNode.Parse(approval.Request.PlanJson ?? throw new InvalidOperationException("Approved plan missing."))!["steps"]!.AsArray()
                .Single(s => (string?)s!["id"] == step.Id)!;
            var fixedArguments = arguments.DeepClone().AsObject();
            var late = step.Review?.LateArguments ?? new System.Collections.Generic.List<string>();
            if (late.Count != 0)
            {
                if (!late.SequenceEqual(new[] { "expectedPlanHash" }) || string.IsNullOrEmpty(previewRequestId) || !PendingApproval.IsHash(previewHash)
                    || (string?)arguments["expectedPlanHash"] != previewHash || approved["arguments"]!.AsObject().ContainsKey("expectedPlanHash"))
                    throw new InvalidOperationException("Only this step's preview hash may fill the declared late slot.");
                fixedArguments.Remove("expectedPlanHash");
            }
            var declared = JsonSerializer.SerializeToNode(step, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            declared!["arguments"] = ApprovalDisplayPayload.RedactArguments(declared["arguments"]);
            if (!JsonNode.DeepEquals(approved, declared)
                || PendingApproval.Canonical(ApprovalDisplayPayload.RedactArguments(fixedArguments)) != PendingApproval.Canonical(approved["arguments"])
                || TiaMcp.Logic.Generation.CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(fixedArguments)) != step.ArgumentDigest)
                throw new InvalidOperationException("Final arguments or review differ from the approved step.");
            var previous = Current.Value;
            Current.Value = new Grant { Release = approval.Request.ReleaseKey, Tool = step.Tool,
                Digest = PendingApproval.Hash(PendingApproval.Canonical(PendingApproval.ReviewArguments(step.Tool, arguments))),
                Approval = approval, SessionKey = sessionKey, RunId = runId };
            return new Scope(() => Current.Value = previous);
        }
#endif
        internal static bool Allows(object sessionKey, string runId, string release, string tool, string arguments, bool dispatched)
        {
            var grant = Current.Value;
            return grant != null && (!grant.Used || dispatched) && ReferenceEquals(grant.SessionKey, sessionKey)
                && grant.RunId == runId && grant.Release == release && grant.Tool == tool
                && grant.Digest == PendingApproval.Hash(PendingApproval.Canonical(
                    PendingApproval.ReviewArguments(tool, JsonNode.Parse(arguments)!.AsObject())));
        }
        internal static ApprovalOutcome? Match(PendingApproval request)
        {
            var grant = Current.Value;
            if (grant == null) return null;
            bool matches = !grant.Used && grant.Release == request.ReleaseKey && grant.Tool == request.Tool && grant.Digest == request
                .InvocationArgumentsDigest;
            grant.Used = true;
            return new ApprovalOutcome(request, grant.Approval.Disabled, matches ? null : "denied", true);
        }
        private sealed class Scope : IDisposable
        {
            private readonly Action restore;
            internal Scope(Action restore) { this.restore = restore; }
            public void Dispose() => restore();
        }
    }
    // Shared by both host boundaries and attached operator calls; never keyed by a transport or actor.
    internal static class GenerationWriteFence
    {
        private sealed class State { internal string? RunId; internal bool Ended; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, State> Sessions = new();
        internal static string? RefusedRun(object key, string release, string tool, string arguments, bool dispatched = false)
        {
            var state = Sessions.GetValue(key, _ => new State());
            lock (state) return state.RunId is { } run && !GenerationStepApproval.Allows(key, run, release, tool, arguments, dispatched) ? run : null;
        }
        internal static IDisposable Acquire(object key, string runId)
        {
            var state = Sessions.GetValue(key, _ => new State());
            lock (state)
            {
                if (state.Ended || state.RunId != null) throw new InvalidOperationException("Generation session ended or already has an active run.");
                state.RunId = runId;
            }
            return new Lease(() => { lock (state) if (state.RunId == runId) state.RunId = null; });
        }
        internal static void Shutdown(object key)
        {
            var state = Sessions.GetValue(key, _ => new State());
            lock (state) { state.Ended = true; state.RunId = null; }
        }
        internal static bool Ended(object key)
        {
            var state = Sessions.GetValue(key, _ => new State());
            lock (state) return state.Ended;
        }
        private sealed class Lease(Action release) : IDisposable { public void Dispose() => release(); }
    }
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed class ApprovalAction
    {
        public string Tool { get; set; } = "";
        private string action = "", target = "";
        public string Action { get => action; set => action = ApprovalDisplayPayload.DisplayText(value); }
        public string Target { get => target; set => target = ApprovalDisplayPayload.DisplayText(value); }
    }
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed class ApprovalDecision
    {
        public int Version { get; set; } = 1;
        public string RequestId { get; set; } = "";
        public string PlanHash { get; set; } = "";
        public string ArgumentDigest { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? Credentials { get; set; }
        public string Decision { get; set; } = "denied";
        internal bool Matches(PendingApproval request) => Version == 1 && RequestId == request.RequestId
            && PlanHash == request.PlanHash && ArgumentDigest == request.ArgumentDigest && Decision is "granted" or "denied"
            && (request.CredentialReferences is { Length: > 0 } names
                ? Decision == "granted" && Credentials != null && Credentials.Count == names.Length
                    && Credentials.All(pair => names.Contains(pair.Key, StringComparer.Ordinal) && pair.Value is { Length: >= 1 and <= 1024 })
                : Credentials == null);
    }
    // Length-prefixed UTF-8, bounded independently of tool/worker transports.
    internal static class ApprovalFrames
    {
        internal const int MaximumBytes = 1024 * 1024;
        internal static async Task Write<T>(Stream stream, T frame, CancellationToken token)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(frame);
            if (data.Length > MaximumBytes) throw new InvalidDataException("Approval frame exceeds its budget.");
            byte[] header = BitConverter.GetBytes(data.Length);
            await stream.WriteAsync(header, 0, header.Length, token).ConfigureAwait(false);
            await stream.WriteAsync(data, 0, data.Length, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        internal static async Task<T> Read<T>(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[4]; await Exact(stream, header, token).ConfigureAwait(false);
            int size = BitConverter.ToInt32(header, 0);
            if (size < 1 || size > MaximumBytes) throw new InvalidDataException("Invalid approval frame length.");
            byte[] data = new byte[size]; await Exact(stream, data, token).ConfigureAwait(false);
            using (var doc = JsonDocument.Parse(data))
            {
                var fields = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in doc.RootElement.EnumerateObject())
                    if (!fields.Add(field.Name)) throw new InvalidDataException("Duplicate approval field.");
                string[] required = typeof(T) == typeof(ApprovalDecision)
                    ? new[] { "Version", "RequestId", "PlanHash", "ArgumentDigest", "Decision" }
                    : new[] {
                        "Version", "Kind", "RequestId", "Host", "ReleaseKey", "Tool", "Risk", "PlanHash", "ArgumentDigest", "ProjectIdentity", "ParametersJson",
                            "Operations", "TimeoutSeconds", "Deadline"
                    };
                if (required.Any(field => !fields.Contains(field))) throw new InvalidDataException("Missing approval field.");
                if (typeof(T) == typeof(ApprovalDecision) && doc.RootElement.TryGetProperty("Credentials", out var credentials)
                    && credentials.ValueKind == JsonValueKind.Object)
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var field in credentials.EnumerateObject())
                        if (!names.Add(field.Name)) throw new InvalidDataException("Duplicate Workbench credential name.");
                }
                if (typeof(T) == typeof(PendingApproval))
                {
                    int version = doc.RootElement.GetProperty("Version").GetInt32();
                    if (version == 1 && (fields.Contains("Actor") || fields.Contains("OperatorCallId"))
                        || version == 2 && !fields.Contains("Actor"))
                        throw new InvalidDataException("Invalid approval attribution fields.");
                }
            }
            var frame = JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("Missing approval frame.");
            if (frame is PendingApproval pending) pending.ValidateAttribution();
            return frame;
        }
        private static async Task Exact(Stream stream, byte[] data, CancellationToken token)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int read = await stream.ReadAsync(data, offset, data.Length - offset, token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }
    }
}
