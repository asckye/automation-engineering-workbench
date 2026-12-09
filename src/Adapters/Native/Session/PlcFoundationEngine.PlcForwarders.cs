using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.TechnologicalObjects;

namespace TiaMcp.Adapters
{
    // Transitional forwarders to the PLC members that moved out of the engine into the PLC domain classes (ARCH-4D; ARCH-4 plan
    // section 1.2, recipe R5). Same names and signatures as the moved members; no native call. Kept apart from
    // PlcFoundationEngine.Forwarders.cs because the Adapters.Contracts tests link that file and declare their own engine stand-ins
    // for these members (ReadSelection, Plcs, ReadProjectTree, ReadAttributes). ARCH-4D-5c deletes this file once every caller
    // reaches the owner.
    public sealed partial class PlcFoundationEngine
    {
        // ARCH-4D-5c: PlcSessionPort (engine.X) and HardwareAddressingSteps (owned by PlcReadOperations since ARCH-4D-1, as are Plcs,
        // Blocks, Tables, ReadProjectTree and ReadAttributes below).
        internal PlcReadCandidate<PlcSoftware> ReadSelection(string softwarePath) => domains.PlcRead.ReadSelection(softwarePath);
        // ARCH-4D-5c: as above.
        internal void RequireTargetOffline(PlcReadCandidate<PlcSoftware> selected) => domains.PlcRead.RequireTargetOffline(selected);
        // ARCH-4D-5c: PlcSessionPort (engine.X) and WorkerFamilyCallbacks.
        internal IEnumerable<Located<PlcSoftware>> Plcs() => domains.PlcRead.Plcs();
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal IEnumerable<Located<PlcBlock>> Blocks(string plc) => domains.PlcRead.Blocks(plc);
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal IEnumerable<Located<PlcTagTable>> Tables(string plc) => domains.PlcRead.Tables(plc);
        // ARCH-4D-5c: host callbacks WorkerFamilyCallbacks sets and PlcSessionPort (engine.X) invokes (owned by PlcExchangeOperations
        // since ARCH-4D-2).
        internal Func<object, string>? EngineeringBlockGroupPath
        { get => domains.PlcExchange.EngineeringBlockGroupPath; set => domains.PlcExchange.EngineeringBlockGroupPath = value; }
        // ARCH-4D-5c: as above.
        internal Action<string?>? EngineeringRecordExportPath
        { get => domains.PlcExchange.EngineeringRecordExportPath; set => domains.PlcExchange.EngineeringRecordExportPath = value; }
        // ARCH-4D-5c: WorkerSessionCallbacks (project validation tree).
        internal string ReadProjectTree() => domains.PlcRead.ReadProjectTree();
        // ARCH-4D-5c: PlcFoundationEngine.ProjectSelection.cs (project details).
        private static PlcAttributeValue[] ReadAttributes(Siemens.Engineering.IEngineeringObject item) => PlcReadOperations.ReadAttributes(item);
        // ARCH-4D-5c: PlcSessionPort (engine.X) reads the organisation identity and host callbacks (owned by PlcOrganisationOperations
        // since ARCH-4D-3, like every member below).
        internal string organisationWorkerIdentity => domains.PlcOrganisation.organisationWorkerIdentity;
        // ARCH-4D-5c: as above.
        internal Func<Dictionary<string, object?>, string>? OrganisationEvidenceJson => domains.PlcOrganisation.OrganisationEvidenceJson;
        // ARCH-4D-5c: as above.
        internal Action<Exception>? OrganisationExportFailure => domains.PlcOrganisation.OrganisationExportFailure;
        // ARCH-4D-5c: as above.
        internal Action<Exception, string>? OrganisationLogFailure => domains.PlcOrganisation.OrganisationLogFailure;
        // ARCH-4D-5c: as above.
        internal void RememberB5Container(object container, string path) => domains.PlcOrganisation.RememberB5Container(container, path);
        // ARCH-4D-5c: the per-request PlcB5Adapter (PlcB5LegacyDocuments, PlcB5DocumentExchange, PlcB5Documents).
        internal string B5ContainerPath(object? container) => domains.PlcOrganisation.B5ContainerPath(container);
        // ARCH-4D-5c: as above.
        internal Func<string, Func<bool>, bool>? PlcB5AutoOffline => domains.PlcOrganisation.PlcB5AutoOffline;
        // ARCH-4D-5c: as above.
        internal Func<string, object>? PlcB5DocumentPreflight => domains.PlcOrganisation.PlcB5DocumentPreflight;
        // ARCH-4D-5c: the per-request SafetySession, SafetyValidationSession, OptionalSession, LegacyOptionalAdapter,
        // OptionalProductSession, PutGetAccess and SecuritySession (same expression as the moved PlcB5Session).
        internal Native.Plc.IPlcOrganisationSession PlcB5Session => domains.PlcSession;
    }
}
