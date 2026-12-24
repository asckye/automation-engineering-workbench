// Managed stand-ins only (issue #54): an open multiuser local session as TIA Portal V21 reports it.
using System;
using System.Collections.Generic;
using System.IO;
using TiaMcp.Adapters.Contracts;

namespace Siemens.Engineering.Multiuser
{
    public sealed class LocalSession
    {
        public Project Project { get; set; } = null!;
        public int WriteCalls { get; private set; }
        public void Save() => WriteCalls++;
        public void Close() => WriteCalls++;
    }
}
namespace Siemens.Engineering
{
    public sealed partial class TiaPortal
    {
        private readonly List<Multiuser.LocalSession> localSessions = new();
        public List<Multiuser.LocalSession> LocalSessions { get { EngineeringCall?.Invoke(); return localSessions; } }
        public Multiuser.LocalSession AddLocalSession(string projectName, string reportedFile)
        {
            var session = new Multiuser.LocalSession { Project = new Project { Name = projectName, Path = new FileInfo(reportedFile) } };
            localSessions.Add(session);
            return session;
        }
    }
}
namespace TiaMcp.Adapters
{
    public sealed partial class ProjectLifecycleOperations
    {
        private Siemens.Engineering.Multiuser.LocalSession? localSession => domains.Context.LocalSession;
    }
}
namespace TiaMcp.Adapters.Native.Session
{
    // The Siemens-typed adapter is not linked here.
    internal sealed class ProjectMultiuserAdapter
    {
        internal ProjectMultiuserAdapter(ProjectLifecycleOperations lifecycle, MultiuserRequest request) { }
        internal SecurityResult ManageMultiuserSession(string action, string serverName, string projectName, string protocol, string host, int port,
            string commitComment, int offset, int limit, bool confirmChange, bool dryRun) => throw new NotSupportedException();
    }
}
