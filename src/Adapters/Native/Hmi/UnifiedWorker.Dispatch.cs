#if HMI_UNIFIED
using System;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;

namespace TiaMcp.Adapters
{
    public sealed partial class PlcFoundationEngine
    {
        internal TiaMcp.Adapters.Native.Plc.IPlcOrganisationSession UnifiedPlcSession => EngineeringPlcSession;
        internal object? UnifiedReadFault => ReadEngineeringHmiReadFault != null ? ReadEngineeringHmiReadFault() : hmiReadFault;
        private MigrationPages? unifiedPages;
        internal MigrationPages UnifiedPages => unifiedPages ??= new MigrationPages();
        public HmiReply ReleaseUnifiedReadCursor(string cursor)
        {
            Check();
            return new HmiReply { Value = UnifiedPages.ReleaseCursor(cursor) };
        }

        private static object? DispatchUnified(UnifiedRequest request, UnifiedSession session)
        {
            switch (request.Operation)
            {
                case "GetUnifiedObjectProperties": return new UnifiedObjectServicesAdapter(session)
                    .ReadUnifiedObjectProperties(request.SoftwarePath, request.ObjectPathJson, request.Offset, request.Limit);
                case "SetUnifiedObjectProperties": return new UnifiedObjectServicesAdapter(session)
                    .UpdateUnifiedObjectProperties(request.SoftwarePath, request.ObjectPathJson, request.PropertiesJson, request.DryRun);
                case "SetUnifiedMultilingualProperty": return new UnifiedObjectServicesAdapter(session)
                    .UpdateUnifiedMultilingualProperty(request.SoftwarePath, request.ObjectPathJson, request.Property, request.Culture, request.RawText,
                        request.DryRun);
                case "ValidateUnifiedObject": return new UnifiedObjectServicesAdapter(session)
                    .ValidateUnifiedObject(request.SoftwarePath, request.ObjectPathJson);
                case "GetUnifiedCrossReferences": return new UnifiedObjectServicesAdapter(session)
                    .GetUnifiedCrossReferences(request.SoftwarePath, request.ObjectPathJson, request.Filter);
                case "ExportUnifiedEngineeringList": return new UnifiedObjectServicesAdapter(session)
                    .ExportUnifiedEngineeringList(request.SoftwarePath, request.Category, request.Name, request.DestinationDirectory, request.DryRun);
                case "ManageUnifiedLoggingTag": return new UnifiedObjectServicesAdapter(session)
                    .ManageUnifiedLoggingTag(request.SoftwarePath, request.TagPathJson, request.Action, request.Name, request.PropertiesJson, request
                        .DryRun);
                case "SetUnifiedLogDuration": return new UnifiedObjectServicesAdapter(session)
                    .SetUnifiedLogDuration(request.SoftwarePath, request.DurationPathJson, request.Kind, request.Days, request.Hours, request.Minutes,
                        request.Seconds, request.HundredNanoseconds, request.DryRun);
                case "ManageUnifiedOpcUaAlarmType": return new UnifiedObjectServicesAdapter(session)
                    .ManageUnifiedOpcUaAlarmType(request.SoftwarePath, request.Name, request.NodeId, request.Connection, request.Action, request.DryRun);
                case "GetUnifiedPlantObject": return new UnifiedObjectServicesAdapter(session)
                    .ReadUnifiedPlantObject(request.PlantPath, request.ObjectPathJson, request.Offset, request.Limit);
                case "ManageUnifiedPlantNode": return new UnifiedObjectServicesAdapter(session)
                    .ManageUnifiedPlantNode(request.PlantPath, request.Action, request.PlantObjectType, request.PropertiesJson, request.DryRun);
                case "SetUnifiedPlantObject": return new UnifiedObjectServicesAdapter(session)
                    .UpdateUnifiedPlantObject(request.PlantPath, request.ObjectPathJson, request.PropertiesJson, request.DryRun);
                case "GetUnifiedObjectEvents": return new UnifiedUiModelAdapter(session)
                    .ReadUnifiedObjectEvents(request.SoftwarePath, request.ObjectPathJson, request.Offset, request.Limit);
                case "ManageUnifiedObjectParts": return new UnifiedUiModelAdapter(session)
                    .ManageUnifiedObjectParts(request.SoftwarePath, request.ObjectPathJson, request.Action, request.CollectionProperty, request.PartName,
                        request.PartIndex, request.PartKind, request.PropertiesJson, request.ConfirmDelete, request.DryRun);
                case "ManageUnifiedDynamization": return new UnifiedUiModelAdapter(session)
                    .ManageUnifiedDynamization(request.SoftwarePath, request.ObjectPathJson, request.PropertyName, request.Action, request.DynamizationKind,
                        request.PropertiesJson, request.MappingEntriesJson, request.ConfirmDelete, request.DryRun);
                case "ManageUnifiedScreenLayout": return new UnifiedUiModelAdapter(session)
                    .ManageUnifiedScreenLayout(request.SoftwarePath, request.ObjectPathJson, request.Action, request.Name, request.PropertiesJson, request
                        .ConfirmDelete, request.DryRun);
                case "ManageUnifiedListEntries": return new UnifiedUiModelAdapter(session)
                    .ManageUnifiedListEntries(request.SoftwarePath, request.Category, request.ListName, request.Action, request.EntryKey, request.EntryJson,
                        request.ConfirmDelete, request.DryRun);
                case "GetUnifiedAlarmCommon": return new UnifiedUiModelAdapter(session)
                    .ReadUnifiedAlarmCommon(request.SoftwarePath, request.Category, request.Name, request.Offset, request.Limit);
                case "GetUnifiedAuditSettings": return new UnifiedUiModelAdapter(session)
                    .ReadUnifiedAuditSettings(request.SoftwarePath, request.Category, request.Name, request.Offset, request.Limit);
                case "ImportUnifiedEngineeringList": return new UnifiedEngineeringAdapter(session)
                    .ImportUnifiedEngineeringList(request.SoftwarePath, request.Category, request.FilePath, request.ExpectedNamesJson, request.DryRun,
                        request.Overwrite);
                case "ListUnifiedEngineeringObjects": return new UnifiedEngineeringAdapter(session)
                    .ReadUnifiedEngineeringObjects(request.SoftwarePath, request.Category, request.Name, request.Offset, request.Limit);
                case "ManageUnifiedEngineeringObject": return new UnifiedEngineeringAdapter(session)
                    .ManageUnifiedEngineeringObject(request.SoftwarePath, request.Category, request.Name, request.Action, request.PropertiesJson, request
                        .DryRun, request.TextsJson);
                case "ManageUnifiedEvent": return new UnifiedEventsAdapter(session)
                    .ManageUnifiedEvent(request.SoftwarePath, request.ObjectPathJson, request.EventType, request.Action, request.PropertyName, request
                        .ScriptPropertiesJson, request.ExpectedToken, request.DryRun);
                case "ExchangeUnifiedTags": return new UnifiedExchangeAdapter(session)
                    .ExchangeUnifiedTags(request.SoftwarePath, request.Action, request.Directory, request.TagTable, request.FileName, request
                        .ExpectedTagNamesJson, request.DryRun, request.Overwrite);
                case "ExchangeUnifiedScriptModules": return new UnifiedExchangeAdapter(session)
                    .ExchangeUnifiedScriptModules(request.SoftwarePath, request.Action, request.Directory, request.ModuleName, request.FileName, request
                        .DryRun, request.Overwrite);
                case "ImportUnifiedOpcUaAlarms": return new UnifiedExchangeAdapter(session)
                    .ImportUnifiedOpcUaAlarms(request.SoftwarePath, request.ConnectionName, request.Action, request.XmlPath, request.DisplayName, request
                        .DryRun, request.Overwrite);
                case "SetUnifiedGlobalScript": return new GlobalScriptEditAdapter(session)
                    .UpdateUnifiedGlobalScript(request.SoftwarePath, request.ExpectedProject, request.ModuleName, request.ScriptCode, request.DryRun,
                        request.ExpectedToken, request.Action);
                case "GetUnifiedGraphicSelection": return new GraphicSelectionAdapter(session, new MigrationReadAdapter(session))
                    .ReadUnifiedGraphicSelection(request.SoftwarePath, request.ExpectedProject, request.ScreenPath, request.ItemNamesJson, request.Cursor,
                        request.PageSize, request.BudgetMs);
                case "GetUnifiedRuntimeSettings": return new RuntimeSettingsAdapter(session)
                    .ReadUnifiedRuntimeSettings(request.SoftwarePath, request.ExpectedProject, request.FieldsJson);
                case "SetUnifiedRuntimeSettings": return new RuntimeSettingsAdapter(session)
                    .UpdateUnifiedRuntimeSettings(request.SoftwarePath, request.ExpectedProject, request.ChangesJson, request.DryRun, request
                        .ExpectedToken);
                case "ListUnifiedGlobalScripts": return new MigrationReadAdapter(session)
                    .ListUnifiedGlobalScripts(request.SoftwarePath, request.ExpectedProject, request.Cursor, request.PageSize, request.BudgetMs);
                case "GetUnifiedGlobalScript": return new MigrationReadAdapter(session)
                    .ReadUnifiedGlobalScript(request.SoftwarePath, request.ExpectedProject, request.ModuleName, request.Cursor, request.PageSize, request
                        .BudgetMs);
                case "ListUnifiedTagDefinitions": return new MigrationReadAdapter(session)
                    .ReadUnifiedTagDefinitions(request.SoftwarePath, request.ExpectedProject, request.Cursor, request.PageSize, request.BudgetMs);
                case "GetUnifiedScreenBranch": return new MigrationReadAdapter(session)
                    .ReadUnifiedScreenBranch(request.SoftwarePath, request.ExpectedProject, request.ScreenPath, request.ItemName, request.BranchJson,
                        request.Cursor, request.PageSize, request.BudgetMs);
                case "GetUnifiedLibraryType": return new MigrationReadAdapter(session)
                    .ReadUnifiedLibraryType(request.SoftwarePath, request.ExpectedProject, request.TypePath, request.Version, request.Cursor, request
                        .PageSize, request.BudgetMs);
                case "ListUnifiedLibraryFolderEntries": return new MigrationReadAdapter(session)
                    .ListUnifiedLibraryFolder(request.SoftwarePath, request.ExpectedProject, request.FolderPath, request.Cursor, request.PageSize, request
                        .BudgetMs);
                case "GetUnifiedFaceplateInstance": return new MigrationReadAdapter(session)
                    .ReadUnifiedFaceplateInstance(request.SoftwarePath, request.ExpectedProject, request.ScreenPath, request.ItemName, request.TypePath,
                        request.Version, request.Cursor, request.PageSize, request.BudgetMs);
                case "ReleaseUnifiedReadCursor": return new MigrationReadAdapter(session).ReleaseUnifiedReadCursor(request.Cursor);
                default: throw new ArgumentException("Unregistered Unified operation: " + request.Operation);
            }
        }
    }
}
#endif
