using System;
using System.Collections.Generic;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The root PLC exports, imports and creates and the block-document export (root rows, plc-analysis). Port shims: the moved
    // bodies keep the engine member names they used (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class PlcExchangeOperations
    {
        private readonly AdapterDomains domains;
        internal PlcExchangeOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        private EngineeringProject? project => domains.Context.Project;
        private EngineeringProject Project() => domains.Context.RequireProject();
        private IPlcBindingView lifecycle => domains.Context.Binding;
        // The per-request PlcSessionPort still takes the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession? EngineeringPlcOrganisationSession => domains.PlcOrganisation.EngineeringPlcOrganisationSession;
        // Session-owner identity check; stays an engine member.
        private void RequireProjectIdentity(string expectedProjectFile) => domains.Engine.RequireProjectIdentity(expectedProjectFile);
        // The shared result helpers stay engine members (the root BindProject uses them).
        private static string Child(string path, string name) => PlcFoundationEngine.Child(path, name);
        private static void Depth(int depth) => PlcFoundationEngine.Depth(depth);
        private PlcMutationResult Mutation(string operation, bool dryRun, IEnumerable<string>? names = null, bool scoped = false)
            => domains.Engine.Mutation(operation, dryRun, names, scoped);
        // Owned by PlcReadOperations since ARCH-4D-1.
        private PlcReadCandidate<PlcSoftware> ReadSelection(string softwarePath) => domains.PlcRead.ReadSelection(softwarePath);
        private void RequireTargetOffline(PlcReadCandidate<PlcSoftware> selected) => domains.PlcRead.RequireTargetOffline(selected);
        private T WithTargetOffline<T>(PlcReadCandidate<PlcSoftware> selected, Func<T> action) => domains.PlcRead.WithTargetOffline(selected, action);
        private PlcSoftware ReadPlc(string softwarePath) => domains.PlcRead.ReadPlc(softwarePath);
        private PlcSoftware Plc(string path) => domains.PlcRead.Plc(path);
        private PlcTagTable Table(string plc, string path) => domains.PlcRead.Table(plc, path);
        private IEnumerable<Located<PlcTagTable>> Tables(string plc) => domains.PlcRead.Tables(plc);
        private static IEnumerable<Located<PlcBlockGroup>> BlockGroups(PlcBlockGroup group, string path = "", int depth = 0)
            => PlcReadOperations.BlockGroups(group, path, depth);
        private static IEnumerable<Located<PlcTypeGroup>> TypeGroups(PlcTypeGroup group, string path = "", int depth = 0)
            => PlcReadOperations.TypeGroups(group, path, depth);
        private static IEnumerable<Located<PlcTagTableGroup>> TagGroups(PlcTagTableGroup group, string path = "", int depth = 0)
            => PlcReadOperations.TagGroups(group, path, depth);
        private static PlcTechnologyReadRow TechnologyMetadata(TechnologicalInstanceDB item) => PlcReadOperations.TechnologyMetadata(item);
    }
}
