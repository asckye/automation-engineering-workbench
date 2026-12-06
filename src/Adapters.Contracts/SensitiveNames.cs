using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Adapters.Contracts;

// One source for the sensitive-name terms, normalisers and mask texts. Each consumer keeps its own predicate, exclusions,
// traversal and choice of mask; a term list here only replaces the literal that consumer used before (same order and
// spelling). Studio Core, WriteGuard and the VCI fixture link this file because they do not reference this assembly.
#if TIA_STANDALONE_VERSION_CATALOG
internal static class SensitiveNames
#else
public static class SensitiveNames
#endif
{
    // Mask texts.
    public const string Bullet = "••••";
    public const string Bracketed = "[REDACTED]";
    public const string Guard = "<redacted>";
    public const string LowerBracketed = "[redacted]";
    public const string CleanupNotice = "(redacted; recover from retained backup)";

    // Assignment markers: journal pair names and the pair regexes of the journal, V4 diagnostics and native failure text.
    public const string AssignmentMarkerAlternation = "password|passwd|pwd|secret|token|key|credential";
    public static readonly IReadOnlyList<string> AssignmentMarkers = List("password", "passwd", "pwd", "secret", "token", "key", "credential");

    // Journal names after LettersAndDigitsLower: password names, broad credential names, response credential suffixes.
    public static readonly IReadOnlyList<string> JournalPasswordContains = List("password", "passwd");
    public static readonly IReadOnlyList<string> JournalPasswordExact = List("pwd", "sk");
    public static readonly IReadOnlyList<string> JournalBroadContains = List("secret", "credential", "authorization");
    public static readonly IReadOnlyList<string> JournalResponseContains = List("passphrase");
    public static readonly IReadOnlyList<string> JournalResponseSuffixes = List("apikey", "accesskey", "privatekey", "secretkey", "signingkey", "clientsecret");
    // The journal digest rule (Sensitive) adds these and excludes the release key.
    public static readonly IReadOnlyList<string> JournalDigestContains = List("token");
    public static readonly IReadOnlyList<string> JournalDigestSuffixes = List("key", "keys");
    public static readonly IReadOnlyList<string> JournalDigestExclusions = List("releasekey");

    // Diagnostic bundle fields after LettersAndDigitsLower, with the four public identifier suffixes that stay readable.
    public static readonly IReadOnlyList<string> DiagnosticContains = List("pwd", "key", "token", "password", "passwd", "passphrase", "secret",
        "credential", "authorization", "cookie");
    public static readonly IReadOnlyList<string> DiagnosticExclusionSuffixes = List("releasekey", "processkey", "hostsessionkey", "publickeytoken");
    // Account fields after ToLowerInvariant; "name" counts only beside a path.
    public static readonly IReadOnlyList<string> DiagnosticAccountFields = List("user", "username", "account");
    public const string DiagnosticAccountPathField = "name";

    // Approval page parameters after WithoutSeparatorsLower.
    public static readonly IReadOnlyList<string> ApprovalParameterNames = List("key", "keys", "accesskey", "privatekey", "protectedkey", "apikey",
        "xapikey", "token", "accesstoken", "refreshtoken", "apikeys", "accesskeys", "privatekeys", "passwd", "pwd", "passphrase", "secret",
        "clientsecret", "credential", "credentials", "authorization", "proxyauthorization", "cookie");

    // Rollback cleanup targets (contains, ordinal ignore case).
    public static readonly IReadOnlyList<string> RollbackCleanupContains = List("password", "secret", "token", "credential");

    // Security reply fields removed after ToLowerInvariant.
    public static readonly IReadOnlyList<string> SecurityReplyFields = List("password", "serverpassword", "newpassword", "privatekey", "rawdata",
        "pem", "certificatedata", "messagedata", "detailmessagedata", "lastfailure");

    // Field names removed or matched by individual contracts (ordinal ignore case unless stated).
    public const string PasswordField = "password";
    public const string TokenField = "token";
    public const string PreviewTokenField = "previewToken";
    // Ordinal: the PLC provider's forbidden character alphabet.
    public const string InvalidPasswordCharactersField = "invalidPasswordCharacters";

    // Policy scalar suffixes (ordinal ignore case) that keep numeric or Boolean credential policy values visible.
    public static readonly IReadOnlyList<string> PolicyScalarSuffixes = List("validity", "count", "length", "attempts", "enabled");

    // Unicode letters and digits only, then lower-case invariant.
    public static string LettersAndDigitsLower(string name) => new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    // Underscores and hyphens removed, then lower-case invariant.
    public static string WithoutSeparatorsLower(string name) => name.Replace("_", "").Replace("-", "").ToLowerInvariant();

    private static IReadOnlyList<string> List(params string[] terms) => Array.AsReadOnly(terms);
}
