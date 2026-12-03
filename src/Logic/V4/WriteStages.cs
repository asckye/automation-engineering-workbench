using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static TiaMcp.Logic.V4.StageState;

namespace TiaMcp.Logic.V4
{
    public static class WriteStages
    {
        private delegate Stages Profile(StageState primary, JsonObject? data);

        private static readonly IReadOnlyDictionary<string, Profile> Profiles = new Dictionary<string, Profile>(StringComparer.Ordinal)
        {
            ["ImportPlcBlock"] = SingleImport,
            ["ImportPlcType"] = SingleImport,
            ["ImportPlcTagTable"] = SingleImport,
            ["ImportPlcBlocksFromDirectory"] = BatchImport,
            ["ImportPlcProgramFromDirectory"] = BatchImport,
            ["RepairAndReimportPlcBlock"] = Repair,
            ["CompilePlcSoftware"] = Compiler,
            ["CompilePlcDiagnostics"] = Compiler,
            ["SaveProject"] = (save, _) => new Stages(NotApplicable, NotApplicable, NotApplicable, save, NotApplicable, NotApplicable),
            ["DownloadPlc"] = (download, _) => new Stages(NotApplicable, NotDone, NotApplicable, NotApplicable, download, NotDone)
        };

        internal static IEnumerable<string> Tools => Profiles.Keys;

        // The longest wire value is "not-applicable". Some declared ports fit a text page before final decoration.
        private static readonly int MaximumJsonChars = ",\"stages\":".Length
            + V4Json.Serialize(new Stages(NotApplicable, NotApplicable, NotApplicable, NotApplicable, NotApplicable, NotApplicable)).Length;
        internal static int ReservedJsonChars(string tool) => Profiles.ContainsKey(tool) ? MaximumJsonChars : 0;

        public static Stages? For(string tool, JsonObject envelope)
        {
            if (!Profiles.TryGetValue(tool, out var profile) || (string?)envelope["meta"]?["tool"] != tool) return null;
            var primary = FromOutcome((string?)envelope["meta"]?["outcome"]);
            return primary.HasValue ? profile(primary.Value, envelope["data"] as JsonObject) : null;
        }

        private static StageState? FromOutcome(string? outcome) => outcome switch {
            "succeeded" => Done,
            "failed" => Failed,
            "partial" => Partial,
            "unknown" => Unknown,
            "rejected-before-operation" or "read-failed" => NotDone,
            _ => null
        };

        private static Stages SingleImport(StageState write, JsonObject? data)
        {
            var readback = write != NotDone && data?["evidence"]?["verifiedAbsent"] is JsonValue proof && proof.TryGetValue<bool>(out var absent) && absent
                ? Done : NotDone;
            return new Stages(write, readback, NotDone, NotDone, NotDone, NotDone);
        }

        private static Stages BatchImport(StageState write, JsonObject? _) => new Stages(write, NotDone, NotDone, NotDone, NotDone, NotDone);
        private static Stages Compiler(StageState compile, JsonObject? _) => new Stages(NotApplicable, NotApplicable, compile, NotDone, NotDone, NotDone);

        private static Stages Repair(StageState aggregate, JsonObject? data)
        {
            StageState Item(string tool)
            {
                var row = (data?["items"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(item => (string?)item["tool"] == tool);
                if (row == null || (string?)row["status"] == "not-started" || aggregate == NotDone) return NotDone;
                var state = FromOutcome((string?)row["result"]?["meta"]?["outcome"]) ?? NotDone;
                return aggregate == Done && state != Done ? NotDone : state;
            }

            var write = Item("ImportPlcBlock");
            var compile = Item("CompilePlcDiagnostics");
            if (aggregate == Unknown && write != Unknown && compile != Unknown)
            {
                // An interrupted batch may retain only earlier child results. Attribute the uncertainty to the last evidenced stage.
                if (compile != NotDone) compile = Unknown;
                else write = Unknown;
            }
            return new Stages(write, NotDone, compile, NotDone, NotDone, NotDone);
        }
    }
}
