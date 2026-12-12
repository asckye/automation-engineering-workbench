using System;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed class TargetStatePolicyTests
    {
        private static readonly DateTime Date = new DateTime(638000000000000001, DateTimeKind.Unspecified);
        private static TargetState Block(string? fingerprint, DateTime date, string name = "Main") =>
            new TargetState("FC", name, "Group", date, Date, Date, fingerprint, fingerprint == null ? "unavailable-inconsistent" : "available");

        [Fact]
        public void Matched_fingerprints_take_precedence_over_dates_and_order()
        {
            var first = Block("one", Date);
            var second = Block("two", Date, "Other");
            TargetState[] admitted = { first, second }, observed = { second, Block("one", Date.AddTicks(1)) };
            TargetStatePolicy.RequireSame(admitted, observed);
            Assert.Equal(TargetStatePolicy.Canonical(admitted), TargetStatePolicy.Canonical(observed));
            Changed(admitted, new[] { second, Block("different", Date) });
            Changed(admitted, new[] { first });
            Changed(new[] { first }, admitted);
        }

        [Theory]
        [InlineData(null, "fingerprint"), InlineData("fingerprint", null), InlineData(null, null)]
        public void Dates_include_kind_and_ticks_when_either_fingerprint_is_unavailable(string? before, string? after)
        {
            var admitted = new[] { Block(before, Date) };
            TargetStatePolicy.RequireSame(admitted, new[] { Block(after, Date) });
            Changed(admitted, new[] { Block(after, Date.AddTicks(1)) });
            Changed(admitted, new[] { Block(after, DateTime.SpecifyKind(Date, DateTimeKind.Utc)) });
        }

        [Fact]
        public void Block_code_type_interface_and_table_timestamps_participate()
        {
            var next = Date.AddTicks(1);
            Changed(new[] { Block(null, Date) }, new[] { new TargetState("FC", "Main", "Group", Date, Date, next) });
            Changed(new[] { new TargetState("UDT", "Item", "", Date, Date) }, new[] { new TargetState("UDT", "Item", "", Date, next) });
            Changed(new[] { new TargetState("TagTable", "Tags", "", Date) }, new[] { new TargetState("TagTable", "Tags", "", next) });
        }

        [Fact]
        public void Only_existing_names_in_the_destination_enter_the_state_hash()
        {
            var group = new[] { Block(null, Date), Block(null, Date, "Other") };
            var selection = TargetStatePolicy.Replaced(group, item => item.Name, new[] { "MAIN", "New" }).ToArray();
            Assert.Same(group[0], Assert.Single(selection));
            Assert.Empty(TargetStatePolicy.Replaced(group, item => item.Name, new[] { "New" }));
            string Hash(string groupPath, TargetState[] states) => TargetStatePolicy.PlanHash("19", "P.ap19", "ImportBlocks", "devices/CPU",
                "Unit", groupPath, true, new[] { "IgnoreUnitAttributes" }, null, new string('0', 64), states);
            string reviewed = Hash("Group", selection);
            Assert.Matches("^[0-9a-f]{64}$", reviewed);
            Assert.Null(TargetStatePolicy.Mismatch(reviewed, Hash("Group", selection)));
            Assert.Equal("arguments-or-target", TargetStatePolicy.Mismatch(reviewed, Hash("Other", selection)));
            Assert.Equal("target-changed", TargetStatePolicy.Mismatch(reviewed, Hash("Group", Array.Empty<TargetState>())));
        }

        private static void Changed(TargetState[] admitted, TargetState[] observed)
        {
            var error = Assert.Throws<AdapterPreconditionException>(() => TargetStatePolicy.RequireSame(admitted, observed));
            Assert.False(error.IsArgument);
            Assert.Equal("expectedPlanHash", error.ParamName);
            Assert.Equal("target-changed", error.Condition);
        }
    }
}
