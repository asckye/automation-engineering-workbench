using TiaMcp.Adapters.Contracts;

namespace Siemens.Engineering.HW
{
    public enum InterfaceOperatingModes { IoController = 1, IoDevice = 2 }
    public enum TransferAreaType { None }
    public class TransferArea : HardwareObject
    {
        public TransferAreaType Type { get; set; }
        public string Direction { get; set; } = "";
        public int PositionNumber { get; set; }
        public int LocalToPartnerLength { get; set; }
        public int PartnerToLocalLength { get; set; }
        public List<Address> LocalAddresses { get; } = [];
        public List<Address> PartnerAddresses { get; } = [];
        public TransferAreaMappingRuleComposition TransferAreaMappingRules { get; } = [];
    }
    public abstract class TransferAreaCollection<T> : List<T>, System.Collections.IEnumerable
    {
        internal Exception? EnumerationFailure;
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
            => EnumerationFailure == null ? GetEnumerator() : throw EnumerationFailure;
    }
    public sealed class TransferAreaComposition : TransferAreaCollection<TransferArea>
    {
        public TransferArea? Find(int position) => this.SingleOrDefault(area => area.PositionNumber == position);
        public TransferArea Create(string name, TransferAreaType type) => throw new NotSupportedException();
    }
    public sealed class TransferAreaMappingRule : HardwareObject
    {
        public int PositionNumber { get; set; }
        public int Begin { get; set; }
        public int End { get; set; }
        public int Offset { get; set; }
        public AddressIoType IoType { get; set; }
        public DeviceItem? Target { get; set; }
    }
    public sealed class TransferAreaMappingRuleComposition : TransferAreaCollection<TransferAreaMappingRule>
    {
        public TransferAreaMappingRule Create() => throw new NotSupportedException();
    }
    public sealed class MulticastableTransferArea : HardwareObject
    {
        public TransferAreaType Type { get; set; }
        public string Direction { get; set; } = "";
        public string Comment { get; set; } = "";
        public int DataLength { get; set; }
        public List<Address> Addresses { get; } = [];
        public List<MulticastableTransferArea> PartnerTransferAreas { get; } = [];
    }
    public sealed class MulticastableTransferAreaComposition : List<MulticastableTransferArea>
    {
        public MulticastableTransferArea Create(Features.NetworkInterface partner, TransferAreaType type, string name = "", int length = 0)
            => throw new NotSupportedException();
        public MulticastableTransferArea Create(MulticastableTransferArea sender, TransferAreaType type) => throw new NotSupportedException();
    }

    public enum CertificateSupportedServiceName { None }
    public sealed class CertificateSupportedService : HardwareObject
    {
        public ushort Id { get; set; }
        public string ServiceGroupName { get; set; } = "";
        public CertificateSupportedServiceName ServiceType { get; set; }
    }
    public sealed class CertificateSupportedServiceComposition : List<CertificateSupportedService>
    {
        public CertificateSupportedService? Find(ushort id) => this.SingleOrDefault(service => service.Id == id);
        public CertificateSupportedService Create(ushort id, string group, CertificateSupportedServiceName type) => throw new NotSupportedException();
    }
}

namespace Siemens.Engineering.HW.Features
{
    public sealed class CertificateManagementConfiguration : IEngineeringService
    {
        public string Usage { get; set; } = "TIAPortal";
        public bool CertificateExpirationEventActivated { get; set; }
        public ushort RemainingCertificateLifetime { get; set; }
        public CertificateSupportedServiceComposition CertificateSupportedServices { get; } = [];
    }
}

namespace Siemens.Engineering.HW.Utilities
{
    public sealed class CardReaderPscProvider : HardwareUtility
    {
        public void Export(Device device, FileInfo file) => throw new NotSupportedException();
    }
}

namespace TiaMcp.Adapters
{
    // ARCH-4D-5a (recipe R3): HardwareModules.cs moved into HardwareDeviceOperations (class header rename).
    public sealed partial class HardwareDeviceOperations
    {
        private Siemens.Engineering.HW.Device? HardwareResolveDevice(string path) => ResolveEngineeringDevice!(path) as Siemens.Engineering.HW.Device;
        private static string ShortExceptionMessage(Exception error) => error.Message;
        // Same as production HardwareDevices.NormalizeOrderNumber (that file is not linked here): all spaces removed.
        private static string NormalizeOrderNumber(string value) => (value ?? string.Empty).Replace(" ", "").Trim();
        internal Func<string, int, List<HardwareCatalogEntry>>? CatalogSearch;
        private List<HardwareCatalogEntry> HardwareLegacySearchHardwareCatalog(string order, int limit)
            => CatalogSearch == null ? throw new NotSupportedException() : CatalogSearch(order, limit);
    }
}
