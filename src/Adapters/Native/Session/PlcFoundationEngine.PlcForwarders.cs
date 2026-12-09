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
        // ARCH-4D-5c: PlcSessionPort (engine.X), HardwareAddressingSteps, the Compile and exchange partials (owned by
        // PlcReadOperations since ARCH-4D-1, like every member in this file).
        internal PlcReadCandidate<PlcSoftware> ReadSelection(string softwarePath) => domains.PlcRead.ReadSelection(softwarePath);
        // ARCH-4D-5c: as above.
        internal void RequireTargetOffline(PlcReadCandidate<PlcSoftware> selected) => domains.PlcRead.RequireTargetOffline(selected);
        // ARCH-4D-5c: PlcSessionPort (engine.X) and WorkerFamilyCallbacks.
        internal IEnumerable<Located<PlcSoftware>> Plcs() => domains.PlcRead.Plcs();
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal IEnumerable<Located<PlcBlock>> Blocks(string plc) => domains.PlcRead.Blocks(plc);
        // ARCH-4D-5c: PlcSessionPort (engine.X) and the exchange partial PlcFoundationEngine.Software.cs.
        internal IEnumerable<Located<PlcTagTable>> Tables(string plc) => domains.PlcRead.Tables(plc);
        // ARCH-4D-5c: WorkerSessionCallbacks (project validation tree).
        internal string ReadProjectTree() => domains.PlcRead.ReadProjectTree();
        // ARCH-4D-5c: PlcFoundationEngine.ProjectSelection.cs (project details).
        private static PlcAttributeValue[] ReadAttributes(Siemens.Engineering.IEngineeringObject item) => PlcReadOperations.ReadAttributes(item);
        // ARCH-4D-3: PlcFoundationEngine.Compile.cs.
        private string[] CheckProjectOfflineProviders() => domains.PlcRead.CheckProjectOfflineProviders();
        // ARCH-4D-2: the exchange partials (PlcFoundationEngine.Software.cs and the Plc export and import files), like every member below.
        private T WithTargetOffline<T>(PlcReadCandidate<PlcSoftware> selected, Func<T> action) => domains.PlcRead.WithTargetOffline(selected, action);
        // ARCH-4D-2: as above.
        private PlcSoftware ReadPlc(string softwarePath) => domains.PlcRead.ReadPlc(softwarePath);
        // ARCH-4D-2: as above.
        private PlcSoftware Plc(string path) => domains.PlcRead.Plc(path);
        // ARCH-4D-2: as above.
        private PlcTagTable Table(string plc, string path) => domains.PlcRead.Table(plc, path);
        // ARCH-4D-2: as above.
        private static IEnumerable<Located<PlcBlockGroup>> BlockGroups(PlcBlockGroup group, string path = "", int depth = 0)
            => PlcReadOperations.BlockGroups(group, path, depth);
        // ARCH-4D-2: as above.
        private static IEnumerable<Located<PlcTypeGroup>> TypeGroups(PlcTypeGroup group, string path = "", int depth = 0)
            => PlcReadOperations.TypeGroups(group, path, depth);
        // ARCH-4D-2: as above.
        private static IEnumerable<Located<PlcTagTableGroup>> TagGroups(PlcTagTableGroup group, string path = "", int depth = 0)
            => PlcReadOperations.TagGroups(group, path, depth);
        // ARCH-4D-2: as above (PlcSpecialExport.cs).
        private static PlcTechnologyReadRow TechnologyMetadata(TechnologicalInstanceDB item) => PlcReadOperations.TechnologyMetadata(item);
    }
}
