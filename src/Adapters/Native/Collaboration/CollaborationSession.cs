using System;
using System.Collections.Generic;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;

namespace TiaMcp.Adapters.Native.Collaboration;

internal sealed class CollaborationSession
{
    private readonly AdapterDomains domains;

    internal CollaborationSession(AdapterDomains domains) => this.domains = domains;

    internal TiaPortal? CurrentPortal => domains.Context.Portal;
    internal IEngineeringServiceProvider? CurrentProject => domains.Context.Project;

    internal VersionControlResult RunHmiStepTool(string tool, Func<HmiObject, string> action, bool requiresProject = true)
    {
        var reply = domains.Steps.RunHmiStep(tool, meta =>
        {
            var values = new HmiObject(meta);
            try { return action(values); }
            finally
            {
                meta.Clear();
                foreach (var pair in values) meta[pair.Key] = pair.Value;
            }
        }, requiresProject);
        return new VersionControlResult { Message = reply.Message, Meta = reply.Meta,
            OutcomeUnknown = reply.OutcomeUnknown
                || reply.Meta.TryGetValue("mayHaveChanged", out var changed) && changed is true
                    && reply.Meta.TryGetValue("operationSuccess", out var success) && success is false };
    }
}
