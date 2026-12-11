namespace Spaarke.Rules.Migration.Input;

/// <summary>
/// Guard for the legacy data folder (enforcement-ladder rung "guard", root CLAUDE.md section 16).
/// The folder holds credentials and personal data in files whose names start with
/// <c>tblAppToken</c>, <c>tblUserInfo</c> or <c>Sessions</c>, including their
/// <c>*_dss_tracking.json</c> companions. Nothing in this tool may open, hash, count or list the
/// contents of such a file. Every path that reaches the file system passes through
/// <see cref="EnsureAllowed"/> FIRST, before any file-system call.
/// </summary>
public static class ForbiddenTables
{
    /// <summary>Name prefixes (matched case-insensitively on the final path segment).</summary>
    public static IReadOnlyList<string> ForbiddenPrefixes { get; } = ["tblAppToken", "tblUserInfo", "Sessions"];

    /// <summary>The last segment of a path (either separator), trimmed. A bare name is returned as is.</summary>
    public static string FinalSegment(string? pathOrName)
    {
        if (string.IsNullOrEmpty(pathOrName))
        {
            return string.Empty;
        }

        var trimmed = pathOrName.TrimEnd('/', '\\');
        var cut = trimmed.LastIndexOfAny(['/', '\\']);
        return (cut >= 0 ? trimmed[(cut + 1)..] : trimmed).Trim();
    }

    /// <summary>True when the final segment of <paramref name="pathOrName"/> starts with a forbidden prefix.</summary>
    public static bool IsForbidden(string? pathOrName)
    {
        var name = FinalSegment(pathOrName);
        foreach (var prefix in ForbiddenPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Throws <see cref="ForbiddenTableException"/> when the name is forbidden. Touches no file.</summary>
    public static void EnsureAllowed(string? pathOrName)
    {
        if (IsForbidden(pathOrName))
        {
            throw new ForbiddenTableException(FinalSegment(pathOrName));
        }
    }
}

/// <summary>Raised when something asks to read a forbidden legacy file. The file was never opened.</summary>
public sealed class ForbiddenTableException : Exception
{
    public ForbiddenTableException(string fileName)
        : base($"Refused: '{fileName}' is a forbidden legacy table (credentials or personal data). It was not opened.")
    {
        FileName = fileName;
    }

    public string FileName { get; }
}
