using System.Reflection;
using Siemens.Engineering;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class OptionalReadTests
{
    [Fact]
    public void Unavailable_fields_keep_first_seen_order_and_ordinal_case_up_to_32_names()
    {
        var meta = new Dictionary<string, object?>();
        var error = new IOException();
        foreach (string field in new[] { "name", "Name", "name" }.Concat(Enumerable.Range(1, 31).Select(i => $"field{i}")))
            OptionalRead.Unavailable(meta, field, error);

        Assert.Equal(new[] { "name", "Name" }.Concat(Enumerable.Range(1, 30).Select(i => $"field{i}")),
            Assert.IsType<List<string>>(meta["unavailableFields"]));
        Assert.Equal(false, meta["dataComplete"]);
    }

    [Fact]
    public void A_successful_read_leaves_the_completeness_flag_as_it_found_it()
    {
        var meta = new Dictionary<string, object?>();
        Assert.True(OptionalRead.TryRead(meta, "count", () => 2, out int count));
        Assert.Equal(2, count);
        Assert.Empty(meta);

        meta["dataComplete"] = true;
        Assert.False(OptionalRead.TryRead(meta, "name", () => throw new IOException(), out string? name));
        Assert.Null(name);
        Assert.True(OptionalRead.TryRead(meta, "count", () => 3, out count));
        Assert.Equal(3, count);
        Assert.Equal(false, meta["dataComplete"]);
    }

    [Fact]
    public void Missing_and_unsupported_members_stay_silent_through_reflection()
    {
        var meta = new Dictionary<string, object?>();
        foreach (var error in new Exception[] { new MissingMemberException(), new MissingFieldException(), new MissingMethodException(),
            new EngineeringNotSupportedException("Unsupported") })
        {
            Assert.False(OptionalRead.TryRead(meta, "isDefault", () => throw error, out bool _));
            Assert.False(OptionalRead.TryRead(meta, "isDefault", () => throw new TargetInvocationException(new TargetInvocationException(error)), out bool _));
        }
        Assert.Empty(meta);
    }

    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException("Message must not be read.");
        public override string ToString() => throw new InvalidOperationException("ToString must not be called.");
    }

    [Fact]
    public void A_wrapped_failure_records_only_field_names_and_completeness()
    {
        var meta = new Dictionary<string, object?>();
        Assert.False(OptionalRead.TryRead(meta, "tags", () => throw new TargetInvocationException(new UnreadableException()), out int count));

        Assert.Equal(0, count);
        Assert.Equal(2, meta.Count);
        Assert.Equal(false, meta["dataComplete"]);
        Assert.Equal("tags", Assert.Single(Assert.IsType<List<string>>(meta["unavailableFields"])));
    }
}
