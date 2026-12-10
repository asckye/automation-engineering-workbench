using Siemens.Engineering.HW;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Hardware;
using Xunit;

namespace Siemens.Engineering.HW
{
    public enum AddressIoType { None, Input, Output }
    public sealed class Address
    {
        public AddressIoType IoType { get; set; }
        public int Length { get; set; }
        private int start;
        internal Action? OnSet;
        public int StartAddress { get => start; set { OnSet?.Invoke(); start = value; } }
    }

    public sealed class AttributeInfo { public string Name => "Value"; public string AccessMode => "ReadWrite"; }

    public partial class DeviceItem
    {
        internal Func<int> ReadValue = () => 1;
        internal Action<object?> SetValue = _ => throw new InvalidOperationException("Attribute refused");
        public AttributeInfo[] GetAttributeInfos() => new[] { new AttributeInfo() };
        public object GetAttribute(string name) => ReadValue();
        public void SetAttribute(string name, object? value) => SetValue(value);
        public List<Address> Addresses { get; } = new();
    }
}

namespace TiaMcp.Adapters
{
    public sealed partial class PlcFoundationEngine
    {
        // The linked step runner lives in EngineeringSteps (ARCH-4B-1); the fixture reaches it through the engine as before.
        private EngineeringSteps? steps;
        internal HardwareAddressingReply RunHmiStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject, bool writing = true)
            => (steps ??= new EngineeringSteps(this)).RunHmiStep(tool, action, requiresProject, writing);
        internal bool IsProjectNull() => !Bound;
        internal IDisposable AcquireHmiEditAccess() => throw new InvalidOperationException("Unexpected edit lock.");
        internal void RecordExportFailure(Exception error) { }
        internal DeviceItem Module { get; } = new();
        private void Check() { }
    }
    // ARCH-4D-5a (recipe R3): HardwareLegacyWrites.Scalars.cs moved into HardwareDeviceOperations; the stand-ins only it calls moved
    // here from the engine stand-in (class header rename), and three shims reach the engine stand-in, whose two members they use
    // became internal (access only). The facade itself is built over the engine by the linked DeviceAdd fakes. ARCH-4D-5b: the linked
    // HardwareAddressing.cs moved into the facade too, so HardwareLegacyItem and HardwareProjectMissing moved here from the engine
    // stand-in with their bodies (class header rename); they read the engine's fixture state (Module, Bound).
    public sealed partial class HardwareDeviceOperations
    {
        private DeviceItem Module => engine.Module;
        private bool Bound => engine.Bound;
        private DeviceItem? HardwareLegacyItem(string path) => path == "PLC/IO" ? Module : null;
        private bool HardwareProjectMissing() => !Bound;
        private void Check() { }
        private DeviceItem? HardwareResolveItem(string path) => HardwareLegacyItem(path);
        private static Dictionary<string, object?> HardwareStepMeta(DateTime? time, bool success) => EngineeringSteps.HardwareStepMeta(time, success);
        private static List<object?> HardwareToArray(IEnumerable<string> values) => values.Cast<object?>().ToList();
        private static string HardwareAttributeTypes(AttributeInfo info) => "System.Int32";
        private static bool HardwareAttributeWritable(AttributeInfo info) => info.AccessMode == "ReadWrite";
        private static string HardwareExceptionDetail(Exception error) => error.Message;
        private object HardwareBuildDeviceItemNetworkReadbackJson(string path) => new { path };
        private static bool HardwareTryCoerceAttributeValue(string value, object? oldValue, AttributeInfo info, out object typed, out string problem)
        {
            bool parsed = int.TryParse(value, out var number);
            typed = number;
            problem = parsed ? "" : "Expected an Int32";
            return parsed;
        }
    }
}
namespace TiaMcp.Adapters
{
    internal sealed partial class EngineeringSteps
    {
        private readonly PlcFoundationEngine engine;
        internal EngineeringSteps(PlcFoundationEngine engine) => this.engine = engine;
        private PlcFoundationEngine EngineeringPlcSession => engine;
        private Func<string, bool, Func<Dictionary<string, object?>, string>, HardwareAddressingReply>? EngineeringServicesStep => null;
        // ARCH-4D-5c: the linked HardwareGroupCreation.cs and HardwareGroupOperations.cs call the owner directly; the stand-in moved here
        // from the engine stand-in (class header rename).
        internal static Dictionary<string, object?> HardwareStepMeta(DateTime? time, bool success) => new() { ["success"] = success };
    }
}

namespace TiaMcp.Engine.Tests
{
    public sealed class HardwareReadbackTests
    {
        [Theory, InlineData(false), InlineData(true)]
        public void Complete_module_readback_detects_a_moved_output(bool moved)
        {
            var engine = new PlcFoundationEngine();
            var input = new Address { IoType = AddressIoType.Input, StartAddress = 2, Length = 1 };
            var output = new Address { IoType = AddressIoType.Output, StartAddress = 4, Length = 1 };
            engine.Module.Addresses.AddRange(new[] { input, output });
            input.OnSet = () => {
                if (moved) output.StartAddress = 8;
                throw new InvalidOperationException("Start address refused");
            };
            var reply = engine.HardwareDevice.SetHardwareIoAddress("PLC/IO", "Input", 8);
            Assert.False(reply.Ok);
            Assert.Equal(moved, reply.MayHaveChanged);
            Assert.Equal(moved, reply.OutcomeUnknown);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void Scalar_setters_verify_the_stored_value_on_net48(bool cpu, bool lost)
        {
            var engine = new PlcFoundationEngine();
            engine.Module.SetValue = _ => throw (lost ? new TimeoutException() : new InvalidOperationException("Value refused"));
            var result = cpu
                ? engine.HardwareDevice.HardwareLegacySetCpuCommonSettings("PLC/IO", new() { ["Value"] = new HardwareScalar { Kind = "number", Text = "8" } })
                : engine.HardwareDevice.HardwareLegacySetDeviceItemAttribute("PLC/IO", "Value", "8");
            Assert.Equal(lost, result.OutcomeUnknown);
            Assert.Equal(lost, result.MayHaveChanged);
            if (!cpu && !lost) Assert.True(result.Meta.TryGetValue("apiCallSuccess", out var success) && success is false);
        }

        [Fact]
        public void Only_detached_matching_attribute_values_settle_a_failed_set()
        {
            var refused = new InvalidOperationException();
            var proxy = new object();
            Assert.True(HardwareAddressingPolicy.ScalarUnchanged(refused, true, 4, () => 4));
            Assert.False(HardwareAddressingPolicy.ScalarUnchanged(refused, true, 4, () => "4"));
            Assert.False(HardwareAddressingPolicy.ScalarUnchanged(refused, true, proxy, () => proxy));
            Assert.False(HardwareAddressingPolicy.ScalarUnchanged(refused, false, null, () => null));
            Assert.False(HardwareAddressingPolicy.ScalarUnchanged(refused, true, 4, () => throw new IOException()));
            Assert.False(HardwareAddressingPolicy.ScalarUnchanged(new TimeoutException(), true, 4, () => 4));
        }
    }
}

namespace TiaMcp.Adapters.Native.Hmi
{
    internal static class HmiReadSafety
    {
        internal static bool ConnectionUnavailable(Exception error) => HmiReadPolicy.ConnectionUnavailable(error);
    }
}
