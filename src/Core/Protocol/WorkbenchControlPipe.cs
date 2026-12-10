using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using TiaMcp.Core.Security;
using TiaMcp.Core.Protocol.Settings;

namespace TiaMcp.Core.Protocol
{
    public static class WorkbenchControlPipe
    {
        public const int MaximumInstances = 8;
        public const int ConnectTimeoutMilliseconds = 250;
        public static string Name(string scope, string sid)
        {
            using (var sha = SHA256.Create())
                return "TiaMcp.Workbench.v1." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                    sid + "\n" + Path.GetFullPath(scope).ToUpperInvariant() + "\nworkbench-control"))).Replace("-", "").ToLowerInvariant();
        }
        public static string CurrentName => Name(ApprovalSettings.SettingsPath, LocalPipeSecurity.CurrentSid);
        public static NamedPipeServerStream CreateServer(string name, string sid, bool first)
            => LocalPipeSecurity.CreateServer(name, sid, first, MaximumInstances);
        // P8-20b checks the peer after reading; P8-20c checks the owner before writing.
        // Paths must be resolved by BundleLayout for the selected bundle, never from a request.
        public static bool PeerMatches(NamedPipeServerStream pipe, string sid, string expectedHostImage)
            => LocalPipeSecurity.PeerMatches(pipe, sid, expectedHostImage);
        public static bool ServerMatches(NamedPipeClientStream pipe, string sid, string expectedWorkbenchImage)
            => LocalPipeSecurity.ServerMatches(pipe, sid, expectedWorkbenchImage);
    }
}
