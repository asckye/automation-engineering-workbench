using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using static TiaMcpServer.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcpServer.ModelContextProtocol
{
    internal static partial class PlcSemanticHazardAnalyzer
    {
        private const int MaxTransitionRows = 2000;

        internal static IEnumerable<JsonObject> ExtractStateMachines(BlockDocument block, List<NetworkInfo> networks, string file, List<JsonObject> skipped)
        {
            var (cases, writes) = ReadCaseModel(block, networks);
            var evaluated = new List<StateCase>();
            foreach (var c in cases.OrderBy(c => c.Start))
            {
                string? reason = c.Variable.Length == 0 || c.End < 0 ? c.SkipReason
                    : !writes.Contains(c.Variable) ? "selector not assigned in this block" : null;
                if (reason == null) evaluated.Add(c);
                else skipped.Add(new JsonObject { ["block"] = block.BlockName, ["file"] = file, ["line"] = c.Line, ["reason"] = reason });
            }
            var byVariable = evaluated.ToLookup(c => c.Variable, StringComparer.OrdinalIgnoreCase);
            foreach (var group in byVariable)
            {
                var labels = group.SelectMany(c => c.Branches.Select(b => (c.Network, Branch: b)))
                    .OrderBy(b => b.Network).ThenBy(b => b.Branch.Position).SelectMany(b => b.Branch.Labels);
                var assignments = writes[group.Key].Where(w => w.Owner == null || w.Owner.End >= 0).ToArray();
                yield return MachineRow(block, file, DisplaySymbol(group.Key, byVariable), group.First().Network, labels, assignments);
            }
        }

        private static JsonObject MachineRow(BlockDocument block, string file, string variable, int network,
            IEnumerable<StateLabel> labels, StateWrite[] writes)
        {
            var states = labels.GroupBy(l => LabelKey(l.Text), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(),
                StringComparer.OrdinalIgnoreCase);
            var undefined = new JsonArray();
            var targets = ResolveTargets(states, writes, undefined);
            var ordered = states.Values.OrderBy(s => s.Symbolic).ThenBy(s => s.Symbolic ? 0 : s.Low).ToList();
            var start = ordered.FirstOrDefault(s => !s.Symbolic && !s.Undeclared);
            var entries = new HashSet<string>();
            var exits = new HashSet<string>();
            var transitions = new JsonArray();
            var diagram = new StateDiagram(ordered);
            int transitionCount = 0, unresolved = 0;
            bool xml = block.Format == "SimaticML";
            foreach (var write in writes)
            {
                string toText = write.ToText;
                string? to = write.Target is decimal value ? targets[value].Text
                    : states.TryGetValue(LabelKey(toText), out var named) && named.Symbolic ? named.Text : null;
                if (write.Branch == null && write.Owner == null) Transition("*", StateDiagram.AnyState);
                else if (write.Branch == null) Transition("ELSE", StateDiagram.ElseState);
                else foreach (var label in write.Branch.Labels) Transition(states[LabelKey(label.Text)].Text);

                void Transition(string from, string? diagramFrom = null)
                {
                    if (from != to)
                    {
                        if (to != null) entries.Add(to);
                        if (write.Branch != null) exits.Add(from);
                    }
                    if (to == null) unresolved++;
                    transitionCount++;
                    if (transitions.Count < MaxTransitionRows)
                        transitions.Add(new JsonObject { ["from"] = from, ["to"] = to, ["toText"] = toText, ["line"] = write.Line,
                            ["network"] = xml ? write.Network : (int?)null });
                    diagram.Add(diagramFrom ?? from, to, write.Line);
                }
            }
            var stateRows = new JsonArray();
            var noEntry = new JsonArray();
            var noExit = new JsonArray();
            foreach (var state in ordered)
            {
                var row = new JsonObject { ["label"] = state.Text, ["line"] = state.Line, ["symbolic"] = state.Symbolic };
                if (state.Undeclared) row["undeclared"] = true;
                stateRows.Add(row);
                if (!entries.Contains(state.Text) && state != start) noEntry.Add(state.Text);
                if (!exits.Contains(state.Text)) noExit.Add(state.Text);
            }
            var machine = new JsonObject { ["block"] = block.BlockName, ["file"] = file, ["variable"] = variable, ["language"] = "SCL",
                ["lineKind"] = xml ? "network" : "file", ["network"] = xml ? network : (int?)null, ["states"] = stateRows,
                ["transitions"] = transitions, ["stateCount"] = stateRows.Count, ["transitionCount"] = transitionCount,
                ["noExit"] = noExit, ["noEntry"] = noEntry, ["undefinedTargets"] = undefined, ["unresolvedTransitions"] = unresolved,
                ["mermaid"] = diagram.Render(), ["truncated"] = diagram.Truncated };
            if (transitionCount > MaxTransitionRows) machine["transitionsTruncated"] = true;
            return machine;
        }

        private static string LabelKey(string text) => text.StartsWith("#", StringComparison.Ordinal) ? text.Substring(1) : text;

        private static Dictionary<decimal, StateLabel> ResolveTargets(Dictionary<string, StateLabel> states, StateWrite[] writes, JsonArray undefined)
        {
            var targets = new Dictionary<decimal, StateLabel>();
            var ranges = states.Values.Where(s => !s.Symbolic).OrderBy(s => s.Low).ToList();
            int range = 0;
            var firstWrites = writes.Where(w => w.Target.HasValue).GroupBy(w => w.Target!.Value).Select(g => g.First()).ToList();
            foreach (var write in firstWrites.OrderBy(w => w.Target))
            {
                decimal value = write.Target!.Value;
                string text = value.ToString(CultureInfo.InvariantCulture);
                while (range < ranges.Count && ranges[range].High < value) range++;
                if (!states.TryGetValue(text, out var state))
                {
                    if (range < ranges.Count && ranges[range].Low <= value) state = ranges[range];
                    else states.Add(text, state = new StateLabel(text, value, value, write.Line, undeclared: true));
                }
                targets.Add(value, state);
            }
            foreach (var write in firstWrites.Where(w => targets[w.Target!.Value].Undeclared))
                undefined.Add(new JsonObject { ["value"] = write.Target, ["line"] = write.Line });
            return targets;
        }

        private sealed class StateDiagram
        {
            internal const string ElseState = "\0else", AnyState = "\0any";
            private const string UnknownState = "\0unknown";
            private const int MaxStates = 200, MaxTransitions = 1000;
            private readonly Dictionary<string, string> ids = new();
            private readonly List<string> lines = new() { "stateDiagram-v2" };
            private readonly List<(string From, string To, int Line)> edges = new();
            private readonly HashSet<(string From, string To)> seen = new();
            private int count;
            private bool hasElse, hasAny, hasUnknown;
            internal bool Truncated { get; private set; }

            internal StateDiagram(List<StateLabel> states)
            {
                Truncated = states.Count > MaxStates;
                foreach (var state in states.Take(MaxStates))
                    Node(state.Text, state.Text, "s_" + ids.Count.ToString(CultureInfo.InvariantCulture));
            }

            private void Node(string key, string label, string id)
            {
                if (ids.Count == MaxStates) { Truncated = true; return; }
                ids.Add(key, id);
                lines.Add("state \"" + PlcDocumentationLogic.MermaidLabel(label) + "\" as " + id);
            }

            internal void Add(string from, string? to, int line)
            {
                hasElse |= from == ElseState;
                hasAny |= from == AnyState;
                hasUnknown |= to == null;
                if (++count > MaxTransitions) Truncated = true;
                if (from != ElseState && from != AnyState && !ids.ContainsKey(from) || to != null && !ids.ContainsKey(to)) return;
                var target = to ?? UnknownState;
                if (edges.Count < MaxTransitions && seen.Add((from, target))) edges.Add((from, target, line));
            }

            internal string Render()
            {
                if (hasElse) Node(ElseState, "ELSE", "s_else");
                if (hasAny) Node(AnyState, "any state", "s_any");
                if (hasUnknown) Node(UnknownState, "?", "s_unknown");
                foreach (var edge in edges)
                    if (ids.TryGetValue(edge.From, out string? from) && ids.TryGetValue(edge.To, out string? to))
                        lines.Add(FormattableString.Invariant($"{from} --> {to} : L{edge.Line}"));
                return string.Join("\n", lines);
            }
        }
    }
}
