using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Core.Security;

// One source for the sensitive-name terms, normalisers and mask texts. Each consumer keeps its own predicate, exclusions,
// traversal and choice of mask. IsCredentialName is the reference credential-name rule: the journal digest rule,
// diagnostic bundles and rollback cleanup mask at least what it masks. IsJournalDigestName is the shared
// journal-digest predicate of the call journal and the V4 native failure diagnostics. WriteGuard and the VCI fixture
// link this file because they do not reference this assembly.
public static class SensitiveNames
{
    // Mask texts.
    public const string Bullet = "••••";
    public const string Bracketed = "[REDACTED]";
    public const string Guard = "<redacted>";
    public const string LowerBracketed = "[redacted]";
    public const string CleanupNotice = "(redacted; recover from retained backup)";

    // Assignment markers: journal pair names and the pair regexes of the journal, V4 diagnostics and native failure text.
    // "authorization" is not a marker: its value pattern would capture the scheme word (Bearer, Basic, Digest).
    public const string AssignmentMarkerAlternation = "password|passwd|pwd|secret|token|key|credential|passphrase|cookie";
    public static readonly IReadOnlyList<string> AssignmentMarkers = List("password", "passwd", "pwd", "secret", "token", "key", "credential",
        "passphrase", "cookie");

    // "pwd" counts anywhere in a normalised name; "sk" is too short for anything but the whole name.
    public const string PasswordAbbreviation = "pwd";
    public const string SecretKeyAbbreviation = "sk";

    // Journal names after LettersAndDigitsLower: password names, broad credential names, response credential suffixes.
    public static readonly IReadOnlyList<string> JournalPasswordContains = List("password", "passwd", PasswordAbbreviation);
    public static readonly IReadOnlyList<string> JournalPasswordExact = List(SecretKeyAbbreviation);
    public static readonly IReadOnlyList<string> JournalBroadContains = List("secret", "credential", "authorization");
    public static readonly IReadOnlyList<string> JournalResponseContains = List("passphrase");
    public static readonly IReadOnlyList<string> JournalResponseSuffixes = List("apikey", "accesskey", "privatekey", "secretkey", "signingkey",
        "clientsecret");
    // The journal digest rule (IsJournalDigestName) adds these to IsCredentialName and excludes the release key and the Open Pipe
    // request-correlation id (clientCookie, declared in every contract baseline).
    public static readonly IReadOnlyList<string> JournalDigestContains = List("token", "cookie");
    public static readonly IReadOnlyList<string> JournalDigestSuffixes = List("key", "keys");
    public static readonly IReadOnlyList<string> JournalDigestExclusions = List("releasekey", "clientcookie");

    // Diagnostic bundle fields after LettersAndDigitsLower, with the four public identifier suffixes that stay readable.
    public static readonly IReadOnlyList<string> DiagnosticContains = List("pwd", "key", "token", "password", "passwd", "passphrase", "secret",
        "credential", "authorization", "cookie");
    public static readonly IReadOnlyList<string> DiagnosticExclusionSuffixes = List("releasekey", "processkey", "hostsessionkey", "publickeytoken");
    // Account fields after ToLowerInvariant; "name" counts only beside a path.
    public static readonly IReadOnlyList<string> DiagnosticAccountFields = List("user", "username", "account");
    public const string DiagnosticAccountPathField = "name";

    // Approval page parameters after WithoutSeparatorsLower; the page adds "pwd" anywhere and the whole name "sk".
    public static readonly IReadOnlyList<string> ApprovalParameterNames = List("key", "keys", "accesskey", "privatekey", "protectedkey", "apikey",
        "xapikey", "token", "accesstoken", "refreshtoken", "apikeys", "accesskeys", "privatekeys", "passwd", "pwd", "passphrase", "secret",
        "clientsecret", "credential", "credentials", "authorization", "proxyauthorization", "cookie", "secretkey", "signingkey");

    // Rollback cleanup targets (contains, ordinal ignore case).
    public static readonly IReadOnlyList<string> RollbackCleanupContains = List("password", "secret", "token", "credential");

    // Security reply fields removed after ToLowerInvariant. No security tool declares a token or cookie output field.
    public static readonly IReadOnlyList<string> SecurityReplyFields = List("password", "serverpassword", "newpassword", "privatekey", "rawdata",
        "pem", "certificatedata", "messagedata", "detailmessagedata", "lastfailure", "token", "accesstoken", "refreshtoken", "cookie");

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

    // Reference credential-name rule (journal V1d): password names, passphrases, credential key suffixes, secret,
    // credential and authorization names.
    public static bool IsCredentialName(string name)
    {
        string normalized = LettersAndDigitsLower(name);
        return ResponseCredential(normalized) || JournalBroadContains.Any(term => normalized.Contains(term));
    }

    // Response credential rule (journal V1e): the reference rule without the secret, credential and authorization names,
    // which replies also use for states and options.
    public static bool IsResponseCredentialName(string name) => ResponseCredential(LettersAndDigitsLower(name));

    // Journal digest rule: IsCredentialName plus token, cookie and key names, without the digest exclusions.
    public static bool IsJournalDigestName(string key)
    {
        string name = LettersAndDigitsLower(key);
        if (JournalDigestExclusions.Contains(name)) return false;
        return IsCredentialName(key) || JournalDigestContains.Any(term => name.Contains(term))
            || JournalDigestSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));
    }

    // Start of a pair value after optional whitespace, one '=' or ':' and optional whitespace; -1 without a separator.
    public static int PairValueStart(string text, int offset)
    {
        while (offset < text.Length && char.IsWhiteSpace(text[offset])) offset++;
        if (offset == text.Length || text[offset] != '=' && text[offset] != ':') return -1;
        do { offset++; } while (offset < text.Length && char.IsWhiteSpace(text[offset]));
        return offset;
    }

    private static bool ResponseCredential(string normalized)
        => JournalPasswordContains.Any(term => normalized.Contains(term)) || JournalPasswordExact.Contains(normalized)
            || JournalResponseContains.Any(term => normalized.Contains(term))
            || JournalResponseSuffixes.Any(suffix => normalized.EndsWith(suffix, StringComparison.Ordinal));

    private static IReadOnlyList<string> List(params string[] terms) => Array.AsReadOnly(terms);
}
