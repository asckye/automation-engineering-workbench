using TiaMcp.Core.Protocol;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using Xunit;

namespace TiaMcp.WorkbenchControl.Tests;

// The audit chain, the approval and online-target settings and the control pipe name exist once, public, in the protocol library.
public sealed class ProtocolAssemblyTests
{
    public static TheoryData<Type> MovedTypes => new()
    {
        typeof(AuditRecord), typeof(AuditVerificationReport), typeof(AuditLog), typeof(AuditStartException), typeof(AuditInvocation),
        typeof(AuditCli), typeof(ApprovalSettings), typeof(OnlineTargetSettings), typeof(OnlineTargetSettingsChangedException),
        typeof(WorkbenchControlPipe),
    };

    [Theory]
    [MemberData(nameof(MovedTypes))]
    public void TypeIsPublicInTheProtocolLibrary(Type type)
    {
        Assert.Equal("TiaMcp.Core.Protocol", type.Assembly.GetName().Name);
        Assert.True(type.IsPublic, type.FullName + " is not public.");
    }
}
