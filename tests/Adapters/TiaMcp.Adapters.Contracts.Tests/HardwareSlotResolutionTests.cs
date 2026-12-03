using Siemens.Engineering;
using Siemens.Engineering.HW;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class HardwareSlotResolutionTests
{
    private readonly PlcFoundationEngine engine = new("21");
    private readonly Device station = new() { Name = "Station" };
    private readonly Project project;
    private readonly DeviceItem cpu;
    private readonly AddressController controller = new();
    private readonly List<(string Item, string Attribute)> reads = new();

    public HardwareSlotResolutionTests()
    {
        engine.ConfigureFixture();
        engine.ProjectConnectionCreated!(new TiaPortal());
        project = engine.NewProject("Fixture");
        engine.ProjectRetrieved!(project);
        project.Devices.Add(station);
        cpu = Item(station, "CPU", 1, "6ES7 214-1AG40-0XB0", "CPU 1214C DC/DC/DC");
        cpu.Services[typeof(AddressController)] = controller;
    }

    private DeviceItem Item(HardwareObject parent, string name, int position, string orderNumber, string typeName = "", string? unread = null)
    {
        var item = new DeviceItem { Parent = parent, Name = name };
        item.AttributeReader = attribute => {
            reads.Add((name, attribute));
            if (attribute == unread) throw new NotSupportedException(attribute);
            return attribute switch {
                "PositionNumber" => position, "OrderNumber" => orderNumber,
                "TypeName" => typeName, "TypeIdentifier" => "Module:" + name, _ => throw new NotSupportedException(attribute)
            };
        };
        parent.DeviceItems.Add(item);
        return item;
    }

    private void Register(DeviceItem item, AddressIoType ioType = AddressIoType.Input, int start = 0) =>
        controller.RegisteredAddresses.Add(new Address { Parent = item, StartAddress = start, Length = 8, IoType = ioType });

    private Dictionary<string, object?>[] Read() =>
        Assert.IsType<Dictionary<string, object?>[]>(engine.ReadHardwareAddressing(["Station"], ["CPU"]).Meta["registeredAddresses"]);

    private void AssertReads(params string[] items)
    {
        string[] attributes = ["PositionNumber", "TypeIdentifier", "OrderNumber", "TypeName"];
        Assert.Equal(items.SelectMany(item => attributes.Select(attribute => (item, attribute))), reads);
        Assert.Empty(station.Calls);
    }

    [Fact]
    public void Owner_with_an_order_number_is_its_own_slot()
    {
        Register(Item(station, "DI", 3, "6ES7 131-6BF01-0BA0"));
        var row = Assert.Single(Read());
        Assert.Equal("owner", row["slotSource"]);
        Assert.Equal(0, row["slotDepth"]);
        Assert.Equal(Assert.IsType<string[]>(row["ownerPath"]), Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(3, row["slotPositionNumber"]);
        Assert.Equal("Module:DI", row["slotTypeIdentifier"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        AssertReads("DI");
    }

    [Fact]
    public void S7_1200_onboard_sub_item_takes_the_cpu_slot()
    {
        Register(Item(cpu, "DI 14/DQ 10_1", 2, ""));
        var row = Assert.Single(Read());
        Assert.Equal(2, row["ownerPositionNumber"]);
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(1, row["slotPositionNumber"]);
        Assert.Equal("6ES7 214-1AG40-0XB0", row["slotOrderNumber"]);
        Assert.Equal("CPU 1214C DC/DC/DC", row["slotTypeName"]);
    }

    [Fact]
    public void Et200sp_submodule_takes_the_module_slot()
    {
        var remote = new Device { Name = "Remote" };
        project.Devices.Add(remote);
        var head = Item(remote, "IM", 0, "6ES7 155-6AU01-0BN0");
        var module = Item(head, "DI", 2, "6ES7 131-6BF01-0BA0");
        Register(Item(module, "DI 8x24VDC ST_1", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(new[] { "Remote", "IM", "DI" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(2, row["slotPositionNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", row["slotOrderNumber"]);
        AssertReads("DI 8x24VDC ST_1", "DI");
        Assert.Empty(remote.Calls);
    }

    [Fact]
    public void Gsd_submodule_without_order_numbers_takes_the_head_slot()
    {
        var head = Item(station, "Head", 0, "GSD-HEAD-1");
        var module = Item(head, "Module", 1, "");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(2, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "Head" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(0, row["slotPositionNumber"]);
        Assert.Equal("GSD-HEAD-1", row["slotOrderNumber"]);
    }

    [Fact]
    public void Walk_stops_at_the_device_without_reading_it()
    {
        Register(Item(station, "Module", 2, ""));
        var row = Assert.Single(Read());
        Assert.Equal("not-found", row["slotSource"]);
        Assert.Null(row["slotDepth"]);
        Assert.Null(row["slotPath"]);
        Assert.Null(row["slotPositionNumber"]);
        Assert.Null(row["slotOrderNumber"]);
        Assert.Null(row["slotTypeName"]);
        Assert.Null(row["slotTypeIdentifier"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        AssertReads("Module");
    }

    [Fact]
    public void Unreadable_order_number_on_an_ancestor_stops_the_walk_as_not_read()
    {
        var module = Item(cpu, "Module", 2, "", unread: "OrderNumber");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("not-read", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU", "Module" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
        Assert.Null(row["slotPositionNumber"]);
        Assert.Null(row["slotOrderNumber"]);
        Assert.Null(row["slotTypeName"]);
        Assert.Null(row["slotTypeIdentifier"]);
        AssertReads("Channel", "Module");
    }

    [Fact]
    public void Unreadable_position_on_the_slot_item_keeps_its_order_number()
    {
        var module = Item(station, "DI", 2, "6ES7 131-6BF01-0BA0", unread: "PositionNumber");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Null(row["slotPositionNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", row["slotOrderNumber"]);
        Assert.Equal(new[] { "PositionNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
    }

    [Fact]
    public void Walk_is_bounded_by_the_maximum_depth()
    {
        var item = Item(station, "Level 1", 1, "");
        for (int level = 2; level <= 10; level++) item = Item(item, "Level " + level, 1, "");
        Register(item);
        var row = Assert.Single(Read());
        Assert.Equal("not-found", row["slotSource"]);
        AssertReads(Enumerable.Range(3, 8).Reverse().Select(i => "Level " + i).ToArray());
    }

    [Fact]
    public void Shared_items_are_read_once_per_call()
    {
        var head = Item(station, "Head", 0, "GSD-HEAD-1");
        for (int i = 0; i < 2; i++)
        {
            var submodule = Item(head, "Channel " + i, i, "");
            Register(submodule, AddressIoType.Input, i);
            Register(submodule, AddressIoType.Output, i);
        }
        for (int call = 0; call < 2; call++)
        {
            reads.Clear();
            var rows = Read();
            Assert.Equal(4, rows.Length);
            Assert.All(rows, row => Assert.Equal("GSD-HEAD-1", row["slotOrderNumber"]));
            AssertReads("Channel 0", "Head", "Channel 1");
        }
    }
}
