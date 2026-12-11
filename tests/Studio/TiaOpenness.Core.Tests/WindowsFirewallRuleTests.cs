using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Core.Tests;

public sealed class WindowsFirewallRuleTests
{
    [Theory]
    [InlineData(true, 1, 1, 6, "8080", "192.168.1.20", "8080", "192.168.1.20", true)]
    [InlineData(false, 1, 1, 6, "8080", "192.168.1.20", "8080", "192.168.1.20", false)]
    [InlineData(true, 2, 1, 6, "8080", "192.168.1.20", "8080", "192.168.1.20", false)]
    [InlineData(true, 1, 2, 6, "8080", "192.168.1.20", "8080", "192.168.1.20", false)]
    [InlineData(true, 1, 1, 17, "8080", "192.168.1.20", "8080", "192.168.1.20", false)]
    [InlineData(true, 1, 1, 6, "8080-8090", "192.168.1.20", "8080", "192.168.1.20", false)]
    [InlineData(true, 1, 1, 6, "8080", "192.168.1.21", "8080", "192.168.1.20", false)]
    public void Only_the_configured_enabled_inbound_tcp_rule_is_accepted(bool enabled, int direction, int action,
        int protocol, string localPorts, string localAddresses, string expectedPort, string expectedAddress, bool expected)
    {
        Assert.Equal(expected, WindowsFirewallRule.Matches(enabled, direction, action, protocol, localPorts, localAddresses,
            expectedPort, expectedAddress));
    }

    [Fact]
    public void Rules_created_by_earlier_releases_are_found_by_display_name_and_address()
    {
        const string name = "TIA-MCP-192.168.1.10-8765";
        string legacy = WindowsFirewallRule.LegacyDisplayName(8765);
        Assert.Equal("TIA MCP TCP 8765", legacy);
        Assert.True(WindowsFirewallRule.IsSameRule(name, "192.168.1.10", name, legacy, "192.168.1.10"));
        Assert.True(WindowsFirewallRule.IsSameRule("TIA MCP TCP 8765", "192.168.1.10", name, legacy, "192.168.1.10"));
        Assert.False(WindowsFirewallRule.IsSameRule("TIA MCP TCP 8765", "192.168.1.11", name, legacy, "192.168.1.10"));
        Assert.False(WindowsFirewallRule.IsSameRule("TIA MCP TCP 8766", "192.168.1.10", name, legacy, "192.168.1.10"));
    }

    private const string Address = "192.168.1.10";
    private const int Port = 8765;
    private const string Name = "TIA-MCP-192.168.1.10-8765";
    private const string DisplayName = "TIA MCP TCP 8765";

    [Theory]
    [InlineData("192.168.216.128", "192.168.216.128", true)]
    [InlineData("192.168.216.128/255.255.255.255", "192.168.216.128", true)]
    [InlineData("192.168.216.128/32", "192.168.216.128", true)]
    [InlineData("192.168.216.128", "192.168.216.128/32", true)]
    [InlineData("192.168.216.1; 192.168.216.128/32 ,192.168.216.2", "192.168.216.128/255.255.255.255", true)]
    [InlineData("192.0.2.10-192.0.2.10", "192.0.2.10", true)]
    [InlineData("192.0.2.1; 192.0.2.10-192.0.2.10", "192.0.2.10/32", true)]
    [InlineData("192.0.2.10-192.0.2.10", "192.0.2.11", false)]
    [InlineData("192.0.2.10-192.0.2.11", "192.0.2.10", false)]
    [InlineData("::1-::1", "::1", false)]
    [InlineData("192.168.216.129/255.255.255.255", "192.168.216.128", false)]
    [InlineData("192.168.216.128/255.255.255.0", "192.168.216.128", false)]
    [InlineData("192.168.216.128/24", "192.168.216.128", false)]
    [InlineData("::1/32", "::1", false)]
    public void Status_and_legacy_rule_lookup_recognize_only_equivalent_host_addresses(string stored, string requested, bool expected)
    {
        Assert.Equal(expected, WindowsFirewallRule.Matches(true, 1, 1, 6, "8765", stored, "8765", requested));
        Assert.Equal(expected, WindowsFirewallRule.IsSameRule(DisplayName, stored, Name, DisplayName, requested));
    }

    [Theory]
    [InlineData("8765/32")]
    [InlineData("8765/255.255.255.255")]
    public void A_port_with_an_address_mask_does_not_match_the_requested_port(string stored)
    {
        Assert.False(WindowsFirewallRule.Matches(true, 1, 1, 6, stored, Address, "8765", Address));
    }

    [Fact]
    public void Settings_allow_inbound_subnet_tcp_on_the_requested_endpoint_without_application_or_service_properties()
    {
        var settings = WindowsFirewallRule.Settings(Name, DisplayName, Address, Port).ToDictionary(s => s.Property, s => s.Value);
        Assert.DoesNotContain("ApplicationName", settings.Keys);
        Assert.DoesNotContain("ServiceName", settings.Keys);
        Assert.Equal(0x7FFFFFFF, settings["Profiles"]);
        Assert.Equal(6, settings["Protocol"]);
        Assert.Equal(1, settings["Direction"]);
        Assert.Equal(1, settings["Action"]);
        Assert.Equal("LocalSubnet", settings["RemoteAddresses"]);
        Assert.Equal(Address, settings["LocalAddresses"]);
        Assert.Equal("8765", settings["LocalPorts"]);
        Assert.Equal(Name, settings["Name"]);
        Assert.Equal(DisplayName, settings["Description"]);
        Assert.Equal(true, settings["Enabled"]);
    }

    [Theory]
    [InlineData(Name, @"C:\Workbench\app.exe", null, true)]
    [InlineData(DisplayName, null, "ExampleService", true)]
    [InlineData(DisplayName, "", null, false)]
    public void Configure_replaces_only_matched_rules_scoped_to_an_application_or_service(
        string originalName, string? application, string? service, bool replace)
    {
        var original = new Rule { Name = originalName, LocalAddresses = Address, ApplicationName = application, ServiceName = service };
        var rules = new Rules { original };
        WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => new Rule());

        var configured = Assert.Single(rules);
        Assert.Equal(replace, !ReferenceEquals(original, configured));
        Assert.Equal(Name, configured.Name);
        Assert.True(configured.Enabled);
    }

    [Fact]
    public void Replacing_a_scoped_legacy_rule_preserves_other_rules_with_its_display_name()
    {
        var original = new Rule { Name = DisplayName, LocalAddresses = Address, ServiceName = "Service" };
        var other = new Rule { Name = DisplayName, LocalAddresses = "192.168.1.11" };
        var rules = new Rules { other, original };
        var fresh = new Rule();

        WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => fresh);

        Assert.Equal(2, rules.Count);
        Assert.Same(fresh, Assert.Single(rules, rule => rule.Name == Name));
        Assert.Same(other, Assert.Single(rules, rule => rule.Name == DisplayName));
        string removed = Assert.Single(rules.RemovedNames);
        Assert.StartsWith(Name, removed);
        Assert.NotEqual(Name, removed);
    }

    [Theory]
    [InlineData(Name)]
    [InlineData(DisplayName)]
    public void A_failed_add_restores_the_original_scoped_rule(string originalName)
    {
        var original = new Rule { Name = originalName, LocalAddresses = Address, ServiceName = "Service" };
        var rules = new Rules { original };
        var failure = new COMException("Cannot add rule.");
        string? nameDuringAdd = null;
        rules.BeforeAdd = () => { nameDuringAdd = original.Name; throw failure; };

        var thrown = Assert.Throws<COMException>(() => WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => new Rule()));

        Assert.Same(failure, thrown);
        Assert.Same(original, Assert.Single(rules));
        Assert.Equal(originalName, original.Name);
        Assert.Equal("Service", original.ServiceName);
        Assert.Empty(rules.RemovedNames);
        Assert.StartsWith(Name, nameDuringAdd);
        Assert.NotEqual(Name, nameDuringAdd);
    }

    [Fact]
    public void A_failed_add_and_failed_rename_back_preserve_both_exceptions_in_order()
    {
        var original = new Rule { Name = DisplayName, LocalAddresses = Address, ServiceName = "Service" };
        var rules = new Rules { original };
        var addError = new COMException("Cannot add rule.");
        var renameError = new COMException("Cannot restore rule name.");
        rules.BeforeAdd = () => { original.RenameError = renameError; throw addError; };

        var thrown = Assert.Throws<AggregateException>(() => WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => new Rule()));

        Assert.Collection(thrown.InnerExceptions, first => Assert.Same(addError, first), second => Assert.Same(renameError, second));
        Assert.Same(original, Assert.Single(rules));

        rules.BeforeAdd = null;
        var fresh = new Rule();
        WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () =>
        {
            Assert.Empty(rules);
            return fresh;
        });
        Assert.Same(fresh, Assert.Single(rules));
    }

    [Fact]
    public void Retrying_after_a_failed_remove_cleans_up_only_this_rules_temporary_names()
    {
        const string hex = "0123456789ABCDEF0123456789ABCDEF";
        var original = new Rule { Name = Name, LocalAddresses = Address, ServiceName = "Service" };
        var fresh = new Rule();
        var rules = new Rules { original };
        var removeError = new COMException("Cannot remove temporary rule.");
        rules.RemoveError = removeError;
        Assert.Same(removeError, Assert.Throws<COMException>(() => WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => fresh)));
        Assert.Contains(original, rules);
        Assert.Contains(fresh, rules);

        rules.RemoveError = null;
        var anotherTemporary = new Rule { Name = Name + "-" + hex };
        rules.Add(anotherTemporary);
        var neighbors = new[] { Name + "-manual", Name + "-" + hex[..31], Name + "-" + hex + "0", Name + "-" + hex[..31] + "G",
            Name + hex, "TIA-MCP-192.168.1.11-8765-" + hex }.Select(n => new Rule { Name = n }).ToArray();
        rules.AddRange(neighbors);
        WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => new Rule());

        Assert.DoesNotContain(original, rules);
        Assert.DoesNotContain(anotherTemporary, rules);
        Assert.Same(fresh, Assert.Single(rules, rule => rule.Name == Name));
        Assert.All(neighbors, neighbor => Assert.Contains(neighbor, rules));
    }

    [Fact]
    public void Configure_propagates_the_original_error_from_a_rule_property()
    {
        var failure = new COMException("Cannot read the firewall rule.");
        var rules = new[] { new UnreadableRule(failure) };
        var thrown = Assert.Throws<COMException>(() => WindowsFirewallRule.Configure(rules, Name, DisplayName, Address, Port, () => new Rule()));
        Assert.Same(failure, thrown);
    }

    private sealed class UnreadableRule(COMException failure)
    {
        public string Name => throw failure;
    }

    private sealed class Rules : List<Rule>
    {
        public List<string> RemovedNames { get; } = new();
        public Action? BeforeAdd { get; set; }
        public COMException? RemoveError { get; set; }

        public new void Add(Rule rule)
        {
            BeforeAdd?.Invoke();
            base.Add(rule);
        }

        public void Remove(string name)
        {
            RemovedNames.Add(name);
            if (RemoveError != null) throw RemoveError;
            RemoveAll(rule => string.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private sealed class Rule
    {
        public COMException? RenameError { get; set; }
        public string? Name
        {
            get;
            set
            {
                if (RenameError != null) throw RenameError;
                field = value;
            }
        }
        public string? Description { get; set; }
        public string? ApplicationName { get; set; }
        public string? ServiceName { get; set; }
        public int Protocol { get; set; }
        public string? LocalPorts { get; set; }
        public string? LocalAddresses { get; set; }
        public string? RemoteAddresses { get; set; }
        public int Direction { get; set; }
        public int Profiles { get; set; }
        public int Action { get; set; }
        public bool Enabled { get; set; }
    }
}
