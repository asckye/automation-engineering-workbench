using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Security;
using TiaMcp.Core.Protocol.V4;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests;

public sealed class SensitiveNamesTests
{
    public static IEnumerable<object[]> TermLists() => typeof(SensitiveNames).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(IReadOnlyList<string>)).Select(field => new object[] { field.Name });

    [Theory, MemberData(nameof(TermLists))]
    public void Term_lists_are_non_empty_distinct_and_lower_case(string list)
    {
        var terms = (IReadOnlyList<string>)typeof(SensitiveNames).GetField(list)!.GetValue(null)!;
        Assert.NotEmpty(terms);
        Assert.Equal(terms.Count, terms.Distinct(StringComparer.Ordinal).Count());
        Assert.All(terms, term => Assert.Equal(term.ToLowerInvariant(), term));
        Assert.All(terms, term => Assert.False(string.IsNullOrWhiteSpace(term)));
        // Read-only views: a consumer cannot change another consumer's vocabulary.
        Assert.False(terms is string[]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)terms).Add("x"));
    }

    [Fact]
    public void Alternation_joins_the_assignment_markers_in_order()
        => Assert.Equal(string.Join("|", SensitiveNames.AssignmentMarkers), SensitiveNames.AssignmentMarkerAlternation);

    [Fact]
    public void Masks_keep_their_texts()
    {
        Assert.Equal("••••", SensitiveNames.Bullet);
        Assert.Equal("[REDACTED]", SensitiveNames.Bracketed);
        Assert.Equal("<redacted>", SensitiveNames.Guard);
        Assert.Equal("[redacted]", SensitiveNames.LowerBracketed);
        Assert.Equal("(redacted; recover from retained backup)", SensitiveNames.CleanupNotice);
        Assert.Equal(SensitiveNames.Bullet, CallJournalPayload.Hidden);
    }

    // The composed patterns equal the consumer literals; FIX-REDACT-1 (approved 2026-12-06) appended passphrase and cookie.
    [Fact]
    public void Composed_pair_patterns_equal_the_previous_literals()
    {
        Assert.Equal(@"(?i)\b[\w.-]*(?:password|passwd|pwd|secret|token|key|credential|passphrase|cookie)[\w.-]*\s*[=:]\s*([^\s&;,""'<>]+)",
            CallJournalPayload.PairSecretPattern);
        Assert.Equal(@"(?i)\b([\w.-]*(?:password|passwd|pwd|secret|token|key|credential|passphrase|cookie)[\w.-]*\s*[=:]\s*)[^\s&;,""'<>]+",
            CallJournalPayload.PairReplacePattern);
        Assert.Equal(@"(?i)\b(?<name>[\w.-]*(?:password|passwd|pwd|secret|token|key|credential|passphrase|cookie)[\w.-]*)\s*(?::=|[=:])\s*"
            + @"(?<value>""[^""]*""|'[^']*'|[^\s&;,""'<>]+)", NativeFailureDiagnostics.CredentialPair);
        Assert.Equal(@"(?i)\b([\w.-]*(?:password|passwd|pwd|secret|token|key|credential|passphrase|cookie)[\w.-]*\s*(?::=|[=:])\s*)"
            + @"(?:""([^""]*)""?|'([^']*)'?|([^\s&;,""'<>]+))", NativeFailureText.AssignmentPairs);
    }

    [Theory]
    [InlineData("Pass_Word-1", "password1")]
    [InlineData("X-API.Key", "xapikey")]
    [InlineData("Пароль_2", "пароль2")]
    public void Letters_and_digits_lower_matches_the_journal_and_diagnostic_normaliser(string name, string expected)
        => Assert.Equal(expected, SensitiveNames.LettersAndDigitsLower(name));

    [Theory]
    [InlineData("Pass_Word-1", "password1")]
    [InlineData("X-API.Key", "xapi.key")]
    public void Without_separators_lower_strips_only_underscores_and_hyphens(string name, string expected)
        => Assert.Equal(expected, SensitiveNames.WithoutSeparatorsLower(name));
}
