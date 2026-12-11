using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace TiaOpenness.Core.Environment
{
    /// <summary>Read and configure the Workbench's one TCP rule through the Windows Firewall COM API.</summary>
    public static class WindowsFirewallRule
    {
        public static bool Matches(bool enabled, int direction, int action, int protocol, string localPorts, string localAddresses,
            string expectedPort, string expectedAddress)
        {
            return enabled && direction == 1 && action == 1 && protocol == 6 &&
                Entries(localPorts).Contains(expectedPort, StringComparer.OrdinalIgnoreCase) && ContainsAddress(localAddresses, expectedAddress);
        }

        /// <summary>
        /// The COM API exposes a rule's display name as Name. Earlier releases created the rule with New-NetFirewallRule, whose rule id
        /// (TIA-MCP-address-port) is not visible here and whose display name is "TIA MCP TCP port", so that rule is matched by its
        /// display name and local address instead.
        /// </summary>
        public static bool IsSameRule(string ruleName, string localAddresses, string name, string legacyDisplayName, string address)
        {
            return string.Equals(ruleName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ruleName, legacyDisplayName, StringComparison.OrdinalIgnoreCase) && ContainsAddress(localAddresses, address);
        }

        public static string LegacyDisplayName(int port) => "TIA MCP TCP " + port.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public static bool? IsAllowed(string name, string address, int port)
        {
            object? policy = null, rules = null, rule = null;
            try
            {
                policy = Create("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                if (rules == null) return null;
                rule = Find(rules, name, LegacyDisplayName(port), address);
                if (rule == null) return false;
                return Matches(Convert.ToBoolean(Get(rule, "Enabled")), Convert.ToInt32(Get(rule, "Direction")),
                    Convert.ToInt32(Get(rule, "Action")), Convert.ToInt32(Get(rule, "Protocol")),
                    Convert.ToString(Get(rule, "LocalPorts")) ?? "", Convert.ToString(Get(rule, "LocalAddresses")) ?? "",
                    port.ToString(System.Globalization.CultureInfo.InvariantCulture), address);
            }
            catch (Exception) /* swallow(env-probe): a firewall COM/API failure leaves rule status unknown to diagnostics */ { return null; }
            finally { Release(rule); Release(rules); Release(policy); }
        }

        public static void Configure(string name, string displayName, string address, int port)
        {
            // Another elevated helper must finish renaming and replacing its rule before we sweep the shared COM collection.
            using var update = new Mutex(false, @"Global\TiaOpenness.Workbench.FirewallRule.Configure");
            try
            {
                if (!update.WaitOne(TimeSpan.FromSeconds(30)))
                    throw new TimeoutException("Another Workbench firewall configuration is still in progress.");
            }
            catch (AbandonedMutexException) /* swallow(cleanup): ownership transferred to this helper; the sweep recovers interrupted replacements */ { }
            object? policy = null, rules = null;
            try
            {
                policy = Create("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                Configure(rules!, name, displayName, address, port, () => Create("HNetCfg.FWRule"));
            }
            finally
            {
                try { Release(rules); Release(policy); }
                finally { update.ReleaseMutex(); }
            }
        }

        internal static void Configure(object rules, string name, string displayName, string address, int port, Func<object> createRule)
        {
            object? existing = null, fresh = null;
            try
            {
                RemoveTemporaryRules(rules, name);
                existing = Find(rules, name, LegacyDisplayName(port), address);
                // Windows rejects empty application and service names. Only an unscoped rule can be updated in place.
                if (existing == null || !string.IsNullOrEmpty((string?)Get(existing, "ApplicationName")) ||
                    !string.IsNullOrEmpty((string?)Get(existing, "ServiceName")))
                    fresh = createRule();

                var rule = fresh ?? existing!;
                foreach (var (property, value) in Settings(name, displayName, address, port))
                    Set(rule, property, value);
                if (fresh == null) return;
                if (existing == null) Invoke(rules, "Add", fresh);
                else ReplaceScopedRule(rules, existing, fresh, name);
            }
            finally { Release(fresh); Release(existing); }
        }

        private static void ReplaceScopedRule(object rules, object existing, object fresh, string name)
        {
            // Remove acts on every rule with the given name. Isolate this object before adding its replacement.
            var originalName = (string)Get(existing, "Name")!;
            string temporaryName = name + "-" + Guid.NewGuid().ToString("N");
            Set(existing, "Name", temporaryName);
            try { Invoke(rules, "Add", fresh); }
            catch (Exception addError)
            {
                try { Set(existing, "Name", originalName); }
                catch (Exception renameError) { throw new AggregateException(addError, renameError); }
                throw;
            }
            Invoke(rules, "Remove", temporaryName);
        }

        private static void RemoveTemporaryRules(object rules, string name)
        {
            string prefix = name + "-";
            var temporaryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object candidate in (IEnumerable)rules)
            {
                try
                {
                    if (Get(candidate, "Name") is string ruleName && ruleName.Length == prefix.Length + 32 &&
                        ruleName.StartsWith(prefix, StringComparison.Ordinal) && ruleName.Skip(prefix.Length).All(Uri.IsHexDigit))
                        temporaryNames.Add(ruleName);
                }
                finally { Release(candidate); }
            }
            // Remove by name only after the COM collection has finished enumerating.
            foreach (string temporaryName in temporaryNames) Invoke(rules, "Remove", temporaryName);
        }

        internal static IReadOnlyList<(string Property, object Value)> Settings(string name, string displayName, string address, int port)
            => new (string, object)[]
            {
                ("Name", name),
                ("Description", displayName),
                ("Protocol", 6), // NET_FW_IP_PROTOCOL_TCP
                ("LocalPorts", port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("LocalAddresses", address),
                ("RemoteAddresses", "LocalSubnet"),
                ("Direction", 1), // NET_FW_RULE_DIR_IN
                ("Profiles", 0x7FFFFFFF), // NET_FW_PROFILE2_ALL
                ("Action", 1), // NET_FW_ACTION_ALLOW
                ("Enabled", true),
            };

        private static object Create(string progId)
        {
            var type = Type.GetTypeFromProgID(progId, true)!;
            return Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows Firewall COM API could not create " + progId);
        }

        private static object? Find(object rules, string name, string legacyDisplayName, string address)
        {
            foreach (object candidate in (IEnumerable)rules)
            {
                bool matches;
                try
                {
                    matches = IsSameRule(Convert.ToString(Get(candidate, "Name")) ?? "", Convert.ToString(Get(candidate, "LocalAddresses")) ?? "",
                        name, legacyDisplayName, address);
                }
                catch { Release(candidate); throw; }
                if (matches) return candidate;
                Release(candidate);
            }
            return null;
        }

        private static object? Get(object target, string property) => InvokeMember(target, property, BindingFlags.GetProperty, null);

        private static void Set(object target, string property, object value) => InvokeMember(target, property, BindingFlags.SetProperty, new[] { value });

        private static object? Invoke(object target, string method, params object[] values) => InvokeMember(target, method, BindingFlags.InvokeMethod, values);

        private static object? InvokeMember(object target, string member, BindingFlags operation, object[]? values)
        {
            try { return target.GetType().InvokeMember(member, operation | BindingFlags.Public | BindingFlags.Instance, null, target, values); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static IEnumerable<string> Entries(string list) =>
            list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(item => item.Trim());

        private static bool ContainsAddress(string list, string address) =>
            Entries(list).Select(NormalizeIPv4Host).Contains(NormalizeIPv4Host(address), StringComparer.OrdinalIgnoreCase);

        private static string NormalizeIPv4Host(string address)
        {
            int separator = address.IndexOfAny(new[] { '/', '-' });
            if (separator < 0) return address;
            string host = address.Substring(0, separator);
            string suffix = address.Substring(separator + 1);
            bool singleHost = address[separator] == '-' ? suffix == host : suffix == "32" || suffix == "255.255.255.255";
            if (!singleHost) return address;
            return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? host : address;
        }

        private static void Release(object? value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
        }
    }
}
